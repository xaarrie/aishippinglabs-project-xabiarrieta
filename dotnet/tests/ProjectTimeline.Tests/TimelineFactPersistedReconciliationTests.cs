using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests durable reconciliation decisions, stale-evidence fences, and normalization of selected save failures.</summary>
public sealed class TimelineFactPersistedReconciliationTests
{
    /// <summary>Fixture diagnostic text used to distinguish backend details from the public conflict.</summary>
    internal const string SerializationSentinel = "SERIALIZATION_SECRET_SENTINEL";

    /// <summary>Derived EF exception for verifying exact wrapper-type matching.</summary>
    private sealed class DerivedUpdate(Exception inner) : DbUpdateException(SerializationSentinel, inner);

    /// <summary>Derived outer exception for verifying exact wrapper-type matching.</summary>
    private sealed class DerivedInvalid(Exception inner) : InvalidOperationException(SerializationSentinel, inner);

    /// <summary>Constructs the requested serialization, deadlock, wrapper, or unrelated failure without contacting PostgreSQL.</summary>
    internal static Exception SerializationFailure(string shape)
    {
        var serialization = new PostgresException(SerializationSentinel, "ERROR", "ERROR", "40001");
        var deadlock = new PostgresException(SerializationSentinel, "ERROR", "ERROR", "40P01");
        return shape switch
        {
            "raw" => serialization,
            "update" => new DbUpdateException(SerializationSentinel, serialization),
            "observed" => new InvalidOperationException(SerializationSentinel, new DbUpdateException(SerializationSentinel, serialization)),
            "raw-deadlock" => deadlock,
            "update-deadlock" => new DbUpdateException(SerializationSentinel, deadlock),
            "wrapped-deadlock" => new InvalidOperationException(SerializationSentinel, new DbUpdateException(SerializationSentinel, deadlock)),
            "bare-invalid" => new InvalidOperationException(SerializationSentinel),
            "bare-update" => new DbUpdateException(SerializationSentinel),
            "extra-wrapper" => new InvalidOperationException(SerializationSentinel, new InvalidOperationException(SerializationSentinel, new DbUpdateException(SerializationSentinel, serialization))),
            "wrong-wrapper" => new Exception(SerializationSentinel, new DbUpdateException(SerializationSentinel, serialization)),
            "wrong-inner" => new DbUpdateException(SerializationSentinel, new InvalidOperationException(SerializationSentinel, serialization)),
            "derived-update" => new DerivedUpdate(serialization),
            "derived-outer" => new DerivedInvalid(new DbUpdateException(SerializationSentinel, serialization)),
            "derived-inner" => new InvalidOperationException(SerializationSentinel, new DerivedUpdate(serialization)),
            "cancel" => new OperationCanceledException(SerializationSentinel),
            "timeout" => new TimeoutException(SerializationSentinel),
            "unrelated" => new Exception(SerializationSentinel),
            "concurrency" => new DbUpdateConcurrencyException(SerializationSentinel),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
    }

    /// <summary>Injects a failure after judgment has staged acceptance but before the write reaches the store.</summary>
    internal sealed class SerializationSaveProbe : SaveChangesInterceptor
    {
        /// <summary>Enables interception checks and failure injection.</summary>
        public bool Armed { get; set; }

        /// <summary>Identifier of the fact that must be staged for acceptance.</summary>
        public Guid FactId { get; set; }

        /// <summary>Original version expected in the tracked update.</summary>
        public Guid BeforeVersion { get; set; }

        /// <summary>Predicate used to verify that the judge ran before saving.</summary>
        public Func<bool> JudgeCompleted { get; set; } = () => false;

        /// <summary>Exception thrown once the staged update has been verified.</summary>
        public Exception Failure { get; set; } = new Exception();

        /// <summary>Number of save attempts observed while armed.</summary>
        public int Attempts { get; private set; }

        /// <summary>Checks the staged status and version transition before throwing the selected failure.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (!Armed) return ValueTask.FromResult(result);
            Attempts++;
            Assert.True(JudgeCompleted());
            var entry = Assert.Single(eventData.Context!.ChangeTracker.Entries<TimelineFact>(),
                x => x.Entity.Id == FactId && x.State == EntityState.Modified);
            Assert.Equal("Accepted", entry.Entity.Status);
            Assert.Equal(BeforeVersion, entry.Property(x => x.Version).OriginalValue);
            Assert.NotEqual(BeforeVersion, entry.Entity.Version);
            throw Failure;
        }
    }

    /// <summary>Serializes stored rows in deterministic order for before-and-after checks, optionally including clarification audit rows.</summary>
    internal static async Task<string> SerializationSnapshotAsync(DbContextOptions<ProjectTimelineDbContext> options,
        bool includeClarificationAudit = false)
    {
        await using var db = new ProjectTimelineDbContext(options);
        // Compare scalar values, not navigation references or provider-specific vector identity.
        static SortedDictionary<string, object?> Scalars(ProjectTimelineDbContext context, object entity) =>
            new(context.Entry(entity).Properties.ToDictionary(x => x.Metadata.Name,
                x => x.CurrentValue is Pgvector.Vector vector ? (object?)vector.ToArray() : x.CurrentValue));
        return JsonSerializer.Serialize(new
        {
            Facts = (await db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Timelines = (await db.Timelines.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Entries = (await db.TimelineEntries.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Relations = (await db.Set<TimelineFactRelation>().AsNoTracking().OrderBy(x => x.FactId).ThenBy(x => x.RelatedFactId).ToArrayAsync()).Select(x => Scalars(db, x)),
            Jobs = (await db.TimelineFactJobs.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Proposals = (await db.TimelineFactProposals.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Additions = (await db.TimelineFactAdditions.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Invalidations = (await db.TimelineFactInvalidations.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Clarifications = (await db.TimelineEntryClarifications.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)),
            Revisions = includeClarificationAudit ? (await db.Set<TimelineFactClarificationRevision>().AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)).ToArray() : null,
            Attempts = includeClarificationAudit ? (await db.Set<TimelineFactClarificationAttempt>().AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => Scalars(db, x)).ToArray() : null
        });
    }

    /// <summary>Checks which exact save exceptions become refresh conflicts and verifies that all injected failures preserve stored state.</summary>
    [Theory]
    [InlineData("raw", true)] [InlineData("update", true)] [InlineData("observed", true)]
    [InlineData("raw-deadlock", false)] [InlineData("update-deadlock", false)] [InlineData("wrapped-deadlock", false)]
    [InlineData("bare-invalid", false)] [InlineData("bare-update", false)] [InlineData("extra-wrapper", false)]
    [InlineData("wrong-wrapper", false)] [InlineData("wrong-inner", false)] [InlineData("derived-update", false)]
    [InlineData("derived-outer", false)] [InlineData("derived-inner", false)] [InlineData("cancel", false)]
    [InlineData("timeout", false)] [InlineData("unrelated", false)] [InlineData("concurrency", false)]
    public async Task Reconciliation_serialization_save_normalizes_only_supported_shapes(string shape, bool normalized)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var draft = await GenerateAsync(f);
        var baseOptions = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await SerializationSnapshotAsync(baseOptions);
        var calls = 0;
        var probe = new SerializationSaveProbe { FactId = draft.Id, BeforeVersion = draft.Version,
            Failure = SerializationFailure(shape), JudgeCompleted = () => calls == 1, Armed = true };
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>(baseOptions).AddInterceptors(probe).Options;
        Exception? error;
        await using (var db = new ProjectTimelineDbContext(options))
        {
            var service = new TimelineFactPersistedReconciliation(db, (candidate, history, ct) =>
            {
                calls++; Assert.Equal(draft.Id, candidate.Id);
                return Task.FromResult(new TimelineFactReconciliationAgent.Judgment(ReconciliationVerdict.Accepted(), null));
            });
            error = await Record.ExceptionAsync(() => service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
        }
        Assert.Equal(1, calls); Assert.Equal(1, probe.Attempts);
        if (normalized)
        {
            var conflict = Assert.IsType<TimelineFactConflictException>(error);
            Assert.Equal("Reconciliation evidence changed; refresh.", conflict.Message);
            Assert.Null(conflict.InnerException);
        }
        else Assert.Same(probe.Failure, error);
        Assert.True(before == await SerializationSnapshotAsync(baseOptions));
    }

    /// <summary>Throws the same exception shape from the judge and checks that it remains a provider failure without a save attempt.</summary>
    [Fact]
    public async Task Reconciliation_serialization_judge_failure_remains_provider_failure()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var draft = await GenerateAsync(f);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await SerializationSnapshotAsync(options);
        var calls = 0;
        var probe = new SerializationSaveProbe { Armed = true };
        await using (var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>(options).AddInterceptors(probe).Options))
        {
            var service = new TimelineFactPersistedReconciliation(db, (_, _, _) =>
            {
                calls++;
                throw SerializationFailure("observed");
            });
            var failure = await Assert.ThrowsAsync<TimelineFactProviderException>(() => service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
            Assert.Equal("Unavailable", failure.Code);
        }
        Assert.Equal(1, calls); Assert.Equal(0, probe.Attempts);
        Assert.True(before == await SerializationSnapshotAsync(options));
    }

    /// <summary>Captures the initial provider request and simulates rate limiting.</summary>
    private sealed class RejectUnexpectedProviderCall : HttpMessageHandler
    {
        internal int Calls;
        internal string? Body;

        /// <summary>Records the serialized request and returns HTTP 429.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new(System.Net.HttpStatusCode.TooManyRequests);
        }
    }

    /// <summary>Builds history beyond the full-frame budget and checks that it is not sent before search or changed by a provider failure.</summary>
    [Fact]
    public async Task Large_history_is_not_preselected_and_provider_failure_preserves_durable_state()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var quotes = Enumerable.Range(0, 30)
            .Select(i => "Alice owns delivery " + new string((char)('a' + i), 3800)).ToArray();
        foreach (var quote in quotes)
        {
            f.Entry.Content = quote + "\nAlice owns delivery.\nBob owns testing.";
            await f.Db.SaveChangesAsync();
            await f.AcceptAsync(quote, "alice");
            await f.NewSourceAsync();
        }
        var draft = await GenerateAsync(f);
        var hits = await f.Search.SearchAsync("alice owns delivery", 50);
        Assert.Equal(30, hits.Count);
        var history = hits.Select(x => new TimelineFactReconciliationAgent.Fact(x.Id, x.Claim, x.EntityKey, x.EntityType, x.SourceQuote)).ToArray();
        // The policy charges six units per JSON byte, before request/schema/protocol overhead.
        Assert.True((long)JsonSerializer.SerializeToUtf8Bytes(history).Length * 6 >
            TimelineFactReviewOptions.AvailableInputTokens);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await SerializationSnapshotAsync(options, includeClarificationAudit: true);
        using var handler = new RejectUnexpectedProviderCall();
        using var http = new HttpClient(handler);
        var service = new TimelineFactPersistedReconciliation(f.Db, () => new CustomOpenAIClient("offline-test", http));
        var failure = await Assert.ThrowsAsync<TimelineFactProviderException>(() =>
            service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
        Assert.Equal("RateLimited", failure.Code);
        Assert.Null(failure.InnerException);
        Assert.Equal(1, handler.Calls); // Large unrelated history is not sent before model-directed search.
        Assert.DoesNotContain("effectiveAccepted", handler.Body!);
        Assert.DoesNotContain(quotes[0], handler.Body!);
        Assert.Equal(before, await SerializationSnapshotAsync(options, includeClarificationAudit: true));
    }

    /// <summary>Produces two grounded drafts for sequential reconciliation tests.</summary>
    private sealed class TwoCandidates : ITimelineFactProvider
    {
        /// <summary>Model label for this local extraction fixture.</summary>
        public string ExtractionModel => "offline";

        /// <summary>Returns both claims supported by the review fixture's source.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TimelineFactCandidate>>([
                new("Alice owns delivery.", "alice", "Person", "Alice owns delivery."),
                new("Bob owns testing.", "bob", "Person", "Bob owns testing.")]);

        /// <summary>Rejects any embedding execution while generating drafts.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new InvalidOperationException();
    }

    /// <summary>Produces a grounded draft whose claim and entity key contain no useful lexical terms.</summary>
    private sealed class NoSearchTerms : ITimelineFactProvider
    {
        /// <summary>Model label for the lexical-seed fixture.</summary>
        public string ExtractionModel => "offline";

        /// <summary>Returns a candidate with a literal quote but punctuation-only search inputs.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TimelineFactCandidate>>([new("--", "__", "Person", "Alice owns delivery.")]);

        /// <summary>Rejects embedding execution in the lexical-seed fixture.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new InvalidOperationException();
    }

    /// <summary>Completes extraction through the worker and reads back a detached draft for the fixture entry.</summary>
    private static async Task<TimelineFact> GenerateAsync(TimelineFactReviewFixture f, bool two = false)
    {
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var worker = new TimelineFactProcessing(() => new(options), two ? new TwoCandidates() : new PendingGenerationProvider());
        var id = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
        Assert.Equal("Completed", await worker.ProcessAsync(id, "offline-reconciliation"));
        f.Db.ChangeTracker.Clear();
        return await f.Db.TimelineFacts.AsNoTracking().FirstAsync(x => x.EntryId == f.Entry.Id);
    }

    /// <summary>Adapts a scripted verdict callback to the persisted reconciliation service.</summary>
    private static TimelineFactPersistedReconciliation Service(TimelineFactReviewFixture f,
        Func<TimelineFactReconciliationAgent.Fact, IReadOnlyList<TimelineFactReconciliationAgent.Fact>, CancellationToken,
            Task<ReconciliationVerdict>> judge) => new(f.Db, async (candidate, history, ct) =>
                new TimelineFactReconciliationAgent.Judgment(await judge(candidate, history, ct), null));

    /// <summary>Checks acceptance queues exactly one embedding job and that replay leaves durable state unchanged.</summary>
    [Fact]
    public async Task Reconciliation_embedding_service_acceptance_enqueues_once_and_replay_does_not_duplicate()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var draft = await GenerateAsync(f);
        var calls = 0;
        var service = Service(f, (_, _, _) => { calls++; return Task.FromResult(ReconciliationVerdict.Accepted()); });
        await service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var beforeReplay = await SerializationSnapshotAsync(options);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
        Assert.Equal(1, calls);
        Assert.True(beforeReplay == await SerializationSnapshotAsync(options));
        await using var fresh = new ProjectTimelineDbContext(options);
        var job = await fresh.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.FactId == draft.Id);
        Assert.Equal("Pending", job.State); Assert.Equal("Embedding", job.Kind);
        Assert.Equal($"embedding:{draft.Id:N}", job.WorkKey); Assert.Equal(draft.SourceFingerprint, job.SourceFingerprint);
    }

    /// <summary>Checks that empty search can yield accepted status while still reporting bounded, nonexhaustive coverage.</summary>
    [Fact]
    public async Task Accepted_with_successful_empty_search_is_persisted_with_explicit_coverage()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var draft = await GenerateAsync(f);
        var calls = 0;
        var service = Service(f, (candidate, history, ct) =>
        {
            calls++;
            Assert.Equal(draft.Id, candidate.Id);
            Assert.Empty(history);
            return Task.FromResult(ReconciliationVerdict.Accepted());
        });
        var result = await service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false);
        Assert.Equal(1, calls);
        Assert.Equal("Accepted", result.Status);
        Assert.Equal("BoundedLexicalSearchNotExhaustive", result.Coverage.SearchStatus);
        Assert.Equal("Accepted", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>Persists conflict with its reason whether or not the judgment cites an accepted fact.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Contradiction_or_ambiguity_is_durable_conflict(bool cite)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var prior = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var draft = await GenerateAsync(f);
        var service = Service(f, (candidate, history, ct) =>
        {
            Assert.Contains(history, x => x.Id == prior.Id);
            return Task.FromResult(ReconciliationVerdict.Conflict("Uncertain relationship", cite ? [prior.Id] : []));
        });
        var result = await service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false);
        Assert.Equal("Conflict", result.Status);
        Assert.Equal("Uncertain relationship", result.Reason);
        Assert.Equal(cite ? new[] { prior.Id } : [], result.RelatedIds);
        Assert.Equal("Conflict", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id)).Status);
    }

    /// <summary>Mutates version, revision, provenance, or permissions during judgment and verifies the fact remains a draft.</summary>
    [Theory]
    [InlineData("version")]
    [InlineData("revision")]
    [InlineData("provenance")]
    [InlineData("permission")]
    public async Task Changes_during_judgment_are_rechecked_before_persistence(string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var draft = await GenerateAsync(f);
        var service = Service(f, async (candidate, history, ct) =>
        {
            await using var raw = f.Unguarded();
            if (change == "version") (await raw.Set<TimelineFact>().SingleAsync()).Version = Guid.NewGuid();
            if (change == "revision") (await raw.Set<Timeline>().SingleAsync()).FactRevision++;
            if (change == "provenance") (await raw.Set<TimelineFactJob>().SingleAsync()).ExtractionResultHash = "changed";
            if (change == "permission") (await raw.Set<User>().SingleAsync()).IsActive = false;
            await raw.SaveChangesAsync(ct);
            return ReconciliationVerdict.Accepted();
        });
        var error = await Record.ExceptionAsync(() => service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString());
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>Changes the version of an uncited fact from the judged history and checks that the whole judgment fails.</summary>
    [Fact]
    public async Task Every_supplied_historical_fact_is_rechecked_even_when_not_cited()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var first = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var second = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var draft = await GenerateAsync(f);
        var service = Service(f, async (candidate, history, ct) =>
        {
            Assert.Contains(history, x => x.Id == first.Id);
            Assert.Contains(history, x => x.Id == second.Id);
            await using var raw = f.Unguarded();
            (await raw.Set<TimelineFact>().SingleAsync(x => x.Id == second.Id)).Version = Guid.NewGuid();
            await raw.SaveChangesAsync(ct);
            return ReconciliationVerdict.Conflict("Conflict", [first.Id]);
        });
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id)).Status);
    }

    /// <summary>Changes the source of a supplied historical fact and rejects even a verdict that cites no historical IDs.</summary>
    [Fact]
    public async Task Changed_uncited_historical_source_rejects_the_whole_frame()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var prior = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var draft = await GenerateAsync(f);
        var service = Service(f, async (_, history, ct) =>
        {
            Assert.Contains(history, x => x.Id == prior.Id);
            await using var raw = f.Unguarded();
            (await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == prior.EntryId)).Content += " changed";
            await raw.SaveChangesAsync(ct);
            return ReconciliationVerdict.Accepted();
        });
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id)).Status);
    }

    /// <summary>Checks that an outsider cannot use an administrator argument in place of stored authorization.</summary>
    [Fact]
    public async Task Forged_admin_does_not_authorize_read_or_judgment()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var draft = await GenerateAsync(f);
        var outsider = new User { Email = "outsider-reconcile@example.test", DisplayName = "Outsider", PasswordHash = "test" };
        f.Db.Add(outsider);
        await f.Db.SaveChangesAsync();
        var called = false;
        var service = Service(f, (_, _, _) => { called = true; return Task.FromResult(ReconciliationVerdict.Accepted()); });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReconcileAsync(f.Scope, draft.Id, outsider.Id, true));
        Assert.False(called);
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>Reconciles one draft successfully and verifies that an independent later judge failure does not undo it.</summary>
    [Fact]
    public async Task Sequential_first_commit_survives_later_provider_failure()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var first = await GenerateAsync(f, two: true);
        var other = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id && x.Id != first.Id);
        var success = Service(f, (_, _, _) => Task.FromResult(ReconciliationVerdict.Accepted()));
        await success.ReconcileAsync(f.Scope, first.Id, f.Actor.Id, false);
        var failure = Service(f, (_, _, _) => throw new TimelineFactProviderException("Unavailable"));
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => failure.ReconcileAsync(f.Scope, other.Id, f.Actor.Id, false));
        Assert.Equal("Accepted", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == first.Id)).Status);
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == other.Id)).Status);
    }

    /// <summary>Checks that missing lexical terms prevent dispatch and leave the generated fact unaccepted.</summary>
    [Fact]
    public async Task Unusable_lexical_seed_does_not_call_judge_or_accept()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var worker = new TimelineFactProcessing(() => new(options), new NoSearchTerms());
        var generation = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
        Assert.Equal("Completed", await worker.ProcessAsync(generation, "offline-terms"));
        f.Db.ChangeTracker.Clear();
        var draft = await f.Db.TimelineFacts.AsNoTracking().SingleAsync();
        var called = false;
        var service = Service(f, (_, _, _) => { called = true; return Task.FromResult(ReconciliationVerdict.Accepted()); });
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
        Assert.False(called);
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>Checks that moving the operation to a different source rejects the draft before judgment.</summary>
    [Fact]
    public async Task Draft_from_another_entry_cannot_be_reconciled_in_scope()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var draft = await GenerateAsync(f);
        var oldScope = f.Scope;
        await f.NewSourceAsync();
        var called = false;
        var service = Service(f, (_, _, _) => { called = true; return Task.FromResult(ReconciliationVerdict.Accepted()); });
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
        Assert.False(called);
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == oldScope.EntryId)).Status);
    }

    /// <summary>Checks that cancellation, budget failure, and an unknown relation never transition a draft to accepted.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("budget")]
    [InlineData("foreign")]
    public async Task Technical_failure_cancellation_and_forged_ids_never_accept(string failure)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var draft = await GenerateAsync(f);
        var service = Service(f, (_, _, _) => failure switch
        {
            "cancel" => throw new OperationCanceledException(),
            "budget" => throw new TimelineFactProviderException("InvalidResponse", "InputLimit"),
            _ => Task.FromResult(ReconciliationVerdict.Conflict("forged", [Guid.NewGuid()]))
        });
        var error = await Record.ExceptionAsync(() => service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
        Assert.True(error is OperationCanceledException or TimelineFactProviderException, error?.ToString());
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>Changes the current source while the judge runs and checks that stale acceptance does not persist.</summary>
    [Fact]
    public async Task Changed_source_after_judgment_does_not_persist()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var draft = await GenerateAsync(f);
        var service = Service(f, async (candidate, history, ct) =>
        {
            await using var raw = f.Unguarded();
            (await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == f.Entry.Id)).Content += " changed";
            await raw.SaveChangesAsync(ct);
            return ReconciliationVerdict.Accepted();
        });
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false));
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
    }
}
