using System.Collections;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks request admission, token accounting, and scope isolation at the provider boundary.</summary>
[Collection(AgentTelemetryCollection.Name)]
public sealed class AgentInputBudgetTests
{
    /// <summary>Starts an input-budget scope with configurable limits and an optional explicit counter.</summary>
    private static AgentExecutionBudget Start(IAgentRequestTokenCounter? counter = null, int context = 10000,
        int output = 1000, int safety = 500, int calls = 4, CancellationToken ct = default, TimeSpan? timeout = null) =>
        AgentExecutionBudget.Start(new(calls, output, timeout ?? TimeSpan.FromSeconds(60))
        {
            InputBudget = new(context, safety) { Counter = counter ?? new AgentRequestTokenCounter() }
        }, ct);

    /// <summary>Wraps the fake with the real shared provider boundary to test admission without SDK option merging.</summary>
    private static IChatClient Boundary(IChatClient chat) => (IChatClient)typeof(CustomOpenAIClient)
        .GetMethod("GetTrackedChatClient", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(new CustomOpenAIClient(chat, true), ["offline"])!;

    /// <summary>Rejects an oversized first request before accounting or reserving a provider call.</summary>
    [Fact]
    public async Task First_request_overflow_is_rejected_before_provider_usage_or_call_reservation()
    {
        var chat = new Chat();
        var leaf = Boundary(chat);
        using var cost = AgentCostSession.Start();
        using var scope = Start();
        var error = await Assert.ThrowsAsync<AgentInputBudgetException>(() => leaf.GetResponseAsync(
            [new(ChatRole.User, "private evidence " + new string('x', 20000))]));
        Assert.Equal(AgentInputBudgetReason.InputLimit, error.Reason);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("private evidence", error.ToString());
        Assert.Equal(0, chat.Calls);
        Assert.Equal(0, scope.ProviderCallCount);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks that each supported input component contributes to the same admission limit.</summary>
    [Theory]
    [InlineData("instructions")]
    [InlineData("tools")]
    [InlineData("response-schema")]
    [InlineData("arguments")]
    [InlineData("results")]
    [InlineData("unicode")]
    [InlineData("protocol")]
    public async Task Every_request_component_can_exhaust_admission_before_forwarding(string field)
    {
        var payload = new string('x', 20000);
        var options = new ChatOptions();
        ChatMessage[] messages = [];
        switch (field)
        {
            case "instructions": options.Instructions = payload; break;
            case "tools": options.Tools = [AIFunctionFactory.Create(() => "ok", "lookup", payload)]; break;
            case "response-schema": options.ResponseFormat = ChatResponseFormat.ForJsonSchema(
                JsonSerializer.SerializeToElement(new { type = "object", description = payload })); break;
            case "arguments": messages = [new(ChatRole.Assistant,
                [new FunctionCallContent("id", "fn", new Dictionary<string, object?> { ["a"] = payload })])]; break;
            case "results": messages = [new(ChatRole.Tool, [new FunctionResultContent("id", payload)])]; break;
            case "unicode": messages = [new(ChatRole.User, string.Concat(Enumerable.Repeat("😀漢é", 2000)))]; break;
            case "protocol": messages = Enumerable.Range(0, 40).Select(_ => new ChatMessage(ChatRole.User, "")).ToArray(); break;
        }
        var chat = new Chat();
        using var cost = AgentCostSession.Start();
        using var scope = Start();
        var error = await Assert.ThrowsAsync<AgentInputBudgetException>(() => Boundary(chat).GetResponseAsync(messages, options));
        Assert.Equal(AgentInputBudgetReason.InputLimit, error.Reason);
        Assert.Equal(0, chat.Calls);
        Assert.Equal(0, scope.ProviderCallCount);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks that the generated schema is admitted and the typed result is returned after one recorded call.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Typed_agent_schema_is_admitted_without_changing_structured_output_or_usage(bool harness)
    {
        var chat = new Chat(_ => new(new ChatMessage(ChatRole.Assistant, "{\"Value\":\"ok\"}"))
        { Usage = new() { InputTokenCount = 2, OutputTokenCount = 1, TotalTokenCount = 3 } });
        ICustomAgent agent = harness ? new LocalCustomHarnessAgent(new CustomOpenAIClient(chat, true))
            : new LocalCustomAgent(new CustomOpenAIClient(chat, true));
        agent.Init("offline", "offline", "Return a result.", []);
        using var cost = AgentCostSession.Start();
        using var scope = Start(context: 80000);
        var result = await agent.RunAsync<AgentResearchExecutionTests.Result>("offline", CancellationToken.None);
        Assert.Equal("ok", result.Result.Value);
        Assert.Equal(1, chat.Calls);
        Assert.Equal(1, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks that the real SDK tool continuation is counted again before forwarding a large result.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actual_SDK_function_continuation_is_readmitted_and_large_result_never_forwarded(bool harness)
    {
        var tools = 0;
        var tool = AIFunctionFactory.Create(() => { tools++; return "private result " + new string('z', 30000); }, "lookup");
        var chat = new Chat(call => call == 1
            ? new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "lookup", new Dictionary<string, object?>())]))
            : Response());
        ICustomAgent agent = harness ? new LocalCustomHarnessAgent(new CustomOpenAIClient(chat, true))
            : new LocalCustomAgent(new CustomOpenAIClient(chat, true));
        agent.Init("offline", "offline", "Use the lookup tool.", [tool]);
        using var cost = AgentCostSession.Start();
        using var scope = Start(context: 80000);
        var error = await Assert.ThrowsAsync<AgentInputBudgetException>(() => agent.RunAsync("Find evidence", CancellationToken.None));
        Assert.Equal(AgentInputBudgetReason.InputLimit, error.Reason);
        Assert.DoesNotContain("private result", error.ToString());
        Assert.Equal(1, tools);
        Assert.Equal(1, chat.Calls);
        Assert.Equal(1, scope.ProviderCallCount);
        Assert.Equal(1, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Pins the exact reserved output and safety margin and checks that input is enumerated only once.</summary>
    [Fact]
    public async Task Fake_counter_reserves_output_and_safety_at_exact_boundary_and_materializes_once()
    {
        var chat = new Chat();
        var leaf = Boundary(chat);
        var counter = new Counter(8500);
        var options = new ChatOptions { MaxOutputTokens = 4000, Instructions = "kept" };
        var messages = new OnceMessages();
        using var scope = Start(counter);
        await leaf.GetResponseAsync(messages, options);
        Assert.Equal(1, messages.Enumerations);
        Assert.Same(counter.Messages, chat.Messages);
        Assert.Equal(1000, counter.Options!.MaxOutputTokens);
        Assert.Equal(4000, options.MaxOutputTokens);
        counter.Value++;
        await Assert.ThrowsAsync<AgentInputBudgetException>(() => leaf.GetResponseAsync([]));
        Assert.Equal(1, chat.Calls);
        // A smaller requested output allowance is honored and reserved consistently.
        await leaf.GetResponseAsync([], new() { MaxOutputTokens = 999 });
        Assert.Equal(2, chat.Calls);
    }

    /// <summary>Checks that the counter includes protocol roles and envelopes as well as content, tools, and schemas.</summary>
    [Fact]
    public void Counter_includes_instructions_roles_unicode_function_envelopes_tools_and_response_schema()
    {
        var counter = new AgentRequestTokenCounter();

        // Hold every other part of the request constant to isolate each component's cost.
        long Count(ChatMessage[]? messages = null, ChatOptions? options = null) =>
            counter.CountTokens(messages ?? [], options ?? new(), CancellationToken.None);
        var empty = Count();
        Assert.True(empty >= 1024);
        Assert.True(Count([new(ChatRole.User, "")]) > empty);
        Assert.True(Count([new(ChatRole.User, "😀漢é")]) >= Count([new(ChatRole.User, "")]) + 9);
        Assert.True(Count(options: new() { Instructions = new string('i', 3000) }) >= empty + 3000);
        Assert.True(Count([new(ChatRole.Assistant, [new FunctionCallContent("id", "fn",
            new Dictionary<string, object?> { ["arg"] = new string('a', 3000) })])]) >= empty + 3000);
        Assert.True(Count([new(ChatRole.Tool, [new FunctionResultContent("id", new string('r', 3000))])]) >= empty + 3000);
        var tool = AIFunctionFactory.Create((string query) => query, "lookup", new string('d', 3000));
        Assert.True(Count(options: new() { Tools = [tool] }) >= empty + 3000);
        var schema = JsonSerializer.SerializeToElement(new { type = "object", description = new string('s', 3000) });
        Assert.True(Count(options: new() { ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "result", "details") }) >= empty + 3000);
        Assert.True(Count(options: new() { StopSequences = [new string('t', 3000)], ToolMode = ChatToolMode.RequireSpecific("lookup") }) >= empty + 3000);
    }

    /// <summary>Checks that unsupported option and content shapes are rejected without executing user-controlled callbacks.</summary>
    [Theory]
    [InlineData("image")]
    [InlineData("raw-options")]
    [InlineData("additional-options")]
    [InlineData("conversation")]
    [InlineData("continuation")]
    [InlineData("background")]
    [InlineData("raw-message")]
    [InlineData("content-metadata")]
    [InlineData("object-result")]
    [InlineData("tool-metadata")]
    [InlineData("reasoning")]
    [InlineData("message-metadata")]
    [InlineData("fake-attribution")]
    [InlineData("content-exception")]
    [InlineData("derived-options")]
    public async Task Unsupported_requests_fail_closed_without_invoking_factories_or_object_serializers(string kind)
    {
        var options = new ChatOptions();
        ChatMessage message = new(ChatRole.User, "private prompt");
        switch (kind)
        {
            case "image": message.Contents.Add(new DataContent(new byte[] { 1, 2 }, "image/png")); break;
            case "raw-options": options.RawRepresentationFactory = _ => throw new Exception("private factory"); break;
            case "reasoning": options.Reasoning = new(); break;
            case "derived-options": options = new UnsafeOptions(); break;
            case "message-metadata": message.AdditionalProperties = new() { ["unknown"] = "private" }; break;
            case "fake-attribution": message.AdditionalProperties = new() { ["_attribution"] = new UnsafeResult() }; break;
            case "content-exception": message = new(ChatRole.Tool,
                [new FunctionResultContent("id", "safe") { Exception = new Exception("private exception") }]); break;
            case "additional-options": options.AdditionalProperties = new() { ["private-option"] = "private value" }; break;
            case "conversation": options.ConversationId = "server-hidden-context"; break;
            case "continuation": options.ContinuationToken = ResponseContinuationToken.FromBytes(new byte[] { 1 }); break;
            case "background": options.AllowBackgroundResponses = true; break;
            case "raw-message": message.RawRepresentation = new object(); break;
            case "content-metadata": message.Contents[0].AdditionalProperties = new() { ["private"] = "unknown" }; break;
            case "object-result": message = new(ChatRole.Tool, [new FunctionResultContent("id", new UnsafeResult())]); break;
            case "tool-metadata":
                var tool = AIFunctionFactory.Create(() => "ok", new AIFunctionFactoryOptions
                { Name = "lookup", AdditionalProperties = new Dictionary<string, object?> { ["unknown"] = "private" } });
                options.Tools = [tool]; break;
        }
        var chat = new Chat();
        using var cost = AgentCostSession.Start();
        using var scope = Start();
        var error = await Assert.ThrowsAsync<AgentInputBudgetException>(() => Boundary(chat).GetResponseAsync([message], options));
        Assert.Equal(AgentInputBudgetReason.UnsupportedRequest, error.Reason);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("private", error.ToString());
        Assert.Equal(0, chat.Calls);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks that counter cancellation and faults stop the request before accounting or transport.</summary>
    [Fact]
    public async Task Cancellation_during_counting_and_counter_failures_never_reach_usage_or_provider()
    {
        var chat = new Chat();
        var leaf = Boundary(chat);
        using var cost = AgentCostSession.Start();
        using var cancel = new CancellationTokenSource();
        var counter = new CallbackCounter(ct => { cancel.Cancel(); ct.ThrowIfCancellationRequested(); return 1; });
        using (var scope = Start(counter, ct: cancel.Token))
        {
            var error = await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => leaf.GetResponseAsync([]));
            Assert.Equal(AgentExecutionBudgetReason.RequestCanceled, error.Reason);
            Assert.Equal(0, scope.ProviderCallCount);
        }
        using (var scope = Start(new CallbackCounter(_ => throw new Exception("private counter failure"))))
        {
            var error = await Assert.ThrowsAsync<AgentInputBudgetException>(() => leaf.GetResponseAsync([]));
            Assert.Equal(AgentInputBudgetReason.InvalidRequest, error.Reason);
            Assert.Null(error.InnerException);
            Assert.DoesNotContain("private", error.ToString());
        }
        using (var scope = Start(new Counter(-1)))
            await Assert.ThrowsAsync<AgentInputBudgetException>(() => leaf.GetResponseAsync([]));
        Assert.Equal(0, chat.Calls);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks that enumeration failures are safe and pre-cancellation skips enumeration and counting.</summary>
    [Fact]
    public async Task Enumeration_failure_is_safe_and_precancellation_never_enumerates_or_counts()
    {
        var chat = new Chat();
        var leaf = Boundary(chat);
        using (var scope = Start())
        {
            IEnumerable<ChatMessage> Fails() { yield return new(ChatRole.User, "private"); throw new Exception("private enumeration"); }
            var error = await Assert.ThrowsAsync<AgentInputBudgetException>(() => leaf.GetResponseAsync(Fails()));
            Assert.Null(error.InnerException);
            Assert.DoesNotContain("private", error.ToString());
        }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var messages = new OnceMessages();
        using (var scope = Start(new CallbackCounter(_ => throw new Exception("must not count")), ct: cancel.Token))
            await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => leaf.GetResponseAsync(messages));
        Assert.Equal(0, messages.Enumerations);
        Assert.Equal(0, chat.Calls);
    }

    /// <summary>Checks that parallel scopes are independent and disposing a nested scope restores its parent.</summary>
    [Fact]
    public async Task Independent_parallel_and_nested_input_policies_restore_without_sharing_state()
    {
        var chat = new Chat();
        var leaf = Boundary(chat);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            using var parent = Start(new Counter(8500), calls: 1);
            await leaf.GetResponseAsync([new(ChatRole.User, "conversation A")]);
            using (var nested = Start(new Counter(8501)))
            {
                await Assert.ThrowsAsync<AgentInputBudgetException>(() => leaf.GetResponseAsync([]));
                Assert.Equal(0, nested.ProviderCallCount);
            }
            Assert.Same(parent, AgentExecutionBudget.Current);
            await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => leaf.GetResponseAsync([new(ChatRole.User, "conversation B")]));
        }));
        Assert.Equal(4, chat.Calls);
        Assert.Null(AgentExecutionBudget.Current);
    }

    /// <summary>Checks that separate transcripts share operation call and deadline limits but not message state.</summary>
    [Fact]
    public async Task Independent_conversations_share_operation_calls_and_deadline_without_sharing_messages()
    {
        var chat = new Chat();
        var leaf = Boundary(chat);
        using (var scope = Start(new Counter(1), calls: 2))
        {
            await leaf.GetResponseAsync([new(ChatRole.User, "conversation A")]);
            await leaf.GetResponseAsync([new(ChatRole.User, "conversation B")]);
            Assert.Equal("conversation B", Assert.Single(chat.Messages!).Text);
            var error = await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => leaf.GetResponseAsync([]));
            Assert.Equal(AgentExecutionBudgetReason.ProviderCallLimit, error.Reason);
            Assert.Equal(2, scope.ProviderCallCount);
        }
        using (var scope = Start(new Counter(1), timeout: TimeSpan.FromMilliseconds(200)))
        {
            await leaf.GetResponseAsync([]);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Delay(Timeout.InfiniteTimeSpan, scope.Token));
            var error = await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => leaf.GetResponseAsync([]));
            Assert.Equal(AgentExecutionBudgetReason.DeadlineExceeded, error.Reason);
            Assert.Equal(1, scope.ProviderCallCount);
        }
        Assert.Equal(3, chat.Calls);
    }

    /// <summary>Checks that inherited work with a disposed scope is denied instead of running unbounded.</summary>
    [Fact]
    public async Task Disposed_inherited_input_scope_cannot_reopen_an_unbounded_request()
    {
        var chat = new Chat();
        var leaf = Boundary(chat);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scope = Start(new Counter(1));
        var stale = Task.Run(async () =>
        {
            await release.Task;
            var error = await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => leaf.GetResponseAsync([]));
            Assert.Equal(AgentExecutionBudgetReason.ScopeDisposed, error.Reason);
        });
        scope.Dispose();
        release.SetResult();
        await stale;
        Assert.Equal(0, chat.Calls);
    }

    /// <summary>Checks pass-through of the original options and enumerable when input budgeting is disabled.</summary>
    [Fact]
    public async Task No_input_opt_in_preserves_unknown_options_and_original_enumerable()
    {
        var chat = new Chat();
        var leaf = Boundary(chat);
        var messages = new OnceMessages();
        var options = new ChatOptions { AdditionalProperties = new() { ["provider-setting"] = "kept" } };
        await leaf.GetResponseAsync(messages, options);
        Assert.Same(messages, chat.Messages);
        Assert.Equal(0, messages.Enumerations);
        using var scope = AgentExecutionBudget.Start(new(1, 1000, TimeSpan.FromSeconds(60)));
        await leaf.GetResponseAsync(messages, options);
        Assert.Same(messages, chat.Messages);
        Assert.Equal(0, messages.Enumerations);
    }

    /// <summary>Checks validation of input limits before ambient state changes and pins the default reserves.</summary>
    [Fact]
    public void Invalid_input_limits_do_not_replace_the_ambient_scope_and_default_reserves_are_consistent()
    {
        using var scope = Start();
        foreach (var input in new AgentInputBudgetOptions[] { new(1000, 500), new(10000, 0), new(-1, 500),
            new(10000, 500) { Counter = null! } })
            Assert.Throws<ArgumentOutOfRangeException>(() => AgentExecutionBudget.Start(new(1, 1000, TimeSpan.FromSeconds(60)) { InputBudget = input }));
        Assert.Same(scope, AgentExecutionBudget.Current);
        var defaults = new AgentInputBudgetOptions();
        Assert.True(defaults.ContextWindowTokens > defaults.SafetyMarginTokens + 1000);
    }

    /// <summary>Pins the SDK's option properties so newly introduced fields require a review of the admission policy.</summary>
    [Fact]
    public void Supported_option_surface_is_pinned_so_new_SDK_fields_require_an_explicit_policy()
    {
        string[] expected = ["ConversationId", "Instructions", "Temperature", "MaxOutputTokens", "TopP", "TopK",
            "FrequencyPenalty", "PresencePenalty", "Seed", "Reasoning", "ResponseFormat", "ModelId", "StopSequences",
            "AllowMultipleToolCalls", "ToolMode", "Tools", "AllowBackgroundResponses", "ContinuationToken",
            "RawRepresentationFactory", "AdditionalProperties"];
        Assert.Equal(expected.Order(), typeof(ChatOptions).GetProperties().Select(p => p.Name).Order());
    }

    /// <summary>Detects cloning of an unsupported options subtype.</summary>
    private sealed class UnsafeOptions : ChatOptions
    {
        /// <summary>Fails if admission tries to clone the unsupported subtype.</summary>
        public override ChatOptions Clone() => throw new Exception("private clone");
    }

    /// <summary>Lets the test inject counter cancellation or failure.</summary>
    /// <param name="count">Count callback that receives the original cancellation token.</param>
    private sealed class CallbackCounter(Func<CancellationToken, long> count) : IAgentRequestTokenCounter
    {
        /// <summary>Delegates counting to the injected callback.</summary>
        public long CountTokens(IReadOnlyList<ChatMessage> messages, ChatOptions options, CancellationToken ct) => count(ct);
    }

    /// <summary>Detects accidental inspection of a tool result that admission cannot safely count.</summary>
    private sealed class UnsafeResult
    {
        /// <summary>Throws if a serializer evaluates the result's property.</summary>
        public string Value => throw new Exception("private getter");

        /// <summary>Throws if a fallback tries to stringify the result.</summary>
        public override string ToString() => throw new Exception("private ToString");
    }

    /// <summary>Returns a controlled token count and captures the counted request.</summary>
    /// <param name="value">Initial count returned by the fake.</param>
    private sealed class Counter(long value) : IAgentRequestTokenCounter
    {
        public long Value = value;
        public IReadOnlyList<ChatMessage>? Messages;
        public ChatOptions? Options;

        /// <summary>Records the request and returns the current synthetic count.</summary>
        public long CountTokens(IReadOnlyList<ChatMessage> messages, ChatOptions options, CancellationToken ct)
        {
            Messages = messages;
            Options = options;
            return Value;
        }
    }

    /// <summary>Detects repeated enumeration of the caller's request messages.</summary>
    private sealed class OnceMessages : IEnumerable<ChatMessage>
    {
        public int Enumerations;

        /// <summary>Yields the single message only during the first enumeration.</summary>
        public IEnumerator<ChatMessage> GetEnumerator()
        {
            if (++Enumerations != 1) throw new Exception("private repeated enumeration");
            yield return new(ChatRole.User, "once");
        }

        /// <summary>Uses the same one-enumeration guard for non-generic consumers.</summary>
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Creates a successful provider response with known token usage.</summary>
    private static ChatResponse Response() => new(new ChatMessage(ChatRole.Assistant, "ok"))
    { Usage = new() { InputTokenCount = 2, OutputTokenCount = 1, TotalTokenCount = 3 } };

    /// <summary>Records provider calls and optionally varies the response by call number.</summary>
    /// <param name="response">Optional response factory receiving the one-based call number.</param>
    private sealed class Chat(Func<int, ChatResponse>? response = null) : IChatClient
    {
        public int Calls;
        public IEnumerable<ChatMessage>? Messages;

        /// <summary>Records the forwarded messages and returns the scripted response for the counted call.</summary>
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Messages = messages;
            var call = Interlocked.Increment(ref Calls);
            return Task.FromResult(response?.Invoke(call) ?? Response());
        }

        /// <summary>Rejects streaming, which this admission fixture does not simulate.</summary>
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        /// <summary>Supplies no additional services.</summary>
        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        /// <summary>Does nothing because the fake owns no external resources.</summary>
        public void Dispose() { }
    }
}
