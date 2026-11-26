using System.Reflection;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests strict conflict selections and the budget, proof, and failure boundaries of native adjudication.</summary>
public sealed class TimelineFactReviewAdjudicationTests
{
    /// <summary>Locates internal static properties and helpers exposed to the fixture through reflection.</summary>
    internal const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

    /// <summary>Locates internal instance methods used by the fixture.</summary>
    internal const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>A complete selection of two alternatives and one intent in the expected wire shape.</summary>
    internal const string Valid = """
        {"components":[{"id":"c1","outcome":"Resolved","alternatives":[{"id":"a1","decision":"Keep"},{"id":"a2","decision":"Reject"}],"intents":[{"id":"i1","decision":"Apply"}]}]}
        """;

    /// <summary>Resolves a business logic type and checks that it remains nonpublic.</summary>
    internal static Type Internal(string name)
    {
        var type = typeof(TimelineFactReviewPlanner).Assembly.GetType("ProjectTimeline.BusinessLogic." + name);
        Assert.NotNull(type);
        Assert.False(type.IsPublic);
        return type;
    }

    /// <summary>Constructs the derived selection contract for one component with the supplied or default alternative IDs.</summary>
    internal static object Contract(string[]? alternatives = null)
    {
        var expected = Internal("TimelineFactReviewExpectedSelection");
        var items = Array.CreateInstance(expected, 1);
        items.SetValue(Activator.CreateInstance(expected, ["c1", alternatives ?? ["a1", "a2"], new[] { "i1" }]), 0);
        return Activator.CreateInstance(Internal("TimelineFactReviewSelectionContract"), [items])!;
    }

    /// <summary>Invokes a nonpublic instance method and propagates its original exception for assertions.</summary>
    internal static object Call(object target, string name, params object?[] arguments)
    {
        var method = target.GetType().GetMethod(name, Instance);
        Assert.NotNull(method);
        try { return method.Invoke(target, arguments)!; }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }

    /// <summary>Parses typed selections and checks that a decision to reject differs from deferring the component.</summary>
    [Theory]
    [InlineData("Resolved", "Keep", "Apply")]
    [InlineData("Resolved", "Reject", "Reject")]
    [InlineData("Unresolved", "Defer", "Defer")]
    public void Selection_is_typed_and_distinguishes_explicit_rejection_from_valid_unresolved(string outcome, string alternative, string intent)
    {
        var contract = Contract();
        var text = Valid.Replace("Resolved", outcome).Replace("Keep", alternative).Replace("Apply", intent);
        var result = Call(contract, "Parse", text);
        Assert.Equal("TimelineFactReviewSelectionResponse", result.GetType().Name);
        var output = JsonSerializer.SerializeToElement(result, (JsonSerializerOptions)Internal("TimelineFactReviewSelectionContract")
            .GetProperty("Json", Static)!.GetValue(null)!);
        Assert.Equal(outcome, output.GetProperty("components")[0].GetProperty("outcome").GetString());
        Assert.Equal(alternative, output.GetProperty("components")[0].GetProperty("alternatives")[0].GetProperty("decision").GetString());
        Assert.Equal(intent, output.GetProperty("components")[0].GetProperty("intents")[0].GetProperty("decision").GetString());
    }

    /// <summary>Supplies malformed wire shapes, invalid identifiers and decisions, and requests beyond the contract bounds.</summary>
    public static IEnumerable<object[]> InvalidShapes()
    {
        foreach (var text in new[]
        {
            "null", "[]", "{}", "{\"components\":null}", "{\"components\":[]}",
            "{\"components\":[],\"components\":[]}",
            Valid.Replace("\"components\"", "\"Components\""),
            Valid.Replace("\"outcome\":\"Resolved\",", ""),
            Valid.Replace("\"Resolved\"", "null"), Valid.Replace("\"Resolved\"", "0"),
            Valid.Replace("\"Resolved\"", "\"resolved\""), Valid.Replace("\"Keep\"", "\"keep\""),
            Valid.Replace("\"Keep\"", "\"Apply\""), Valid.Replace("\"Apply\"", "\"Keep\""),
            Valid.Replace("\"id\":\"c1\"", "\"id\":\"c1\",\"id\":\"c1\""),
            Valid.Replace("\"id\":\"a1\"", "\"id\":\"a1\",\"id\":\"a1\""),
            Valid.Replace("\"id\":\"i1\"", "\"id\":null"),
            Valid.Replace("\"id\":\"i1\"", "\"ID\":\"i1\""),
            Valid.Replace("\"decision\":\"Apply\"", "\"decision\":\"Apply\",\"reason\":\"PRIVATE\""),
            Valid.Replace("{\"id\":\"a2\",\"decision\":\"Reject\"}", "null"),
            Valid.Replace("\"alternatives\":[", "\"alternatives\":{\"PRIVATE\":["),
            Valid.Replace("\"c1\"", "\"unknown\""), Valid.Replace("\"a2\"", "\"a1\""),
            Valid.Replace("\"a2\"", "\"unknown\""), Valid.Replace("\"i1\"", "\"unknown\""),
            Valid.Replace(",{\"id\":\"a2\",\"decision\":\"Reject\"}", ""),
            Valid.Replace("[{\"id\":\"i1\",\"decision\":\"Apply\"}]", "[]"),
            "{\"components\":" + new string('[', 20) + "0" + new string(']', 20) + "}",
            "```json\n" + Valid + "\n```", Valid + "{}", Valid + new string(' ', 524289),
            "{\"components\":[" + string.Join(',', Enumerable.Repeat("{}", 51)) + "]}",
            Valid.Replace("\"a1\"", "\"" + new string('a', 65) + "\""),
            Valid.Replace("\"a1\"", "\"a:1\""),
            Valid.Replace("\"decision\":\"Keep\"", "\"decision\":\"Keep\",\"decision\":\"Reject\""),
            Valid.Replace("\"id\":\"i1\"", "\"id\":\"i1\",\"id\":\"i1\""),
            Valid.Replace("\"intents\":[", "\"intents\":null,\"PRIVATE\":["),
            Valid.Replace("[{\"id\":\"i1\",\"decision\":\"Apply\"}]", "[{\"id\":\"i1\",\"decision\":\"Apply\"},{\"id\":\"i1\",\"decision\":\"Reject\"}]"),
            Valid.Replace("[{\"id\":\"i1\",\"decision\":\"Apply\"}]", "[" + string.Join(',', Enumerable.Repeat("{}", 51)) + "]"),
            Valid.Replace("[{\"id\":\"a1\",\"decision\":\"Keep\"},{\"id\":\"a2\",\"decision\":\"Reject\"}]", "[" + string.Join(',', Enumerable.Repeat("{}", 201)) + "]"),
            "{\"components\":[" + Valid[15..^2] + "," + Valid[15..^2] + "]}"
        }) yield return [text];
    }

    /// <summary>Checks that invalid selections fail with a safe conflict rather than being interpreted as a decision.</summary>
    [Theory]
    [MemberData(nameof(InvalidShapes))]
    public void Malformed_or_inexact_selection_is_never_implicit_rejection_or_semantic_unresolved(string text)
    {
        var error = Assert.Throws<TimelineFactConflictException>(() => Call(Contract(), "Parse", text));
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("PRIVATE", error.ToString());
    }

    /// <summary>Captures native HTTP requests and returns test-selected JSON replies.</summary>
    private sealed class SelectionHttp(Func<JsonElement, Task<string>> reply) : HttpMessageHandler
    {
        /// <summary>Detached copies of requests in arrival order.</summary>
        public List<JsonElement> Requests { get; } = [];

        /// <summary>Captures the request body before passing it to the scripted reply.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement.Clone();
            Requests.Add(body);
            return new(HttpStatusCode.OK) { Content = new StringContent(await reply(body), Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Builds either a final completion with usage figures or an unexpected tool call for rejection tests.</summary>
    private static string Completion(string text, bool tool = false) => tool ? """
        {"id":"offline","model":"gpt-4o-mini","created":0,"choices":[{"index":0,"finish_reason":"tool_calls","message":{"role":"assistant","content":null,"tool_calls":[{"id":"c","type":"function","function":{"name":"unexpected","arguments":"{}"}}]}}]}
        """ : JsonSerializer.Serialize(new { id = "offline", model = "gpt-4o-mini", created = 0,
            choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = text } } },
            usage = new { prompt_tokens = 7, completion_tokens = 3, total_tokens = 10 } });

    /// <summary>Extracts the structured input from the last user message in the native request.</summary>
    private static JsonElement Envelope(JsonElement body) => JsonDocument.Parse(body.GetProperty("messages").EnumerateArray()
        .Last(x => x.GetProperty("role").GetString() == "user").GetProperty("content").GetString()!).RootElement.Clone();

    /// <summary>Replies for the exact IDs in the request by selecting the first choices or deferring all of them.</summary>
    private static string Selected(JsonElement body, bool unresolved = false)
    {
        var expected = Envelope(body).GetProperty("expected_selection");
        return JsonSerializer.Serialize(new { components = expected.EnumerateArray().Select(c => new {
            id = c.GetProperty("Id").GetString(), outcome = unresolved ? "Unresolved" : "Resolved",
            alternatives = c.GetProperty("AlternativeIds").EnumerateArray().Select((id, i) => new { id = id.GetString(), decision = unresolved ? "Defer" : i == 0 ? "Keep" : "Reject" }),
            intents = c.GetProperty("IntentIds").EnumerateArray().Select((id, i) => new { id = id.GetString(), decision = unresolved ? "Defer" : i == 0 ? "Apply" : "Reject" }) }) });
    }

    /// <summary>Creates the same request counter used by fact review.</summary>
    private static IAgentRequestTokenCounter Counter() => (IAgentRequestTokenCounter)Activator.CreateInstance(Internal("TimelineFactReviewRequestCounter"), nonPublic: true)!;

    /// <summary>Starts the fixture's shared execution budget with the supplied input counter.</summary>
    private static AgentExecutionBudget Budget(IAgentRequestTokenCounter counter, CancellationToken ct = default) =>
        AgentExecutionBudget.Start(new(32, 4096, TimeSpan.FromMinutes(5)) { InputBudget = AgentModelPolicy.InputBudget() with { Counter = counter } }, ct);

    /// <summary>Spends provider calls through the tracked client so counters and usage reflect real harness reservations.</summary>
    private static async Task Consume(CustomOpenAIClient client, AgentExecutionBudget budget, int count)
    {
        var leaf = (IChatClient)typeof(CustomOpenAIClient).GetMethod("GetTrackedChatClient", Instance)!.Invoke(client, ["gpt-4o-mini"])!;
        for (var i = 0; i < count; i++) await leaf.GetResponseAsync([new(ChatRole.User, "{}")], cancellationToken: budget.Token);
    }

    /// <summary>Invokes internal adjudication with the captured evidence, trusted questions, and shared execution budget.</summary>
    private static async Task<object> Adjudicate(object assembly, TimelineFactReviewSnapshot snapshot, TimelineFactReviewEvidence evidence,
        TimelineFactOptimizationAgent agent, IAgentRequestTokenCounter counter, AgentExecutionBudget budget, CancellationToken ct = default)
    {
        var type = Internal("TimelineFactReviewConflictAdjudicator");
        var method = type.GetMethod("AdjudicateAsync", Static);
        Assert.NotNull(method);
        Task task;
        try { task = (Task)method.Invoke(null, [assembly, snapshot, evidence, agent, counter, budget, snapshot.Questions, ct])!; }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    /// <summary>Varies remaining provider calls and checks attempted components, retained decisions, and scoped evidence.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task Optional_native_components_share_actual_budget_and_preserve_earlier_resolutions(int headroom, bool unresolved)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var (assembly, snapshot) = await TimelineFactReviewConflictTests.TwoComponents(f);
        var counter = Counter(); using var budget = Budget(counter); using var usage = AgentCostSession.Start();
        using var handler = new SelectionHttp(body => Task.FromResult(Completion(Envelope(body).TryGetProperty("expected_selection", out _) ? Selected(body, unresolved) : "{}")));
        using var http = new HttpClient(handler);
        var client = CustomOpenAIClient.CreateReviewClient("offline-fake", http);
        // Leave only the requested number of calls for optional component adjudication.
        await Consume(client, budget, 32 - headroom);
        var evidence = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db, cancellationToken: budget.Token);
        var result = await Adjudicate(assembly, snapshot, evidence, new(new LocalCustomHarnessAgent(client)), counter, budget);
        var draft = (TimelineFactDraft)TimelineFactReviewAssemblyTests.Property(result, "Draft");
        var resolved = unresolved ? 0 : headroom;
        Assert.Equal(1 + resolved, draft.Additions.Count); Assert.Equal(1 + resolved, draft.Invalidations.Count);
        Assert.Equal((2 - resolved) * 4, draft.Questions.Count);
        Assert.Equal(32, budget.ProviderCallCount); Assert.Equal(32, handler.Requests.Count); Assert.Equal(32, usage.GetSnapshot().Totals.CallCount);
        Assert.Equal(60 - headroom, evidence.RemainingReads);
        var attempts = handler.Requests.Skip(32 - headroom).Select(Envelope).ToArray();
        foreach (var attempt in attempts)
        {
            var data = attempt.GetProperty("evidence");
            Assert.Single(data.GetProperty("allowed_target_ids").EnumerateArray());
            Assert.All(data.GetProperty("seed_contexts").EnumerateArray(), context => {
                Assert.Equal("Complete", context.GetProperty("Scope").GetString());
                Assert.All(context.GetProperty("Passages").EnumerateArray(), span => Assert.NotNull(span.GetProperty("Text").GetString())); });
            Assert.All(data.GetProperty("current_source").GetProperty("passages").EnumerateArray(), span => Assert.NotNull(span.GetProperty("Text").GetString()));
            Assert.DoesNotContain("previous_proposal", attempt.GetRawText());
            Assert.DoesNotContain("unaffected", attempt.GetRawText());
        }
    }

    /// <summary>Injects failures into the first adjudication attempt and checks that there is no retry or question-only recovery.</summary>
    [Theory]
    [InlineData("json")]
    [InlineData("tool")]
    [InlineData("provider")]
    [InlineData("read")]
    [InlineData("cancel")]
    [InlineData("deadline")]
    [InlineData("relational")]
    public async Task Attempted_technical_faults_never_return_partial_questions_or_retry(string fault)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var (assembly, snapshot) = await TimelineFactReviewConflictTests.TwoComponents(f);
        var counter = Counter(); using var cancellation = new CancellationTokenSource(); using var budget = Budget(counter, cancellation.Token);
        var evidence = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db, cancellationToken: budget.Token);
        var attempts = 0;
        using var handler = new SelectionHttp(async body => {
            attempts++;
            if (fault == "provider") throw new HttpRequestException("offline provider failure");
            if (fault == "cancel") cancellation.Cancel();
            if (fault == "deadline") ((CancellationTokenSource)typeof(AgentExecutionBudget).GetField("deadline", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(budget)!).Cancel();
            if (fault == "read") { try { await evidence.CreateConversation().fetch_facts([Guid.Empty, Guid.Empty]); } catch (ArgumentException) { } }
            return Completion(fault == "json" ? "not JSON" : fault == "relational" ? Selected(body, true).Replace("Unresolved", "Resolved") : Selected(body), fault == "tool");
        });
        using var http = new HttpClient(handler);
        var error = await Record.ExceptionAsync(() => Adjudicate(assembly, snapshot, evidence,
            new(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("offline-fake", http))), counter, budget));
        Assert.NotNull(error); Assert.Equal(1, attempts); Assert.Equal(1, budget.ProviderCallCount);
        Assert.Equal(59 - (fault == "read" ? 1 : 0), evidence.RemainingReads);
    }

    /// <summary>Checks for existing faults and invalid input even when there are no provider calls left to spend.</summary>
    [Theory]
    [InlineData("sticky")]
    [InlineData("cancel")]
    [InlineData("invalidBase")]
    public async Task Zero_headroom_does_not_mask_prior_failure_cancellation_or_invalid_originals(string fault)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var (assembly, snapshot) = await TimelineFactReviewConflictTests.TwoComponents(f);
        var counter = Counter(); using var cancellation = new CancellationTokenSource(); using var budget = Budget(counter, cancellation.Token);
        using var handler = new SelectionHttp(_ => Task.FromResult(Completion("{}"))); using var http = new HttpClient(handler);
        var client = CustomOpenAIClient.CreateReviewClient("offline-fake", http); await Consume(client, budget, 32);
        var evidence = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db, cancellationToken: budget.Token);
        if (fault == "sticky") { try { await evidence.CreateConversation().fetch_facts([Guid.Empty, Guid.Empty]); } catch (ArgumentException) { } }
        if (fault == "cancel") cancellation.Cancel();
        if (fault == "invalidBase")
        {
            var draft = (TimelineFactDraft)TimelineFactReviewAssemblyTests.Property(assembly, "Draft");
            assembly = Activator.CreateInstance(assembly.GetType(), [draft with { Additions = [] }, TimelineFactReviewAssemblyTests.Property(assembly, "Assessments"),
                TimelineFactReviewAssemblyTests.Property(assembly, "Conflicts"), TimelineFactReviewAssemblyTests.Property(assembly, "Bindings")])!;
        }
        var error = await Record.ExceptionAsync(() => Adjudicate(assembly, snapshot, evidence, new(new LocalCustomHarnessAgent(client)), counter, budget));
        if (fault == "sticky") Assert.IsAssignableFrom<ArgumentException>(error);
        else if (fault == "cancel") Assert.IsAssignableFrom<OperationCanceledException>(error);
        else Assert.IsType<TimelineFactConflictException>(error);
        Assert.Equal(32, handler.Requests.Count); Assert.Equal(32, budget.ProviderCallCount);
    }

    /// <summary>Checks that input admission or seed activation failure occurs before transport and cannot be converted into questions.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Attempted_input_admission_or_seed_activation_failure_has_zero_sends_and_no_question_fallback(bool activation)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        if (!activation) { f.Entry.Content += new string('x', 180000); await f.Db.SaveChangesAsync(); }
        var target = await f.AcceptAsync("Alice owns delivery.", "alice"); await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var batches = new List<object>();
        for (var i = 0; i < 2; i++)
        {
            var tools = TimelineFactReviewAssemblyTests.Conversation(f, snapshot);
            await (Task)Call(tools, "PrepareSeedContextsAsync", snapshot.Facts);
            await (Task)Call(tools, "ActivateSeedsAsync");
            var addition = TimelineFactReviewConflictTests.Addition("choice" + i);
            batches.Add(TimelineFactReviewAssemblyTests.Batch(i, tools, new() { Additions = [addition], Invalidations = [new(target.Id, "intent", 0)],
                InvalidationAssessments = [TimelineFactReviewConflictTests.Proof(target, addition, 0)] }));
        }
        var assembly = await TimelineFactReviewAssemblyTests.AssembleObject(f, snapshot, batches.ToArray());
        var counter = Counter(); using var budget = Budget(counter); using var usage = AgentCostSession.Start();
        var evidence = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db, cancellationToken: budget.Token);
        if (activation) for (var i = 0; i < 60; i++) await evidence.CreateConversation().fetch_facts([]);
        using var handler = new SelectionHttp(body => Task.FromResult(Completion(Selected(body)))); using var http = new HttpClient(handler);
        var error = await Record.ExceptionAsync(() => Adjudicate(assembly, snapshot, evidence,
            new(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("offline-fake", http))), counter, budget));
        if (activation) { Assert.IsType<TimelineFactBudgetExceededException>(error); Assert.Same(error, Record.Exception(evidence.ThrowIfFailed)); }
        else
        {
            Assert.True(error is AgentInputBudgetException or TimelineFactConflictException);
            Assert.True((long)counter.GetType().GetProperty("LastInputCost", Instance)!.GetValue(counter)! + 12288 > 922000);
        }
        Assert.Empty(handler.Requests); Assert.Equal(0, budget.ProviderCallCount); Assert.Equal(0, usage.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks that the adjudication request contains its own complete historical answer context for both targets.</summary>
    [Fact]
    public async Task Own_complete_shared_historical_answer_scope_resolves_literal_references_without_inherited_proof()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var service = new TimelineFactService(f.Db);
        var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([new("old A", "a", "Requirement", "actual historical answer", "Clarification"), new("old B", "b", "Requirement", "actual historical answer", "Clarification")],
                [], [new("historical identity?", "actual historical answer")]));
        await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false);
        var facts = await f.Db.TimelineFacts.ToArrayAsync(); await f.NewSourceAsync();
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var batches = new List<object>();
        for (var i = 0; i < 2; i++)
        {
            var tools = TimelineFactReviewAssemblyTests.Conversation(f, snapshot); await tools.fetch_fact_contexts(facts.Select(x => x.Id).ToArray());
            var a = TimelineFactReviewConflictTests.Addition("replacement" + i);
            batches.Add(TimelineFactReviewAssemblyTests.Batch(i, tools, new() { Additions = [a], Invalidations = facts.Select(x => new TimelineFactRetraction(x.Id, "intent", 0)).ToList(),
                InvalidationAssessments = facts.Select(x => TimelineFactReviewConflictTests.Proof(x, a, 0)).ToList() }));
        }
        var assembly = await TimelineFactReviewAssemblyTests.AssembleObject(f, snapshot, batches.ToArray());
        var counter = Counter(); using var budget = Budget(counter);
        using var handler = new SelectionHttp(body => Task.FromResult(Completion(Selected(body)))); using var http = new HttpClient(handler);
        await Adjudicate(assembly, snapshot, new(f.Search.Freeze(snapshot), f.Db), new(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("offline-fake", http))), counter, budget);
        var contexts = Envelope(Assert.Single(handler.Requests)).GetProperty("evidence").GetProperty("seed_contexts");
        Assert.Equal(2, contexts.GetArrayLength());
        Assert.All(contexts.EnumerateArray(), x => Assert.Equal("Complete", x.GetProperty("Scope").GetString()));
        Assert.Contains("actual historical answer", contexts.GetRawText());
    }

    /// <summary>Injects a callback just before configuring the native agent, after the request was measured.</summary>
    private sealed class BeforeRun(LocalCustomHarnessAgent inner, Action before) : ICustomAgent
    {
        /// <summary>Accepts subscriptions without forwarding events from the inner agent.</summary>
        public event EventHandler<ProjectTimeline.BusinessLogic.Agents.Models.FunctionCallEventArgs>? FunctionCalled { add { } remove { } }

        /// <summary>Runs the injected callback and then initializes the native agent with the original arguments.</summary>
        public void Init(string name, string model, string instructions, List<AITool> tools)
        {
            before();
            inner.Init(name, model, instructions, tools);
        }

        /// <summary>Rejects untyped dispatch in this fixture.</summary>
        public Task<Microsoft.Agents.AI.AgentResponse> RunAsync(string message) => throw new NotSupportedException();

        /// <summary>Rejects typed dispatch without structured run options.</summary>
        public Task<Microsoft.Agents.AI.AgentResponse<T>> RunAsync<T>(string message) where T : class => throw new NotSupportedException();

        /// <summary>Forwards the structured dispatch to the native agent.</summary>
        public Task<Microsoft.Agents.AI.AgentResponse<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
            => inner.RunAsync<T>(message, options, ct);
    }

    /// <summary>Exhausts the budget between measurement and dispatch and checks that the later reservation fails rather than deferring.</summary>
    [Fact]
    public async Task Exhaustion_after_successful_measurement_is_a_reservation_failure_not_deferral()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var (assembly, snapshot) = await TimelineFactReviewConflictTests.TwoComponents(f);
        var counter = Counter(); using var budget = Budget(counter); using var usage = AgentCostSession.Start();
        using var handler = new SelectionHttp(_ => Task.FromResult(Completion("{}"))); using var http = new HttpClient(handler);
        var client = CustomOpenAIClient.CreateReviewClient("offline-fake", http);
        var evidence = new TimelineFactReviewEvidence(f.Search.Freeze(snapshot), f.Db, cancellationToken: budget.Token);
        var agent = new TimelineFactOptimizationAgent(new BeforeRun(new(client), () => Task.Run(() => Consume(client, budget, 32)).GetAwaiter().GetResult()));
        var error = await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => Adjudicate(assembly, snapshot, evidence, agent, counter, budget));
        Assert.Equal(AgentExecutionBudgetReason.ProviderCallLimit, error.Reason);
        Assert.Equal(32, budget.ProviderCallCount); Assert.Equal(32, handler.Requests.Count); Assert.Equal(32, usage.GetSnapshot().Totals.CallCount);
        Assert.Equal(59, evidence.RemainingReads);
    }

    /// <summary>Checks the native request for literal modeled quotes and the scoped durable input relationship despite canonicalization in the draft.</summary>
    [Fact]
    public async Task Original_modeled_quote_and_scoped_durable_input_are_sent_instead_of_canonical_substitution()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var target = await f.AcceptAsync("Alice owns delivery.", "alice"); await f.NewSourceAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search);
        var input = snapshot.Generation!.Candidates[0];
        var modeled = input.Candidate with { SourceQuote = "Alice owns" };
        var tools = TimelineFactReviewAssemblyTests.Conversation(f, snapshot); await tools.fetch_fact_contexts([target.Id]);
        // A second original intent competes in the same untouched canonical draft without inventing an input mapping.
        var other = modeled with { EntityKey = "competing" };
        var second = TimelineFactReviewAssemblyTests.Conversation(f, snapshot); await second.fetch_fact_contexts([target.Id]);
        var assembly = await TimelineFactReviewAssemblyTests.AssembleObject(f, snapshot, [TimelineFactReviewAssemblyTests.Batch(0, tools, new() { Additions = [modeled],
            Invalidations = [new(target.Id, "first", 0)], InvalidationAssessments = [TimelineFactReviewConflictTests.Proof(target, modeled, 0)] }, snapshot.Generation.Candidates),
            TimelineFactReviewAssemblyTests.Batch(1, second, new() { Additions = [other], Invalidations = [new(target.Id, "second", 0)],
                InvalidationAssessments = [TimelineFactReviewConflictTests.Proof(target, other, 0)] })]);
        Assert.Equal(input.Candidate.SourceQuote, ((TimelineFactDraft)TimelineFactReviewAssemblyTests.Property(assembly, "Draft")).Additions[0].SourceQuote);
        var counter = Counter(); using var budget = Budget(counter);
        using var handler = new SelectionHttp(body => Task.FromResult(Completion(Selected(body)))) ; using var http = new HttpClient(handler);
        await Adjudicate(assembly, snapshot, new(f.Search.Freeze(snapshot), f.Db), new(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("offline-fake", http))), counter, budget);
        var data = Envelope(Assert.Single(handler.Requests)).GetProperty("evidence");
        Assert.Equal("Alice owns", data.GetProperty("alternatives")[0].GetProperty("Addition").GetProperty("SourceQuote").GetString());
        Assert.Equal("Alice owns", data.GetProperty("intents")[0].GetProperty("Assessment").GetProperty("ReplacementQuote").GetString());
        Assert.Equal("LiteralEvidenceOverlapOnly", Assert.Single(data.GetProperty("current_source").GetProperty("scope_related_inputs").EnumerateArray()).GetProperty("relationship").GetString());
    }

    /// <summary>Walks the wire schema to verify closed required objects, bounded arrays, and only enums or bounded IDs.</summary>
    [Fact]
    public void Selection_wire_schema_is_closed_required_and_has_no_unbounded_arrays_or_free_text()
    {
        var schema = (JsonElement)Internal("TimelineFactReviewSelectionContract").GetProperty("Schema", Static)!.GetValue(null)!;
        Check(schema);
        static void Check(JsonElement node)
        {
            switch (node.GetProperty("type").GetString())
            {
                case "object":
                    Assert.False(node.GetProperty("additionalProperties").GetBoolean());
                    var properties = node.GetProperty("properties").EnumerateObject().ToArray();
                    Assert.Equal(properties.Select(x => x.Name).Order(), node.GetProperty("required").EnumerateArray().Select(x => x.GetString()).Order());
                    foreach (var property in properties) Check(property.Value);
                    break;
                case "array":
                    Assert.Equal(1, node.GetProperty("minItems").GetInt32());
                    Assert.InRange(node.GetProperty("maxItems").GetInt32(), 1, 200);
                    Check(node.GetProperty("items"));
                    break;
                case "string":
                    if (!node.TryGetProperty("enum", out _)) Assert.Equal(64, node.GetProperty("maxLength").GetInt32());
                    break;
                default: Assert.Fail("Selection schema must contain only closed objects, bounded arrays, IDs and string enums."); break;
            }
        }
    }

    /// <summary>Checks that mutating caller-owned IDs does not affect the contract and that unsupported expected ID sets fail construction.</summary>
    [Fact]
    public void Expected_contract_is_owned_and_refuses_nonrepresentable_or_duplicate_identifiers()
    {
        var ids = new[] { "a1", "a2" };
        var contract = Contract(ids);
        ids[0] = "mutated";
        Call(contract, "Parse", Valid);
        foreach (var invalid in new[] { new[] { "a1", "a1" }, Array.Empty<string>(), new[] { "bad:id" },
            Enumerable.Range(0, 201).Select(i => "a" + i).ToArray() })
            Assert.IsType<TimelineFactConflictException>(Assert.Throws<TargetInvocationException>(() => Contract(invalid)).InnerException);
    }
}
