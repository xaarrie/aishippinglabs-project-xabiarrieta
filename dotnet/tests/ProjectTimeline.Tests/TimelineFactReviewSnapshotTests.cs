using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class TimelineFactReviewSnapshotTests
{
    [Theory]
    [InlineData("result")]
    [InlineData("candidateIdentity")]
    [InlineData("generationIdentity")]
    [InlineData("missingGeneration")]
    public async Task Same_source_valid_generation_mutations_reject_even_question_only_results(string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var fake = new FactReviewFakeAgent { Result = new() { Questions = [new("Which milestone?", null)] } };
        fake.Script = async () =>
        {
            await using var raw = f.Unguarded();
            var job = await raw.Set<TimelineFactJob>().SingleAsync();
            var proposal = await raw.Set<TimelineFactProposal>().SingleAsync();
            var addition = await raw.Set<TimelineFactAddition>().SingleAsync();
            if (change == "result")
            {
                addition.Claim = "Bob owns testing.";
                addition.SourceQuote = addition.Claim;
                job.ExtractionResultHash = TimelineFactEvidence.ResultHash([TimelineFactEvidence.CandidateEvidence(addition)]);
            }
            if (change == "candidateIdentity")
            {
                addition.ProposalId = Guid.NewGuid();
                raw.Add(new TimelineFactAddition { ProposalId = proposal.Id, Claim = addition.Claim,
                    EntityKey = addition.EntityKey, EntityType = addition.EntityType, SourceQuote = addition.SourceQuote });
            }
            if (change is "generationIdentity" or "missingGeneration")
            {
                job.State = "Superseded"; proposal.Status = "Superseded";
                if (change == "generationIdentity")
                {
                    var id = Guid.NewGuid();
                    raw.Add(new TimelineFactJob { Id = id, EntryId = job.EntryId, Kind = "Extraction", State = "Completed",
                        WorkKey = $"extraction:{job.EntryId:N}:{id:N}", SourceFingerprint = job.SourceFingerprint,
                        ExtractionRevision = job.ExtractionRevision, ExtractionResultHash = job.ExtractionResultHash });
                    raw.Add(new TimelineFactProposal { Id = id, EntryId = proposal.EntryId, Status = "Generated",
                        ExpectedRevision = proposal.ExpectedRevision, SourceFingerprint = proposal.SourceFingerprint });
                    addition.ProposalId = id;
                }
            }
            await raw.SaveChangesAsync();
        };
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync());
        Assert.NotNull(fake.Message);
    }

    [Fact]
    public async Task Effective_metadata_change_without_revision_is_not_a_new_search_baseline()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        var fake = new FactReviewFakeAgent();
        fake.Script = async () =>
        {
            await using var raw = f.Unguarded();
            var fact = await raw.Set<TimelineFact>().SingleAsync();
            fact.Claim = "A zebra owns delivery.";
            await raw.SaveChangesAsync();
            var tool = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "search_facts_batch"));
            var reply = JsonSerializer.SerializeToElement(await tool.InvokeAsync(new AIFunctionArguments { ["queries"] = new[] { "zebra" } }));
            Assert.Empty(reply[0].GetProperty("hits").EnumerateArray());
        };
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync());
    }

    [Theory]
    [InlineData("newFact")]
    [InlineData("newFactAccepted")]
    [InlineData("draftChange")]
    [InlineData("factAdditionIdentity")]
    [InlineData("revision")]
    [InlineData("source")]
    [InlineData("author")]
    [InlineData("status")]
    [InlineData("permission")]
    [InlineData("writePermission")]
    public async Task Mutating_the_captured_scope_never_publishes_a_plan(string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var draftId = Guid.NewGuid();
        if (change == "draftChange")
        {
            await using var raw = f.Unguarded();
            raw.Add(new TimelineFact { Id = draftId, EntryId = fact.EntryId, CreationReviewId = fact.CreationReviewId,
                AdditionId = draftId, Claim = "Pending claim", EntityKey = "pending", EntityType = "Work",
                SourceQuote = "Bob owns testing.", SourceFingerprint = fact.SourceFingerprint, Status = "Draft" });
            await raw.SaveChangesAsync();
        }
        if (change == "writePermission")
        {
            await using var raw = f.Unguarded();
            (await raw.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid();
            raw.Add(new ProjectParticipant { ProjectId = f.Project.Id, UserId = f.Actor.Id, ProjectRoleName = "Contributor" });
            await raw.SaveChangesAsync();
        }
        var fake = new FactReviewFakeAgent();
        fake.Script = async () =>
        {
            await using var raw = f.Unguarded();
            var entry = await raw.Set<TimelineEntry>().SingleAsync();
            switch (change)
            {
                case "source": entry.Content += " changed"; break;
                case "author": entry.AuthorId = Guid.NewGuid(); break;
                case "status": entry.Status = "Published"; break;
                case "revision": (await raw.Set<Timeline>().SingleAsync()).FactRevision++; break;
                case "permission": (await raw.Set<User>().SingleAsync()).IsActive = false; break;
                case "writePermission": (await raw.Set<ProjectParticipant>().SingleAsync()).ProjectRoleName = "Reader"; break;
                case "factAdditionIdentity": (await raw.Set<TimelineFact>().SingleAsync()).AdditionId = Guid.NewGuid(); break;
                case "draftChange": (await raw.Set<TimelineFact>().SingleAsync(x => x.Id == draftId)).Claim = "Changed pending claim"; break;
                case "newFact": case "newFactAccepted":
                    var addition = new TimelineFactAddition { ProposalId = fact.CreationReviewId!.Value, Claim = "Bob owns testing.",
                        EntityKey = "bob", EntityType = "Person", SourceQuote = "Bob owns testing." };
                    raw.Add(addition);
                    raw.Add(new TimelineFact { Id = addition.Id, EntryId = fact.EntryId, CreationReviewId = fact.CreationReviewId,
                        AdditionId = addition.Id, Claim = addition.Claim, EntityKey = addition.EntityKey, EntityType = addition.EntityType,
                        SourceQuote = addition.SourceQuote, SourceFingerprint = fact.SourceFingerprint,
                        Status = change == "newFactAccepted" ? "Accepted" : "Draft" }); break;
            }
            await raw.SaveChangesAsync();
        };
        var error = await Record.ExceptionAsync(() => Planner(f, fake).PlanAsync());
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString() ?? "Plan unexpectedly published.");
    }

    [Fact]
    public async Task Snapshot_deep_copies_tracked_source_and_actual_answer_collections()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var previous = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([], [], [new("Who owns release?", null)]));
        var answers = new List<TimelineFactAnswer> { new(0, "Carol owns release.") };
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search, previous.Id, answers);
        var original = snapshot.Source.Content;
        f.Entry.Content = "Unpersisted tracked mutation";
        answers[0] = new(0, "Invented replacement");
        Assert.Equal(original, snapshot.Source.Content);
        Assert.Equal("Carol owns release.", Assert.Single(snapshot.Answers).Answer);
        Assert.Equal("Carol owns release.", Assert.Single(snapshot.Questions).Answer);
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactQuestion>)snapshot.Questions).Clear());
        Assert.Equal("Carol owns release.", snapshot.PreviousProposal!.Value.GetProperty("questions")[0].GetProperty("Answer").GetString());
    }

    [Theory]
    [InlineData("facts")]
    [InlineData("bytes")]
    public async Task Snapshot_capture_overflow_fails_before_the_model(string bound)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        await f.AcceptAsync("Bob owns testing.", "bob");
        var fake = new FactReviewFakeAgent();
        var options = bound == "facts" ? new TimelineFactReviewOptions { MaximumFacts = 1 }
            : new TimelineFactReviewOptions { MaximumCaptureBytes = 1 };
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => new TimelineFactReviewPlanner(f.Db, f.Scope, f.Actor.Id,
            false, new TimelineFactOptimizationAgent(fake), options).PlanAsync());
        Assert.Null(fake.Message);
    }

    [Fact]
    public async Task New_valid_generation_without_revision_change_rejects_an_absent_generation_baseline()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fake = new FactReviewFakeAgent { Script = async () =>
        {
            await using var raw = f.Unguarded();
            var id = Guid.NewGuid();
            var addition = new TimelineFactAddition { ProposalId = id, Claim = "Alice owns delivery.", EntityKey = "alice",
                EntityType = "Person", SourceQuote = "Alice owns delivery." };
            raw.AddRange(addition, new TimelineFactProposal { Id = id, EntryId = f.Entry.Id, Status = "Generated",
                ExpectedRevision = 1, SourceFingerprint = TimelineFactEvidence.Fingerprint(f.Entry) },
                new TimelineFactJob { Id = id, EntryId = f.Entry.Id, State = "Completed", Kind = "Extraction",
                    WorkKey = $"extraction:{f.Entry.Id:N}:{id:N}", ExtractionRevision = 0,
                    SourceFingerprint = TimelineFactEvidence.Fingerprint(f.Entry),
                    ExtractionResultHash = TimelineFactEvidence.ResultHash([TimelineFactEvidence.CandidateEvidence(addition)]) });
            await raw.SaveChangesAsync();
        } };
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync());
    }

    [Theory]
    [InlineData("answer")]
    [InlineData("support")]
    [InlineData("answerPermission")]
    public async Task Actual_extraction_answers_and_support_remain_bound_after_the_model(string mutation)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var provider = new AnsweredProvider();
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var worker = new TimelineFactProcessing(() => new(options), provider);
        var first = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
        Assert.Equal("AwaitingClarification", await worker.ProcessAsync(first, "test"));
        var row = await f.Db.TimelineEntryClarifications.AsNoTracking().SingleAsync();
        await new TimelineEntryClarificationService(f.Db).AnswerAsync(f.Scope, first, row.Id, f.Actor.Id, false, "Carol owns release.");
        var next = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false, true, first);
        Assert.Equal("Completed", await worker.ProcessAsync(next, "test"));
        var fake = new FactReviewFakeAgent { Result = new() { Questions = [new("Which milestone?", null)] }, Script = async () =>
        {
            await using var raw = f.Unguarded();
            if (mutation == "answer") (await raw.Set<TimelineEntryClarification>().SingleAsync()).Answer = "Replaced answer";
            if (mutation == "support") (await raw.Set<TimelineFactJob>().SingleAsync(x => x.Id == next)).ExtractionSupportJson = "[]";
            if (mutation == "answerPermission") (await raw.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid();
            await raw.SaveChangesAsync();
        } };
        var error = await Record.ExceptionAsync(() => Planner(f, fake).PlanAsync());
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException);
        Assert.NotNull(fake.Message);
    }

    [Fact]
    public async Task A_source_mutation_between_capture_reads_is_rejected_before_model_start()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        var probe = new CaptureMutation(() =>
        {
            using var raw = f.Unguarded();
            raw.Set<TimelineEntry>().Single().Content += " capture race";
            raw.SaveChanges();
        });
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>(options).AddInterceptors(probe).Options);
        var fake = new FactReviewFakeAgent();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => new TimelineFactReviewPlanner(db, f.Scope, f.Actor.Id,
            false, new TimelineFactOptimizationAgent(fake)).PlanAsync());
        Assert.True(probe.Fired); Assert.Null(fake.Message);
    }

    [Fact]
    public async Task Capture_does_not_require_loading_all_historical_document_bodies()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Entry.Content += new string('x', 20000);
        await f.Db.SaveChangesAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        f.Entry.Content = "Short current source";
        await f.Db.SaveChangesAsync();
        var options = new TimelineFactReviewOptions { MaximumHistoricalDocumentBytes = 1 };
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search, options: options);
        Assert.Single(snapshot.Facts); Assert.Equal("Short current source", snapshot.Source.Content);
        var tools = new ProjectTimeline.BusinessLogic.Agents.Tools.TimelineFactReviewTools(f.Search.Freeze(snapshot), db: f.Db, options: options);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => tools.fetch_fact_contexts([fact.Id]));
    }

    private sealed class CaptureMutation(Action mutate) : IQueryExpressionInterceptor
    {
        public bool Fired { get; private set; }
        public Expression QueryCompilationStarting(Expression expression, QueryExpressionEventData eventData)
        {
            if (!Fired && expression.ToString().Contains("TimelineFactSearchHit", StringComparison.Ordinal))
            { Fired = true; mutate(); }
            return expression;
        }
    }

    private sealed class AnsweredProvider : ITimelineFactProvider
    {
        public string ExtractionModel => "offline";
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct)
            => throw new NotSupportedException();
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new NotSupportedException();
        public Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            var spans = TimelineFactSourceEvidence.Create(source);
            var answer = spans.FirstOrDefault(x => x.SourceKind == "Clarification");
            return Task.FromResult(answer is null ? new TimelineFactExtractionOutcome([], [new("owner", "Who owns release?")], [])
                : new TimelineFactExtractionOutcome([new("Carol owns release.", "carol", "Person", answer.Text, "Clarification")], [],
                    [new(0, answer.Id, [answer])]));
        }
    }

    private static TimelineFactReviewPlanner Planner(TimelineFactReviewFixture f, FactReviewFakeAgent fake)
        => new(f.Db, f.Scope, f.Actor.Id, false, new TimelineFactOptimizationAgent(fake));
}
