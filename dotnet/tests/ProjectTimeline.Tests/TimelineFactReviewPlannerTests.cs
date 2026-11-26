using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests the planner's read-only proposal, clarification, evidence, and tool boundaries.</summary>
public sealed class TimelineFactReviewPlannerTests
{
    /// <summary>Creates a planner with the fixture's source and authorization scope and a scripted review agent.</summary>
    private static TimelineFactReviewPlanner Planner(TimelineFactReviewFixture f, FactReviewFakeAgent fake)
        => new(f.Db, f.Scope, f.Actor.Id, false, new TimelineFactOptimizationAgent(fake));

    /// <summary>Checks that source text, accepted seed facts, and pending candidates stay distinct without persisting a review.</summary>
    [Fact]
    public async Task Planner_keeps_source_pending_candidates_and_incomplete_coverage_without_writes()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var accepted = await f.AcceptAsync("Alice owns delivery.", "alice");
        var entry = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 3,
            Title = f.Entry.Title, Content = f.Entry.Content };
        f.Db.Add(entry);
        await f.Db.SaveChangesAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, entry, f.Actor.Id, f.Project.Id);
        var pending = await f.Db.TimelineFactProposals.SingleAsync(x => x.EntryId == entry.Id);
        var fake = new FactReviewFakeAgent { Result = new() { Additions = [new("Bob owns testing.", "bob", "Person", "Bob owns testing.")] } };
        var revision = f.Timeline.FactRevision;
        var count = await f.Db.TimelineFactProposals.CountAsync();
        var result = await new TimelineFactReviewPlanner(f.Db, new(f.Project.Id, f.Timeline.Id, entry.Id), f.Actor.Id, false,
            new TimelineFactOptimizationAgent(fake)).PlanAsync();
        var json = JsonDocument.Parse(fake.Message!).RootElement;
        Assert.Equal(entry.Content, CurrentText(json, "Content"));
        Assert.Equal(entry.Title, CurrentText(json, "Title"));
        Assert.Contains(json.GetProperty("seed_facts").EnumerateArray(), x => x.GetProperty("Id").GetGuid() == accepted.Id);
        Assert.DoesNotContain(json.GetProperty("seed_facts").EnumerateArray(), x => x.GetProperty("CreationReviewId").GetGuid() == pending.Id);
        Assert.Equal("alice", Assert.Single(json.GetProperty("pending_extraction_candidates").EnumerateArray()).GetProperty("Candidate").GetProperty("EntityKey").GetString());
        Assert.Equal(revision, result.ExpectedRevision);
        Assert.Equal(TimelineFactEvidence.Fingerprint(entry), result.SourceFingerprint);
        Assert.Equal(count, await f.Db.TimelineFactProposals.CountAsync());
        Assert.False(f.Db.ChangeTracker.HasChanges());
        Assert.Equal(new[] { "expand_current_source", "fetch_fact_contexts", "fetch_facts", "search_facts_batch" }, fake.Tools.Select(x => x.Name).Order().ToArray());
        Assert.Equal(typeof(TimelineFactReviewResult), fake.ResponseType);
    }

    /// <summary>Rejects invented quotes, invented answers, and unknown invalidation targets without storing a proposal.</summary>
    [Theory]
    [InlineData("quote")]
    [InlineData("answer")]
    [InlineData("invalidation")]
    public async Task Rejects_model_fabricated_evidence_or_unknown_invalidation(string kind)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fake = new FactReviewFakeAgent();
        if (kind == "quote") fake.Result.Additions.Add(new("Invented", "x", "Person", "Not in source"));
        if (kind == "answer") fake.Result.Questions.Add(new("Who owns release?", "Invented user answer"));
        if (kind == "invalidation") fake.Result.Invalidations.Add(new(Guid.NewGuid(), "Contradiction"));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync());
        Assert.Empty(await f.Db.TimelineFactProposals.ToListAsync());
    }

    /// <summary>Checks verbatim answer preservation from the request through proposal preparation while keeping unanswered questions pending.</summary>
    [Fact]
    public async Task Clarifications_use_stored_questions_and_actual_verbatim_answers_preserving_unanswered_questions()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var previous = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([], [], [new("Who owns release?", null), new("Which milestone?", null)]));
        // Significant whitespace detects trimming or line folding anywhere in the answer path.
        const string answer = "  Carol owns release.\nNot Dave.  ";
        var fake = new FactReviewFakeAgent { Result = new() { Additions = [new("Carol owns release.", "carol", "Person", "Carol owns release.", "Clarification")] } };
        var plan = await Planner(f, fake).PlanAsync(previous.Id, [new(0, answer)]);
        Assert.Equal(answer, plan.Draft.Questions[0].Answer);
        Assert.Null(plan.Draft.Questions[1].Answer);
        Assert.EndsWith("NeedsClarification", plan.Status);
        var json = JsonDocument.Parse(fake.Message!).RootElement;
        Assert.Equal(answer, json.GetProperty("user_answers")[0].GetProperty("Answer").GetString());
        Assert.Equal(previous.Id, json.GetProperty("previous_proposal").GetProperty("Id").GetGuid());
        Assert.Equal(f.Entry.Content, CurrentText(json, "Content"));
        Assert.Equal(previous.Id, plan.PreviousProposalId);
        Assert.Equal("Pending", previous.Status);
        var prepared = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, plan.ExpectedRevision, plan.Draft);
        Assert.Equal(plan.SourceFingerprint, prepared.SourceFingerprint);
        Assert.Equal(answer, JsonSerializer.Deserialize<TimelineFactQuestion[]>(prepared.QuestionsJson)![0].Answer);
    }

    /// <summary>Checks rejected clarification rounds with invented evidence, invalid answer indices, or unusable prior proposals.</summary>
    [Theory]
    [InlineData("fabricatedAnswer")]
    [InlineData("fabricatedQuote")]
    [InlineData("unknownIndex")]
    [InlineData("duplicateIndex")]
    [InlineData("noProposal")]
    [InlineData("foreignProposal")]
    [InlineData("staleProposal")]
    public async Task Rejects_untrusted_clarification_rounds(string kind)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var previous = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([], [], [new("Who owns release?", null)]));
        var fake = new FactReviewFakeAgent();
        Guid? id = previous.Id;
        IReadOnlyList<TimelineFactAnswer> answers = [new(0, "Carol owns release.")];
        if (kind == "fabricatedAnswer") fake.Result.Questions.Add(new("Who owns release?", "Dave owns release."));
        if (kind == "fabricatedQuote") fake.Result.Additions.Add(new("Dave owns release.", "dave", "Person", "Dave owns release.", "Clarification"));
        if (kind == "unknownIndex") answers = [new(99, "Carol")];
        if (kind == "duplicateIndex") answers = [new(0, "Carol"), new(0, "Dave")];
        if (kind == "noProposal") id = null;
        if (kind == "foreignProposal") id = Guid.NewGuid();
        if (kind == "staleProposal") await f.PrepareAsync("Alice owns delivery.", "alice");
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync(id, answers));
    }

    /// <summary>Checks that a supported invalidation points to the proposed replacement but leaves the accepted fact untouched at planning and preparation.</summary>
    [Fact]
    public async Task Existing_fact_invalidation_is_validated_and_preparable_without_mutation()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var accepted = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        f.Entry.Content = "Bob now owns delivery instead of Alice.";
        await f.Db.SaveChangesAsync();
        var replacement = new TimelineFactCandidate(f.Entry.Content, "bob", "Person", f.Entry.Content);
        var fake = new FactReviewFakeAgent { Result = new() {
            Additions = [replacement],
            Invalidations = [new(accepted.Id, "Explicit delivery ownership supersession", 0)],
            InvalidationAssessments = [TimelineFactContextReconciliationTests.Assessment(accepted, replacement, "ExplicitSupersession")] } };
        var plan = await Planner(f, fake).PlanAsync();
        Assert.Equal(accepted.Id, Assert.Single(plan.Draft.Invalidations).FactId);
        Assert.True(accepted.Valid);
        Assert.Equal(0, Assert.Single(plan.Draft.Invalidations).InvalidatingAdditionIndex);
        Assert.Contains("InvalidatingAdditionIndex", fake.Instructions);
        Assert.Contains("ask a clarification Question", fake.Instructions);
        Assert.Equal(1, await f.Db.TimelineFactProposals.CountAsync());
        var proposal = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, plan.ExpectedRevision, plan.Draft);
        Assert.Equal(plan.SourceFingerprint, proposal.SourceFingerprint);
        Assert.Equal(f.Entry.Id, proposal.EntryId); Assert.NotEqual(accepted.EntryId, proposal.EntryId);
        Assert.True(accepted.Valid);
    }

    /// <summary>Checks that incomplete extraction produces explicit coverage and no new draft facts without altering the job.</summary>
    [Theory]
    [InlineData("Pending")]
    [InlineData("Failed")]
    [InlineData("Processing")]
    public async Task Extraction_not_completed_is_reported_without_inventing_context(string state)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Db.Add(new TimelineFactJob { EntryId = f.Entry.Id, State = state, WorkKey = $"extraction:{f.Entry.Id:N}",
            SourceFingerprint = TimelineFactEvidence.Fingerprint(f.Entry) });
        await f.Db.SaveChangesAsync();
        var plan = await Planner(f, new()).PlanAsync();
        Assert.Equal(state, plan.Coverage.CurrentExtractionState);
        Assert.Equal(1, plan.Coverage.EntriesWithoutCompletedExtraction);
        Assert.StartsWith("IncompleteHistory:", plan.Status);
        Assert.Empty(plan.Draft.Additions);
        Assert.Equal(state, (await f.Db.TimelineFactJobs.SingleAsync()).State);
    }

    /// <summary>Invokes the exposed SDK functions and checks that their schema cannot override server-owned scope or actor identity.</summary>
    [Fact]
    public async Task Actual_sdk_tools_are_scope_free_read_only_and_allow_bounded_followup()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var accepted = await f.AcceptAsync("Alice owns delivery.", "alice");
        var fake = new FactReviewFakeAgent();
        fake.Script = async () =>
        {
            var search = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "search_facts_batch"));
            var fetch = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "fetch_facts"));
            Assert.DoesNotContain("scope", search.JsonSchema.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("actor", search.JsonSchema.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("array", search.JsonSchema.GetProperty("properties").GetProperty("queries").GetProperty("type").GetString());
            var hits = await search.InvokeAsync(new AIFunctionArguments { ["queries"] = new[] { "ALICE", "ALIC" }, ["limit"] = 1 });
            var groups = JsonSerializer.SerializeToElement(hits);
            Assert.Equal(2, groups.GetArrayLength());
            Assert.Equal("ALICE", groups[0].GetProperty("query").GetString());
            Assert.Equal(accepted.Id, groups[0].GetProperty("hits")[0].GetProperty("id").GetGuid());
            Assert.Equal("ALIC", groups[1].GetProperty("query").GetString());
            Assert.Empty(groups[1].GetProperty("hits").EnumerateArray());
            Assert.Contains("Reuse seed_facts", fake.Instructions);
            Assert.Contains("distinct query strings", fake.Instructions);
            Assert.Contains($"At most {TimelineFactReviewTools.MaximumBatchQueries} queries per batch; {TimelineFactReviewTools.MaximumCalls} shared reads ({TimelineFactReviewTools.MaximumCalls - 1} remaining)", fake.Instructions);
            Assert.Contains("At most four search attempts across the entire operation", fake.Instructions);
            Assert.Contains("cache hits spend no reads", fake.Instructions);
            Assert.Contains($"1..{TimelineFactReviewTools.MaximumBatchQueries} queries", search.Description);
            var fetched = await fetch.InvokeAsync(new AIFunctionArguments { ["ids"] = new[] { accepted.Id } });
            Assert.Equal(accepted.Id, JsonSerializer.SerializeToElement(fetched)[0].GetProperty("id").GetGuid());
        };
        await Planner(f, fake).PlanAsync();
        Assert.True(accepted.Valid);
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Reuses one planner after several failure paths and checks that the next run receives fresh tools and a full post-seed read budget.</summary>
    [Theory]
    [InlineData("success")]
    [InlineData("provider")]
    [InlineData("tool")]
    [InlineData("cancel")]
    public async Task Reused_planner_owns_fresh_tools_and_exactly_fifty_nine_remaining_reads_after_each_outcome(string ending)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var cancel = new CancellationTokenSource();
        var fake = new FactReviewFakeAgent();
        AIFunction? previousFetch = null;
        var independent = false;
        fake.Script = async () =>
        {
            var fetch = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "fetch_facts"));
            Assert.NotSame(previousFetch, fetch);
            previousFetch = fetch;
            Assert.Contains($"{TimelineFactReviewTools.MaximumCalls} shared reads ({TimelineFactReviewTools.MaximumCalls - 1} remaining)", fake.Instructions);
            var search = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "search_facts_batch"));
            // The seed and three distinct searches exhaust the search cap, but only four reads.
            var groups = JsonSerializer.SerializeToElement(await search.InvokeAsync(new AIFunctionArguments
            {
                ["queries"] = Enumerable.Range(0, 3).Select(i => "query " + i).ToArray()
            }));
            Assert.Equal(3, groups.GetArrayLength());
            var remaining = TimelineFactReviewTools.MaximumCalls - 1 - 3;
            UnauthorizedAccessException? backendFailure = null;
            for (var i = 0; i < remaining; i++)
            {
                if (!independent && ending == "tool" && i == remaining - 1)
                {
                    f.Actor.IsActive = false;
                    await f.Db.SaveChangesAsync();
                    try { backendFailure = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await fetch.InvokeAsync(new() { ["ids"] = Array.Empty<Guid>() })); }
                    finally { f.Actor.IsActive = true; await f.Db.SaveChangesAsync(); }
                }
                else await fetch.InvokeAsync(new() { ["ids"] = Array.Empty<Guid>() });
            }
            if (!independent && ending is "success" or "tool")
            {
                var denial = JsonSerializer.SerializeToElement(await fetch.InvokeAsync(new() { ["ids"] = Array.Empty<Guid>() }));
                Assert.Equal("{\"Status\":\"BudgetExceeded\"}", denial.GetRawText());
            }
            // Success/tool paths cross the exact cap; catching it cannot authorize publication. Provider/cancel
            // paths exercise their own failure without an earlier sticky error. Fresh attempts use exactly 59 reads.
            if (backendFailure is not null) throw backendFailure;
            if (!independent && ending == "provider") throw new InvalidDataException("offline model failure");
            if (!independent && ending == "cancel") cancel.Cancel();
        };
        var planner = Planner(f, fake);
        var error = await Record.ExceptionAsync(() => planner.PlanAsync(ct: cancel.Token));
        if (ending == "provider") Assert.IsType<InvalidDataException>(error);
        else if (ending == "tool") Assert.IsType<TimelineFactBudgetExceededException>(error);
        else if (ending == "cancel") Assert.IsAssignableFrom<OperationCanceledException>(error);
        else Assert.IsType<TimelineFactBudgetExceededException>(error);
        independent = true;
        var successful = await planner.PlanAsync();
        Assert.EndsWith("NoChangesProposed", successful.Status);
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Rejects repeated invalidation targets, oversized collections, unsupported source kinds, and empty required fields.</summary>
    [Theory]
    [InlineData("duplicateInvalidation")]
    [InlineData("oversizedAdditions")]
    [InlineData("oversizedQuestions")]
    [InlineData("unsupportedKind")]
    [InlineData("emptyClaim")]
    [InlineData("blankReason")]
    public async Task Bounded_schema_rejects_malformed_model_changes(string kind)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fake = new FactReviewFakeAgent();
        var addition = new TimelineFactCandidate("Alice owns delivery.", "alice", "Person", "Alice owns delivery.");
        if (kind == "duplicateInvalidation") fake.Result.Invalidations = [new(Guid.Empty, "x"), new(Guid.Empty, "x")];
        if (kind == "oversizedAdditions") fake.Result.Additions = Enumerable.Repeat(addition, 201).ToList();
        if (kind == "oversizedQuestions") fake.Result.Questions = Enumerable.Range(0, 101).Select(i => new TimelineFactQuestion("Q" + i, null)).ToList();
        if (kind == "unsupportedKind") fake.Result.Additions.Add(addition with { SourceKind = "History" });
        if (kind == "emptyClaim") fake.Result.Additions.Add(addition with { Claim = "" });
        if (kind == "blankReason") fake.Result.Invalidations.Add(new(Guid.Empty, " "));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync());
    }

    /// <summary>Injects stale evidence and operational failures during native adjudication and verifies that neither partial reviews nor fact changes persist.</summary>
    [Theory]
    [InlineData("source")]
    [InlineData("revision")]
    [InlineData("permission")]
    [InlineData("generation-revision")]
    [InlineData("previous-answer")]
    [InlineData("candidate-id")]
    [InlineData("generation-status")]
    [InlineData("historical-source")]
    [InlineData("provider")]
    [InlineData("second-component")]
    [InlineData("json")]
    [InlineData("cancel")]
    [InlineData("deadline")]
    [InlineData("reserve")]
    public async Task Changes_or_technical_failure_during_native_adjudication_cannot_publish_partial_review(string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        // Each historical target needs competing replacements across actual Luna-sized batches.
        var targets = await ConflictReviewHttp.SeedAsync(f, mixed: change == "second-component");
        var previous = change == "previous-answer" ? await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false,
            await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync(), new([], [], [new("Confirm?", "Actual answer")])) : null;
        var proposalCount = await f.Db.TimelineFactProposals.CountAsync();
        var factsBefore = JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().ToArrayAsync());
        using var cancel = new CancellationTokenSource();
        using var handler = new ConflictReviewHttp(targets) { Fault = change };
        using var http = new HttpClient(handler);
        handler.DuringAdjudication = async () =>
        {
            if (change == "second-component" && handler.AdjudicationCalls == 2) throw new HttpRequestException("synthetic later component failure");
            if (change == "cancel") cancel.Cancel();
            if (change == "reserve")
                for (var i = handler.Budget!.ProviderCallCount; i <= 32; i++) TimelineFactReviewAdjudicationTests.Call(handler.Budget, "Reserve", cancel.Token);
            await using var raw = f.Unguarded();
            if (change == "source") (await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == f.Entry.Id)).Content += " changed";
            if (change == "revision") (await raw.Set<Timeline>().SingleAsync()).FactRevision++;
            if (change == "permission") (await raw.Set<User>().SingleAsync()).IsActive = false;
            if (change == "generation-revision") (await raw.Set<TimelineFactJob>().SingleAsync(x => x.Kind == "Extraction")).ExtractionRevision++;
            if (change == "previous-answer") (await raw.Set<TimelineFactProposal>().SingleAsync(x => x.Id == previous!.Id)).QuestionsJson = "[]";
            if (change == "candidate-id")
            {
                var row = await raw.Set<TimelineFactAddition>().FirstAsync(x => x.ProposalId != targets[0].CreationReviewId);
                raw.Add(new TimelineFactAddition { ProposalId = row.ProposalId, Claim = row.Claim, EntityKey = row.EntityKey,
                    EntityType = row.EntityType, SourceKind = row.SourceKind, SourceQuote = row.SourceQuote });
                row.ProposalId = Guid.NewGuid(); // Same result hash/count, different durable candidate ID.
            }
            if (change == "generation-status") (await raw.Set<TimelineFactProposal>().SingleAsync(x => x.Status == "Generated")).Status = "Superseded";
            if (change == "historical-source") (await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == targets[0].EntryId)).Content += " changed";
            await raw.SaveChangesAsync();
        };
        var api = new TimelineFactApplication(f.Db, () => handler.Agent(http));
        var error = await Record.ExceptionAsync(() => api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(previous?.Id, []), cancel.Token));
        Assert.NotNull(error);
        if (change is "cancel" or "deadline" or "reserve") Assert.IsAssignableFrom<OperationCanceledException>(error);
        else if (change == "permission") Assert.IsType<UnauthorizedAccessException>(error);
        else if (change is "provider" or "second-component")
        {
            Assert.True(error is TimelineFactProviderException,
                $"Initial={handler.InitialCalls}; adjudications={handler.AdjudicationCalls}; {error}");
            Assert.IsType<TimelineFactProviderException>(error);
        }
        else Assert.IsType<TimelineFactConflictException>(error);
        Assert.Equal(change == "second-component" ? 2 : 1, handler.AdjudicationCalls); // No retry or fabricated ambiguity after an attempted failure.
        Assert.Equal(proposalCount, await f.Db.TimelineFactProposals.CountAsync());
        Assert.Equal(previous is null ? 0 : 1, await f.Db.TimelineFactProposals.CountAsync(x => x.Status == "Pending"));
        Assert.Equal(factsBefore, JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().ToArrayAsync()));
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Changes the revision while the fake model runs and checks that planning fails without saving.</summary>
    [Fact]
    public async Task Concurrent_revision_change_stops_planning_without_saving_a_proposal()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fake = new FactReviewFakeAgent { Script = async () =>
        {
            await using var raw = f.Unguarded();
            var timeline = await raw.Set<Timeline>().SingleAsync();
            timeline.FactRevision++;
            await raw.SaveChangesAsync();
        } };
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync());
        Assert.Empty(await f.Db.TimelineFactProposals.ToListAsync());
    }

    /// <summary>Checks that an exact candidate match reuses the stored quote while preserving reply order, questions, and the original model response.</summary>
    [Fact]
    public async Task Exact_generated_identity_reuses_only_quote_preserving_response_order_and_questions()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var fake = new FactReviewFakeAgent { Result = new() { Additions = [
            new("New literal fact", "bob", "Person", "Bob owns testing."),
            new("Alice owns delivery.", "alice", "Person", f.Entry.Content)],
            Questions = [new("Which milestone?", null)] } };
        var plan = await Planner(f, fake).PlanAsync();
        Assert.Equal(fake.Result.Additions[0], plan.Draft.Additions[0]);
        Assert.Equal(new("Alice owns delivery.", "alice", "Person", "Alice owns delivery."), plan.Draft.Additions[1]);
        Assert.Equal(f.Entry.Content, fake.Result.Additions[1].SourceQuote); // Original response remains untouched.
        Assert.Equal("Which milestone?", Assert.Single(plan.Draft.Questions).Question);
        Assert.Equal("Generated", (await f.Db.TimelineFactProposals.SingleAsync()).Status);
        Assert.Empty(await f.Db.TimelineFacts.ToListAsync());
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Checks that a clarification-sourced addition still needs a literal human answer even with verified extraction evidence.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Verified_generation_does_not_relax_actual_clarification_evidence(bool literalAnswer)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var previous = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([], [], [new("Who owns delivery?", null)]));
        var quote = literalAnswer ? "The user confirms Alice." : "Alice owns delivery.";
        var fake = new FactReviewFakeAgent { Result = new() { Additions = [
            new("Alice owns delivery.", "alice", "Person", quote, "Clarification")] } };
        Task<TimelineFactReviewPlan> Plan() => Planner(f, fake).PlanAsync(previous.Id, [new(0, "The user confirms Alice.")]);
        if (literalAnswer) Assert.Equal(quote, Assert.Single((await Plan()).Draft.Additions).SourceQuote);
        else await Assert.ThrowsAsync<TimelineFactConflictException>(Plan);
    }

    /// <summary>Checks that changes to candidate identity, including case and whitespace, cannot qualify an invalid quote for reuse.</summary>
    [Theory]
    [InlineData("claim")]
    [InlineData("key")]
    [InlineData("type")]
    [InlineData("kind")]
    [InlineData("case")]
    [InlineData("space")]
    public async Task Nonexact_identity_never_repairs_invalid_quote(string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var candidate = new TimelineFactCandidate("Alice owns delivery.", "alice", "Person", "Paraphrased evidence");
        candidate = change switch {
            "claim" => candidate with { Claim = "Alice owns testing." },
            "key" => candidate with { EntityKey = "bob" },
            "type" => candidate with { EntityType = "Team" },
            "kind" => candidate with { SourceKind = "Clarification" },
            "case" => candidate with { EntityKey = "Alice" },
            _ => candidate with { Claim = "Alice owns delivery. " }
        };
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f,
            new() { Result = new() { Additions = [candidate] } }).PlanAsync());
    }

    /// <summary>Checks that invalid generation records stop planning before any model request, even when the scripted addition has literal support.</summary>
    [Theory]
    [InlineData("hash")]
    [InlineData("row")]
    [InlineData("deleted")]
    [InlineData("missingHash")]
    [InlineData("jobState")]
    [InlineData("jobFingerprint")]
    [InlineData("jobEntry")]
    [InlineData("jobKey")]
    [InlineData("revision")]
    [InlineData("lease")]
    [InlineData("competingJob")]
    public async Task Corrupt_current_generation_fails_before_model_even_for_literal_new_addition(string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        await using (var raw = f.Unguarded())
        {
            var job = await raw.Set<TimelineFactJob>().SingleAsync();
            var addition = await raw.Set<TimelineFactAddition>().SingleAsync();
            switch (change)
            {
                case "hash": job.ExtractionResultHash = "wrong"; break;
                case "row": addition.Claim += " changed"; break;
                // Simulate a missing row without a destructive test operation.
                case "deleted": addition.ProposalId = Guid.NewGuid(); break;
                case "missingHash": job.ExtractionResultHash = null; break;
                case "jobState": job.State = "Superseded"; break;
                case "jobFingerprint": job.SourceFingerprint = "wrong"; break;
                case "jobEntry": job.EntryId = Guid.NewGuid(); break;
                case "jobKey": job.WorkKey = "wrong"; break;
                case "revision": job.ExtractionRevision++; break;
                case "lease": job.LeaseOwner = "other"; break;
                case "competingJob": raw.Add(new TimelineFactJob { EntryId = f.Entry.Id, Kind = "Extraction", State = "Pending" }); break;
            }
            await raw.SaveChangesAsync();
        }
        var fake = new FactReviewFakeAgent { Result = new() { Additions = [new("New", "bob", "Person", "Bob owns testing.")] } };
        var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync());
        Assert.Equal("Generated extraction evidence is invalid.", error.Message);
        Assert.Null(fake.Message);
    }

    /// <summary>Checks that ambiguous, stale, superseded, or nonliteral stored evidence cannot ground a paraphrased quote.</summary>
    [Theory]
    [InlineData("ambiguous")]
    [InlineData("unsupported")]
    [InlineData("stale")]
    [InlineData("superseded")]
    public async Task Ambiguous_stale_or_unsupported_stored_evidence_cannot_repair_quote(string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        await using (var raw = f.Unguarded())
        {
            var addition = await raw.Set<TimelineFactAddition>().SingleAsync();
            if (change == "ambiguous") raw.Add(new TimelineFactAddition { ProposalId = addition.ProposalId,
                Claim = addition.Claim, EntityKey = addition.EntityKey, EntityType = addition.EntityType,
                SourceKind = addition.SourceKind, SourceQuote = "Alice owns" });
            if (change == "unsupported") addition.SourceQuote = "Not literal source";
            if (change == "stale") (await raw.Set<TimelineEntry>().SingleAsync()).Content += " edited";
            if (change == "superseded") (await raw.Set<TimelineFactProposal>().SingleAsync()).Status = "Superseded";
            await raw.SaveChangesAsync();
            var job = await raw.Set<TimelineFactJob>().SingleAsync();
            job.ExtractionResultHash = TimelineFactEvidence.ResultHash((await raw.Set<TimelineFactAddition>().ToListAsync())
                .Select(TimelineFactEvidence.CandidateEvidence));
            await raw.SaveChangesAsync();
        }
        var fake = new FactReviewFakeAgent { Result = new() { Additions = [new("Alice owns delivery.", "alice", "Person", "Paraphrase")] } };
        var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync());
        if (change == "unsupported")
        {
            Assert.Equal("Candidate has no literal current-source passage binding.", error.Message);
            Assert.Null(fake.Message); // Unsupported frozen evidence fails before any call.
        }
        else
        {
            Assert.Equal("Addition quote is not in source or actual user answers.", error.Message);
            Assert.NotNull(fake.Message);
        }
    }

    /// <summary>Checks candidate-set hashing, count limits, and input budgets without sending invalid or oversized evidence to the agent.</summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(200, false)]
    [InlineData(200, true)]
    [InlineData(202, false)]
    public async Task Hash_covers_entire_set_and_bounds_fail_closed(int count, bool partialHash)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        await using (var raw = f.Unguarded())
        {
            var job = await raw.Set<TimelineFactJob>().SingleAsync();
            for (var i = 1; i < count; i++) raw.Add(new TimelineFactAddition { ProposalId = job.Id,
                Claim = "Claim " + i + (count == 200 && !partialHash ? new string('x', 1000) : ""),
                EntityKey = "alice", EntityType = "Person", SourceQuote = "Alice owns delivery." });
            await raw.SaveChangesAsync();
            var rows = await raw.Set<TimelineFactAddition>().OrderByDescending(x => x.Id).ToListAsync();
            job.ExtractionResultHash = TimelineFactEvidence.ResultHash(rows.Take(partialHash ? 1 : count)
                .Select(TimelineFactEvidence.CandidateEvidence));
            await raw.SaveChangesAsync();
        }
        var fake = new FactReviewFakeAgent { Result = new() { Additions = [new("Alice owns delivery.", "alice", "Person", "Paraphrase")] } };
        if (count < 200 && !partialHash)
        {
            fake.Result.Additions[0] = fake.Result.Additions[0] with { SourceQuote = "Alice owns delivery." };
            Assert.Equal("Alice owns delivery.", Assert.Single((await Planner(f, fake).PlanAsync()).Draft.Additions).SourceQuote);
        }
        else
        {
            if (count == 200 && !partialHash)
                await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => Planner(f, fake).PlanAsync());
            else await Assert.ThrowsAsync<TimelineFactConflictException>(() => Planner(f, fake).PlanAsync());
            Assert.Null(fake.Message);
        }
    }

    /// <summary>Reconstructs a source field from its literal passages in source position order.</summary>
    private static string CurrentText(JsonElement envelope, string field) => string.Concat(envelope.GetProperty("current_source")
        .GetProperty("passages").EnumerateArray().Where(x => x.GetProperty("Field").GetString() == field)
        .OrderBy(x => x.GetProperty("Start").GetInt32()).Select(x => x.GetProperty("Text").GetString()));

    /// <summary>Checks that no proposed changes still reports missing extraction coverage and the need for explicit backfill.</summary>
    [Fact]
    public async Task Missing_extraction_is_explicit_not_a_claim_of_no_conflicts()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var result = await Planner(f, new()).PlanAsync();
        Assert.Equal(1, result.Coverage.EntriesWithoutCompletedExtraction);
        Assert.Equal("AbsentRequiresExplicitBackfill", result.Coverage.CurrentExtractionState);
        Assert.Equal("IncompleteHistory:NoChangesProposed", result.Status);
    }
}

/// <summary>Captures review input and returns a scripted typed response without a live provider.</summary>
internal sealed class FactReviewFakeAgent : ICustomAgent
{
    /// <summary>Result serialized after the optional script runs.</summary>
    public TimelineFactReviewResult Result { get; set; } = new();

    /// <summary>Tool list supplied by the latest initialization.</summary>
    public List<AITool> Tools { get; private set; } = [];

    /// <summary>Structured input from the latest typed run, or null before dispatch.</summary>
    public string? Message { get; private set; }

    /// <summary>Instructions supplied by the latest initialization.</summary>
    public string Instructions { get; private set; } = "";

    /// <summary>Generic result type requested by the latest run.</summary>
    public Type? ResponseType { get; private set; }

    /// <summary>Number of times dispatch configured this agent.</summary>
    public int InitCalls { get; private set; }

    /// <summary>Optional callback for inspecting the request, invoking tools, or injecting fixture changes before the reply.</summary>
    public Func<Task>? Script { get; set; }

    /// <summary>Accepts subscriptions without emitting events from this fake.</summary>
    public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }

    /// <summary>Captures tools and instructions and increments the configuration count.</summary>
    public void Init(string agentName, string model, string instructions, List<AITool> tools)
    {
        Tools = tools;
        Instructions = instructions;
        InitCalls++;
    }

    /// <summary>Rejects untyped review dispatch.</summary>
    public Task<AgentResponse> RunAsync(string message) => throw new NotSupportedException();

    /// <summary>Captures the input and result type, runs the script, and wraps the configured reply as a typed response.</summary>
    public async Task<AgentResponse<T>> RunAsync<T>(string message) where T : class
    {
        Message = message;
        ResponseType = typeof(T);
        if (Script is not null) await Script();
        return new AgentResponse<T>(new AgentResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(Result))), JsonSerializerOptions.Default);
    }
}
