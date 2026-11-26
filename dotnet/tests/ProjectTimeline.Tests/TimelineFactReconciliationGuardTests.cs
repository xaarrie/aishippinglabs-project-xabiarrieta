using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using System.Linq.Expressions;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises the persistence guards that bind reconciliation to source, actor, revision and exact staged writes.</summary>
public sealed class TimelineFactReconciliationGuardTests
{
    /// <summary>Runs a competing operation at the first timeline query compilation.</summary>
    private sealed class TimelineReadInterleaver(Action action) : IQueryExpressionInterceptor
    {
        /// <summary>Distinguishes an executed interleaving from an unrelated rejection.</summary>
        public bool Fired { get; private set; }

        /// <summary>Retains observed query shapes to diagnose a missed timing window.</summary>
        public List<string> Queries { get; } = [];

        /// <summary>Records each compilation and invokes the callback only on the first timeline-rooted query.</summary>
        public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)
        {
            Queries.Add(queryExpression.ToString());
            if (!Fired && queryExpression is MethodCallExpression call
                && call.Arguments[0] is EntityQueryRootExpression root && root.EntityType.ClrType == typeof(Timeline))
            {
                Fired = true;
                action();
            }
            return queryExpression;
        }
    }

    /// <summary>Acceptance during the timeline read must not let supersession adopt the newer revision or overwrite history.</summary>
    [Theory]
    [InlineData("helper")]
    [InlineData("proposal")]
    [InlineData("job")]
    public async Task Supersession_reserves_revision_before_accepted_history_check(string path)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        var probe = new TimelineReadInterleaver(() =>
        {
            StageAsync(f, fact, revision, ReconciliationVerdict.Accepted()).GetAwaiter().GetResult();
            f.Db.SaveChanges();
        });
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var builder = new DbContextOptionsBuilder<ProjectTimelineDbContext>();
        foreach (var extension in options.Extensions)
            ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(extension);
        // Force a new provider so cached query compilation cannot skip the interleaving probe.
        builder.EnableServiceProviderCaching(false).AddInterceptors(probe);
        await using var other = new ProjectTimelineDbContext(builder.Options);
        if (path == "proposal") (await other.TimelineFactProposals.SingleAsync()).Status = "Superseded";
        if (path == "job") (await other.TimelineFactJobs.SingleAsync()).State = "Superseded";
        long? adoptedRevision = null;
        other.SavingChanges += (_, _) =>
        {
            adoptedRevision = other.ChangeTracker.Entries<Timeline>().Single().Property(x => x.FactRevision).OriginalValue;
            throw new InvalidOperationException("Prevent provider write after the interleaving.");
        };
        var error = await Record.ExceptionAsync(async () =>
        {
            if (path == "helper") await other.SupersedeFactProposalsAsync(f.Entry.Id, true);
            await other.SaveChangesAsync();
        });
        Assert.True(probe.Fired, "The timeline read interleaving must actually run: " + string.Join(" | ", probe.Queries));
        Assert.True(error is TimelineFactConflictException || error is DbUpdateConcurrencyException,
            $"Supersession reached provider with adopted revision {adoptedRevision}: {error}");
        Assert.True(await TimelineFactEvidence.Effective(f.Db, f.Timeline.Id).AnyAsync(x => x.Id == fact.Id));
        Assert.Equal("Generated", (await f.Db.TimelineFactProposals.AsNoTracking().SingleAsync()).Status);
        Assert.Equal("Completed", (await f.Db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Kind == "Extraction")).State);
        Assert.Equal(revision + 1, await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
    }

    /// <summary>A commit after the guard check must leave the original revision reserved for the supersession write.</summary>
    [Theory]
    [InlineData("helper")]
    [InlineData("proposal")]
    [InlineData("job")]
    public async Task Supersession_retains_reserved_baseline_when_acceptance_follows_check(string path)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        await using var other = new ProjectTimelineDbContext(options);
        if (path == "helper") await other.SupersedeFactProposalsAsync(f.Entry.Id, true);
        if (path == "proposal") (await other.TimelineFactProposals.SingleAsync()).Status = "Superseded";
        if (path == "job") (await other.TimelineFactJobs.SingleAsync()).State = "Superseded";
        long? reserved = null;
        other.SavingChanges += (_, _) =>
        {
            StageAsync(f, fact, revision, ReconciliationVerdict.Accepted()).GetAwaiter().GetResult();
            f.Db.SaveChanges();
            reserved = other.ChangeTracker.Entries<Timeline>().Single().Property(x => x.FactRevision).OriginalValue;
            throw new InvalidOperationException("Prevent provider write after the interleaving.");
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => other.SaveChangesAsync());
        Assert.Equal("Prevent provider write after the interleaving.", error.Message);
        Assert.Equal(revision, reserved);
        Assert.Equal(revision + 1, await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
        Assert.Equal("Generated", (await f.Db.TimelineFactProposals.AsNoTracking().SingleAsync()).Status);
        Assert.Equal("Completed", (await f.Db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Kind == "Extraction")).State);
        Assert.True(await TimelineFactEvidence.Effective(f.Db, f.Timeline.Id).AnyAsync(x => x.Id == fact.Id));
    }

    /// <summary>Produces two independently reconcilable drafts from the fixture entry without a model call.</summary>
    private sealed class TwoCandidateProvider : ITimelineFactProvider
    {
        /// <summary>Identifies the synthetic provider in generated job metadata.</summary>
        public string ExtractionModel => "offline";

        /// <summary>Returns the two supported claims in fixture order.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TimelineFactCandidate>>([
                new("Alice owns delivery.", "alice", "Person", "Alice owns delivery."),
                new("Bob owns testing.", "bob", "Person", "Bob owns testing.")]);

        /// <summary>Fails if generation tries to execute embedding work.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new InvalidOperationException();
    }

    /// <summary>Creates genuine extraction provenance through the worker rather than manufacturing accepted rows.</summary>
    private static async Task GenerateAsync(TimelineFactReviewFixture f, bool two = false)
    {
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        ITimelineFactProvider provider = two ? new TwoCandidateProvider() : new PendingGenerationProvider();
        var worker = new TimelineFactProcessing(() => new(options), provider);
        var id = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
        Assert.Equal("Completed", await worker.ProcessAsync(id, "offline-worker"));
        f.Db.ChangeTracker.Clear();
    }

    /// <summary>Captures the untracked fact and revision used for staging and concurrency assertions.</summary>
    private static async Task<(TimelineFact Fact, long Revision)> SnapshotAsync(TimelineFactReviewFixture f) =>
        (await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id),
            await f.Db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync());

    /// <summary>Binds a verdict to the observed version and source fingerprint without saving it.</summary>
    private static Task StageAsync(TimelineFactReviewFixture f, TimelineFact fact, long revision, ReconciliationVerdict verdict) =>
        f.Db.StageFactReconciliationAsync(fact.Id, f.Actor.Id, false, fact.Version, revision, fact.SourceFingerprint, verdict);

    /// <summary>Acceptance adds exactly the canonical pending embedding job and advances the timeline revision once.</summary>
    [Fact]
    public async Task Reconciliation_embedding_acceptance_creates_exact_pending_job()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        await StageAsync(f, fact, revision, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync();
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        await using var fresh = new ProjectTimelineDbContext(options);
        var job = await fresh.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.FactId == fact.Id);
        // Verify the durable queue identity before checking the uninitialized execution fields.
        Assert.Equal(f.Entry.Id, job.EntryId);
        Assert.Equal("Embedding", job.Kind);
        Assert.Equal($"embedding:{fact.Id:N}", job.WorkKey);
        Assert.Equal(fact.SourceFingerprint, job.SourceFingerprint);
        Assert.Equal("Pending", job.State);
        Assert.Equal("text-embedding-3-small", job.Model);
        Assert.Equal(0, job.Attempts); Assert.Null(job.NextAttemptAtUtc); Assert.Null(job.LastErrorCode);
        Assert.Null(job.LeaseOwner); Assert.Null(job.LeaseExpiresAtUtc);
        Assert.Null(job.ExtractionRevision); Assert.Null(job.ExtractionResultHash); Assert.Null(job.ExtractionInputJson);
        Assert.Null(job.EffectiveInputFingerprint); Assert.Null(job.ExtractionSupportJson); Assert.Null(job.ExtractionFeedbackJson);
        Assert.NotEqual(Guid.Empty, job.Id); Assert.NotEqual(Guid.Empty, job.Version);
        Assert.NotEqual(default, job.CreatedAtUtc); Assert.NotEqual(default, job.UpdatedAtUtc);
        Assert.Equal(revision + 1, await fresh.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
    }

    /// <summary>Conflict does not queue embedding work; later acceptance queues it once and cannot be replayed.</summary>
    [Fact]
    public async Task Reconciliation_embedding_conflict_then_acceptance_enqueues_only_on_acceptance()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (draft, revision) = await SnapshotAsync(f);
        await StageAsync(f, draft, revision, ReconciliationVerdict.Conflict("Uncertain", []));
        await f.Db.SaveChangesAsync(); f.Db.ChangeTracker.Clear();
        Assert.False(await f.Db.TimelineFactJobs.AsNoTracking().AnyAsync(x => x.FactId == draft.Id));
        var conflict = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id);
        await StageAsync(f, conflict, revision + 1, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync(); f.Db.ChangeTracker.Clear();
        var job = await f.Db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.FactId == draft.Id);
        Assert.Equal("Pending", job.State); Assert.Equal($"embedding:{draft.Id:N}", job.WorkKey);
        Assert.Equal(revision + 2, await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
        var accepted = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => StageAsync(f, accepted, revision + 2, ReconciliationVerdict.Accepted()));
        Assert.Equal(1, await f.Db.TimelineFactJobs.AsNoTracking().CountAsync(x => x.FactId == draft.Id));
    }

    /// <summary>Changing the staged job set or editing an existing job causes the entire save to leave persisted state unchanged.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("replaced")]
    [InlineData("tampered")]
    [InlineData("extra")]
    [InlineData("modified-existing")]
    public async Task Reconciliation_embedding_staged_job_changes_are_rejected_without_writes(string attack)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options);
        await StageAsync(f, fact, revision, ReconciliationVerdict.Accepted());
        var job = Assert.Single(f.Db.ChangeTracker.Entries<TimelineFactJob>(), x => x.State == EntityState.Added).Entity;
        if (attack is "missing" or "replaced") f.Db.Entry(job).State = EntityState.Detached;
        if (attack == "replaced")
            f.Db.Add(System.Text.Json.JsonSerializer.Deserialize<TimelineFactJob>(System.Text.Json.JsonSerializer.Serialize(job))!);
        if (attack == "tampered") job.Model = "forged";
        if (attack == "extra") f.Db.Add(new TimelineFactJob { EntryId = f.Entry.Id, FactId = Guid.NewGuid(), Kind = "Embedding", WorkKey = "extra", SourceFingerprint = fact.SourceFingerprint });
        if (attack == "modified-existing") (await f.Db.TimelineFactJobs.SingleAsync(x => x.Kind == "Extraction")).Model = "forged";
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.SaveChangesAsync());
        Assert.True(before == await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options));
    }

    /// <summary>Unexpected stored embedding evidence blocks staging without being repaired as a side effect.</summary>
    [Theory]
    [InlineData("job")]
    [InlineData("workkey")]
    [InlineData("vector")]
    public async Task Reconciliation_embedding_existing_evidence_fails_closed_without_repair(string anomaly)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        await using (var raw = f.Unguarded())
        {
            if (anomaly == "vector")
            {
                var stored = await raw.Set<TimelineFact>().SingleAsync(x => x.Id == fact.Id);
                stored.Embedding = new Pgvector.Vector(Enumerable.Repeat(0.25f, 1536).ToArray());
                stored.EmbeddedAtUtc = DateTime.UtcNow;
            }
            else raw.Add(new TimelineFactJob { EntryId = f.Entry.Id, FactId = anomaly == "job" ? fact.Id : Guid.NewGuid(),
                Kind = "Embedding", WorkKey = anomaly == "job" ? "noncanonical" : $"embedding:{fact.Id:N}", SourceFingerprint = fact.SourceFingerprint });
            await raw.SaveChangesAsync();
        }
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => StageAsync(f, fact, revision, ReconciliationVerdict.Accepted()));
        Assert.True(before == await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options));
    }

    /// <summary>Each verdict changes the version, and a new conflict replaces rather than appends its links.</summary>
    [Fact]
    public async Task Conflict_replaces_relations_and_each_transition_changes_version()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var previous = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        await StageAsync(f, fact, revision, ReconciliationVerdict.Conflict("Contradicts prior fact", [previous.Id]));
        await f.Db.SaveChangesAsync(); f.Db.ChangeTracker.Clear();
        var conflict = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == fact.Id);
        Assert.Equal("Conflict", conflict.Status);
        Assert.Equal("Contradicts prior fact", conflict.ConflictReason);
        Assert.NotEqual(fact.Version, conflict.Version);
        Assert.Equal(previous.Id, (await f.Db.Set<TimelineFactRelation>().SingleAsync()).RelatedFactId);
        Assert.Equal("Draft", (await f.Db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == f.Entry.Id)).Status);
        Assert.False(await TimelineFactEvidence.Effective(f.Db, f.Timeline.Id).AnyAsync(x => x.Id == fact.Id));
        await StageAsync(f, conflict, revision + 1, ReconciliationVerdict.Conflict("Still uncertain", []));
        await f.Db.SaveChangesAsync(); f.Db.ChangeTracker.Clear();
        var revised = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == fact.Id);
        Assert.NotEqual(conflict.Version, revised.Version);
        Assert.Equal("Still uncertain", revised.ConflictReason);
        Assert.Empty(await f.Db.Set<TimelineFactRelation>().ToListAsync());
        await StageAsync(f, revised, revision + 2, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync(); f.Db.ChangeTracker.Clear();
        var accepted = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == fact.Id);
        Assert.Equal("Accepted", accepted.Status);
        Assert.Null(accepted.ConflictReason);
        Assert.Equal("Accepted", (await f.Db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == f.Entry.Id)).Status);
    }

    /// <summary>Staging requires current evidence and a real authorized actor; a supplied admin flag is not sufficient.</summary>
    [Theory]
    [InlineData("version")]
    [InlineData("revision")]
    [InlineData("source")]
    [InlineData("actor")]
    public async Task Staging_rejects_stale_scope_and_forged_admin(string attack)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        var action = () => f.Db.StageFactReconciliationAsync(fact.Id, attack == "actor" ? Guid.NewGuid() : f.Actor.Id,
            attack == "actor", attack == "version" ? Guid.NewGuid() : fact.Version,
            attack == "revision" ? revision + 1 : revision, attack == "source" ? "wrong" : fact.SourceFingerprint,
            ReconciliationVerdict.Accepted());
        if (attack == "actor") await Assert.ThrowsAsync<UnauthorizedAccessException>(action);
        else await Assert.ThrowsAsync<TimelineFactConflictException>(action);
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>Saving requires the original authorization and evidence snapshot as well as an exact change set.</summary>
    [Theory]
    [InlineData("version")]
    [InlineData("revision")]
    [InlineData("source")]
    [InlineData("actor")]
    [InlineData("payload")]
    [InlineData("unrelated")]
    [InlineData("unmarkStatus")]
    [InlineData("originalStatus")]
    public async Task Save_revalidates_snapshot_and_rejects_unrelated_writes(string attack)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        await StageAsync(f, fact, revision, ReconciliationVerdict.Accepted());
        if (attack is "version" or "revision" or "source" or "actor")
        {
            await using var raw = f.Unguarded();
            if (attack == "version") (await raw.Set<TimelineFact>().SingleAsync()).Version = Guid.NewGuid();
            if (attack == "revision") (await raw.Set<Timeline>().SingleAsync()).FactRevision++;
            if (attack == "source") (await raw.Set<TimelineEntry>().SingleAsync()).Content += " changed";
            if (attack == "actor") (await raw.Set<User>().SingleAsync()).IsActive = false;
            await raw.SaveChangesAsync();
        }
        if (attack == "payload") (await f.Db.TimelineFacts.SingleAsync()).Claim = "forged";
        if (attack == "unrelated") f.Db.Add(new TimelineFactRelation { FactId = fact.Id, RelatedFactId = Guid.NewGuid() });
        if (attack == "unmarkStatus") f.Db.Entry(await f.Db.TimelineFacts.SingleAsync()).Property(x => x.Status).IsModified = false;
        if (attack == "originalStatus") f.Db.Entry(await f.Db.TimelineFacts.SingleAsync()).Property(x => x.Status).OriginalValue = "Accepted";
        if (attack == "actor") await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Db.SaveChangesAsync());
        else await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.SaveChangesAsync());
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>Conflict links are limited to distinct effective facts from in-scope chronological history.</summary>
    [Theory]
    [InlineData("self")]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("invalid")]
    [InlineData("draft")]
    [InlineData("future")]
    [InlineData("foreign")]
    public async Task Related_ids_must_be_distinct_effective_and_in_chronological_scope(string attack)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var previous = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync(); await GenerateAsync(f);
        if (attack is "invalid" or "draft" or "future" or "foreign")
        {
            await using var raw = f.Unguarded();
            var target = await raw.Set<TimelineFact>().SingleAsync(x => x.Id == previous.Id);
            var entry = await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == previous.EntryId);
            if (attack == "invalid") target.Valid = false;
            if (attack == "draft") target.Status = "Draft";
            if (attack == "future") entry.EntryNumber = f.Entry.EntryNumber + 1;
            if (attack == "foreign") entry.TimelineId = Guid.NewGuid();
            await raw.SaveChangesAsync();
        }
        var (fact, revision) = await SnapshotAsync(f);
        var ids = attack switch
        {
            "self" => new[] { fact.Id }, "duplicate" => new[] { previous.Id, previous.Id },
            "missing" => new[] { Guid.NewGuid() }, _ => new[] { previous.Id }
        };
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => StageAsync(f, fact, revision,
            ReconciliationVerdict.Conflict("Conflict", ids)));
    }

    /// <summary>Assigning an accepted status or adding a relation directly does not establish a staged verdict.</summary>
    [Fact]
    public async Task Direct_relation_and_status_writes_are_rejected()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var fact = await f.Db.TimelineFacts.SingleAsync();
        fact.Status = "Accepted";
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.SaveChangesAsync());
        f.Db.ChangeTracker.Clear();
        f.Db.Add(new TimelineFactRelation { FactId = fact.Id, RelatedFactId = Guid.NewGuid() });
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.SaveChangesAsync());
    }

    /// <summary>An entry with two drafts does not become accepted after only its first transition.</summary>
    [Fact]
    public async Task Entry_remains_pending_until_the_last_fact_is_accepted()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f, two: true);
        var facts = await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Claim).ToArrayAsync();
        Assert.Equal(2, facts.Length);
        var revision = await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        await StageAsync(f, facts[0], revision, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync(); f.Db.ChangeTracker.Clear();
        Assert.Equal("Draft", (await f.Db.TimelineEntries.AsNoTracking().SingleAsync()).Status);
        await StageAsync(f, facts[1], revision + 1, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync(); f.Db.ChangeTracker.Clear();
        Assert.Equal("Accepted", (await f.Db.TimelineEntries.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>Historical generation remains reconcilable without fields introduced for newer extraction inputs.</summary>
    [Fact]
    public async Task Legacy_generated_draft_does_not_require_newer_input_or_support_fields()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        await using (var raw = f.Unguarded())
        {
            var job = await raw.Set<TimelineFactJob>().SingleAsync();
            job.ExtractionInputJson = null; job.EffectiveInputFingerprint = null; job.ExtractionSupportJson = null;
            await raw.SaveChangesAsync();
        }
        var (fact, revision) = await SnapshotAsync(f);
        await StageAsync(f, fact, revision, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync();
        Assert.Equal("Accepted", (await f.Db.TimelineEntries.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>The draft cannot be accepted without compatible completed extraction, proposal and addition evidence.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("failed")]
    [InlineData("running")]
    [InlineData("proposal")]
    [InlineData("addition")]
    public async Task Unfinished_or_missing_extraction_evidence_never_accepts_entry(string attack)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        await using (var raw = f.Unguarded())
        {
            var job = await raw.Set<TimelineFactJob>().SingleAsync();
            if (attack == "missing") raw.Remove(job);
            if (attack == "failed") job.State = "Failed";
            if (attack == "running") job.State = "Running";
            if (attack == "proposal") (await raw.Set<TimelineFactProposal>().SingleAsync()).Status = "Superseded";
            if (attack == "addition") (await raw.Set<TimelineFactAddition>().SingleAsync()).Claim = "forged";
            await raw.SaveChangesAsync();
        }
        var (fact, revision) = await SnapshotAsync(f);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => StageAsync(f, fact, revision, ReconciliationVerdict.Accepted()));
        Assert.Equal("Draft", (await f.Db.TimelineEntries.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>A linked fact becoming ineffective after staging invalidates the pending write.</summary>
    [Fact]
    public async Task Related_fact_is_revalidated_at_save()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var previous = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync(); await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        await StageAsync(f, fact, revision, ReconciliationVerdict.Conflict("Conflict", [previous.Id]));
        await using (var raw = f.Unguarded())
        {
            (await raw.Set<TimelineFact>().SingleAsync(x => x.Id == previous.Id)).Valid = false;
            await raw.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.SaveChangesAsync());
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == fact.Id)).Status);
    }

    /// <summary>The relational guard rejects staging without an active transaction before opening a connection.</summary>
    [Fact]
    public async Task Relational_staging_without_transaction_fails_before_connecting()
    {
        await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseNpgsql("Host=localhost;Database=offline_only").Options);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.StageFactReconciliationAsync(Guid.NewGuid(),
            Guid.NewGuid(), false, Guid.NewGuid(), 0, "source", ReconciliationVerdict.Accepted()));
    }

    /// <summary>Competing extraction makes the verdict ineligible before or after staging unless that work is superseded.</summary>
    [Theory]
    [InlineData("Completed", false)]
    [InlineData("Pending", false)]
    [InlineData("Running", false)]
    [InlineData("Failed", false)]
    [InlineData("Superseded", false)]
    [InlineData("Completed", true)]
    [InlineData("Pending", true)]
    [InlineData("Running", true)]
    [InlineData("Failed", true)]
    [InlineData("Superseded", true)]
    public async Task Competing_extraction_is_checked_at_staging_and_save(string state, bool afterStage)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        if (afterStage) await StageAsync(f, fact, revision, ReconciliationVerdict.Accepted());
        await using (var raw = f.Unguarded())
        {
            raw.Add(new TimelineFactJob { EntryId = f.Entry.Id, Kind = "Extraction", State = state,
                SourceFingerprint = fact.SourceFingerprint, WorkKey = "other-generation" });
            await raw.SaveChangesAsync();
        }
        if (state == "Superseded")
        {
            if (!afterStage) await StageAsync(f, fact, revision, ReconciliationVerdict.Accepted());
            await f.Db.SaveChangesAsync();
            Assert.Equal("Accepted", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
            return;
        }
        if (afterStage) await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.SaveChangesAsync());
        else await Assert.ThrowsAsync<TimelineFactConflictException>(() => StageAsync(f, fact, revision, ReconciliationVerdict.Accepted()));
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
        Assert.Equal("Draft", (await f.Db.TimelineEntries.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(revision, await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
    }

    /// <summary>Two contexts can stage against the same baseline, but only the first transition may persist.</summary>
    [Fact]
    public async Task Stale_concurrent_context_cannot_repeat_transition()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        await using var second = new ProjectTimelineDbContext(options);
        await StageAsync(f, fact, revision, ReconciliationVerdict.Accepted());
        await second.StageFactReconciliationAsync(fact.Id, f.Actor.Id, false, fact.Version, revision,
            fact.SourceFingerprint, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => second.SaveChangesAsync());
        Assert.Equal(revision + 1, await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
        Assert.Equal("Accepted", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Status);
        Assert.True(await TimelineFactEvidence.Effective(f.Db, f.Timeline.Id).AnyAsync(x => x.Id == fact.Id));
    }

    /// <summary>A no-op save and rejected replay do not consume revisions reserved for distinct draft transitions.</summary>
    [Fact]
    public async Task Same_context_sequential_transitions_noop_and_replay_do_not_repeat_acceptance()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f, two: true);
        var facts = await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Claim).ToArrayAsync();
        var revision = await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        await StageAsync(f, facts[0], revision, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync();
        await f.Db.SaveChangesAsync();
        Assert.Equal(revision + 1, await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
        await StageAsync(f, facts[1], revision + 1, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => StageAsync(f, facts[1], revision + 2, ReconciliationVerdict.Accepted()));
        Assert.Equal(revision + 2, await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
        Assert.Equal("Accepted", (await f.Db.TimelineEntries.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(2, await TimelineFactEvidence.Effective(f.Db, f.Timeline.Id).CountAsync());
    }

    /// <summary>Staging can reconcile uniquely proven historical work even when strict evidence lookup rejects its legacy key.</summary>
    [Fact]
    public async Task Unique_legacy_extraction_with_noncanonical_work_key_can_be_reconciled()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        await using (var raw = f.Unguarded())
        {
            (await raw.Set<TimelineFactJob>().SingleAsync()).WorkKey = "legacy-unique-key";
            await raw.SaveChangesAsync();
        }
        var (fact, revision) = await SnapshotAsync(f);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.ReadReconciliationEvidenceAsync(f.Entry, fact.CreationReviewId!.Value));
        await StageAsync(f, fact, revision, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync();
        Assert.True(await TimelineFactEvidence.Effective(f.Db, f.Timeline.Id).AnyAsync(x => x.Id == fact.Id));
    }

    /// <summary>Ambiguous or foreign work keys leave the revision, draft and embedding queue unchanged.</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    public async Task Ambiguous_or_foreign_legacy_work_keys_never_authorize_reconciliation(string attack)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        await using (var raw = f.Unguarded())
        {
            var job = await raw.Set<TimelineFactJob>().SingleAsync(x => x.EntryId == f.Entry.Id && x.Kind == "Extraction");
            job.WorkKey = attack == "foreign" ? $"extraction:{Guid.NewGuid():N}" : "legacy-duplicate-key";
            if (attack == "duplicate") raw.Add(new TimelineFactJob { EntryId = Guid.NewGuid(), Kind = "Extraction",
                State = "Superseded", WorkKey = job.WorkKey, SourceFingerprint = job.SourceFingerprint });
            await raw.SaveChangesAsync();
        }
        var (fact, revision) = await SnapshotAsync(f);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.ReadReconciliationEvidenceAsync(f.Entry, fact.CreationReviewId!.Value));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => StageAsync(f, fact, revision, ReconciliationVerdict.Accepted()));
        Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options));
        Assert.Equal(revision, await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
        Assert.Equal("Draft", (await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == fact.Id)).Status);
        Assert.False(await f.Db.TimelineFactJobs.AnyAsync(x => x.FactId == fact.Id));
    }

    /// <summary>Both currently effective and later invalidated acceptance history block supersession without mixed writes.</summary>
    [Theory]
    [InlineData("helper", false)]
    [InlineData("proposal", false)]
    [InlineData("job", false)]
    [InlineData("helper", true)]
    [InlineData("proposal", true)]
    [InlineData("job", true)]
    public async Task Accepted_generated_history_cannot_be_superseded(string path, bool invalidated)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var (fact, revision) = await SnapshotAsync(f);
        await StageAsync(f, fact, revision, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync(); f.Db.ChangeTracker.Clear();
        if (invalidated)
        {
            await using var raw = f.Unguarded();
            var stored = await raw.Set<TimelineFact>().SingleAsync();
            stored.Status = "Invalidated"; stored.Valid = false;
            await raw.SaveChangesAsync();
        }
        Assert.Equal(!invalidated, await TimelineFactEvidence.Effective(f.Db, f.Timeline.Id).AnyAsync(x => x.Id == fact.Id));
        var unrelated = new User { Email = "unrelated@example.test", DisplayName = "Unrelated", PasswordHash = "test" };
        f.Db.Add(unrelated);
        if (path == "helper")
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.SupersedeFactProposalsAsync(f.Entry.Id, true));
        else
        {
            if (path == "proposal") (await f.Db.TimelineFactProposals.SingleAsync()).Status = "Superseded";
            if (path == "job") (await f.Db.TimelineFactJobs.SingleAsync(x => x.Kind == "Extraction")).State = "Superseded";
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.SaveChangesAsync());
        }
        f.Db.ChangeTracker.Clear();
        Assert.Equal("Generated", (await f.Db.TimelineFactProposals.AsNoTracking().SingleAsync()).Status);
        Assert.Equal("Completed", (await f.Db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Kind == "Extraction")).State);
        Assert.Equal(revision + 1, await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
        Assert.Equal(!invalidated, await TimelineFactEvidence.Effective(f.Db, f.Timeline.Id).AnyAsync(x => x.Id == fact.Id));
        Assert.False(await f.Db.Users.AsNoTracking().AnyAsync(x => x.Id == unrelated.Id));
    }

    /// <summary>A single properly proven draft makes both itself and its source accepted and advances the revision.</summary>
    [Fact]
    public async Task Accepting_the_only_genuine_draft_accepts_entry_and_makes_fact_effective()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await GenerateAsync(f);
        var fact = await f.Db.TimelineFacts.AsNoTracking().SingleAsync();
        var job = await f.Db.TimelineFactJobs.AsNoTracking().SingleAsync();
        Assert.NotNull(job.ExtractionResultHash);
        Assert.NotNull(job.ExtractionSupportJson);
        var revision = await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        await f.Db.StageFactReconciliationAsync(fact.Id, f.Actor.Id, false, fact.Version, revision,
            fact.SourceFingerprint, ReconciliationVerdict.Accepted());
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        var accepted = await f.Db.TimelineFacts.AsNoTracking().SingleAsync();
        Assert.Equal("Accepted", accepted.Status);
        Assert.NotEqual(fact.Version, accepted.Version);
        Assert.Equal("Accepted", (await f.Db.TimelineEntries.AsNoTracking().SingleAsync()).Status);
        Assert.True(await TimelineFactEvidence.Effective(f.Db, f.Timeline.Id).AnyAsync(x => x.Id == fact.Id));
        Assert.Equal(revision + 1, await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync());
    }
}
