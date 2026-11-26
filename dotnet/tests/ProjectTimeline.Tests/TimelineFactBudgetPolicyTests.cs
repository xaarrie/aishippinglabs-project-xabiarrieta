using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks that fact-review search and wire budgets are shared and that exhaustion stops publication.</summary>
public sealed class TimelineFactBudgetPolicyTests
{
    /// <summary>Rejects an oversized indivisible mixed plan before model invocation or persistence.</summary>
    [Fact]
    public async Task Oversized_atomic_mixed_plan_returns_public_budget_before_any_model_or_persistence()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var targets = await ConflictReviewHttp.SeedAsync(f, mixed: true, oversizedAtomic: true);
        using var handler = new ConflictReviewHttp(targets);
        using var http = new HttpClient(handler);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true);
        var api = new TimelineFactApplication(f.Db, () => handler.Agent(http));
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, f.Actor.Id.ToString())], "test"));
        var response = await TimelineFactEndpoints.RespondAsync(principal, (actor, admin) => api.PlanAsync(f.Entry.Id, actor, admin, new(null, [])));
        Assert.Equal(502, Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(response).StatusCode);
        var body = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IValueHttpResult>(response).Value);
        Assert.Equal("{\"code\":\"BudgetExceeded\",\"error\":\"Fact evidence budget exceeded; no facts were accepted.\"}", body.GetRawText());
        Assert.Equal(0, handler.InitialCalls); Assert.Equal(0, handler.AdjudicationCalls);
        Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true));
    }

    /// <summary>Checks that broad mixed-scope search exhaustion returns the public budget marker without durable changes.</summary>
    [Fact]
    public async Task Broad_mixed_search_exhaustion_returns_public_budget_without_durable_effects()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var targets = await TimelineFactBudgetMixedFixture.SeedAsync(f);
        using var handler = new TimelineFactBudgetMixedTransport(targets, broadQuery: true);
        using var http = new HttpClient(handler);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true);
        var api = new TimelineFactApplication(f.Db, () => handler.Agent(http));
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, f.Actor.Id.ToString())], "test"));
        var response = await TimelineFactEndpoints.RespondAsync(principal, (actor, admin) => api.PlanAsync(f.Entry.Id, actor, admin, new(null, [])));
        Assert.Equal(502, Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(response).StatusCode);
        var body = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IValueHttpResult>(response).Value);
        Assert.Equal("{\"code\":\"BudgetExceeded\",\"error\":\"Fact evidence budget exceeded; no facts were accepted.\"}", body.GetRawText());
        Assert.Equal(1, handler.ObservedModelSearches);
        Assert.Equal(0, handler.InitialCalls); Assert.Equal(0, handler.AdjudicationCalls);
        Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true));
    }

    /// <summary>Finds a missing target with a narrow search but withholds its context when no delivery headroom remains.</summary>
    [Fact]
    public async Task Targeted_mixed_search_then_zero_headroom_returns_budget_without_delivering_missing_fact()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var targets = await TimelineFactBudgetMixedFixture.SeedAsync(f);
        using var handler = new TimelineFactBudgetMixedTransport(targets);
        using var http = new HttpClient(handler);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true);
        var api = new TimelineFactApplication(f.Db, () => handler.Agent(http));
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, f.Actor.Id.ToString())], "test"));
        var response = await TimelineFactEndpoints.RespondAsync(principal, (actor, admin) => api.PlanAsync(f.Entry.Id, actor, admin, new(null, [])));
        Assert.Equal(502, Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(response).StatusCode);
        var body = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IValueHttpResult>(response).Value);
        Assert.Equal("{\"code\":\"BudgetExceeded\",\"error\":\"Fact evidence budget exceeded; no facts were accepted.\"}", body.GetRawText());
        Assert.Equal(1, handler.ObservedModelSearches);
        Assert.Equal(1, handler.ObservedSearchReplies);
        Assert.Equal(1, handler.ObservedContextRequests);
        Assert.Equal(0, handler.ObservedContextReplies);
        Assert.True(handler.ObservedSeedWithoutMissingFact);
        Assert.Equal(0, handler.InitialCalls); Assert.Equal(0, handler.AdjudicationCalls);
        Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true));
    }

    /// <summary>Exercises a fitting mixed review and verifies that a later component failure does not publish partial results.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Minimal_seeded_mixed_review_preserves_adjudication_and_later_failure(bool laterFailure)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var targets = await TimelineFactMinimalMixedFixture.SeedAsync(f);
        using var handler = new TimelineFactMinimalMixedTransport(targets);
        handler.Inner.UnresolvedTargets.Add(targets.Single(x => x.EntityKey == "aa").Id);
        if (laterFailure) handler.Inner.DuringAdjudication = () => handler.Inner.AdjudicationCalls == 2
            ? Task.FromException(new HttpRequestException("synthetic later component failure")) : Task.CompletedTask;
        using var http = new HttpClient(handler);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true);
        var priorFacts = JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync());
        var priorCount = await f.Db.TimelineFactProposals.CountAsync();
        var priorRevision = await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync();
        var api = new TimelineFactApplication(f.Db, () => handler.Inner.Agent(http));
        if (laterFailure)
        {
            var error = await Assert.ThrowsAsync<TimelineFactProviderException>(() => api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, [])));
            Assert.Equal("Unavailable", error.Code);
            Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true));
        }
        else
        {
            var result = await api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, []));
            Assert.Equal("Pending", result.State); Assert.False(result.Ready);
            Assert.EndsWith("NeedsClarification", result.Status);
            Assert.Single(result.Invalidations); Assert.NotEmpty(result.Questions);
            Assert.Contains(result.Additions, x => x.EntityKey == "free");
            Assert.Equal(handler.Inner.KeptClaims.Order(), result.Additions.Where(x => x.EntityKey != "free").Select(x => x.Claim).Order());
            var unresolved = handler.Inner.Adjudications.Select(x => x.GetProperty("evidence"))
                .Single(x => x.GetProperty("allowed_target_ids").EnumerateArray().Any(id => handler.Inner.UnresolvedTargets.Contains(id.GetGuid())));
            Assert.Equal(unresolved.GetProperty("alternatives").GetArrayLength() + unresolved.GetProperty("intents").GetArrayLength(), result.Questions.Count);
            Assert.All(result.Questions, question => Assert.Null(question.Answer));
            foreach (var alternative in unresolved.GetProperty("alternatives").EnumerateArray())
                Assert.Contains(result.Questions, question => question.Question.Contains(alternative.GetProperty("Addition").GetProperty("Claim").GetString()!, StringComparison.Ordinal));
            foreach (var pendingIntent in unresolved.GetProperty("intents").EnumerateArray())
                Assert.Contains(result.Questions, question => question.Question.Contains(pendingIntent.GetProperty("Invalidation").GetProperty("Reason").GetString()!, StringComparison.Ordinal));
            var intent = Assert.Single(result.Invalidations);
            var cause = result.Additions[intent.InvalidatingAdditionIndex!.Value];
            Assert.Equal(cause.Claim, cause.SourceQuote);
            Assert.Equal(cause.Claim, intent.InvalidatingClaim);
            var stored = await f.Db.TimelineFactAdditions.AsNoTracking().SingleAsync(x => x.Id == intent.InvalidatingAdditionId);
            Assert.Equal(cause.SourceQuote, stored.SourceQuote); Assert.Equal("Entry", stored.SourceKind);
            Assert.Equal(priorCount + 1, await f.Db.TimelineFactProposals.CountAsync());
            Assert.Single(await f.Db.TimelineFactProposals.Where(x => x.Status == "Pending").ToArrayAsync());
            Assert.Equal(priorRevision + 1, await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync());
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => api.AcceptAsync(f.Entry.Id, result.ProposalId!.Value, f.Actor.Id, false));
            Assert.Equal(priorRevision + 1, await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync());
            Assert.Equal(priorCount + 1, await f.Db.TimelineFactProposals.CountAsync());
            Assert.Equal("Pending", (await f.Db.TimelineFactProposals.AsNoTracking().SingleAsync(x => x.Id == result.ProposalId)).Status);
        }
        Assert.True(handler.Inner.InitialCalls > 1);
        Assert.Equal(2, handler.Inner.AdjudicationCalls);
        Assert.Equal(handler.Inner.InitialCalls + handler.Inner.AdjudicationCalls, handler.Inner.Budget!.ProviderCallCount);
        Assert.Equal(handler.Inner.InitialCalls, handler.InitialCosts.Count);
        Assert.Equal(handler.Inner.AdjudicationCalls, handler.AdjudicationCosts.Count);
        Assert.All(handler.InitialCosts.Concat(handler.AdjudicationCosts), cost => Assert.InRange(cost, 1, TimelineFactReviewOptions.AvailableInputTokens - TimelineFactReviewOptions.ContinuationReserveUnits));
        Assert.Equal(priorFacts, JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()));
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Counts cached search attempts toward the same four-attempt terminal limit.</summary>
    [Fact]
    public async Task Review_cached_search_attempts_stop_at_four_and_failure_is_terminal()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        var operation = new TimelineFactReviewEvidence(f.Search, f.Db);
        var tools = operation.CreateConversation();
        for (var i = 0; i < 4; i++)
            Assert.Single(await tools.search_facts("alice"));
        var error = await Record.ExceptionAsync(() => tools.search_facts("alice"));
        Assert.NotNull(error);
        Assert.Equal("BudgetExceeded", error!.GetType().GetProperty("Code")?.GetValue(error));
        Assert.Same(error, Record.Exception(operation.ThrowIfFailed));
    }

    /// <summary>Preserves terminal budget failure even when a prior error might otherwise allow cached evidence to escape.</summary>
    [Fact]
    public async Task Earlier_nonbudget_failure_cannot_mask_later_exhaustion_or_release_cached_results()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true);
        var operation = new TimelineFactReviewEvidence(f.Search, f.Db);
        var tools = operation.CreateConversation();
        var first = await Assert.ThrowsAsync<ArgumentException>(() => tools.fetch_facts([fact.Id, fact.Id]));
        Assert.Same(first, Record.Exception(operation.ThrowIfFailed));
        Assert.Equal(fact.Id, Assert.Single(await tools.search_facts("alice")).Id);
        while (tools.RemainingReads > 0) await tools.fetch_facts([]);
        var denied = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.fetch_facts([]));
        Assert.Equal("BudgetExceeded", denied.Code);
        var cached = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.search_facts("alice"));
        Assert.Equal("BudgetExceeded", cached.Code);
        Assert.Equal("BudgetExceeded", Assert.IsType<TimelineFactBudgetExceededException>(Record.Exception(operation.ThrowIfFailed)).Code);
        Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true));
    }

    /// <summary>Requires exhaustion to prevent publication even after an earlier invalid tool request.</summary>
    [Fact]
    public async Task Earlier_invalid_tool_then_exhaustion_cannot_publish_a_valid_review()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true);
        var fake = new FactReviewFakeAgent();
        fake.Result.Additions.Add(new("Alice owns delivery.", "alice", "Person", "Alice owns delivery."));
        var denialSeen = false;
        fake.Script = async () =>
        {
            var search = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "search_facts_batch"));
            var fetch = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "fetch_facts"));
            await search.InvokeAsync(new AIFunctionArguments { ["queries"] = new[] { "alice" } });
            Assert.NotNull(await Record.ExceptionAsync(async () =>
                await fetch.InvokeAsync(new AIFunctionArguments { ["ids"] = new[] { fact.Id, fact.Id } })));
            for (var i = 0; i < 57; i++) await fetch.InvokeAsync(new AIFunctionArguments { ["ids"] = Array.Empty<Guid>() });
            var denial = JsonSerializer.SerializeToElement(await fetch.InvokeAsync(new AIFunctionArguments { ["ids"] = Array.Empty<Guid>() }));
            Assert.Equal("BudgetExceeded", denial.GetProperty("Status").GetString());
            Assert.Single(denial.EnumerateObject()); denialSeen = true;
            // A swallowed control must not authorize an otherwise valid final review.
        };
        var api = new TimelineFactApplication(f.Db, () => fake);
        var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, [])));
        Assert.Equal("BudgetExceeded", error.Code); Assert.True(denialSeen);
        Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true));
    }

    /// <summary>Checks terminal, evidence-free budget responses when either historical document bound is reached.</summary>
    [Theory]
    [InlineData("source")]
    [InlineData("catalogue")]
    public async Task Native_historical_document_limit_returns_terminal_evidence_free_budget_control(string limit)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true);
        var limits = limit == "source" ? new TimelineFactReviewOptions { MaximumHistoricalDocumentBytes = 1 }
            : new TimelineFactReviewOptions { MaximumCatalogueBytes = 1 };
        var operation = new TimelineFactReviewEvidence(f.Search, f.Db, limits);
        var request = TimelineFactOptimizationAgent.Prepare(new { }, operation.CreateConversation());
        var function = Assert.IsAssignableFrom<AIFunction>(request.Tools.Single(x => x.Name == "fetch_fact_contexts"));
        var result = JsonSerializer.SerializeToElement(await function.InvokeAsync(new AIFunctionArguments { ["ids"] = new[] { fact.Id } }));
        Assert.Equal("{\"Status\":\"BudgetExceeded\"}", result.GetRawText());
        Assert.Equal("BudgetExceeded", Assert.Throws<TimelineFactBudgetExceededException>(operation.ThrowIfFailed).Code);
        Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true));
    }

    /// <summary>Checks that native overflow exposes no evidence and prevents the review from publishing.</summary>
    [Fact]
    public async Task Native_overflow_control_has_no_evidence_and_poisoned_review_cannot_publish()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true);
        var operation = new TimelineFactReviewEvidence(f.Search, f.Db, new() { MaximumToolReplyBytes = 1 });
        var tools = operation.CreateConversation();
        var request = TimelineFactOptimizationAgent.Prepare(new { }, tools);
        var function = Assert.IsAssignableFrom<AIFunction>(request.Tools.Single(x => x.Name == "fetch_fact_contexts"));
        var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(async () =>
            await function.InvokeAsync(new AIFunctionArguments { ["ids"] = new[] { fact.Id } }));
        Assert.Equal("BudgetExceeded", error.Code); // Even the constant control cannot fit one byte.
        Assert.Same(error, Record.Exception(operation.ThrowIfFailed));
        Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true));
    }

    /// <summary>Checks the budget response at the exact serialized reply allowance and one unit below it.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Review_budget_control_obeys_exact_serialized_reply_boundary(int delta)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var control = JsonSerializer.SerializeToElement(new { Status = "BudgetExceeded" });
        var limit = JsonSerializer.SerializeToUtf8Bytes(control).Length + delta;
        var operation = new TimelineFactReviewEvidence(f.Search, f.Db, new() { MaximumToolReplyBytes = limit });
        var request = TimelineFactOptimizationAgent.Prepare(new { }, operation.CreateConversation());
        var function = Assert.IsAssignableFrom<AIFunction>(request.Tools.Single(x => x.Name == "fetch_fact_contexts"));
        if (delta == 0)
        {
            var actual = JsonSerializer.SerializeToElement(await function.InvokeAsync(new AIFunctionArguments { ["ids"] = new[] { fact.Id } }));
            Assert.Equal(control.GetRawText(), actual.GetRawText());
            Assert.Equal(limit, JsonSerializer.SerializeToUtf8Bytes(actual).Length);
        }
        else
        {
            var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(async () =>
                await function.InvokeAsync(new AIFunctionArguments { ["ids"] = new[] { fact.Id } }));
            Assert.Equal("BudgetExceeded", error.Code);
        }
        Assert.Throws<TimelineFactBudgetExceededException>(operation.ThrowIfFailed);
    }

    /// <summary>Checks one cap across seed, binding, and cached attempts even if the model ignores the marker.</summary>
    [Fact]
    public async Task Seed_native_binding_and_cached_model_attempts_share_cap_even_when_marker_is_ignored()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true);
        var sawMarker = false;
        var fake = new FactReviewFakeAgent();
        fake.Script = async () =>
        {
            var search = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "search_facts_batch"));
            Assert.NotNull(await Record.ExceptionAsync(async () => await search.InvokeAsync(new AIFunctionArguments { ["queries"] = 42 })));
            for (var i = 0; i < 2; i++)
            {
                var groups = JsonSerializer.SerializeToElement(await search.InvokeAsync(new AIFunctionArguments { ["queries"] = new[] { "alice" } }));
                Assert.Equal(JsonValueKind.Array, groups.ValueKind);
                Assert.Single(groups.EnumerateArray());
            }
            var marker = JsonSerializer.SerializeToElement(await search.InvokeAsync(new AIFunctionArguments { ["queries"] = new[] { "alice" } }));
            Assert.Equal("BudgetExceeded", marker.GetProperty("Status").GetString());
            Assert.Single(marker.EnumerateObject());
            sawMarker = true;
        };
        var planner = new TimelineFactReviewPlanner(f.Db, f.Scope, f.Actor.Id, false, new TimelineFactOptimizationAgent(fake));
        var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => planner.PlanAsync());
        Assert.Equal("BudgetExceeded", error.Code);
        Assert.True(sawMarker);
        Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options, includeClarificationAudit: true));
    }

    /// <summary>Checks normalization of legacy provider codes without exposing arbitrary provider text.</summary>
    [Theory]
    [InlineData("Timeout", "Timeout")]
    [InlineData("RateLimited", "RateLimited")]
    [InlineData("InvalidResponse", "InvalidResponse")]
    [InlineData("Unavailable", "Unavailable")]
    [InlineData("unrecognized", "Unavailable")]
    public void Legacy_provider_codes_remain_closed_and_sanitized(string input, string expected)
    {
        var error = new TimelineFactProviderException(input, "PRIVATE");
        Assert.Equal(expected, error.Code);
        Assert.Null(error.DiagnosticCode);
    }

    /// <summary>Charges an oversized malformed batch one attempt without querying or blocking the remaining valid attempts.</summary>
    [Fact]
    public async Task Malformed_oversized_batch_spends_one_attempt_without_querying_or_poisoning_three_remaining_attempts()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var tools = new TimelineFactReviewEvidence(f.Search, f.Db).CreateConversation();
        await Assert.ThrowsAsync<ArgumentException>(() => tools.search_facts_batch(Enumerable.Repeat("alice", 21).ToArray()));
        Assert.Equal(60, tools.RemainingReads);
        for (var i = 0; i < 3; i++) Assert.Equal(fact.Id, Assert.Single(await tools.search_facts("alice")).Id);
        var failure = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.search_facts("alice"));
        Assert.Equal("BudgetExceeded", failure.Code);
    }

    /// <summary>Refuses to emit the budget marker if the marker itself cannot fit.</summary>
    [Fact]
    public async Task Budget_control_that_cannot_fit_fails_closed_without_emitting_oversized_marker()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id),
            f.Actor.Id, false, new TimelineFactResearchOptions(maxTotalSerializedToolEvidenceChars: 1));
        var function = Assert.Single(tools.SearchFunctions);
        var error = await Assert.ThrowsAsync<TimelineFactResearchException>(async () =>
            await function.InvokeAsync(new AIFunctionArguments { ["query"] = "alice" }));
        Assert.Equal("BudgetExceeded", error.Code);
        Assert.Same(error, await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync()));
    }

    /// <summary>Checks the standalone budget response against the total output allowance.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Standalone_budget_control_obeys_exact_total_output_boundary(int delta)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var probe = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id),
            f.Actor.Id, false, new TimelineFactResearchOptions(maxToolCalls: 1));
        var success = JsonSerializer.SerializeToElement(await Assert.Single(probe.SearchFunctions)
            .InvokeAsync(new AIFunctionArguments { ["query"] = "alice" }));
        var markerLength = JsonSerializer.SerializeToElement(new { Status = "BudgetExceeded" }).GetRawText().Length;
        var limit = success.GetRawText().Length + markerLength + delta;
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id),
            f.Actor.Id, false, new TimelineFactResearchOptions(maxToolCalls: 1, maxTotalSerializedToolEvidenceChars: limit));
        var function = Assert.Single(tools.SearchFunctions);
        var first = JsonSerializer.SerializeToElement(await function.InvokeAsync(new AIFunctionArguments { ["query"] = "alice" }));
        Assert.Equal(success.GetRawText().Length, first.GetRawText().Length);
        if (delta == 0)
        {
            var marker = JsonSerializer.SerializeToElement(await function.InvokeAsync(new AIFunctionArguments { ["query"] = "alice" }));
            Assert.Equal("BudgetExceeded", marker.GetProperty("Status").GetString());
            Assert.Single(marker.EnumerateObject());
            Assert.Equal(limit, first.GetRawText().Length + marker.GetRawText().Length);
        }
        else
        {
            var error = await Assert.ThrowsAsync<TimelineFactResearchException>(async () =>
                await function.InvokeAsync(new AIFunctionArguments { ["query"] = "alice" }));
            Assert.Equal("BudgetExceeded", error.Code);
        }
        var failure = await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
        Assert.Equal("BudgetExceeded", failure.Code);
    }

    /// <summary>Requires native search to stop at the configured limit without delivering evidence.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Native_fact_search_denial_is_evidence_free_and_terminal_at_configured_limit(int cap)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id),
            f.Actor.Id, false, new TimelineFactResearchOptions(maxToolCalls: cap));
        var function = Assert.Single(tools.SearchFunctions);
        for (var i = 0; i < cap; i++)
        {
            var result = JsonSerializer.SerializeToElement(await function.InvokeAsync(new AIFunctionArguments { ["query"] = "alice" }));
            Assert.Equal("Available", result.GetProperty("Status").GetString());
            Assert.Single(result.GetProperty("Results").EnumerateArray());
        }
        var denial = JsonSerializer.SerializeToElement(await function.InvokeAsync(new AIFunctionArguments { ["query"] = "alice" }));
        Assert.Equal("BudgetExceeded", denial.GetProperty("Status").GetString());
        Assert.Single(denial.EnumerateObject());
        var failure = await Record.ExceptionAsync(() => tools.ValidateLedgerAsync());
        Assert.NotNull(failure);
        Assert.Equal("BudgetExceeded", failure!.GetType().GetProperty("Code")?.GetValue(failure));
    }
}

/// <summary>Builds mixed review inputs calibrated to exercise tight request and delivery budgets.</summary>
internal static class TimelineFactBudgetMixedFixture
{
    /// <summary>Accepts two historical facts, then generates new alternatives with an intentionally oversized claim.</summary>
    internal static async Task<TimelineFact[]> SeedAsync(TimelineFactReviewFixture f)
    {
        var keys = new[] { "legacy", "b" };
        f.Entry.Title = ""; f.Entry.Content = string.Join(' ', keys);
        await f.Db.SaveChangesAsync();
        var service = new TimelineFactService(f.Db);
        var prior = await service.PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new(keys.Select(key => new TimelineFactCandidate(key, key, key == "b" ? "Special" : "Requirement", key)).ToArray(), [], []));
        await service.AcceptAsync(f.Scope, prior.Id, f.Actor.Id, false);
        var facts = await f.Db.TimelineFacts.ToArrayAsync();
        await f.NewSourceAsync();
        var candidates = new[] { "legacy0", "b0", "legacy1", "b1" }
            .Select(claim => new TimelineFactCandidate(claim + (claim == "legacy0" ? " " + new string('x', 132000) : ""),
                claim.StartsWith("legacy") ? "legacy" : "b", claim.StartsWith("legacy") ? "Requirement" : "Special", claim)).ToArray();
        f.Entry.Title = "unaffected Alice owns delivery.";
        f.Entry.Content = "legacy0 b0 unaffected " + new string('z', 1300) + " legacy1 b1";
        await f.Db.SaveChangesAsync();
        await TimelineFactReviewBatchTests.GenerateAsync(f, candidates);
        return facts;
    }
}

/// <summary>Builds a two-key mixed case with separable alternatives for the bounded planner.</summary>
internal static class TimelineFactMinimalMixedFixture
{
    /// <summary>Seeds two accepted keys and generates alternating alternatives for both.</summary>
    internal static async Task<TimelineFact[]> SeedAsync(TimelineFactReviewFixture f)
    {
        var keys = new[] { "aa", "bb" };
        f.Entry.Title = ""; f.Entry.Content = string.Join(' ', keys);
        await f.Db.SaveChangesAsync();
        var service = new TimelineFactService(f.Db);
        var prior = await service.PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new(keys.Select(key => new TimelineFactCandidate(key, key, "R", key)).ToArray(), [], []));
        await service.AcceptAsync(f.Scope, prior.Id, f.Actor.Id, false);
        var facts = await f.Db.TimelineFacts.ToArrayAsync();
        await f.NewSourceAsync();
        var candidates = Enumerable.Range(0, 190).Select(i =>
        {
            var key = keys[i % keys.Length];
            var claim = key + i + (i == 0 ? " bb " : " ") + new string('x', 500);
            return new TimelineFactCandidate(claim, key, "R", claim);
        }).ToArray();
        f.Entry.Title = "";
        // Keep literal alternatives separated and both historical keys present in the initial seed query.
        f.Entry.Content = "unaffected " + string.Join(new string('z', 1500), candidates.Select(x => x.SourceQuote));
        await f.Db.SaveChangesAsync();
        await TimelineFactReviewBatchTests.GenerateAsync(f, candidates);
        return facts;
    }
}

/// <summary>Measures initial versus adjudication traffic while reusing the standard conflict transport.</summary>
internal sealed class TimelineFactMinimalMixedTransport : HttpMessageHandler
{
    private readonly HttpMessageInvoker invoker;
    private readonly HashSet<Guid> targetIds;

    /// <summary>Exposes counters and scripted controls of the underlying conflict transport.</summary>
    internal ConflictReviewHttp Inner { get; }

    /// <summary>Records measured request costs before adjudication.</summary>
    internal List<long> InitialCosts { get; } = [];

    /// <summary>Records measured costs of requests that ask for adjudication.</summary>
    internal List<long> AdjudicationCosts { get; } = [];

    /// <summary>Configures the expected historical seed IDs and creates the forwarding invoker.</summary>
    internal TimelineFactMinimalMixedTransport(TimelineFact[] targets)
    {
        Inner = new(targets);
        invoker = new(Inner);
        targetIds = targets.Select(x => x.Id).ToHashSet();
    }

    /// <summary>Measures capacity and checks the initial seed context before forwarding the native request.</summary>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var envelope = JsonDocument.Parse(body.RootElement.GetProperty("messages").EnumerateArray()
            .Last(x => x.GetProperty("role").GetString() == "user").GetProperty("content").GetString()!).RootElement;
        var cost = TimelineFactReviewBatchTests.AssertCapacity();
        if (envelope.TryGetProperty("expected_selection", out _)) AdjudicationCosts.Add(cost);
        else
        {
            var seeds = envelope.GetProperty("seed_facts").EnumerateArray().Select(x => x.GetProperty("Id").GetGuid()).ToHashSet();
            Assert.True(targetIds.SetEquals(seeds));
            var contexts = envelope.GetProperty("seed_contexts").EnumerateArray().ToArray();
            Assert.Equal(2, contexts.Length);
            Assert.All(contexts, x => Assert.Equal("Complete", x.GetProperty("Scope").GetString()));
            InitialCosts.Add(cost);
        }
        return await invoker.SendAsync(request, ct);
    }

    /// <summary>Disposes the forwarding invoker with the transport.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) invoker.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Scripts native discovery and context reads before handing final replies to the strict conflict handler.</summary>
internal sealed class TimelineFactBudgetMixedTransport : HttpMessageHandler
{
    private readonly ConflictReviewHttp inner;
    private readonly HttpMessageInvoker invoker;
    private readonly bool broadQuery;

    /// <summary>Configures the target set and whether the script uses a broad or narrowly targeted query.</summary>
    internal TimelineFactBudgetMixedTransport(TimelineFact[] targets, bool broadQuery = false)
    {
        inner = new(targets);
        invoker = new(inner);
        this.broadQuery = broadQuery;
    }

    /// <summary>Counts initial requests handled by the conflict transport.</summary>
    internal int InitialCalls => inner.InitialCalls;

    /// <summary>Counts adjudication requests handled by the conflict transport.</summary>
    internal int AdjudicationCalls => inner.AdjudicationCalls;

    /// <summary>Exposes the execution budget captured by the conflict transport.</summary>
    internal ProjectTimeline.BusinessLogic.Agents.Framework.AgentExecutionBudget? Budget => inner.Budget;

    /// <summary>Identifies the targets the script must leave unresolved.</summary>
    internal HashSet<Guid> UnresolvedTargets => inner.UnresolvedTargets;

    /// <summary>Exposes claims selected by the conflict script for retention.</summary>
    internal List<string> KeptClaims => inner.KeptClaims;

    /// <summary>Exposes captured adjudication inputs for evidence assertions.</summary>
    internal List<JsonElement> Adjudications => inner.Adjudications;

    /// <summary>Allows the test to suspend or perturb the adjudication call.</summary>
    internal Func<Task>? DuringAdjudication { get => inner.DuringAdjudication; set => inner.DuringAdjudication = value; }

    /// <summary>Counts scripted native search calls.</summary>
    internal int ObservedModelSearches { get; private set; }

    /// <summary>Counts search replies retained in a subsequent model request.</summary>
    internal int ObservedSearchReplies { get; private set; }

    /// <summary>Counts subsequent requests for historical context.</summary>
    internal int ObservedContextRequests { get; private set; }

    /// <summary>Counts continuations in which historical context actually reached the model.</summary>
    internal int ObservedContextReplies { get; private set; }

    /// <summary>Indicates that the initial seed supplied only complete legacy context and omitted the second fact.</summary>
    internal bool ObservedSeedWithoutMissingFact { get; private set; }

    /// <summary>Builds the native test agent using the caller's transport.</summary>
    internal ICustomAgent Agent(HttpClient client) => inner.Agent(client);

    /// <summary>Scripts a search and a context read, then forwards final review and adjudication requests.</summary>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement;
        var messages = body.GetProperty("messages").EnumerateArray().ToArray();
        var envelope = JsonDocument.Parse(messages.Last(x => x.GetProperty("role").GetString() == "user").GetProperty("content").GetString()!).RootElement;
        if (envelope.TryGetProperty("expected_selection", out _)) return await invoker.SendAsync(request, ct);
        var results = messages.Where(x => x.GetProperty("role").GetString() == "tool").ToArray();
        if (results.Length >= 2) { ObservedContextReplies++; return await invoker.SendAsync(request, ct); }
        object call;
        if (results.Length == 0)
        {
            var measured = TimelineFactReviewBatchTests.AssertCapacity();
            // Calibrated through the real counter: 905172 units, leaving 756 reply bytes.
            Assert.InRange(measured, 900000, TimelineFactReviewOptions.AvailableInputTokens - TimelineFactReviewOptions.ContinuationReserveUnits);
            var seeds = envelope.GetProperty("seed_facts").EnumerateArray().ToArray();
            var contexts = envelope.GetProperty("seed_contexts").EnumerateArray().ToArray();
            ObservedSeedWithoutMissingFact = seeds.Length == 1 && seeds[0].GetProperty("EntityKey").GetString() == "legacy"
                && contexts.Length == 1 && contexts[0].GetProperty("Scope").GetString() == "Complete";
            ObservedModelSearches++;
            var args = JsonSerializer.Serialize(new { queries = new[] { broadQuery ? "Requirement Special" : "Special" }, limit = 50 });
            call = new { id = "mixed-search", type = "function", function = new { name = "search_facts_batch", arguments = args } };
        }
        else
        {
            using var found = JsonDocument.Parse(results[0].GetProperty("content").GetString()!);
            var hit = Assert.Single(found.RootElement[0].GetProperty("hits").EnumerateArray(), x => x.GetProperty("entityKey").GetString() == "b");
            ObservedSearchReplies++; ObservedContextRequests++;
            var args = JsonSerializer.Serialize(new { ids = new[] { hit.GetProperty("id").GetGuid() } });
            call = new { id = "mixed-context", type = "function", function = new { name = "fetch_fact_contexts", arguments = args } };
        }
        var response = JsonSerializer.Serialize(new { id = "offline", model = "gpt-4o-mini", created = 0,
            choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new { role = "assistant", content = (string?)null, tool_calls = new[] { call } } } },
            usage = new { prompt_tokens = 7, completion_tokens = 3, total_tokens = 10 } });
        return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(response, System.Text.Encoding.UTF8, "application/json") };
    }

    /// <summary>Disposes the nested invoker when the test transport is released.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) invoker.Dispose();
        base.Dispose(disposing);
    }
}
