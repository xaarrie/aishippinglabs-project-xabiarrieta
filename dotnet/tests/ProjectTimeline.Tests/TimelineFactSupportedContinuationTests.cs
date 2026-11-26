using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Covers continuation from rejected extraction evidence, including provenance, authorization and guarded writes.</summary>
public sealed class TimelineFactSupportedContinuationTests
{
    /// <summary>Builds a rejected or clarification-bound generation through real staging APIs in an isolated store.</summary>
    private sealed class Fixture
    {
        private readonly string database = Guid.NewGuid().ToString();

        /// <summary>Creates a guarded tracker and scopes each optional boundary probe to that context.</summary>
        public ProjectTimelineDbContext Db(params IInterceptor[] interceptors)
        {
            var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
                .UseInMemoryDatabase(database).AddInterceptors(QueryFailure.Instance).AddInterceptors(interceptors).Options);
            foreach (var probe in interceptors.OfType<BoundaryFailure>()) QueryFailure.Instance.Arm(db, probe);
            return db;
        }

        /// <summary>Shares the EF model and store without save guards for deliberate fixture corruption.</summary>
        public DbContext Raw()
        {
            using var db = Db();
            return new(new DbContextOptionsBuilder().UseInMemoryDatabase(database)
                .AddInterceptors(QueryFailure.Instance).UseModel(db.Model).Options);
        }
        public User Actor = new() { Email = "continuation@example.test", DisplayName = "Writer", PasswordHash = "test" };
        public Project Project = new() { Code = "P", Name = "Project" };
        public Timeline Timeline = new() { Code = "T", Name = "Timeline" };
        public TimelineEntry Entry = null!;
        public Guid GenerationId;
        public Guid? AnswerGenerationId;
        public Guid? AnswerId;
        public string FeedbackJson = "";
        public string InputJson = "";

        /// <summary>Uses the persisted source entry and its containing project and timeline.</summary>
        public TimelineFactScope Scope => new(Project.Id, Timeline.Id, Entry.Id);

        /// <summary>Persists a source, optionally carries a real answer, and saves feedback under a valid worker lease.</summary>
        public async Task Initialize(int supported = 17, int unsupported = 1, bool carriedAnswer = false,
            bool needsClarification = false)
        {
            await using var db = Db();
            Project.OwnerId = Actor.Id;
            Timeline.ProjectId = Project.Id;
            db.AddRange(Actor, Project, Timeline);
            await db.SaveChangesAsync();
            Entry = await new TimelineService(db).AddEntryAsync(Timeline.Id, Actor.Id,
                "Delivery", "Delivery is planned. Alice owns delivery.", default);
            var job = await db.TimelineFactJobs.SingleAsync();
            await Lease(db, job);
            if (carriedAnswer)
            {
                // Submit the answer through the service, then let the successor carry its stored lineage.
                AnswerGenerationId = job.Id;
                await db.StageEntryQuestionsForLeaseAsync(job.Id, "fixture", job.Version,
                    [new("owner", "Who owns delivery?")]);
                await db.SaveChangesAsync();
                var question = await db.TimelineEntryClarifications.SingleAsync();
                AnswerId = question.Id;
                await new TimelineEntryClarificationService(db).AnswerAsync(Scope, job.Id, question.Id,
                    Actor.Id, false, "Alice owns delivery.");
                job = await PendingSuccessor(db, job.Id);
                await Lease(db, job);
            }
            GenerationId = job.Id;
            var snapshot = await db.ReadExtractionInputAsync(job, Entry);
            var ids = TimelineExtractionEvidence.Create(Entry.Title, Entry.Content, Entry.Id, snapshot.Input)
                .Where(x => x.Source == "Content" || carriedAnswer && x.Source == "Answer").Select(x => x.Id).ToArray();
            var findings = Enumerable.Range(0, supported + unsupported).Select(i => new TimelineExtractionFinding(
                i, $"Original claim {i}.", $"entity-{i}", "OriginalType", "Model-written quote, not canonical evidence",
                i < supported, i < supported ? 1 : 0, i < supported ? [] : ["Unsupported"],
                i < supported ? ids : [])).ToArray();
            var feedback = new TimelineExtractionFeedback(1, job.Id, Entry.Id, job.SourceFingerprint,
                job.EffectiveInputFingerprint!, needsClarification ? "NeedsClarification" : "Rejected", findings,
                needsClarification ? [new("owner", "Who owns delivery?", "MissingInformation", ids)] : []);
            await db.StageExtractionFeedbackForLeaseAsync(job.Id, "fixture", job.Version, feedback);
            await db.SaveChangesAsync();
            FeedbackJson = job.ExtractionFeedbackJson!;
            InputJson = job.ExtractionInputJson!;
        }

        /// <summary>Reserves the current revision and grants the offline fixture a live lease for guarded staging.</summary>
        private static async Task Lease(ProjectTimelineDbContext db, TimelineFactJob job)
        {
            job.State = "Running";
            job.Model = "offline-fixture";
            job.LeaseOwner = "fixture";
            job.LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(5);
            job.ExtractionRevision = (await db.Timelines.SingleAsync()).FactRevision;
            await db.SaveChangesAsync();
        }

        /// <summary>Freezes successor input from its predecessor and supersedes the previous work before saving.</summary>
        public async Task<TimelineFactJob> PendingSuccessor(ProjectTimelineDbContext db, Guid? predecessorId = null)
        {
            var job = TimelineFactProcessing.NewExtractionJob(Entry);
            job.WorkKey = $"extraction:{Entry.Id:N}:{job.Id:N}";
            await db.StageExtractionInputAsync(job, Entry, predecessorId ?? GenerationId);
            await db.SupersedeFactProposalsAsync(Entry.Id, true);
            db.TimelineFactJobs.Add(job);
            await db.SaveChangesAsync();
            return job;
        }

        /// <summary>Rewrites only persisted feedback to test validation of an inconsistent historical record.</summary>
        public async Task MutateFeedback(Func<TimelineExtractionFeedback, TimelineExtractionFeedback> mutate)
        {
            await using var raw = Raw();
            var job = await raw.Set<TimelineFactJob>().SingleAsync(x => x.Id == GenerationId);
            job.ExtractionFeedbackJson = TimelineExtractionFeedbackCodec.Encode(mutate(
                TimelineExtractionFeedbackCodec.Decode(job.ExtractionFeedbackJson!)));
            await raw.SaveChangesAsync();
        }

        /// <summary>Calls continuation with the stored generation and owner unless the test overrides them.</summary>
        public Task<Guid> Continue(ProjectTimelineDbContext db, Guid? actor = null, bool administrator = false,
            Guid? expected = null) => new TimelineFactService(db).ContinueSupportedAsync(
                Scope, actor ?? Actor.Id, administrator, expected ?? GenerationId);
    }

    // These failures simulate typed provider exceptions without opening PostgreSQL. InMemory
    // proves only boundary translation here, never relational rollback or race semantics.
    /// <summary>Routes materialization to context-owned probes despite EF caching the interceptor as a singleton.</summary>
    private sealed class QueryFailure : IMaterializationInterceptor
    {
        /// <summary>Shares the dispatcher without sharing an armed probe between contexts.</summary>
        public static readonly QueryFailure Instance = new();
        private readonly ConditionalWeakTable<DbContext, BoundaryFailure> probes = new();

        /// <summary>Registers the one probe allowed to observe this context's reads.</summary>
        public void Arm(DbContext db, BoundaryFailure probe) => probes.Add(db, probe);

        /// <summary>Leaves unarmed reads unchanged and routes armed reads to the boundary check.</summary>
        public object InitializedInstance(MaterializationInterceptionData data, object entity) =>
            probes.TryGetValue(data.Context, out var probe) ? probe.InitializedInstance(data, entity) : entity;
    }

    /// <summary>Injects the same exception instance at a selected read or save boundary.</summary>
    private sealed class BoundaryFailure(Exception failure, string boundary) : SaveChangesInterceptor
    {
        private int saves;

        /// <summary>Confirms the selected boundary was actually reached.</summary>
        public bool Fired { get; private set; }

        /// <summary>Counts save attempts and throws only for the selected write boundary.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            saves++;
            if (boundary is "prepare-save" or "continue-save-one" || boundary == "continue-save-two" && saves == 2)
            {
                Fired = true;
                throw failure;
            }
            return ValueTask.FromResult(result);
        }
        /// <summary>Distinguishes the initial read from reads after the first save attempt.</summary>
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        {
            if (boundary == "continue-query" || boundary == "continue-query-after-save" && saves == 1)
            {
                Fired = true;
                throw failure;
            }
            return entity;
        }
    }

    /// <summary>Lists the preparation and continuation boundaries exercised by the translation theories.</summary>
    private static readonly string[] FailureBoundaries =
        ["prepare-save", "continue-save-one", "continue-save-two", "continue-query", "continue-query-after-save"];

    /// <summary>Builds typed provider failures and similarly worded controls without opening a connection.</summary>
    private static Exception ProviderFailure(string wrapper, string state)
    {
        var postgres = new PostgresException("PRIVATE_PROVIDER_DETAIL", "ERROR", "ERROR", state);
        return wrapper switch
        {
            "raw" => postgres,
            "update" => new DbUpdateException("PRIVATE_UPDATE_DETAIL", postgres),
            "provider-raw" => new InvalidOperationException("PRIVATE_PROVIDER_WRAPPER", postgres),
            "provider-update" => new InvalidOperationException("PRIVATE_PROVIDER_WRAPPER", new DbUpdateException("PRIVATE_UPDATE_DETAIL", postgres)),
            "programming" => new InvalidOperationException("40001 40P01 are only message text"),
            "update-without-postgres" => new DbUpdateException("40001", new InvalidOperationException("40P01")),
            "unrelated" => new ApplicationException("Unrelated wrapper", postgres),
            "update-unrelated" => new DbUpdateException("Unrelated wrapper", new ApplicationException("Other cause", postgres)),
            "repeated-wrapper" => new InvalidOperationException("Outer", new InvalidOperationException("Inner", postgres)),
            _ => throw new ArgumentOutOfRangeException(nameof(wrapper))
        };
    }

    /// <summary>Chooses the public operation that reaches the configured interceptor boundary.</summary>
    private static async Task InvokeBoundary(Fixture f, ProjectTimelineDbContext db, string boundary)
    {
        if (boundary == "prepare-save")
            await new TimelineFactService(db).PrepareAsync(f.Scope, f.Actor.Id, false,
                (await db.Timelines.AsNoTracking().SingleAsync()).FactRevision,
                new([new("Delivery is planned.", "delivery", "Plan", f.Entry.Content)], [], []));
        else await f.Continue(db);
    }

    /// <summary>Crosses each boundary with the supported SQL states and exception shapes.</summary>
    public static IEnumerable<object[]> KnownProviderConflictCases()
    {
        foreach (var boundary in FailureBoundaries)
        foreach (var state in new[] { "40001", "40P01" })
        foreach (var wrapper in new[] { "raw", "update", "provider-raw", "provider-update" })
            yield return [boundary, state, wrapper];
    }

    /// <summary>Recognized provider conflicts expose a refresh or regeneration message without the original payload.</summary>
    [Theory]
    [MemberData(nameof(KnownProviderConflictCases))]
    public async Task Known_typed_provider_conflicts_become_sanitized_service_conflicts(string boundary, string state, string wrapper)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        var probe = new BoundaryFailure(ProviderFailure(wrapper, state), boundary);
        await using var db = f.Db(probe);
        var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => InvokeBoundary(f, db, boundary));
        Assert.True(probe.Fired);
        Assert.Contains(error.Message, new[]
        {
            "Concurrent timeline change; refresh before continuing.",
            "Concurrent timeline change; regenerate the proposal."
        });
        Assert.Null(error.InnerException);
    }

    /// <summary>Supplies negative controls for unrelated states, wrappers and misleading message text.</summary>
    public static IEnumerable<object[]> UnrelatedFailureCases()
    {
        foreach (var boundary in FailureBoundaries)
        {
            foreach (var wrapper in new[] { "raw", "update", "provider-raw", "provider-update" })
                yield return [boundary, "23505", wrapper];
            foreach (var wrapper in new[] { "programming", "update-without-postgres", "unrelated", "update-unrelated", "repeated-wrapper" })
                yield return [boundary, "40001", wrapper];
        }
    }

    /// <summary>An unrecognized failure must propagate as the same exception object.</summary>
    [Theory]
    [MemberData(nameof(UnrelatedFailureCases))]
    public async Task Nonconflict_states_programming_errors_and_unknown_wrappers_preserve_the_actual_exception(
        string boundary, string state, string wrapper)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        var original = ProviderFailure(wrapper, state);
        var probe = new BoundaryFailure(original, boundary);
        await using var db = f.Db(probe);
        var actual = await Record.ExceptionAsync(() => InvokeBoundary(f, db, boundary));
        Assert.True(probe.Fired);
        Assert.Same(original, actual);
    }

    /// <summary>EF optimistic conflicts retain the same sanitized mapping on all three save paths.</summary>
    [Theory]
    [InlineData("prepare-save")]
    [InlineData("continue-save-one")]
    [InlineData("continue-save-two")]
    public async Task Optimistic_save_conflicts_keep_the_existing_sanitized_mapping(string boundary)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        var probe = new BoundaryFailure(new DbUpdateConcurrencyException("PRIVATE_CONCURRENCY_DETAIL"), boundary);
        await using var db = f.Db(probe);
        var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => InvokeBoundary(f, db, boundary));
        Assert.True(probe.Fired);
        Assert.Equal("Concurrent timeline change; regenerate the proposal.", error.Message);
    }

    /// <summary>Creates one draft per supported finding with canonical quote provenance, without acceptance or embedding.</summary>
    [Fact]
    public async Task Mixed_batch_preserves_every_supported_candidate_as_generated_canonical_additions()
    {
        var f = new Fixture();
        await f.Initialize();
        Guid successor;
        long baseline;
        await using (var db = f.Db())
        {
            baseline = (await db.Timelines.SingleAsync()).FactRevision;
            successor = await f.Continue(db);
        }
        await using var verify = f.Db();
        var previous = await verify.TimelineFactJobs.SingleAsync(x => x.Id == f.GenerationId);
        Assert.Equal("Superseded", previous.State);
        Assert.Equal(f.FeedbackJson, previous.ExtractionFeedbackJson);
        Assert.Equal(f.InputJson, previous.ExtractionInputJson);
        var job = await verify.TimelineFactJobs.SingleAsync(x => x.Id == successor);
        Assert.Equal("Completed", job.State);
        Assert.Equal(0, job.Attempts);
        Assert.Null(job.LeaseOwner);
        Assert.Null(job.LeaseExpiresAtUtc);
        Assert.Null(job.ExtractionFeedbackJson);
        Assert.Equal(baseline + 1, job.ExtractionRevision);
        var snapshot = await verify.ReadExtractionInputAsync(job, f.Entry);
        Assert.Equal(f.GenerationId, snapshot.PredecessorId);
        Assert.Equal(f.FeedbackJson, TimelineExtractionFeedbackCodec.Encode(snapshot.ExtractionFeedback!));
        var proposal = await verify.TimelineFactProposals.SingleAsync();
        Assert.Equal(successor, proposal.Id);
        Assert.Equal("Generated", proposal.Status);
        Assert.Equal(baseline + 2, proposal.ExpectedRevision);
        Assert.Equal(proposal.ExpectedRevision, (await verify.Timelines.SingleAsync()).FactRevision);
        var additions = await verify.TimelineFactAdditions.ToDictionaryAsync(x => x.Id);
        var support = JsonSerializer.Deserialize<TimelineExtractionSupport[]>(job.ExtractionSupportJson!)!;
        Assert.Equal(17, additions.Count);
        Assert.Equal(Enumerable.Range(0, 17), support.Select(x => x.CandidateIndex));
        for (var i = 0; i < support.Length; i++)
        {
            var addition = additions[support[i].AdditionId!.Value];
            Assert.Equal($"Original claim {i}.", addition.Claim);
            Assert.Equal($"entity-{i}", addition.EntityKey);
            Assert.Equal("OriginalType", addition.EntityType);
            Assert.Equal(f.Entry.Content, addition.SourceQuote);
            Assert.Equal("Entry", addition.SourceKind);
            Assert.Contains($":{successor:N}:", support[i].PrimarySpanId);
        }
        Assert.Equal(TimelineFactEvidence.ResultHash(additions.Values.Select(TimelineFactEvidence.CandidateEvidence)), job.ExtractionResultHash);
        await verify.ReadReconciliationEvidenceAsync(f.Entry, successor);
        var drafts = await verify.TimelineFacts.ToDictionaryAsync(x => x.Id);
        Assert.Equal(additions.Keys.Order(), drafts.Keys.Order());
        foreach (var addition in additions.Values)
        {
            var fact = drafts[addition.Id];
            Assert.Equal("Draft", fact.Status); Assert.Equal(addition.Id, fact.AdditionId);
            Assert.Equal(proposal.Id, fact.CreationReviewId); Assert.Equal(addition.Claim, fact.Claim);
            Assert.Equal(addition.SourceQuote, fact.SourceQuote); Assert.Equal(addition.SourceKind, fact.SourceKind);
        }
        Assert.Empty(await new TimelineFactService(verify).EffectiveAsync(f.Scope, f.Actor.Id, false));
        Assert.Empty(await verify.TimelineFactInvalidations.ToListAsync());
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => new TimelineFactService(verify)
            .AcceptAsync(f.Scope, successor, f.Actor.Id, false));
    }

    /// <summary>An all-excluded batch still records explicit completion with no effective facts.</summary>
    [Fact]
    public async Task All_unsupported_is_an_explicit_empty_generated_result_not_effective_facts()
    {
        var f = new Fixture();
        await f.Initialize(0, 3);
        await using var db = f.Db();
        var id = await f.Continue(db);
        var job = await db.TimelineFactJobs.SingleAsync(x => x.Id == id);
        Assert.Equal("Completed", job.State);
        Assert.Equal("[]", job.ExtractionSupportJson);
        Assert.Equal(TimelineFactEvidence.ResultHash([]), job.ExtractionResultHash);
        Assert.Equal("Generated", (await db.TimelineFactProposals.SingleAsync()).Status);
        Assert.Empty(await db.TimelineFactAdditions.ToListAsync());
        Assert.Empty(await db.TimelineFacts.ToListAsync());
        Assert.Empty(await db.TimelineFactInvalidations.ToListAsync());
        Assert.Equal("Accepted", (await db.TimelineEntries.SingleAsync()).Status);
        await db.ReadReconciliationEvidenceAsync(f.Entry, id);
    }

    /// <summary>Open issues disqualify a nominally supported finding; surviving text stays intact as its indices are compacted.</summary>
    [Fact]
    public async Task Supported_with_issues_is_excluded_and_retained_indices_are_rebased_without_rewriting_text()
    {
        var f = new Fixture();
        await f.Initialize(3, 1);
        await f.MutateFeedback(feedback => feedback with
        {
            Findings = feedback.Findings.Select(x => x.CandidateIndex == 1 ? x with { Issues = ["Actor"] } : x).ToArray()
        });
        await using var db = f.Db();
        var id = await f.Continue(db);
        var job = await db.TimelineFactJobs.SingleAsync(x => x.Id == id);
        var support = JsonSerializer.Deserialize<TimelineExtractionSupport[]>(job.ExtractionSupportJson!)!;
        var additions = await db.TimelineFactAdditions.ToDictionaryAsync(x => x.Id);
        Assert.Equal(new[] { 0, 1 }, support.Select(x => x.CandidateIndex));
        Assert.Equal(new[] { "Original claim 0.", "Original claim 2." },
            support.Select(x => additions[x.AdditionId!.Value].Claim));
    }

    /// <summary>Successor spans change generation identity while retaining the actual question and answer lineage.</summary>
    [Fact]
    public async Task Carried_answers_keep_actual_lineage_but_every_span_is_rebound_to_successor_generation()
    {
        var f = new Fixture();
        await f.Initialize(2, 1, carriedAnswer: true);
        await using var db = f.Db();
        var id = await f.Continue(db);
        var job = await db.TimelineFactJobs.SingleAsync(x => x.Id == id);
        var snapshot = await db.ReadExtractionInputAsync(job, f.Entry);
        var answer = Assert.Single(snapshot.Input.Answers);
        Assert.Equal(f.AnswerGenerationId, answer.GenerationId);
        Assert.Equal(f.AnswerId, answer.Id);
        var original = JsonSerializer.Deserialize<TimelineExtractionSnapshot>(f.InputJson)!;
        var oldSpans = TimelineExtractionEvidence.Create(f.Entry.Title, f.Entry.Content, f.Entry.Id, original.Input);
        var support = JsonSerializer.Deserialize<TimelineExtractionSupport[]>(job.ExtractionSupportJson!)!;
        foreach (var item in support)
        {
            Assert.Equal(2, item.Spans.Count);
            foreach (var span in item.Spans)
            {
                Assert.Contains($":{id:N}:", span.Id);
                var prior = oldSpans.Single(x => x.Source == span.Source && x.Start == span.Start && x.AnswerId == span.AnswerId);
                Assert.NotEqual(prior.Id, span.Id);
                Assert.Equal(prior with { Id = span.Id }, span);
            }
            var primary = TimelineExtractionEvidence.Primary(item.Spans);
            Assert.Equal("Clarification", primary.SourceKind);
            Assert.Equal(answer.Id, primary.AnswerId);
            Assert.Equal(primary.Id, item.PrimarySpanId);
        }
        Assert.All(await db.TimelineFactAdditions.ToListAsync(), x =>
        {
            Assert.Equal("Clarification", x.SourceKind);
            Assert.Equal(answer.Answer, x.SourceQuote);
        });
        await db.ReadReconciliationEvidenceAsync(f.Entry, id);
        Assert.Equal(f.FeedbackJson, (await db.TimelineFactJobs.SingleAsync(x => x.Id == f.GenerationId)).ExtractionFeedbackJson);
    }

    /// <summary>Only an active actor with the required persisted role or project grant can continue.</summary>
    [Theory]
    [InlineData("None", false, true, false)]
    [InlineData("Reader", false, true, false)]
    [InlineData("Contributor", false, true, true)]
    [InlineData("Creator", false, true, true)]
    [InlineData("Admin", true, true, true)]
    [InlineData("Admin", false, true, false)]
    [InlineData("Reader", true, true, false)]
    [InlineData("Contributor", false, false, false)]
    public async Task Actor_requires_active_persisted_write_permission_and_admin_flag_cannot_forge_role(
        string role, bool administrator, bool active, bool allowed)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        var user = new User
        {
            Email = "other@example.test", DisplayName = "Other", PasswordHash = "test", IsActive = active,
            UserRole = new UserRole { RoleName = role == "Admin" ? "Admin" : "User" }
        };
        await using (var seed = f.Db())
        {
            seed.Users.Add(user);
            if (role is "Reader" or "Contributor" or "Creator")
                seed.ProjectParticipants.Add(new() { ProjectId = f.Project.Id, UserId = user.Id, ProjectRoleName = role });
            await seed.SaveChangesAsync();
        }
        await using var db = f.Db();
        if (allowed) await f.Continue(db, user.Id, administrator);
        else
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Continue(db, user.Id, administrator));
            Assert.Equal(1, await db.TimelineFactJobs.CountAsync());
            Assert.Empty(await db.TimelineFactProposals.ToListAsync());
        }
    }

    /// <summary>A valid request actor cannot substitute for an inactive or unauthorized source author.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Source_author_must_still_be_active_and_authorized_even_when_request_actor_can_write(bool inactive)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        var owner = new User { Email = "owner@example.test", DisplayName = "Owner", PasswordHash = "test" };
        await using (var seed = f.Db())
        {
            seed.Users.Add(owner);
            (await seed.Projects.SingleAsync()).OwnerId = owner.Id;
            if (inactive)
            {
                (await seed.Users.SingleAsync(x => x.Id == f.Actor.Id)).IsActive = false;
                seed.ProjectParticipants.Add(new() { ProjectId = f.Project.Id, UserId = f.Actor.Id, ProjectRoleName = "Contributor" });
            }
            await seed.SaveChangesAsync();
        }
        await using var db = f.Db();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Continue(db, owner.Id));
        Assert.Equal(1, await db.TimelineFactJobs.CountAsync());
    }

    /// <summary>Validation covers the entire feedback record before superseding it, including findings that would be excluded.</summary>
    [Theory]
    [InlineData("unknown-retained")]
    [InlineData("unknown-excluded")]
    [InlineData("empty-retained")]
    [InlineData("duplicate-evidence")]
    [InlineData("duplicate-index")]
    [InlineData("duplicate-identity")]
    [InlineData("conflicting-identity")]
    [InlineData("foreign-generation")]
    [InlineData("foreign-effective")]
    [InlineData("all-supported")]
    [InlineData("questions")]
    [InlineData("malformed-json")]
    public async Task Entire_feedback_is_validated_before_supersession_including_discarded_evidence(string attack)
    {
        var f = new Fixture();
        await f.Initialize(2, 1);
        if (attack == "malformed-json")
        {
            await using var raw = f.Raw();
            (await raw.Set<TimelineFactJob>().SingleAsync()).ExtractionFeedbackJson = "{}";
            await raw.SaveChangesAsync();
        }
        else await f.MutateFeedback(feedback =>
        {
            var findings = feedback.Findings.ToArray();
            switch (attack)
            {
                case "unknown-retained": findings[0] = findings[0] with { EvidenceIds = ["unknown"] }; break;
                case "unknown-excluded": findings[2] = findings[2] with { EvidenceIds = ["unknown"] }; break;
                case "empty-retained": findings[0] = findings[0] with { EvidenceIds = [] }; break;
                case "duplicate-evidence": findings[0] = findings[0] with { EvidenceIds = [findings[0].EvidenceIds[0], findings[0].EvidenceIds[0]] }; break;
                case "duplicate-index": findings[2] = findings[2] with { CandidateIndex = 0 }; break;
                case "duplicate-identity": findings[1] = findings[0] with { CandidateIndex = 1 }; break;
                case "conflicting-identity": findings[2] = findings[2] with
                    { Claim = findings[0].Claim, EntityKey = findings[0].EntityKey, EntityType = findings[0].EntityType }; break;
                case "foreign-generation": return feedback with { GenerationId = Guid.NewGuid() };
                case "foreign-effective": return feedback with { EffectiveInputFingerprint = "foreign" };
                case "all-supported": return feedback with
                    { Disposition = "Approved", Findings = findings.Select(x => x with { Supported = true, Issues = [], EvidenceIds = findings[0].EvidenceIds }).ToArray() };
                case "questions": return feedback with
                    { Disposition = "NeedsClarification", Questions = [new("owner", "Who owns delivery?", "MissingInformation", findings[0].EvidenceIds)] };
            }
            return feedback with { Findings = findings };
        });
        await using var db = f.Db();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Continue(db));
        Assert.Equal(1, await db.TimelineFactJobs.CountAsync());
        var unchanged = await db.TimelineFactJobs.AsNoTracking().SingleAsync();
        Assert.Equal("Failed", unchanged.State);
        Assert.Equal(f.InputJson, unchanged.ExtractionInputJson);
        Assert.Empty(await db.TimelineFactProposals.ToListAsync());
    }

    /// <summary>Only a qualifying rejected generation can continue; worker states and other failures cannot authorize it.</summary>
    [Theory]
    [InlineData("Pending")]
    [InlineData("Running")]
    [InlineData("Retry")]
    [InlineData("Completed")]
    [InlineData("Skipped")]
    [InlineData("Superseded")]
    [InlineData("technical-failure")]
    [InlineData("no-feedback")]
    public async Task Nonrejected_terminal_or_worker_states_cannot_continue(string state)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        await using (var raw = f.Raw())
        {
            var job = await raw.Set<TimelineFactJob>().SingleAsync();
            if (state is "technical-failure" or "no-feedback") job.ExtractionFeedbackJson = null;
            if (state == "technical-failure") job.LastErrorCode = "InvalidResponse";
            if (state is not ("technical-failure" or "no-feedback")) job.State = state;
            await raw.SaveChangesAsync();
        }
        await using var db = f.Db();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Continue(db));
        Assert.Equal(1, await db.TimelineFactJobs.CountAsync());
        Assert.Equal("Draft", (await db.TimelineEntries.SingleAsync()).Status);
        Assert.Empty(await db.TimelineFacts.ToListAsync());
    }

    /// <summary>Continuation cannot discard a genuine pending question or change its generation.</summary>
    [Fact]
    public async Task Genuine_clarification_remains_waiting_and_no_answer_or_question_is_discarded()
    {
        var f = new Fixture();
        await f.Initialize(1, 1, needsClarification: true);
        await using var db = f.Db();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Continue(db));
        Assert.Equal("AwaitingClarification", (await db.TimelineFactJobs.SingleAsync()).State);
        Assert.Single(await db.TimelineEntryClarifications.ToListAsync());
        Assert.Empty(await db.TimelineFactProposals.ToListAsync());
        Assert.Equal("Draft", (await db.TimelineEntries.SingleAsync()).Status);
        Assert.Empty(await db.TimelineFacts.ToListAsync());
    }

    /// <summary>Matching source text alone cannot revive a stale generation after an intervening edit or revision change.</summary>
    [Theory]
    [InlineData("source")]
    [InlineData("restore")]
    [InlineData("revision")]
    [InlineData("stale-generation")]
    public async Task Source_edits_restoration_revision_changes_and_stale_generation_fail_before_writes(string change)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        if (change is "source" or "restore")
        {
            await using (var edit = f.Db())
            {
                (await edit.TimelineEntries.SingleAsync()).Content = "Changed source";
                await edit.SaveChangesAsync();
            }
            if (change == "restore")
            {
                await using var restore = f.Db();
                (await restore.TimelineEntries.SingleAsync()).Content = f.Entry.Content;
                await restore.SaveChangesAsync();
            }
        }
        if (change == "revision")
        {
            await using var edit = f.Db();
            await new TimelineService(edit).AddEntryAsync(f.Timeline.Id, f.Actor.Id, "Later", "Later source", default);
        }
        await using var db = f.Db();
        var before = await db.TimelineFactJobs.CountAsync();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Continue(db,
            expected: change == "stale-generation" ? Guid.NewGuid() : f.GenerationId));
        Assert.Equal(before, await db.TimelineFactJobs.CountAsync());
        Assert.Empty(await db.TimelineFactProposals.ToListAsync());
    }

    /// <summary>Replaying the predecessor ID cannot replace its completed successor or reinsert its additions.</summary>
    [Fact]
    public async Task Repeated_request_cannot_supersede_the_completed_successor_or_duplicate_additions()
    {
        var f = new Fixture();
        await f.Initialize(2, 1);
        Guid successor;
        await using (var db = f.Db()) successor = await f.Continue(db);
        await using var repeated = f.Db();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Continue(repeated));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Continue(repeated, expected: successor));
        Assert.Equal(2, await repeated.TimelineFactJobs.CountAsync());
        Assert.Equal(2, await repeated.TimelineFactAdditions.CountAsync());
        Assert.Single(await repeated.TimelineFactProposals.ToListAsync());
    }

    /// <summary>Continuation must not commit unrelated tracked changes together with generation work.</summary>
    [Theory]
    [InlineData("unsaved-source")]
    [InlineData("unsaved-user")]
    public async Task Service_rejects_dirty_context_without_persisting_mixed_writes(string attack)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        await using var db = f.Db();
        if (attack == "unsaved-source") (await db.TimelineEntries.SingleAsync()).Title = "Unsaved";
        else (await db.Users.SingleAsync()).DisplayName = "Unsaved";
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Continue(db));
        await using var verify = f.Db();
        Assert.Equal(1, await verify.TimelineFactJobs.CountAsync());
        Assert.Equal("Writer", (await verify.Users.SingleAsync()).DisplayName);
        Assert.Equal(f.Entry.Title, (await verify.TimelineEntries.SingleAsync()).Title);
    }

    /// <summary>A directly assembled completion cannot replace authorization obtained through the guarded staging flow.</summary>
    [Fact]
    public async Task Direct_pending_completion_cannot_forge_the_staged_authorization()
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        await using var db = f.Db();
        var job = await f.PendingSuccessor(db);
        job.State = "Completed";
        job.ExtractionRevision = (await db.Timelines.SingleAsync()).FactRevision;
        job.ExtractionSupportJson = "[]";
        job.ExtractionResultHash = TimelineFactEvidence.ResultHash([]);
        db.TimelineFactProposals.Add(new()
        {
            Id = job.Id, EntryId = f.Entry.Id, Status = "Generated", SourceFingerprint = job.SourceFingerprint,
            ExpectedRevision = job.ExtractionRevision.Value + 1
        });
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.SaveChangesAsync());
        await using var verify = f.Db();
        Assert.Equal("Pending", (await verify.TimelineFactJobs.SingleAsync(x => x.Id == job.Id)).State);
        Assert.Empty(await verify.TimelineFactProposals.ToListAsync());
    }

    /// <summary>Trusted staging authorizes only its exact successor payload, not added writes or modified draft evidence.</summary>
    [Theory]
    [InlineData("claim")]
    [InlineData("quote")]
    [InlineData("addition-id")]
    [InlineData("support")]
    [InlineData("hash")]
    [InlineData("revision")]
    [InlineData("proposal")]
    [InlineData("extra-addition")]
    [InlineData("unrelated-user")]
    [InlineData("worker-lease")]
    [InlineData("missing-draft")]
    [InlineData("extra-draft")]
    [InlineData("draft-claim")]
    [InlineData("draft-source")]
    [InlineData("draft-status")]
    public async Task Trusted_stage_allows_only_its_exact_generated_changes_and_no_mixed_writes(string attack)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        await using var db = f.Db();
        var job = await f.PendingSuccessor(db);
        await db.StageSupportedExtractionCompletionAsync(job.Id, f.Actor.Id, false);
        var proposal = db.ChangeTracker.Entries<TimelineFactProposal>().Single().Entity;
        var addition = Assert.Single(proposal.Additions);
        switch (attack)
        {
            case "claim": addition.Claim = "Forged"; break;
            case "quote": addition.SourceQuote = "Arbitrary quote"; break;
            case "addition-id": addition.Id = Guid.NewGuid(); break;
            case "support": job.ExtractionSupportJson = "[]"; break;
            case "hash": job.ExtractionResultHash = "forged"; break;
            case "revision": job.ExtractionRevision++; break;
            case "proposal": proposal.ExpectedRevision++; break;
            case "extra-addition": db.TimelineFactAdditions.Add(new() { ProposalId = job.Id, Claim = "Extra" }); break;
            case "unrelated-user": (await db.Users.SingleAsync()).DisplayName = "Mixed write"; break;
            case "worker-lease": job.LeaseOwner = "forged"; job.LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(5); break;
            case "missing-draft": db.Entry(db.ChangeTracker.Entries<TimelineFact>().Single().Entity).State = EntityState.Detached; break;
            case "extra-draft": db.TimelineFacts.Add(new TimelineFact { EntryId = f.Entry.Id }); break;
            case "draft-claim": db.ChangeTracker.Entries<TimelineFact>().Single().Entity.Claim = "Forged"; break;
            case "draft-source": db.ChangeTracker.Entries<TimelineFact>().Single().Entity.SourceFingerprint = "Forged"; break;
            case "draft-status": db.ChangeTracker.Entries<TimelineFact>().Single().Entity.Status = "Accepted"; break;
        }
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        await using var verify = f.Db();
        Assert.Empty(await verify.TimelineFactProposals.ToListAsync());
        Assert.Empty(await verify.TimelineFactAdditions.ToListAsync());
        Assert.Empty(await verify.TimelineFacts.ToListAsync());
        Assert.Equal("Writer", (await verify.Users.SingleAsync()).DisplayName);
    }

    /// <summary>Saving revalidates the source, revision and both principals against independently persisted state.</summary>
    [Theory]
    [InlineData("source")]
    [InlineData("revision")]
    [InlineData("actor")]
    [InlineData("actor-permission")]
    [InlineData("author")]
    [InlineData("author-permission")]
    public async Task Save_rechecks_persisted_source_revision_actor_and_author_after_staging(string change)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        var actor = new User { Email = "writer@example.test", DisplayName = "Writer two", PasswordHash = "test" };
        await using (var seed = f.Db())
        {
            seed.Users.Add(actor);
            seed.ProjectParticipants.Add(new() { ProjectId = f.Project.Id, UserId = actor.Id, ProjectRoleName = "Contributor" });
            await seed.SaveChangesAsync();
        }
        await using var db = f.Db();
        var job = await f.PendingSuccessor(db);
        await db.StageSupportedExtractionCompletionAsync(job.Id, actor.Id, false);
        await using (var concurrent = f.Db())
        {
            if (change == "source") (await concurrent.TimelineEntries.SingleAsync()).Content = "Changed";
            if (change == "revision") await new TimelineService(concurrent)
                .AddEntryAsync(f.Timeline.Id, f.Actor.Id, "Later", "Later source", default);
            if (change is "actor" or "author")
                (await concurrent.Users.SingleAsync(x => x.Id == (change == "actor" ? actor.Id : f.Actor.Id))).IsActive = false;
            if (change == "actor-permission") (await concurrent.ProjectParticipants.SingleAsync()).ProjectRoleName = "Reader";
            if (change == "author-permission") (await concurrent.Projects.SingleAsync()).OwnerId = actor.Id;
            await concurrent.SaveChangesAsync();
        }
        if (change is "actor" or "actor-permission") await Assert.ThrowsAsync<UnauthorizedAccessException>(() => db.SaveChangesAsync());
        else await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.SaveChangesAsync());
        await using var verify = f.Db();
        Assert.Empty(await verify.TimelineFactProposals.ToListAsync());
        Assert.Empty(await verify.TimelineFactAdditions.ToListAsync());
        Assert.Empty(await verify.TimelineFacts.ToListAsync());
    }

    /// <summary>The public service contract accepts a generation identity but leaves candidate selection and evidence on the server.</summary>
    [Fact]
    public void Continuation_contract_has_no_client_candidate_evidence_or_approval_parameters()
    {
        var service = typeof(TimelineFactService).GetMethod(nameof(TimelineFactService.ContinueSupportedAsync))!;
        Assert.Equal(typeof(Task<Guid>), service.ReturnType);
        Assert.Equal(new[] { typeof(TimelineFactScope), typeof(Guid), typeof(bool), typeof(Guid), typeof(CancellationToken) },
            service.GetParameters().Select(x => x.ParameterType));
        var stage = typeof(ProjectTimelineDbContext).GetMethod(nameof(ProjectTimelineDbContext.StageSupportedExtractionCompletionAsync))!;
        Assert.Equal(new[] { typeof(Guid), typeof(Guid), typeof(bool), typeof(CancellationToken) },
            stage.GetParameters().Select(x => x.ParameterType));
    }

    /// <summary>A scope mismatch must leave the persisted generation unchanged.</summary>
    [Theory]
    [InlineData("project")]
    [InlineData("timeline")]
    [InlineData("entry")]
    public async Task Foreign_scope_never_mutates_the_generation(string foreign)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        var scope = foreign switch
        {
            "project" => f.Scope with { ProjectId = Guid.NewGuid() },
            "timeline" => f.Scope with { TimelineId = Guid.NewGuid() },
            _ => f.Scope with { EntryId = Guid.NewGuid() }
        };
        await using var db = f.Db();
        var service = new TimelineFactService(db);
        if (foreign == "project") await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.ContinueSupportedAsync(scope, f.Actor.Id, false, f.GenerationId));
        else await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            service.ContinueSupportedAsync(scope, f.Actor.Id, false, f.GenerationId));
        Assert.Equal("Failed", (await db.TimelineFactJobs.SingleAsync()).State);
        Assert.Empty(await db.TimelineFactProposals.ToListAsync());
    }

    /// <summary>Existing reconciliation or inconsistent frozen input disqualifies the source from continuation.</summary>
    [Theory]
    [InlineData("accepted")]
    [InlineData("fact")]
    [InlineData("input")]
    [InlineData("effective")]
    public async Task Reconciled_sources_and_tampered_durable_input_fail_closed(string attack)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        await using (var raw = f.Raw())
        {
            if (attack == "accepted") raw.Set<TimelineFactProposal>().Add(new()
                { EntryId = f.Entry.Id, Status = "Accepted", SourceFingerprint = TimelineFactEvidence.Fingerprint(f.Entry) });
            if (attack == "fact") raw.Set<TimelineFact>().Add(new() { EntryId = f.Entry.Id, Claim = "Historical fact" });
            if (attack == "input") (await raw.Set<TimelineFactJob>().SingleAsync()).ExtractionInputJson = "{}";
            if (attack == "effective") (await raw.Set<TimelineFactJob>().SingleAsync()).EffectiveInputFingerprint = "forged";
            await raw.SaveChangesAsync();
        }
        await using var db = f.Db();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Continue(db));
        Assert.Equal(1, await db.TimelineFactJobs.CountAsync());
    }

    /// <summary>Neither completed successor support nor historical predecessor input and feedback may be rewritten.</summary>
    [Theory]
    [InlineData("replace-feedback")]
    [InlineData("clear-feedback")]
    [InlineData("change-input")]
    [InlineData("change-support")]
    public async Task Completed_successor_and_historical_predecessor_provenance_remain_immutable(string attack)
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        Guid id;
        await using (var complete = f.Db()) id = await f.Continue(complete);
        await using var db = f.Db();
        var job = await db.TimelineFactJobs.SingleAsync(x => x.Id == (attack == "change-support" ? id : f.GenerationId));
        if (attack == "replace-feedback") job.ExtractionFeedbackJson += " ";
        if (attack == "clear-feedback") job.ExtractionFeedbackJson = null;
        if (attack == "change-input") job.ExtractionInputJson += " ";
        if (attack == "change-support") job.ExtractionSupportJson = "[]";
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.SaveChangesAsync());
        await using var verify = f.Db();
        var previous = await verify.TimelineFactJobs.SingleAsync(x => x.Id == f.GenerationId);
        Assert.Equal(f.FeedbackJson, previous.ExtractionFeedbackJson);
        Assert.Equal(f.InputJson, previous.ExtractionInputJson);
    }

    /// <summary>Stored answer text and author permission are checked before creating a successor.</summary>
    [Theory]
    [InlineData("actual-answer")]
    [InlineData("answer-author")]
    public async Task Carried_answer_text_and_author_permissions_are_revalidated_before_any_successor_write(string attack)
    {
        var f = new Fixture();
        await f.Initialize(1, 1, carriedAnswer: true);
        await using (var raw = f.Raw())
        {
            if (attack == "actual-answer") (await raw.Set<TimelineEntryClarification>().SingleAsync()).Answer = "Forged answer";
            if (attack == "answer-author") (await raw.Set<User>().SingleAsync()).IsActive = false;
            await raw.SaveChangesAsync();
        }
        await using var db = f.Db();
        if (attack == "answer-author") await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Continue(db));
        else await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Continue(db));
        Assert.Equal(2, await db.TimelineFactJobs.CountAsync());
        Assert.Empty(await db.TimelineFactProposals.ToListAsync());
    }

    /// <summary>A second staged context cannot overwrite or duplicate a successor already completed by the first.</summary>
    [Fact]
    public async Task Two_staged_contexts_cannot_complete_the_same_successor_twice()
    {
        var f = new Fixture();
        await f.Initialize(1, 1);
        Guid id;
        await using (var setup = f.Db()) id = (await f.PendingSuccessor(setup)).Id;
        await using var first = f.Db();
        await using var stale = f.Db();
        await first.StageSupportedExtractionCompletionAsync(id, f.Actor.Id, false);
        await stale.StageSupportedExtractionCompletionAsync(id, f.Actor.Id, false);
        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => stale.SaveChangesAsync());
        await using var verify = f.Db();
        Assert.Single(await verify.TimelineFactProposals.ToListAsync());
        Assert.Single(await verify.TimelineFactAdditions.ToListAsync());
    }
}

