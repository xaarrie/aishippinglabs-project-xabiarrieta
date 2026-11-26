using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.FactsInitializer;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests durable clarification answers and provenance across generation, review, and explicit acceptance.</summary>
public sealed class TimelineFactClarificationReviewTests
{
    /// <summary>Exercises current and legacy source shapes using a provider that records its input and outcome.</summary>
    private sealed class Fixture : ITimelineFactProvider
    {
        private readonly string database = Guid.NewGuid().ToString();
        private readonly InMemoryDatabaseRoot root = new();

        /// <summary>Opens a fresh guarded context over the fixture's in-memory store.</summary>
        public ProjectTimelineDbContext Db() => new(new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(database, root).Options);

        /// <summary>Uses the same model without domain save guards for deliberate persistence drift.</summary>
        public DbContext Raw()
        {
            using var db = Db();
            return new(new DbContextOptionsBuilder().UseInMemoryDatabase(database, root).UseModel(db.Model).Options);
        }
        public User Actor = new() { Email = "review@example.test", DisplayName = "Writer", PasswordHash = "test" };
        public Project Project = new() { Code = "P", Name = "Project" };
        public Timeline Timeline = new() { Code = "T", Name = "Timeline" };
        public TimelineEntry Entry = null!;
        public Guid JobId;
        public Guid AnswerId;
        public Guid QuestionGeneration;
        public int Calls;
        public TimelineFactExtraction? Seen;
        public TimelineFactExtractionOutcome? Returned;
        public string AnswerText = "Alice owns delivery.";
        public bool AskAgain;

        /// <summary>Identifies the scripted extraction provider.</summary>
        public string ExtractionModel => "fake";

        /// <summary>Identifies the fixture's project, timeline, and entry.</summary>
        public TimelineFactScope Scope => new(Project.Id, Timeline.Id, Entry.Id);

        /// <summary>Creates a real worker with the fixture as its provider.</summary>
        public TimelineFactProcessing Worker => new(Db, this);

        /// <summary>Seeds the owner and source using either the current entry service or the legacy row shape.</summary>
        public async Task Initialize(bool legacy = false)
        {
            await using var db = Db();
            Project.OwnerId = Actor.Id; Timeline.ProjectId = Project.Id;
            var role = new UserRole { RoleName = "User" }; Actor.IDUserRole = role.Id;
            db.AddRange(role, Actor, Project, Timeline); await db.SaveChangesAsync();
            if (legacy)
            {
                Entry = new() { TimelineId = Timeline.Id, AuthorId = Actor.Id, EntryNumber = 1, Title = "Delivery", Content = "Delivery is planned." };
                db.Add(Entry); await db.SaveChangesAsync();
            }
            else
            {
                Entry = await new TimelineService(db).AddEntryAsync(Timeline.Id, Actor.Id, "Delivery", "Delivery is planned.", default);
                JobId = await db.TimelineFactJobs.Select(x => x.Id).SingleAsync();
            }
        }

        /// <summary>Signals required clarification through the legacy exception contract.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) =>
            throw new TimelineFactClarificationRequiredException(new([], [new("owner", "Who owns delivery?")], []));

        /// <summary>Requests an answer or returns a claim with its exact answer span and supporting entry span.</summary>
        public Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            Calls++; Seen = source;
            var spans = TimelineFactSourceEvidence.Create(source);
            var answer = spans.FirstOrDefault(x => x.SourceKind == "Clarification");
            Returned = answer is null || AskAgain ? new([], [new("owner", "Who owns delivery?")], [])
                : new([new("Alice owns delivery.", "alice", "Person", answer.Text, "Clarification")], [],
                    [new(0, answer.Id, [spans[0], answer])]);
            return Task.FromResult(Returned);
        }

        /// <summary>Rejects embedding calls during clarification and review preparation.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new Exception("No embeddings");

        /// <summary>Pauses, saves an indexed answer, and requests the successor generation with optional completion.</summary>
        public async Task Generate(bool complete = true)
        {
            Assert.Equal("AwaitingClarification", await Worker.ProcessAsync(JobId, "test"));
            QuestionGeneration = JobId;
            await using (var db = Db())
            {
                AnswerId = await db.TimelineEntryClarifications.Select(x => x.Id).SingleAsync();
                await new TimelineEntryClarificationService(db).AnswerAsync(Scope, JobId, AnswerId, Actor.Id, false, AnswerText);
            }
            JobId = await Worker.RequestGenerationAsync(Scope, Actor.Id, false, true, JobId);
            if (complete) Assert.Equal("Completed", await Worker.ProcessAsync(JobId, "test"));
        }

        /// <summary>Checks draft lineage against its generated addition and serializes the stored row for comparison.</summary>
        public async Task<string> DraftImageAsync()
        {
            await using var db = Db();
            var addition = await db.TimelineFactAdditions.AsNoTracking().SingleAsync(x => x.ProposalId == JobId);
            var fact = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == Entry.Id);
            Assert.Equal("Draft", fact.Status); Assert.Equal(addition.Id, fact.Id); Assert.Equal(addition.Id, fact.AdditionId);
            Assert.Equal(JobId, fact.CreationReviewId); Assert.Equal(addition.Claim, fact.Claim);
            Assert.Equal(addition.EntityKey, fact.EntityKey); Assert.Equal(addition.EntityType, fact.EntityType);
            Assert.Equal(addition.SourceQuote, fact.SourceQuote); Assert.Equal(addition.SourceKind, fact.SourceKind);
            Assert.Equal(TimelineFactEvidence.Fingerprint(Entry), fact.SourceFingerprint);
            return JsonSerializer.Serialize(fact);
        }

        /// <summary>Builds a review agent with a configurable quotation to exercise literal repair.</summary>
        public FactReviewFakeAgent Fake(string quote = "paraphrased") => new() { Result = new() {
            Additions = [new("Alice owns delivery.", "alice", "Person", quote, "Clarification")] } };

        /// <summary>Runs the real planner against the fixture scope and the scripted review agent.</summary>
        public Task<TimelineFactReviewPlan> Plan(ProjectTimelineDbContext db, FactReviewFakeAgent fake) =>
            new TimelineFactReviewPlanner(db, Scope, Actor.Id, false, new TimelineFactOptimizationAgent(fake)).PlanAsync();
    }

    /// <summary>Preserves existing answers while an unresolved native replan creates distinct unanswered followups.</summary>
    [Fact]
    public async Task Actual_review_answers_survive_unresolved_native_replan_with_distinct_unanswered_followups()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var targets = await ConflictReviewHttp.SeedAsync(f);
        using var handler = new ConflictReviewHttp(targets) { QuestionsOnly = true };
        handler.UnresolvedTargets.Add(targets[0].Id);
        using var http = new HttpClient(handler);
        var api = new TimelineFactApplication(f.Db, () => handler.Agent(http));
        var first = await api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, []));
        Assert.Single(first.Questions); Assert.Equal(0, handler.AdjudicationCalls);
        handler.QuestionsOnly = false; handler.NextOperation();
        const string actual = "  Unsure.  ";
        var supplied = first.Questions.Select((_, i) => new TimelineFactAnswer(i, actual)).ToArray();
        var next = await api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(first.ProposalId, supplied));
        Assert.False(next.Ready);
        Assert.Equal(first.Questions.Count, next.Questions.Count(x => x.Answer == actual));
        foreach (var q in first.Questions)
            Assert.Contains(next.Questions, x => x == q with { Answer = actual });
        var pending = next.Questions.Where(x => x.Answer is null).ToArray();
        Assert.NotEmpty(pending);
        Assert.All(pending, x => Assert.DoesNotContain(first.Questions, old => old.Question == x.Question));
        Assert.Equal(next.Questions.Count, next.Questions.Select(x => x.Question).Distinct().Count());
        Assert.All(next.Questions, x => { Assert.Null(x.ExtractionGenerationId); Assert.Null(x.ExtractionAnswerId); });
        var stored = await f.Db.TimelineFactProposals.AsNoTracking().SingleAsync(x => x.Id == next.ProposalId);
        Assert.Equal(next.Questions, JsonSerializer.Deserialize<TimelineFactQuestion[]>(stored.QuestionsJson));
        Assert.Equal(first.Questions.Count, JsonSerializer.Deserialize<TimelineFactQuestion[]>(stored.ClarificationEvidence)!.Length);
        Assert.Equal("Superseded", (await f.Db.TimelineFactProposals.AsNoTracking().SingleAsync(x => x.Id == first.ProposalId)).Status);
        var revision = await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => api.AcceptAsync(f.Entry.Id, next.ProposalId!.Value, f.Actor.Id, false));
        Assert.Equal(revision, await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync());
        Assert.True((await f.Db.TimelineFacts.AsNoTracking().SingleAsync()).Valid);
        Assert.Equal("Pending", stored.Status);
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Checks exact frozen input and output forwarding through both freshness checks for either wrapper.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Both_wrappers_forward_complete_frozen_answer_input_and_outcome_through_two_checks(bool retry)
    {
        var f = new Fixture(); await f.Initialize(); await f.Generate();
        var source = f.Seen!;
        var checks = 0;
        var type = (retry ? typeof(TimelineFactRetryRunner) : typeof(FactInitializer))
            .GetNestedType(retry ? "GuardedProvider" : "CheckedProvider", BindingFlags.NonPublic)!;
        var wrapper = (ITimelineFactProvider)Activator.CreateInstance(type, f, (Func<CancellationToken, Task>)(_ => { checks++; return Task.CompletedTask; }))!;
        var calls = f.Calls;
        var result = await wrapper.ExtractOutcomeAsync(source, default);
        Assert.Same(source, f.Seen); Assert.Same(f.Returned, result);
        Assert.Single(result.Candidates); Assert.Empty(result.Questions); Assert.Equal(2, Assert.Single(result.Evidence).Spans.Count);
        Assert.Equal(calls + 1, f.Calls); Assert.Equal(2, checks);
    }

    /// <summary>Checks provider invocation counts when authorization fails before or after the call.</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task Both_wrappers_preserve_pre_and_post_denial_and_invocation_counts(bool retry, int denyAt)
    {
        var f = new Fixture(); await f.Initialize();
        await using var db = f.Db();
        var job = await db.TimelineFactJobs.SingleAsync();
        var source = new TimelineFactExtraction(f.Entry, (await db.ReadExtractionInputAsync(job, f.Entry)).Input);
        var checks = 0;
        var type = (retry ? typeof(TimelineFactRetryRunner) : typeof(FactInitializer))
            .GetNestedType(retry ? "GuardedProvider" : "CheckedProvider", BindingFlags.NonPublic)!;
        var wrapper = (ITimelineFactProvider)Activator.CreateInstance(type, f, (Func<CancellationToken, Task>)(_ => {
            if (++checks == denyAt) throw new UnauthorizedAccessException(); return Task.CompletedTask;
        }))!;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => wrapper.ExtractOutcomeAsync(source, default));
        Assert.Equal(denyAt, checks); Assert.Equal(denyAt - 1, f.Calls);
    }

    /// <summary>Requires either runner to report a waiting job without retrying or creating facts.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Both_runners_report_waiting_without_retrying_or_creating_facts(bool retry)
    {
        var f = new Fixture(); await f.Initialize(legacy: !retry);
        if (retry)
        {
            await using var raw = f.Raw();
            (await raw.Set<TimelineFactJob>().SingleAsync()).State = "Retry";
            await raw.SaveChangesAsync();
        }
        var results = new List<EntryResult>();
        if (retry) await new TimelineFactRetryRunner(f.Db, () => f, f.ExtractionModel).RunAsync(new(f.Actor.Id, f.Timeline.Id, true), results.Add);
        else await new FactInitializer(f.Db, () => f).RunAsync(new(f.Actor.Id, true), results.Add);
        Assert.Equal("AwaitingClarification", Assert.Single(results).Outcome);
        await using var db = f.Db();
        var job = await db.TimelineFactJobs.SingleAsync();
        Assert.Equal("AwaitingClarification", job.State); Assert.Equal(1, job.Attempts); Assert.Equal(1, f.Calls);
        Assert.Single(await db.TimelineEntryClarifications.ToListAsync());
        Assert.Empty(await db.TimelineFactProposals.ToListAsync()); Assert.Empty(await db.TimelineFacts.ToListAsync());
    }

    /// <summary>Checks that retry preserves actual answers and all support while avoiding embeddings.</summary>
    [Fact]
    public async Task Retry_runner_forwards_actual_answers_and_all_support_without_embeddings()
    {
        var f = new Fixture(); await f.Initialize(); await f.Generate(complete: false);
        await using (var raw = f.Raw())
        {
            (await raw.Set<TimelineFactJob>().SingleAsync(x => x.Id == f.JobId)).State = "Retry";
            await raw.SaveChangesAsync();
        }
        var results = new List<EntryResult>();
        await new TimelineFactRetryRunner(f.Db, () => f, f.ExtractionModel).RunAsync(new(f.Actor.Id, f.Timeline.Id, true), results.Add);
        Assert.Equal("Saved", Assert.Single(results).Outcome);
        Assert.Equal(f.AnswerText, Assert.Single(f.Seen!.Input!.Answers).Answer);
        await using var db = f.Db();
        var job = await db.TimelineFactJobs.SingleAsync(x => x.Id == f.JobId);
        Assert.Equal(2, Assert.Single(JsonSerializer.Deserialize<TimelineExtractionSupport[]>(job.ExtractionSupportJson!)!).Spans.Count);
        Assert.Equal(1, job.Attempts); Assert.Equal(2, f.Calls);
        Assert.Equal(await f.DraftImageAsync(), JsonSerializer.Serialize(await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id)));
    }

    /// <summary>Rejects corrupted actual records or support before invoking the review model.</summary>
    [Theory]
    [InlineData("actual-answer")]
    [InlineData("actual-question")]
    [InlineData("answer-entry")]
    [InlineData("answer-generation")]
    [InlineData("answer-time")]
    [InlineData("support-text")]
    [InlineData("support-id")]
    [InlineData("addition-id")]
    [InlineData("support-index")]
    [InlineData("effective-hash")]
    [InlineData("ledger-hash")]
    [InlineData("superseded")]
    public async Task Corrupted_actual_records_or_full_support_fail_before_review_model(string attack)
    {
        var f = new Fixture(); await f.Initialize(); await f.Generate();
        var draftBefore = await f.DraftImageAsync();
        await using (var raw = f.Raw())
        {
            var row = await raw.Set<TimelineEntryClarification>().SingleAsync();
            var job = await raw.Set<TimelineFactJob>().SingleAsync(x => x.Id == f.JobId);
            var support = JsonSerializer.Deserialize<TimelineExtractionSupport[]>(job.ExtractionSupportJson!)!;
            switch (attack)
            {
                case "actual-answer": row.Answer = "Mallory owns delivery."; break;
                case "actual-question": row.Question = "Different question?"; break;
                case "answer-entry": row.EntryId = Guid.NewGuid(); break;
                case "answer-generation": row.GenerationId = Guid.NewGuid(); break;
                case "answer-time": row.AnsweredAtUtc = row.AnsweredAtUtc!.Value.AddSeconds(1); break;
                case "support-text": support[0] = support[0] with { Spans = [support[0].Spans[0] with { Text = "Forged" }] }; break;
                case "support-id": support[0] = support[0] with { PrimarySpanId = "foreign" }; break;
                case "addition-id": support[0] = support[0] with { AdditionId = Guid.NewGuid() }; break;
                case "support-index": support[0] = support[0] with { CandidateIndex = 1 }; break;
                case "effective-hash": job.EffectiveInputFingerprint = "wrong"; break;
                case "ledger-hash": job.ExtractionResultHash = "wrong"; break;
                case "superseded": job.State = "Superseded"; break;
            }
            job.ExtractionSupportJson = JsonSerializer.Serialize(support);
            await raw.SaveChangesAsync();
        }
        await using var db = f.Db(); var fake = f.Fake("Alice owns delivery.");
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Plan(db, fake));
        Assert.Null(fake.Message);
        Assert.Equal(draftBefore, JsonSerializer.Serialize(await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id)));
    }

    /// <summary>Introduces drift after model output or at a persistence boundary and checks that proof is revalidated.</summary>
    [Theory]
    [InlineData("model")]
    [InlineData("prepare")]
    [InlineData("accept")]
    public async Task Actual_proof_is_rechecked_after_model_and_at_both_persistence_boundaries(string stage)
    {
        var f = new Fixture(); await f.Initialize(); await f.Generate();
        var before = await f.DraftImageAsync();
        async Task Tamper()
        {
            await using var raw = f.Raw();
            (await raw.Set<TimelineEntryClarification>().SingleAsync()).Answer = "Replaced";
            await raw.SaveChangesAsync();
        }
        await using var db = f.Db(); var fake = f.Fake(f.AnswerText);
        var draft = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id);
        var revision = await db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync();
        Task Stage() => db.StageFactReconciliationAsync(draft.Id, f.Actor.Id, false, draft.Version, revision,
            draft.SourceFingerprint, ReconciliationVerdict.Accepted());
        TimelineFactConflictException error;
        if (stage == "model")
        {
            fake.Script = Tamper;
            error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Plan(db, fake));
        }
        else
        {
            await f.Plan(db, fake);
            if (stage == "accept") await Stage();
            await Tamper();
            error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => stage == "prepare" ? Stage() : db.SaveChangesAsync());
        }
        Assert.NotNull(fake.Message);
        Assert.Equal("Actual answer provenance changed.", error.Message);
        Assert.Equal(before, JsonSerializer.Serialize(await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id)));
        Assert.Equal(revision, await db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync());
        Assert.False(await db.TimelineFactJobs.AnyAsync(x => x.FactId == draft.Id));
    }

    /// <summary>Checks provenance freshness both when staging persisted reconciliation and when saving it.</summary>
    [Theory]
    [InlineData("answer", false)]
    [InlineData("answer", true)]
    [InlineData("support", false)]
    [InlineData("support", true)]
    [InlineData("hash", false)]
    [InlineData("hash", true)]
    public async Task Persisted_reconciliation_rechecks_actual_extraction_provenance_before_stage_and_save(string attack, bool afterStage)
    {
        var f = new Fixture(); await f.Initialize(); await f.Generate();
        await using var db = f.Db();
        var draft = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id);
        var revision = await db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync();
        async Task Stage() => await db.StageFactReconciliationAsync(draft.Id, f.Actor.Id, false, draft.Version, revision,
            draft.SourceFingerprint, ReconciliationVerdict.Accepted());
        if (afterStage) await Stage();
        await using (var raw = f.Raw())
        {
            var job = await raw.Set<TimelineFactJob>().SingleAsync(x => x.Id == f.JobId);
            if (attack == "answer") (await raw.Set<TimelineEntryClarification>().SingleAsync(x => x.Id == f.AnswerId)).Answer = "Forged answer";
            if (attack == "support")
            {
                var support = JsonSerializer.Deserialize<TimelineExtractionSupport[]>(job.ExtractionSupportJson!)!;
                support[0] = support[0] with { AdditionId = Guid.NewGuid() };
                job.ExtractionSupportJson = JsonSerializer.Serialize(support);
            }
            if (attack == "hash") job.ExtractionResultHash = new string('0', 64);
            await raw.SaveChangesAsync();
        }
        var options = (DbContextOptions<ProjectTimelineDbContext>)db.GetService<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options);
        var error = await Record.ExceptionAsync(async () => { if (!afterStage) await Stage(); await db.SaveChangesAsync(); });
        var after = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options);
        await using var check = f.Db();
        var status = (await check.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id)).Status;
        var actualRevision = await check.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync();
        var embeddings = await check.TimelineFactJobs.CountAsync(x => x.FactId == draft.Id);
        Assert.True(error is TimelineFactConflictException,
            $"Expected provenance rejection; error={error}, persisted status={status}, revision={actualRevision} (before {revision}), embeddings={embeddings}.");
        Assert.Equal(before, after); Assert.Equal("Draft", status); Assert.Equal(revision, actualRevision); Assert.Equal(0, embeddings);
    }

    /// <summary>Rejects attempts to repair changed candidate identity or replace a durable answer through model output.</summary>
    [Theory]
    [InlineData("claim")]
    [InlineData("key")]
    [InlineData("type")]
    [InlineData("kind")]
    [InlineData("answer")]
    public async Task Model_cannot_restore_changed_identity_or_replace_actual_answer(string change)
    {
        var f = new Fixture(); await f.Initialize(); await f.Generate();
        await using var db = f.Db(); var fake = f.Fake();
        var candidate = fake.Result.Additions[0];
        fake.Result.Additions[0] = change switch {
            "claim" => candidate with { Claim = "Mallory owns delivery." },
            "key" => candidate with { EntityKey = "mallory" },
            "type" => candidate with { EntityType = "Team" },
            "kind" => candidate with { SourceKind = "Entry" },
            _ => candidate
        };
        if (change == "answer") fake.Result.Questions.Add(new("Who owns delivery?", "Mallory owns delivery."));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Plan(db, fake));
    }

    /// <summary>Preserves separate answer identities even when different review rounds ask identical text.</summary>
    [Fact]
    public async Task Repeated_question_text_retains_distinct_durable_actual_answers_across_review_rounds()
    {
        var f = new Fixture(); await f.Initialize(); await f.Generate(complete: false);
        f.AskAgain = true;
        Assert.Equal("AwaitingClarification", await f.Worker.ProcessAsync(f.JobId, "test"));
        await using (var answer = f.Db())
        {
            var row = await answer.TimelineEntryClarifications.SingleAsync(x => x.GenerationId == f.JobId);
            await new TimelineEntryClarificationService(answer).AnswerAsync(f.Scope, f.JobId, row.Id, f.Actor.Id, false, "Alice Smith owns delivery.");
        }
        f.JobId = await f.Worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false, true, f.JobId);
        f.AskAgain = false;
        Assert.Equal("Completed", await f.Worker.ProcessAsync(f.JobId, "test"));
        await using var db = f.Db();
        var first = await f.Plan(db, f.Fake(f.AnswerText));
        Assert.Equal(2, first.Draft.Questions.Count);
        Assert.Equal(2, first.Draft.Questions.Select(x => x.ExtractionAnswerId).Distinct().Count());
        Assert.Single(first.Draft.Questions.Select(x => x.Question).Distinct());
        // Generated Drafts are reconciled in place, not by making a legacy pending proposal on the locked source.
        var next = await new TimelineFactReviewPlanner(db, f.Scope, f.Actor.Id, false, new TimelineFactOptimizationAgent(f.Fake(f.AnswerText))).PlanAsync();
        Assert.Equal(first.Draft.Questions, next.Draft.Questions);
        var actual = first.Draft.Questions[0];
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.ValidateExtractionReviewReferencesAsync(f.Entry,
            [new(actual.ExtractionGenerationId, actual.ExtractionAnswerId, actual.Question, "Replaced actual answer")]));
        var (snapshot, _) = await db.ReadReconciliationEvidenceAsync(f.Entry, f.JobId);
        Assert.Equal(first.Draft.Questions.Select(x => (x.ExtractionAnswerId, x.Answer)),
            snapshot!.Input.Answers.Select(x => ((Guid?)x.Id, (string?)x.Answer)));
    }

    /// <summary>Rejects preparation after scope, revision, source, or extraction reference drift.</summary>
    [Theory]
    [InlineData("source")]
    [InlineData("scope")]
    [InlineData("revision")]
    [InlineData("generation")]
    [InlineData("reference")]
    public async Task Normal_preparation_rejects_changed_scope_revision_or_extraction_reference(string change)
    {
        var f = new Fixture(); await f.Initialize(); await f.Generate();
        var before = await f.DraftImageAsync();
        await using var db = f.Db();
        var plan = await f.Plan(db, f.Fake(f.AnswerText));
        var draft = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id);
        if (change is "source" or "revision" or "generation")
        {
            await using var raw = f.Raw();
            if (change == "source") (await raw.Set<TimelineEntry>().SingleAsync()).Content += " edited";
            if (change == "revision") (await raw.Set<Timeline>().SingleAsync()).FactRevision++;
            if (change == "generation") (await raw.Set<TimelineFactJob>().SingleAsync(x => x.Id == f.JobId)).State = "Superseded";
            await raw.SaveChangesAsync();
        }
        var expectedRevision = await db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync();
        if (change == "scope")
        {
            var service = new TimelineFactPersistedReconciliation(db, (_, _, _) =>
                Task.FromResult(new TimelineFactReconciliationAgent.Judgment(ReconciliationVerdict.Accepted(), default)));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ReconcileAsync(f.Scope with { EntryId = Guid.NewGuid() }, draft.Id, f.Actor.Id, false));
        }
        else if (change == "reference")
        {
            var question = Assert.Single(plan.Draft.Questions);
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.ValidateExtractionReviewReferencesAsync(f.Entry,
                [new(question.ExtractionGenerationId, Guid.NewGuid(), question.Question, question.Answer)]));
        }
        else await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.StageFactReconciliationAsync(draft.Id, f.Actor.Id, false,
            draft.Version, plan.ExpectedRevision, plan.SourceFingerprint, ReconciliationVerdict.Accepted()));
        Assert.Equal(before, JsonSerializer.Serialize(await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id)));
        Assert.Equal(expectedRevision, await db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync());
        Assert.False(await db.TimelineFactJobs.AnyAsync(x => x.FactId == draft.Id));
    }

    /// <summary>Requires an unambiguous exact match before repairing a clarification quote.</summary>
    [Fact]
    public async Task Ambiguous_exact_identity_never_repairs_clarification_quote()
    {
        var f = new Fixture { AnswerText = new string('x', 256) + "Alice owns delivery." };
        await f.Initialize(); await f.Generate();
        await using (var raw = f.Raw())
        {
            var job = await raw.Set<TimelineFactJob>().SingleAsync(x => x.Id == f.JobId);
            var addition = await raw.Set<TimelineFactAddition>().SingleAsync();
            var second = new TimelineFactAddition { ProposalId = addition.ProposalId, Claim = addition.Claim,
                EntityKey = addition.EntityKey, EntityType = addition.EntityType, SourceKind = addition.SourceKind, SourceQuote = "Alice owns delivery." };
            raw.Add(second);
            var span = TimelineFactSourceEvidence.Create(f.Seen!).Last(x => x.SourceKind == "Clarification");
            var support = JsonSerializer.Deserialize<TimelineExtractionSupport[]>(job.ExtractionSupportJson!)!.ToList();
            support.Add(new(1, span.Id, [new(span.Id, span.Source, span.Start, span.Length, span.Text, span.SourceKind, span.AnswerId)], second.Id));
            job.ExtractionSupportJson = JsonSerializer.Serialize(support);
            await raw.SaveChangesAsync();
            job.ExtractionResultHash = TimelineFactEvidence.ResultHash((await raw.Set<TimelineFactAddition>().ToListAsync()).Select(TimelineFactEvidence.CandidateEvidence));
            await raw.SaveChangesAsync();
        }
        await using var db = f.Db(); var fake = f.Fake();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Plan(db, fake));
        Assert.NotNull(fake.Message); // Full proof is valid; ambiguous identity is not repaired.
    }

    /// <summary>Checks answer identity from generation through review and explicit acceptance.</summary>
    [Fact]
    public async Task Generated_answers_flow_through_normal_review_and_explicit_acceptance_with_durable_identity()
    {
        var f = new Fixture(); await f.Initialize();
        Guid protectedId;
        string protectedEvidence;
        await using (var earlier = f.Db())
        {
            var entry = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 0,
                Title = "Protected", Content = "Bob owns testing." };
            earlier.Add(entry); await earlier.SaveChangesAsync();
            var scope = new TimelineFactScope(f.Project.Id, f.Timeline.Id, entry.Id);
            var earlierService = new TimelineFactService(earlier);
            var proposal = await earlierService.PrepareAsync(scope, f.Actor.Id, false, await earlier.Timelines.Select(x => x.FactRevision).SingleAsync(),
                new([new("Bob owns testing.", "bob", "Person", entry.Content)], [], []));
            await earlierService.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
            var protectedFact = await earlier.TimelineFacts.SingleAsync();
            protectedId = protectedFact.Id; protectedEvidence = JsonSerializer.Serialize(protectedFact);
        }
        await f.Generate();
        await using var db = f.Db();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => new TimelineFactService(db).AcceptAsync(f.Scope, f.JobId, f.Actor.Id, false));
        var fake = f.Fake(f.AnswerText);
        fake.Script = () =>
        {
            var input = JsonDocument.Parse(fake.Message!).RootElement;
            var supplied = Assert.Single(TimelineFactReviewBatchTests.ReadClarifications(input));
            Assert.Equal(new TimelineFactQuestion("Who owns delivery?", f.AnswerText, f.JobId, f.AnswerId), supplied);
            return Task.CompletedTask;
        };
        var plan = await f.Plan(db, fake);
        var question = Assert.Single(plan.Draft.Questions);
        Assert.Equal("Alice owns delivery.", question.Answer);
        var json = JsonSerializer.SerializeToElement(question);
        Assert.Equal(f.AnswerId, json.GetProperty("ExtractionAnswerId").GetGuid());
        Assert.Equal(f.JobId, json.GetProperty("ExtractionGenerationId").GetGuid());
        Assert.Contains("Alice owns delivery.", fake.Message);
        Assert.Equal("Alice owns delivery.", Assert.Single(plan.Draft.Additions).SourceQuote);
        var draft = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id);
        Assert.Equal("Draft", draft.Status); Assert.Equal(f.JobId, draft.CreationReviewId);
        await db.StageFactReconciliationAsync(draft.Id, f.Actor.Id, false, draft.Version, plan.ExpectedRevision,
            draft.SourceFingerprint, ReconciliationVerdict.Accepted());
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var fact = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id);
        Assert.Equal(draft.Id, fact.Id); Assert.Equal("Accepted", fact.Status); Assert.Equal("Clarification", fact.SourceKind);
        Assert.Equal(draft.CreationReviewId, fact.CreationReviewId); Assert.Equal(draft.AdditionId, fact.AdditionId);
        var (input, additions) = await db.ReadReconciliationEvidenceAsync(f.Entry, f.JobId);
        var answer = Assert.Single(input!.Input.Answers);
        Assert.Equal(f.AnswerId, answer.Id); Assert.Equal(f.AnswerText, answer.Answer);
        Assert.Equal(f.QuestionGeneration, answer.GenerationId); Assert.Equal(fact.AdditionId, Assert.Single(additions).Id);
        Assert.Equal(f.Entry.Content, (await db.TimelineEntries.SingleAsync(x => x.Id == f.Entry.Id)).Content);
        Assert.Equal(protectedEvidence, JsonSerializer.Serialize(await db.TimelineFacts.SingleAsync(x => x.Id == protectedId)));
    }
}
