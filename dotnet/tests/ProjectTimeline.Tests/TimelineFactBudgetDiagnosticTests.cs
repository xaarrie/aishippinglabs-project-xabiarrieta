using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class TimelineFactBudgetDiagnosticTests
{
    [Fact]
    public void Search_rejection_reports_exact_admission_without_debit()
    {
        var operation = new TimelineFactReviewEvidence(null!);
        operation.CountSearches(3);
        using var activity = new Activity("test").Start();
        var failure = Assert.Throws<TimelineFactBudgetExceededException>(() => operation.CountSearches(2));
        Assert.Equal("BudgetExceeded", failure.Code);
        AssertDiagnostic(failure, "ReviewSearchAttempts", 3, 2, 4, "attempts");
        Assert.Single(activity.Events);
        operation.CountSearches(1); // rejected batch did not debit either attempt
        Assert.Throws<TimelineFactBudgetExceededException>(() => operation.CountSearches(1));
    }

    [Fact]
    public void Read_rejection_reports_exact_admission_without_debit()
    {
        var operation = new TimelineFactReviewEvidence(null!);
        for (var i = 0; i < 59; i++) operation.CountRead();
        using var activity = new Activity("test").Start();
        var failure = Assert.Throws<TimelineFactBudgetExceededException>(() => operation.RequireBudget(2));
        AssertDiagnostic(failure, "ReviewReads", 59, 2, 60, "reads");
        Assert.Single(activity.Events);
        Assert.Equal(1, operation.RemainingReads);
        operation.CountRead();
        Assert.Equal(0, operation.RemainingReads);
    }

    [Fact]
    public void Oversized_review_reply_reports_serialized_bytes_without_content_in_event()
    {
        using var activity = new Activity("test").Start();
        var options = new TimelineFactReviewOptions();
        var secret = "PRIVATE-QUERY-CONTENT";
        var size = JsonSerializer.SerializeToUtf8Bytes(secret).Length;
        var failure = Assert.Throws<TimelineFactBudgetExceededException>(() => options.RequireBudgetBytes(secret, size - 1));
        AssertDiagnostic(failure, "ReviewSerializedBytes", 0, size, size - 1, "bytes");
        var evt = Assert.Single(activity.Events);
        Assert.Equal("budget.exceeded", evt.Name);
        Assert.DoesNotContain(evt.Tags, t => t.Value?.ToString()?.Contains(secret) == true);
        Assert.Equal(size, options.RequireBudgetBytes(secret, size));
    }

    [Fact]
    public async Task Isolated_invalid_attempts_produce_terminal_safe_budget_cause()
    {
        var tools = new TimelineFactIsolatedReconciliationTools(null!, null!);
        var function = tools.Function;
        for (var i = 0; i < 4; i++)
        {
            var value = JsonSerializer.SerializeToElement(await function.InvokeAsync(new AIFunctionArguments { ["query"] = "" }));
            Assert.Equal("InvalidQuery", value.GetProperty("status").GetString());
        }
        using var activity = new Activity("test").Start();
        var denied = JsonSerializer.SerializeToElement(await function.InvokeAsync(new AIFunctionArguments { ["query"] = "" }));
        Assert.Equal("BudgetExceeded", denied.GetProperty("status").GetString());
        var error = Assert.Throws<TimelineFactBudgetExceededException>(tools.RequireSuccess);
        AssertDiagnostic(error, "IsolatedSearchAttempts", 4, 1, 4, "attempts");
        Assert.Single(activity.Events);
        Assert.Same(error, Assert.Throws<TimelineFactBudgetExceededException>(tools.RequireSuccess));
    }

    [Fact]
    public async Task Standalone_binding_failures_exhaust_attempts_and_emit_safe_terminal_cause()
    {
        await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var actor = new User { Email = "test@example.test", DisplayName = "test", PasswordHash = "test" };
        var project = new Project { Code = "P", Name = "P", OwnerId = actor.Id };
        var timeline = new Timeline { Code = "T", Name = "T", ProjectId = project.Id };
        db.AddRange(actor, project, timeline);
        await db.SaveChangesAsync();
        using var tools = await TimelineFactInformationTools.CreateAsync(db, new(project.Id, timeline.Id), actor.Id, false);
        var function = Assert.Single(tools.SearchFunctions);
        for (var i = 0; i < 4; i++)
            Assert.NotNull(await Record.ExceptionAsync(async () => await function.InvokeAsync(new AIFunctionArguments { ["query"] = 42 })));
        using var activity = new Activity("test").Start();
        var denial = JsonSerializer.SerializeToElement(await function.InvokeAsync(new AIFunctionArguments { ["query"] = 42 }));
        Assert.Equal("{\"Status\":\"BudgetExceeded\"}", denial.GetRawText());
        var failure = Assert.Throws<TimelineFactResearchException>(tools.ThrowIfBudgetExceeded);
        var diagnostic = tools.GetType().GetProperty("BudgetFailureDiagnostic", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(tools);
        Assert.NotNull(diagnostic);
        Assert.Equal("StandaloneSearchAttempts", diagnostic!.GetType().GetProperty("Kind")!.GetValue(diagnostic)!.ToString());
        Assert.Equal(4L, Convert.ToInt64(diagnostic.GetType().GetProperty("Consumed")!.GetValue(diagnostic)));
        Assert.Equal(1L, Convert.ToInt64(diagnostic.GetType().GetProperty("Requested")!.GetValue(diagnostic)));
        Assert.Equal(4L, Convert.ToInt64(diagnostic.GetType().GetProperty("Limit")!.GetValue(diagnostic)));
        Assert.Equal("attempts", diagnostic.GetType().GetProperty("Unit")!.GetValue(diagnostic));
        Assert.Single(activity.Events);
        Assert.Same(failure, Assert.Throws<TimelineFactResearchException>(tools.ThrowIfBudgetExceeded));
    }

    [Fact]
    public void Legacy_parameterless_budget_exception_remains_unknown_and_does_not_emit()
    {
        using var activity = new Activity("test").Start();
        var error = new TimelineFactBudgetExceededException();
        Assert.Equal("BudgetExceeded", error.Code);
        Assert.Null(error.Diagnostic);
        Assert.Empty(activity.Events);
    }

    [Fact]
    public async Task Native_raw_batch_overflow_does_not_dispatch_calls_and_reports_exact_counter()
    {
        var calls = 0;
        var tool = AIFunctionFactory.Create(() => { calls++; return "ok"; }, "search_accepted_facts");
        var client = new OfflineBatchClient();
        var agent = new LocalCustomHarnessAgent(new CustomOpenAIClient(client, true));
        agent.Init("offline", "gpt-4o-mini", "Use search.", [tool]);
        var chatOptions = new ChatOptions { ResponseFormat = ChatResponseFormat.Json };
        CustomOpenAIClient.RequireSearchToolCallAdmission(chatOptions, 2, budgetSignal: true);
        var options = new StructuredAgentRunOptions
        {
            ChatOptions = chatOptions,
            SerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web),
            ValidateResponse = _ => { },
            InvalidResult = () => new InvalidOperationException("Invalid offline result.")
        };
        using var cost = AgentCostSession.Start();
        using var activity = new Activity("test").Start();
        var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(async () =>
            await agent.RunAsync<OfflineResult>("offline", options, CancellationToken.None));
        Assert.Equal("BudgetExceeded", error.Code);
        AssertDiagnostic(error, "RawToolCalls", 0, 3, 2, "calls");
        Assert.Equal(0, calls);
        var evt = Assert.Single(activity.Events);
        Assert.DoesNotContain(evt.Tags, x => x.Value?.ToString()?.Contains("private") == true);
    }

    public sealed class OfflineResult { public string Value { get; set; } = ""; }

    private sealed class OfflineBatchClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var calls = Enumerable.Range(0, 3).Select(i => (AIContent)new FunctionCallContent("private-id-" + i,
                "search_accepted_facts", new Dictionary<string, object?>())).ToList();
            var result = new ChatResponse(new ChatMessage(ChatRole.Assistant, calls)) { FinishReason = ChatFinishReason.ToolCalls };
            result.RawRepresentation = System.ClientModel.Primitives.ModelReaderWriter.Read<OpenAI.Chat.ChatCompletion>(BinaryData.FromString(
                "{\"id\":\"offline\",\"model\":\"gpt-4o-mini\",\"created\":0,\"choices\":[{\"index\":0,\"finish_reason\":\"tool_calls\",\"message\":{\"role\":\"assistant\",\"content\":null}}]}"))!;
            result.Usage = new() { InputTokenCount = 10, OutputTokenCount = 2, TotalTokenCount = 12 };
            result.ModelId = "gpt-4o-mini";
            return Task.FromResult(result);
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task Isolated_reply_overflow_preserves_emission_ledger_and_reports_chars()
    {
        await using var fixture = await DiagnosticFixture.CreateAsync(string.Concat(Enumerable.Repeat("alpha ", 3000)));
        var tools = new TimelineFactIsolatedReconciliationTools(fixture.Db, fixture.Search);
        var facts = await fixture.Db.TimelineFacts.AsNoTracking().ToArrayAsync();
        var before = JsonSerializer.Serialize(facts.OrderBy(x => x.Id));
        var expectedSize = JsonSerializer.SerializeToElement(new { status = "Available", facts = facts.Select(x => new
            { x.Id, x.Claim, x.EntityKey, x.EntityType, x.SourceQuote, x.SourceKind }) }, TimelineFactStructuredResponse.Json).GetRawText().Length;
        using var activity = new Activity("test").Start();
        var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(async () =>
            await tools.Function.InvokeAsync(new AIFunctionArguments { ["query"] = "alpha" }));
        Assert.Equal("BudgetExceeded", error.Code);
        AssertDiagnostic(error, "IsolatedOutputChars", 0, expectedSize, 32000, "characters");
        Assert.Empty(tools.Ids);
        Assert.Equal(0, tools.Successful);
        Assert.Equal(before, JsonSerializer.Serialize((await fixture.Db.TimelineFacts.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id)));
        Assert.False(fixture.Db.ChangeTracker.HasChanges());
        Assert.Same(error, Assert.Throws<TimelineFactBudgetExceededException>(tools.RequireSuccess));
        AssertSafeEvent(activity, "alpha");
    }

    [Fact]
    public async Task Repeated_isolated_overflow_preserves_first_failure_and_emits_one_event()
    {
        await using var fixture = await DiagnosticFixture.CreateAsync(string.Concat(Enumerable.Repeat("alpha ", 3000)));
        var tools = new TimelineFactIsolatedReconciliationTools(fixture.Db, fixture.Search);
        var before = JsonSerializer.Serialize((await fixture.Db.TimelineFacts.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id));
        using var activity = new Activity("test").Start();
        var first = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(async () =>
            await tools.Function.InvokeAsync(new AIFunctionArguments { ["query"] = "alpha" }));
        var second = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(async () =>
            await tools.Function.InvokeAsync(new AIFunctionArguments { ["query"] = "alpha" }));
        Assert.NotSame(first, second);
        Assert.Equal("BudgetExceeded", first.Code);
        Assert.Equal("BudgetExceeded", second.Code);
        Assert.Same(first, Assert.Throws<TimelineFactBudgetExceededException>(tools.RequireSuccess));
        Assert.Empty(tools.Ids);
        Assert.Equal(0, tools.Successful);
        Assert.Equal(before, JsonSerializer.Serialize((await fixture.Db.TimelineFacts.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id)));
        Assert.False(fixture.Db.ChangeTracker.HasChanges());
        AssertSafeEvent(activity, "alpha");
    }

    [Fact]
    public void Oversized_planning_uses_exact_independently_counted_input_cost()
    {
        var count = new AgentRequestTokenCounter().CountTokens([new ChatMessage(ChatRole.User, new string('x', 160000))], new ChatOptions(), CancellationToken.None);
        Assert.False(TimelineFactReviewBatchPlanner.Fits(count));
        using var activity = new Activity("test").Start();
        var error = TimelineFactReviewBatchPlanner.Oversized(count);
        AssertDiagnostic(error, "ReviewInputEstimate", 0, count,
            TimelineFactReviewOptions.AvailableInputTokens - TimelineFactReviewOptions.ContinuationReserveUnits, "estimated_units");
        AssertSafeEvent(activity, new string('x', 30));
    }

    [Fact]
    public async Task Current_expansion_that_cannot_fit_is_terminal_and_reports_bytes()
    {
        await using var fixture = await DiagnosticFixture.CreateAsync("alpha");
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(fixture.Db, fixture.Search);
        var operation = new TimelineFactReviewEvidence(fixture.Search, fixture.Db, new() { MaximumToolReplyBytes = 1 });
        var tools = operation.CreateConversation();
        tools.PrepareCurrentSource(snapshot, []);
        var before = JsonSerializer.Serialize(await fixture.Db.TimelineFacts.AsNoTracking().ToArrayAsync());
        var passages = TimelineFactReviewCurrentSource.Catalogue(snapshot);
        var reply = new { Scope = "Complete", TotalPassages = passages.Count, NextPassageStart = (int?)null,
            Passages = new[] { passages[0] with { Text = (string?)null } } };
        var size = Math.Max(JsonSerializer.SerializeToUtf8Bytes(reply).Length, JsonSerializer.SerializeToUtf8Bytes(reply, JsonSerializerOptions.Web).Length);
        using var activity = new Activity("test").Start();
        var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.expand_current_source(0));
        AssertDiagnostic(error, "ReviewExpansionBytes", 0, size, 1, "bytes");
        Assert.Equal(59, tools.RemainingReads);
        Assert.Equal(before, JsonSerializer.Serialize(await fixture.Db.TimelineFacts.AsNoTracking().ToArrayAsync()));
        Assert.False(fixture.Db.ChangeTracker.HasChanges());
        Assert.Same(error, Record.Exception(operation.ThrowIfFailed));
        AssertSafeEvent(activity, "alpha");
    }

    [Fact]
    public async Task Cumulative_catalogue_rejection_reports_existing_and_requested_bytes()
    {
        await using var fixture = await DiagnosticFixture.CreateAsync("alpha " + new string('x', 500));
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(fixture.Db, fixture.Search);
        var current = TimelineFactReviewCurrentSource.Catalogue(snapshot);
        var consumed = Math.Max(JsonSerializer.SerializeToUtf8Bytes(current).Length,
            JsonSerializer.SerializeToUtf8Bytes(current, JsonSerializerOptions.Web).Length);
        var max = consumed + 1;
        var historical = await fixture.Db.TimelineEntries.AsNoTracking().SingleAsync(x => x.EntryNumber == 1);
        var fact = await fixture.Db.TimelineFacts.AsNoTracking().SingleAsync();
        var before = JsonSerializer.Serialize(fact);
        var source = TimelineExtractionSource.From(historical);
        var prefix = $"review:{historical.Id:N}:{fact.SourceFingerprint}";
        var spans = TimelineExtractionEvidence.Create(historical.Title, historical.Content, historical.Id, null)
            .Select(x => new TimelineFactReviewPassage($"{prefix}:{x.Id}", x.Source, null, x.Start, x.Length, x.Text)).ToArray();
        var document = new { source, spans };
        var requested = Math.Max(JsonSerializer.SerializeToUtf8Bytes(document).Length, JsonSerializer.SerializeToUtf8Bytes(document, JsonSerializerOptions.Web).Length);
        var operation = new TimelineFactReviewEvidence(fixture.Search.Freeze(snapshot), fixture.Db, new() { MaximumCatalogueBytes = max });
        var tools = operation.CreateConversation();
        tools.PrepareCurrentSource(snapshot, []);
        tools.NativeReviewInvocation = true;
        using var activity = new Activity("test").Start();
        var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => tools.fetch_fact_contexts([fixture.FactId]));
        AssertDiagnostic(error, "ReviewCatalogueBytes", consumed, requested, max, "bytes");
        Assert.Equal(59, tools.RemainingReads);
        Assert.Equal(before, JsonSerializer.Serialize(await fixture.Db.TimelineFacts.AsNoTracking().SingleAsync()));
        Assert.False(fixture.Db.ChangeTracker.HasChanges());
        Assert.Same(error, Record.Exception(operation.ThrowIfFailed));
        AssertSafeEvent(activity, "alpha");
    }

    [Fact]
    public async Task Fitting_isolated_search_still_emits_and_retains_fact()
    {
        await using var fixture = await DiagnosticFixture.CreateAsync("alpha");
        var tools = new TimelineFactIsolatedReconciliationTools(fixture.Db, fixture.Search);
        using var activity = new Activity("test").Start();
        var reply = JsonSerializer.SerializeToElement(await tools.Function.InvokeAsync(new AIFunctionArguments { ["query"] = "alpha" }));
        Assert.Equal("Available", reply.GetProperty("status").GetString());
        Assert.Contains(fixture.FactId, tools.Ids);
        Assert.Equal(1, tools.Successful);
        tools.RequireSuccess();
        Assert.Empty(activity.Events);
    }

    [Fact]
    public async Task Fitting_expansion_and_catalogue_still_deliver_evidence()
    {
        await using var fixture = await DiagnosticFixture.CreateAsync("alpha");
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(fixture.Db, fixture.Search);
        var operation = new TimelineFactReviewEvidence(fixture.Search.Freeze(snapshot), fixture.Db);
        var tools = operation.CreateConversation();
        tools.PrepareCurrentSource(snapshot, []);
        using var activity = new Activity("test").Start();
        var expansion = JsonSerializer.SerializeToElement(await tools.expand_current_source(0));
        Assert.Equal("Complete", expansion.GetProperty("Scope").GetString());
        tools.NativeReviewInvocation = true;
        var contexts = await tools.fetch_fact_contexts([fixture.FactId]);
        Assert.Equal(fixture.FactId, Assert.Single(contexts).Fact.Id);
        Assert.Equal(58, tools.RemainingReads);
        Assert.Empty(activity.Events);
    }

    [Fact]
    public async Task Oversized_atomic_planner_input_rejects_before_agent_or_storage_changes()
    {
        await using var fixture = await DiagnosticFixture.CreateAsync("alpha", "alpha " + new string('x', 120000));
        var before = JsonSerializer.Serialize(await fixture.Db.TimelineFacts.AsNoTracking().ToArrayAsync());
        var fake = new PlannerOfflineAgent();
        var planner = new TimelineFactReviewPlanner(fixture.Db, fixture.Scope, fixture.ActorId, false, new TimelineFactOptimizationAgent(fake));
        using var activity = new Activity("test").Start();
        var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => planner.PlanAsync());
        Assert.Equal("BudgetExceeded", error.Code);
        Assert.NotNull(error.Diagnostic);
        Assert.Equal("ReviewInputEstimate", error.Diagnostic!.Kind.ToString());
        Assert.Equal("estimated_units", error.Diagnostic.Unit);
        Assert.Equal(0, error.Diagnostic.Consumed);
        Assert.True(error.Diagnostic.Requested > error.Diagnostic.Limit);
        Assert.Equal(TimelineFactReviewOptions.AvailableInputTokens - TimelineFactReviewOptions.ContinuationReserveUnits, error.Diagnostic.Limit);
        Assert.Equal(0, fake.InitCalls);
        Assert.Equal(before, JsonSerializer.Serialize(await fixture.Db.TimelineFacts.AsNoTracking().ToArrayAsync()));
        Assert.False(fixture.Db.ChangeTracker.HasChanges());
        AssertSafeEvent(activity, "alpha");
    }

    [Fact]
    public async Task Planner_translates_unknown_input_limit_without_inventing_counters()
    {
        await using var fixture = await DiagnosticFixture.CreateAsync("alpha");
        var fake = new PlannerOfflineAgent { FailInput = true };
        var planner = new TimelineFactReviewPlanner(fixture.Db, fixture.Scope, fixture.ActorId, false, new TimelineFactOptimizationAgent(fake));
        using var activity = new Activity("test").Start();
        var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => planner.PlanAsync());
        Assert.Equal("BudgetExceeded", error.Code);
        Assert.NotNull(error.Diagnostic);
        Assert.Equal("ReviewInputLimitUnknown", error.Diagnostic!.Kind.ToString());
        Assert.Null(error.Diagnostic.Consumed);
        Assert.Null(error.Diagnostic.Requested);
        Assert.Null(error.Diagnostic.Limit);
        Assert.Equal("unknown", error.Diagnostic.Unit);
        Assert.Equal(1, fake.InitCalls);
        AssertSafeEvent(activity, "alpha");
    }

    [Fact]
    public async Task Fitting_planner_request_still_dispatches_and_returns_a_plan()
    {
        await using var fixture = await DiagnosticFixture.CreateAsync("alpha");
        var fake = new PlannerOfflineAgent();
        var planner = new TimelineFactReviewPlanner(fixture.Db, fixture.Scope, fixture.ActorId, false, new TimelineFactOptimizationAgent(fake));
        using var activity = new Activity("test").Start();
        var result = await planner.PlanAsync();
        Assert.NotNull(result);
        Assert.Equal(1, fake.InitCalls);
        Assert.Empty(activity.Events);
    }

    private sealed class PlannerOfflineAgent : ICustomAgent
    {
        public int InitCalls { get; private set; }
        public bool FailInput { get; init; }
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }
        public void Init(string name, string model, string instructions, List<AITool> tools) => InitCalls++;
        public Task<AgentResponse> RunAsync(string message) => throw new NotSupportedException();
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class
        {
            if (FailInput) throw new AgentInputBudgetException(AgentInputBudgetReason.InputLimit);
            var result = new ProjectTimeline.BusinessLogic.Agents.AgentModels.TimelineFactReviewResult();
            return Task.FromResult(new AgentResponse<T>(new AgentResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(result))), JsonSerializerOptions.Default));
        }
    }

    [Fact]
    public async Task Standalone_initial_envelope_overflow_reports_measured_characters()
    {
        await using var f = await DiagnosticFixture.CreateAsync("alpha");
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Scope.ProjectId, f.Scope.TimelineId), f.ActorId, false,
            new TimelineFactResearchOptions(maxTotalSerializedToolEvidenceChars: 1));
        var envelope = new { Status = "Available", Results = new[] { new { Query = "alpha", Facts = Array.Empty<object>(), Truncated = false } },
            RemainingSearchQueries = (int?)null, Truncated = false, Contexts = Array.Empty<object>(), OmittedEntryIds = Array.Empty<Guid>() };
        var expected = JsonSerializer.SerializeToElement(envelope).GetRawText().Length;
        var before = JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().ToArrayAsync());
        using var activity = new Activity("test").Start();
        var error = await Assert.ThrowsAsync<TimelineFactResearchException>(async () => await Assert.Single(tools.SearchFunctions)
            .InvokeAsync(new AIFunctionArguments { ["query"] = "alpha" }));
        Assert.Equal("BudgetExceeded", error.Code);
        AssertDiagnosticValue(tools.BudgetFailureDiagnostic, "StandaloneOutputChars", 0, expected, 1, "characters");
        Assert.Same(error, Assert.Throws<TimelineFactResearchException>(tools.ThrowIfBudgetExceeded));
        Assert.False(tools.HasEmittedFacts);
        Assert.Equal(before, JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().ToArrayAsync()));
        Assert.False(f.Db.ChangeTracker.HasChanges());
        AssertSafeEvent(activity, "alpha");
    }

    [Fact]
    public async Task Standalone_distinct_fact_limit_reports_exact_attempt_without_emission()
    {
        await using var f = await DiagnosticFixture.CreateAsync(string.Concat(Enumerable.Repeat("alpha ", 3000)));
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Scope.ProjectId, f.Scope.TimelineId), f.ActorId, false,
            new TimelineFactResearchOptions(maxDistinctFacts: 1));
        var before = JsonSerializer.Serialize((await f.Db.TimelineFacts.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id));
        using var activity = new Activity("test").Start();
        var marker = JsonSerializer.SerializeToElement(await Assert.Single(tools.SearchFunctions).InvokeAsync(new AIFunctionArguments { ["query"] = "alpha" }));
        Assert.Equal("{\"Status\":\"BudgetExceeded\"}", marker.GetRawText());
        AssertDiagnosticValue(tools.BudgetFailureDiagnostic, "StandaloneDistinctFacts", 1, 1, 1, "facts");
        Assert.False(tools.HasEmittedFacts);
        Assert.Equal(before, JsonSerializer.Serialize((await f.Db.TimelineFacts.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id)));
        Assert.False(f.Db.ChangeTracker.HasChanges());
        Assert.Throws<TimelineFactResearchException>(tools.ThrowIfBudgetExceeded);
        AssertSafeEvent(activity, "alpha");
    }

    [Theory]
    [InlineData(200)]
    [InlineData(3000)]
    public async Task Standalone_evidence_or_context_overflow_reports_first_failed_output_measurement(int limit)
    {
        await using var f = await DiagnosticFixture.CreateAsync("alpha " + new string('x', 1800));
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Scope.ProjectId, f.Scope.TimelineId), f.ActorId, false,
            new TimelineFactResearchOptions(maxTotalSerializedToolEvidenceChars: limit));
        var fact = await f.Db.TimelineFacts.AsNoTracking().SingleAsync();
        var entry = await f.Db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == fact.EntryId);
        var modelFact = new { fact.Id, fact.EntryId, EntryNumber = entry.EntryNumber, fact.Claim, fact.EntityKey,
            fact.EntityType, fact.SourceQuote, fact.SourceKind, fact.ClarificationEvidence };
        var contexts = limit == 200 ? Array.Empty<object>() : new object[] { new { EvidenceId = Guid.Empty, entry.EntryNumber,
            AnchorFactIds = new[] { fact.Id }, Text = entry.Title + "\n" + entry.Content,
            Truncated = false, EvidenceKind = "SeparateSourceEntryContextNotFactProof" } };
        var expectedEnvelope = new { Status = limit == 200 ? "Partial" : "Available",
            Results = new[] { new { Query = "alpha", Facts = new[] { modelFact }, Truncated = false } },
            RemainingSearchQueries = (int?)null, Truncated = limit == 200, Contexts = contexts,
            OmittedEntryIds = limit == 200 ? new[] { entry.Id } : Array.Empty<Guid>() };
        var expectedSize = JsonSerializer.SerializeToElement(expectedEnvelope).GetRawText().Length;
        var before = JsonSerializer.Serialize(fact);
        using var activity = new Activity("test").Start();
        var marker = JsonSerializer.SerializeToElement(await Assert.Single(tools.SearchFunctions).InvokeAsync(new AIFunctionArguments { ["query"] = "alpha" }));
        Assert.Equal("{\"Status\":\"BudgetExceeded\"}", marker.GetRawText());
        var diagnostic = tools.BudgetFailureDiagnostic;
        Assert.NotNull(diagnostic);
        Assert.Equal("StandaloneOutputChars", diagnostic!.Kind.ToString());
        Assert.Equal(0, diagnostic.Consumed);
        Assert.Equal(expectedSize, diagnostic.Requested);
        Assert.True(diagnostic.Requested > limit);
        Assert.Equal(limit, diagnostic.Limit);
        Assert.Equal("characters", diagnostic.Unit);
        Assert.False(tools.HasEmittedFacts);
        Assert.Equal(before, JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().SingleAsync()));
        Assert.False(f.Db.ChangeTracker.HasChanges());
        Assert.Throws<TimelineFactResearchException>(tools.ThrowIfBudgetExceeded);
        AssertSafeEvent(activity, "alpha");
    }

    [Fact]
    public async Task Standalone_hit_clipping_remains_nonterminal_and_emits_evidence()
    {
        await using var f = await DiagnosticFixture.CreateAsync("alpha", twoFacts: true);
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Scope.ProjectId, f.Scope.TimelineId), f.ActorId, false,
            new TimelineFactResearchOptions(maxHitsPerSearch: 1));
        using var activity = new Activity("test").Start();
        var reply = JsonSerializer.SerializeToElement(await Assert.Single(tools.SearchFunctions).InvokeAsync(new AIFunctionArguments { ["query"] = "alpha" }));
        Assert.Equal("Partial", reply.GetProperty("Status").GetString());
        Assert.True(reply.GetProperty("Truncated").GetBoolean());
        Assert.Single(reply.GetProperty("Results")[0].GetProperty("Facts").EnumerateArray());
        Assert.True(tools.HasEmittedFacts);
        var ledger = await tools.ValidateLedgerAsync();
        Assert.Single(ledger.Facts);
        Assert.True(ledger.Truncated);
        Assert.Empty(activity.Events);
    }

    [Fact]
    public async Task Search_agent_translates_attempt_budget_and_preserves_metadata_once()
    {
        await using var f = await DiagnosticFixture.CreateAsync("alpha");
        var fake = new ExhaustSearchAgent();
        var agent = new SearchEntriesAgent(f.Db, new(f.Scope.ProjectId, f.Scope.TimelineId), f.ActorId, false, () => fake);
        var before = JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().ToArrayAsync());
        using var activity = new Activity("test").Start();
        var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(() => agent.RunAsync("alpha"));
        Assert.Equal("BudgetExceeded", error.Code);
        AssertDiagnostic(error, "StandaloneSearchAttempts", 4, 1, 4, "attempts");
        Assert.Equal(5, fake.Attempts);
        Assert.Equal(before, JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().ToArrayAsync()));
        Assert.False(f.Db.ChangeTracker.HasChanges());
        AssertSafeEvent(activity, "alpha");
    }

    private sealed class ExhaustSearchAgent : ICustomAgent
    {
        private AIFunction function = null!;
        public int Attempts { get; private set; }
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }
        public void Init(string name, string model, string instructions, List<AITool> tools) => function = Assert.IsAssignableFrom<AIFunction>(Assert.Single(tools));
        public Task<AgentResponse> RunAsync(string message) => throw new NotSupportedException();
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => throw new NotSupportedException();
        public async Task<AgentResponse<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
        {
            for (var i = 0; i < 4; i++)
            {
                Attempts++;
                Assert.NotNull(await Record.ExceptionAsync(async () => await function.InvokeAsync(new AIFunctionArguments { ["query"] = 42 }, ct)));
            }
            Attempts++;
            var marker = JsonSerializer.SerializeToElement(await function.InvokeAsync(new AIFunctionArguments { ["query"] = 42 }, ct));
            Assert.Equal("{\"Status\":\"BudgetExceeded\"}", marker.GetRawText());
            throw new InvalidOperationException("Offline agent stopped.");
        }
    }

    private static void AssertDiagnosticValue(TimelineFactBudgetDiagnostic? diagnostic, string kind, long consumed, long requested, long limit, string unit)
    {
        Assert.NotNull(diagnostic);
        Assert.Equal(kind, diagnostic!.Kind.ToString());
        Assert.Equal(consumed, diagnostic.Consumed);
        Assert.Equal(requested, diagnostic.Requested);
        Assert.Equal(limit, diagnostic.Limit);
        Assert.Equal(unit, diagnostic.Unit);
    }

    private static void AssertSafeEvent(Activity activity, string forbidden)
    {
        var evt = Assert.Single(activity.Events);
        Assert.Equal("budget.exceeded", evt.Name);
        Assert.DoesNotContain(evt.Tags, tag => tag.Value?.ToString()?.Contains(forbidden, StringComparison.OrdinalIgnoreCase) == true);
    }

    private sealed class DiagnosticFixture : IAsyncDisposable
    {
        public required ProjectTimelineDbContext Db { get; init; }
        public required TimelineFactSearch Search { get; init; }
        public required Guid FactId { get; init; }
        public required TimelineFactScope Scope { get; init; }
        public required Guid ActorId { get; init; }
        public static async Task<DiagnosticFixture> CreateAsync(string historicalText, string? currentText = null, bool twoFacts = false)
        {
            var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            var actor = new User { Email = "fixture@example.test", DisplayName = "test", PasswordHash = "test" };
            var project = new Project { Code = "P", Name = "P", OwnerId = actor.Id };
            var timeline = new Timeline { Code = "T", Name = "T", ProjectId = project.Id };
            var historical = new TimelineEntry { TimelineId = timeline.Id, AuthorId = actor.Id, EntryNumber = 1, Title = "title", Content = historicalText };
            db.AddRange(actor, project, timeline, historical);
            await db.SaveChangesAsync();
            var service = new TimelineFactService(db);
            var candidates = twoFacts || historicalText.Length > 10000
                ? new[] { new TimelineFactCandidate("alpha", "alpha", "Person", historicalText), new TimelineFactCandidate("alpha", "alpha2", "Person", historicalText) }
                : new[] { new TimelineFactCandidate("alpha", "alpha", "Person", historicalText) };
            var proposal = await service.PrepareAsync(new(project.Id, timeline.Id, historical.Id), actor.Id, false, timeline.FactRevision,
                new(candidates, [], []));
            await service.AcceptAsync(new(project.Id, timeline.Id, historical.Id), proposal.Id, actor.Id, false);
            var factId = await db.TimelineFacts.Select(x => x.Id).FirstAsync();
            var source = new TimelineEntry { TimelineId = timeline.Id, AuthorId = actor.Id, EntryNumber = 2, Title = "title", Content = currentText ?? "alpha " + new string('y', 1800) };
            db.Add(source); await db.SaveChangesAsync();
            var scope = new TimelineFactScope(project.Id, timeline.Id, source.Id);
            return new DiagnosticFixture { Db = db, Search = new(db, scope, actor.Id, false), FactId = factId, Scope = scope, ActorId = actor.Id };
        }
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private static void AssertDiagnostic(Exception error, string kind, long consumed, long requested, long limit, string unit)
    {
        var diagnostic = error.GetType().GetProperty("Diagnostic")?.GetValue(error);
        Assert.NotNull(diagnostic);
        var type = diagnostic!.GetType();
        Assert.Equal(kind, type.GetProperty("Kind")!.GetValue(diagnostic)!.ToString());
        Assert.Equal(consumed, Convert.ToInt64(type.GetProperty("Consumed")!.GetValue(diagnostic)));
        Assert.Equal(requested, Convert.ToInt64(type.GetProperty("Requested")!.GetValue(diagnostic)));
        Assert.Equal(limit, Convert.ToInt64(type.GetProperty("Limit")!.GetValue(diagnostic)));
        Assert.Equal(unit, type.GetProperty("Unit")!.GetValue(diagnostic));
    }
}
