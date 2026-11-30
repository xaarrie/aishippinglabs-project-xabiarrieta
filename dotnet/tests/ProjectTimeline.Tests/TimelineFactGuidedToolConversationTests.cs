using System.Collections;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using ProjectTimeline.DataAccessLogic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Xunit;
using Xunit.Abstractions;
using static ProjectTimeline.Tests.TimelineFactGuidedEffectiveStateTests;

namespace ProjectTimeline.Tests;

/// <summary>Exercises native tool admission, exact retention, historical and virtual provenance, and repeatable guided issuance.</summary>
/// <param name="log">Receives native request measurements and packet diagnostics.</param>
public sealed class TimelineFactGuidedToolConversationTests(ITestOutputHelper log)
{
    /// <summary>Supplies an empty guided result independently of preceding tool turns.</summary>
    private const string Final = """{"additions":[],"invalidations":[],"questions":[],"invalidationAssessments":[]}""";

    /// <summary>Combines whitespace and Unicode with escaped punctuation to detect rewritten literals.</summary>
    private const string Literal = "  original literal claim 🧭\r\n \"quoted\"  ";

    /// <summary>Builds a structural one-output view, optionally shortening payload values for byte-boundary tests.</summary>
    private static (TimelineFactGuidedEffectiveState State, TimelineFactGuidedOutputId Output) Fixture(bool compact = false)
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var addition = compact ? new TimelineFactCandidate("a", "e", "t", "q") : Addition(Literal);
        var response = TimelineFactGuidedResponse.Issue(initial, 7, new() { Additions = [addition] },
            initial.Anchor.Baseline.CandidateIds.Take(1), [new(0, [], [], [], null)], []);
        return (Install(initial, response), response.Outputs[0].Id);
    }

    /// <summary>Serializes the session-scoped virtual identity as the tool argument.</summary>
    private static string Args(TimelineFactGuidedOutputId output) => JsonSerializer.Serialize(new
        { sessionId = output.SessionId, outputId = output.Value });

    /// <summary>Creates a native call while keeping argument JSON as raw text for admission tests.</summary>
    private static JsonObject Call(string arguments, string id = "opaque-call/1", string name = TimelineFactGuidedToolConversation.ToolName)
        => new() { ["id"] = id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments } };

    /// <summary>Wraps calls in an assistant tool-turn message without adding assistant text.</summary>
    private static JsonObject Message(params JsonObject[] calls) => new()
        { ["role"] = "assistant", ["content"] = null, ["tool_calls"] = new JsonArray(calls.Select(x => (JsonNode)x).ToArray()) };

    /// <summary>Records emitted request packets and plays back one scripted message per native transport call.</summary>
    /// <param name="script">Selects the assistant message using the one-based attempt number.</param>
    private sealed class Provider(Func<int, JsonObject> script) : HttpMessageHandler
    {
        /// <summary>Retains detached request packets in actual transport order.</summary>
        internal List<JsonElement> Requests { get; } = [];

        /// <summary>Injects a one-shot race after request capture and before the scripted reply.</summary>
        internal Func<Task>? BeforeReply { get; set; }

        /// <summary>Captures the emitted request and wraps the scripted turn in a native completion envelope.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Requests.Add(document.RootElement.Clone());
            if (BeforeReply is { } before)
            {
                BeforeReply = null;
                await before();
            }
            var message = script(Requests.Count);
            var body = new JsonObject
            {
                ["id"] = "offline-guided-tools", ["model"] = "gpt-4o-mini", ["created"] = 0,
                ["choices"] = new JsonArray(new JsonObject { ["index"] = 0,
                    ["finish_reason"] = message.ContainsKey("tool_calls") ? "tool_calls" : "stop", ["message"] = message }),
                ["usage"] = new JsonObject { ["prompt_tokens"] = 7, ["completion_tokens"] = 3, ["total_tokens"] = 10 }
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Builds the empty terminal reply as a normal assistant message.</summary>
    private static JsonObject FinalMessage() => new() { ["role"] = "assistant", ["content"] = Final };

    /// <summary>Detaches a parsed JSON root from the disposable document.</summary>
    private static JsonElement OwnedJson(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    /// <summary>Creates the bounded execution budget with the supplied request counter.</summary>
    private static AgentExecutionBudget Budget(TimelineFactReviewRequestCounter counter, int max = 6, int window = 128000,
        CancellationToken ct = default) => AgentExecutionBudget.Start(new(max, 4096, TimeSpan.FromSeconds(90))
        { InputBudget = new(window, 2048) { Counter = counter } }, ct);

    /// <summary>Runs the conversation against the supplied offline transport and request counter.</summary>
    private static Task<TimelineFactGuidedReviewResult> Run(TimelineFactGuidedToolConversation conversation,
        HttpClient http, TimelineFactReviewRequestCounter counter, object? envelope = null, CancellationToken ct = default)
        => conversation.RunAsync(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http, new(false)),
            envelope ?? new { data = "virtual proof only" }, counter, ct);

    /// <summary>Logs the actual counter value alongside individually serialized request components.</summary>
    /// <remarks>Component bytes are not additive because raw and projected forms overlap.</remarks>
    private void TraceActual(int instance, int turn, IReadOnlyList<ChatMessage> messages, ChatOptions options, long count)
    {
        static int Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value).Length;
        var contents = messages.SelectMany(x => x.Contents).ToArray();
        var calls = contents.OfType<FunctionCallContent>().ToArray();
        var results = contents.OfType<FunctionResultContent>().ToArray();
        var declarations = options.Tools!.Cast<AIFunctionDeclaration>().ToArray();
        var strict = CustomOpenAIClient.GetStrictJsonSchemaSetting(options)!.WireFormat;
        var rawCompletions = messages.Where(x => x.RawRepresentation is not null).Sum(x => Bytes(OwnedJson(
            System.ClientModel.Primitives.ModelReaderWriter.Write((OpenAI.Chat.ChatCompletion)x.RawRepresentation!).ToString())));
        var rawCalls = calls.Where(x => x.RawRepresentation is not null).Sum(x => Bytes(OwnedJson(
            System.ClientModel.Primitives.ModelReaderWriter.Write((OpenAI.Chat.ChatToolCall)x.RawRepresentation!).ToString())));
        log.WriteLine($"instance={instance} turn={turn} count={count} messages={messages.Count} contents={contents.Length} "
            + $"tools={declarations.Length} calls={calls.Length} results={results.Length} strictBytes={Bytes(strict)} "
            + $"declarationBytes={Bytes(declarations.Select(x => new { x.Name, x.Description, Schema = x.JsonSchema, ReturnSchema = x.ReturnJsonSchema }).ToArray())} "
            + $"returnSchemaBytes={declarations.Sum(x => Bytes(x.ReturnJsonSchema))} resultBytes={results.Sum(x => Bytes(x.Result))} "
            + $"argumentBytes={calls.Sum(x => Bytes(x.Arguments))} rawCompletionBytes={rawCompletions} rawCallBytes={rawCalls} "
            // Derived from the unchanged allowance equation, not substituted into admission.
            + $"continuationHeadroom={128000L - 4096 - 2048 - 12288 - count}");
        foreach (var tool in declarations)
            log.WriteLine($"turn={turn} tool={tool.Name} declarationBytes={Bytes(new { tool.Name, tool.Description, Schema = tool.JsonSchema, ReturnSchema = tool.ReturnJsonSchema })} "
                + $"returnSchemaBytes={Bytes(tool.ReturnJsonSchema)}");
    }

    /// <summary>Logs actual HTTP packet sizes and their tool and message components by turn.</summary>
    private void TraceHttp(int instance, IReadOnlyList<JsonElement> requests)
    {
        static int Bytes(JsonElement value) => Encoding.UTF8.GetByteCount(value.GetRawText());
        for (var i = 0; i < requests.Count; i++)
        {
            var packet = requests[i];
            var messages = packet.GetProperty("messages").EnumerateArray().ToArray();
            log.WriteLine($"instance={instance} httpTurn={i + 1} emittedBytes={Bytes(packet)} "
                + $"messageBytes={Bytes(packet.GetProperty("messages"))} toolBytes={Bytes(packet.GetProperty("tools"))} "
                + $"formatBytes={Bytes(packet.GetProperty("response_format"))} messages={messages.Length} "
                + $"toolResults={messages.Count(x => x.GetProperty("role").GetString() == "tool")} "
                + $"resultContentBytes={messages.Where(x => x.GetProperty("role").GetString() == "tool").Sum(x => Bytes(x.GetProperty("content")))} "
                + $"callBytes={messages.Where(x => x.TryGetProperty("tool_calls", out _)).Sum(x => Bytes(x.GetProperty("tool_calls")))}");
        }
    }

    /// <summary>Checks the actual second HTTP packet for the full literal proof, not just a helper's prepared return.</summary>
    [Fact]
    public async Task Actual_native_second_request_retains_full_owned_literal_proof()
    {
        var (state, output) = Fixture();
        var conversation = new TimelineFactGuidedToolConversation(state);
        var counter = new TimelineFactReviewRequestCounter();
        counter.ActualRequest = (messages, options, _, _) =>
        {
            var declaration = (AIFunctionDeclaration)Assert.Single(options.Tools!);
            Assert.Equal(TimelineFactGuidedToolConversation.ToolName, declaration.Name);
            foreach (var retained in messages.SelectMany(x => x.Contents).OfType<FunctionResultContent>())
                Assert.DoesNotContain("\n", Assert.IsType<JsonElement>(retained.Result).GetRawText());
            foreach (var call in messages.SelectMany(x => x.Contents).OfType<FunctionCallContent>())
            {
                Assert.Equal("opaque-call/1", call.CallId);
                Assert.Equal(TimelineFactGuidedToolConversation.ToolName, call.Name);
                Assert.True(call.InformationalOnly);
                Assert.Null(call.Exception);
            }
        };
        var observer = counter.ActualRequest;
        using var provider = new Provider(turn => turn == 1 ? Message(Call(Args(output))) : FinalMessage());
        using var http = new HttpClient(provider);
        using var usage = AgentCostSession.Start();
        using var budget = Budget(counter);
        TimelineFactGuidedReviewResult? result = null;
        var failure = await Record.ExceptionAsync(async () => result = await Run(conversation, http, counter));
        Assert.True(failure is null, $"Native cost {counter.LastInputCost}; {failure}");
        Assert.Empty(result!.Additions); // Parsed, NOT admitted or installed.
        Assert.Equal(2, provider.Requests.Count);
        var packet = provider.Requests[1];
        Assert.Equal("gpt-5.6-luna", packet.GetProperty("model").GetString());
        Assert.Single(packet.GetProperty("tools").EnumerateArray());
        Assert.True(packet.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean());
        var messages = packet.GetProperty("messages").EnumerateArray().ToArray();
        var callIndex = Array.FindIndex(messages, x => x.TryGetProperty("tool_calls", out _));
        var call = Assert.Single(messages[callIndex].GetProperty("tool_calls").EnumerateArray());
        Assert.Equal("opaque-call/1", call.GetProperty("id").GetString());
        using var retainedArguments = JsonDocument.Parse(call.GetProperty("function").GetProperty("arguments").GetString()!);
        using var originalArguments = JsonDocument.Parse(Args(output));
        Assert.True(JsonElement.DeepEquals(originalArguments.RootElement, retainedArguments.RootElement));
        var tool = messages[callIndex + 1];
        Assert.Equal("tool", tool.GetProperty("role").GetString());
        Assert.Equal("opaque-call/1", tool.GetProperty("tool_call_id").GetString());
        using var payload = JsonDocument.Parse(tool.GetProperty("content").GetString()!);
        Assert.Equal(Literal, payload.RootElement.GetProperty("proof").GetProperty("addition").GetProperty("claim").GetString());
        Assert.True(JsonElement.DeepEquals(state.Responses[0].ParsedResponse,
            payload.RootElement.GetProperty("proof").GetProperty("originalResponse").GetProperty("parsedResponse")));
        Assert.Equal(1, conversation.ConfirmedRetentionCount);
        Assert.Equal(0, conversation.PendingRetentionCount);
        Assert.Null(conversation.Failure);
        Assert.Equal(2, budget.ProviderCallCount);
        Assert.Equal(2, usage.GetSnapshot().Totals.CallCount);
        Assert.Same(observer, counter.ActualRequest);
        Assert.Single(state.Catalogue);
    }

    /// <summary>Requires retained full proof before returning a repeat and does not share it across conversations.</summary>
    [Fact]
    public async Task Repeat_requires_original_full_payload_and_fresh_conversation_inherits_nothing()
    {
        var (state, output) = Fixture(compact: true);
        foreach (var fresh in Enumerable.Range(0, 2))
        {
            var conversation = new TimelineFactGuidedToolConversation(state);
            var counter = new TimelineFactReviewRequestCounter();
            var countedTurns = 0;
            counter.ActualRequest = (messages, options, count, _) => TraceActual(fresh, ++countedTurns, messages, options, count);
            using var provider = new Provider(turn => turn <= 2 ? Message(Call(Args(output), "repeat-" + turn)) : FinalMessage());
            using var http = new HttpClient(provider);
            using var budget = Budget(counter);
            var error = await Record.ExceptionAsync(() => Run(conversation, http, counter));
            TraceHttp(fresh, provider.Requests);
            var sizes = string.Join(",", provider.Requests.Last().GetProperty("messages").EnumerateArray()
                .Select(x => x.GetProperty("role").GetString() + ":" + x.GetRawText().Length));
            Assert.True(error is null, $"Native repeat cost {counter.LastInputCost}; message sizes {sizes}; {error}");
            Assert.Equal(3, provider.Requests.Count);
            Assert.Equal(3, countedTurns);
            Assert.Equal(3, budget.ProviderCallCount);
            Assert.Equal(2, conversation.PreparedReturnCount);
            var payloads = provider.Requests[2].GetProperty("messages").EnumerateArray()
                .Where(x => x.GetProperty("role").GetString() == "tool")
                .Select(x => JsonNode.Parse(x.GetProperty("content").GetString()!)!).ToArray();
            Assert.NotNull(payloads[0]["proof"]);
            Assert.True(JsonElement.DeepEquals(state.Responses[0].ParsedResponse,
                OwnedJson(payloads[0]["proof"]!["originalResponse"]!["parsedResponse"]!.ToJsonString())));
            Assert.Null(payloads[1]["proof"]);
            Assert.Equal(payloads[0]["returnId"]!.ToJsonString(), payloads[1]["previousSuccessfulReturnId"]!.ToJsonString());
            Assert.Equal(2, conversation.ConfirmedRetentionCount);
            Assert.Equal(0, conversation.PendingRetentionCount);
            Assert.Null(conversation.Failure);
        }
    }

    /// <summary>Rejects duplicate raw JSON arguments before tool dispatch or a second model attempt.</summary>
    [Fact]
    public async Task Duplicate_raw_argument_is_rejected_before_dispatch_or_next_attempt()
    {
        var (state, output) = Fixture();
        var args = Args(output).Replace("{", "{\"outputId\":\"" + output.Value + "\",");
        var conversation = new TimelineFactGuidedToolConversation(state);
        var counter = new TimelineFactReviewRequestCounter();
        using var provider = new Provider(turn => turn == 1 ? Message(Call(args)) : FinalMessage());
        using var http = new HttpClient(provider);
        using var usage = AgentCostSession.Start();
        using var budget = Budget(counter);
        var error = await Record.ExceptionAsync(() => Run(conversation, http, counter));
        Assert.NotNull(error);
        Assert.Single(provider.Requests);
        Assert.Equal(0, conversation.PreparedReturnCount);
        Assert.Equal(1, budget.ProviderCallCount);
        Assert.Equal(1, usage.GetSnapshot().Totals.CallCount);
        Assert.Same(conversation.Failure, error);
    }

    /// <summary>Checks that raw tool validation precedes dispatch and a failed conversation cannot be reused.</summary>
    [Theory]
    [InlineData("unknown")]
    [InlineData("multiple")]
    [InlineData("duplicate-calls")]
    [InlineData("empty-id")]
    [InlineData("blank-id")]
    [InlineData("extra-arg")]
    [InlineData("duplicate-session")]
    [InlineData("case")]
    [InlineData("missing")]
    [InlineData("array")]
    [InlineData("null")]
    [InlineData("number")]
    [InlineData("bad-guid")]
    [InlineData("empty-guid")]
    [InlineData("foreign-session")]
    [InlineData("unknown-output")]
    [InlineData("malformed")]
    [InlineData("depth")]
    public async Task Raw_tool_admission_precedes_dispatch_and_poison_blocks_reuse(string mutation)
    {
        var (state, output) = Fixture();
        var arguments = mutation switch
        {
            "extra-arg" => Args(output).Replace("{", "{\"actor\":\"not-authority\","),
            "duplicate-session" => Args(output).Replace("{", "{\"sessionId\":\"" + output.SessionId + "\","),
            "case" => Args(output).Replace("sessionId", "SessionId"),
            "missing" => "{}", "array" => "[]", "null" => "null", "number" => "42",
            "bad-guid" => Args(output).Replace(output.Value.ToString(), "invalid"),
            "empty-guid" => Args(output).Replace(output.Value.ToString(), Guid.Empty.ToString()),
            "foreign-session" => Args(new(Guid.NewGuid(), output.Value)),
            "unknown-output" => Args(new(output.SessionId, Guid.NewGuid())),
            "malformed" => "{", "depth" => new string('[', 40) + "0" + new string(']', 40),
            _ => Args(output)
        };
        var first = mutation switch
        {
            "unknown" => Message(Call(arguments, name: "invented_tool")),
            "multiple" => Message(Call(arguments), Call(arguments, "other")),
            "duplicate-calls" => Message(Call(arguments), Call(arguments)),
            "empty-id" => Message(Call(arguments, "")), "blank-id" => Message(Call(arguments, "  ")),
            _ => Message(Call(arguments))
        };
        var conversation = new TimelineFactGuidedToolConversation(state);
        var counter = new TimelineFactReviewRequestCounter();
        using var provider = new Provider(turn => turn == 1 ? first : FinalMessage());
        using var http = new HttpClient(provider);
        using var usage = AgentCostSession.Start();
        using var budget = Budget(counter);
        var error = await Record.ExceptionAsync(() => Run(conversation, http, counter));
        Assert.NotNull(error);
        Assert.Equal(0, conversation.PreparedReturnCount);
        await AssertSticky(conversation, http, counter, provider, budget, usage, 1, error!);
    }

    /// <summary>Checks that a failed conversation rejects subsequent execution without more native requests.</summary>
    private static async Task AssertSticky(TimelineFactGuidedToolConversation conversation, HttpClient http,
        TimelineFactReviewRequestCounter counter, Provider provider, AgentExecutionBudget budget,
        AgentCostSession usage, int attempts, Exception first)
    {
        Assert.Same(first, conversation.Failure);
        Assert.Equal(0, conversation.PendingRetentionCount);
        var again = await Record.ExceptionAsync(() => Run(conversation, http, counter));
        Assert.Same(first, again);
        Assert.Equal(attempts, provider.Requests.Count);
        Assert.Equal(attempts, budget.ProviderCallCount);
        Assert.Equal(attempts, usage.GetSnapshot().Totals.CallCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        Assert.Equal(10 * attempts, usage.GetSnapshot().Totals.TotalTokenCount);
    }

    /// <summary>Rejects a corrupted admission view before another native request is made.</summary>
    [Theory]
    [InlineData("altered")]
    [InlineData("removed")]
    [InlineData("unknown-id")]
    [InlineData("duplicate-result")]
    [InlineData("duplicate-call")]
    [InlineData("order")]
    [InlineData("exception")]
    [InlineData("dto")]
    [InlineData("unserializable")]
    [InlineData("deep")]
    [InlineData("oversized")]
    [InlineData("duplicate-field")]
    [InlineData("call-args")]
    [InlineData("missing-call")]
    public async Task Corrupted_admission_view_fails_closed_without_next_native_attempt(string mutation)
    {
        var (state, output) = Fixture();
        var conversation = new TimelineFactGuidedToolConversation(state);
        var counter = new TimelineFactReviewRequestCounter();
        // Fault injection into the PRIVATE counted snapshot, not a claim of observed SDK packet loss.
        counter.ActualRequest = (messages, options, _, _) =>
        {
            var tool = messages.SingleOrDefault(x => x.Role == ChatRole.Tool);
            if (tool is null) return;
            var assistant = messages.Single(x => x.Contents.OfType<FunctionCallContent>().Any());
            var call = Assert.Single(assistant.Contents.OfType<FunctionCallContent>());
            var result = Assert.Single(tool.Contents.OfType<FunctionResultContent>());
            switch (mutation)
            {
                case "altered": result.Result = JsonSerializer.SerializeToElement(new { changed = "payload" }); break;
                case "removed": tool.Contents.Clear(); break;
                case "unknown-id": tool.Contents[0] = new FunctionResultContent("unknown", result.Result); break;
                case "duplicate-result": tool.Contents.Add(result); break;
                case "duplicate-call": assistant.Contents.Add(call); break;
                case "order": assistant.Contents[0] = result; tool.Contents[0] = call; break;
                case "exception": result.Exception = new InvalidOperationException("synthetic"); break;
                case "dto": result.Result = new { not = "supported wire" }; break;
                case "unserializable": result.Result = (Action)(() => { }); break;
                case "deep": result.Result = OwnedJson(new string('[', 40) + "0" + new string(']', 40)); break;
                case "oversized": result.Result = new string('x', 128 * 1024 + 1); break;
                case "duplicate-field":
                    var wire = ((JsonElement)result.Result!).GetRawText();
                    result.Result = OwnedJson(wire.Replace("{", "{\"kind\":\"duplicate\",", StringComparison.Ordinal));
                    break;
                case "call-args": call.Arguments!["outputId"] = Guid.NewGuid().ToString(); break;
                case "missing-call": assistant.Contents.Clear(); break;
            }
        };
        using var provider = new Provider(turn => turn == 1 ? Message(Call(Args(output))) : FinalMessage());
        using var http = new HttpClient(provider);
        using var usage = AgentCostSession.Start();
        using var budget = Budget(counter);
        var error = await Record.ExceptionAsync(() => Run(conversation, http, counter));
        Assert.NotNull(error);
        Assert.Equal(1, conversation.PreparedReturnCount);
        Assert.Equal(0, conversation.ConfirmedRetentionCount);
        await AssertSticky(conversation, http, counter, provider, budget, usage, 1, error!);
    }

    /// <summary>Requires a previous full return and a new call ID for a later virtual repeat.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Later_repeat_requires_earlier_full_proof_and_unique_call_id(bool duplicateId)
    {
        var (state, output) = Fixture(compact: true);
        var conversation = new TimelineFactGuidedToolConversation(state);
        var counter = new TimelineFactReviewRequestCounter();
        var removedFullProof = false;
        var countedTurns = 0;
        counter.ActualRequest = (messages, options, count, _) =>
        {
            TraceActual(duplicateId ? 1 : 0, ++countedTurns, messages, options, count);
            var results = messages.SelectMany(x => x.Contents).OfType<FunctionResultContent>().ToArray();
            if (results.Length == 2 && !duplicateId)
            {
                // Keep the reference-only repeat, remove ONLY its original full proof from the view.
                var first = messages.First(x => x.Contents.Contains(results[0]));
                first.Contents.Clear();
                removedFullProof = true;
            }
        };
        using var provider = new Provider(turn => turn <= 2
            ? Message(Call(Args(output), duplicateId ? "same" : "repeat-" + turn)) : FinalMessage());
        using var http = new HttpClient(provider);
        using var usage = AgentCostSession.Start();
        using var budget = Budget(counter);
        var error = await Record.ExceptionAsync(() => Run(conversation, http, counter));
        TraceHttp(duplicateId ? 1 : 0, provider.Requests);
        log.WriteLine($"countedTurns={countedTurns} preparedReturns={conversation.PreparedReturnCount} "
            + $"confirmedReturns={conversation.ConfirmedRetentionCount} removedFullProof={(removedFullProof ? 1 : 0)} "
            + $"sentRequests={provider.Requests.Count} reservations={budget.ProviderCallCount}");
        Assert.Equal(duplicateId ? 2 : 3, countedTurns);
        Assert.Equal("Invalid guided virtual-proof conversation.", Assert.IsType<ProjectTimeline.DataAccessLogic.TimelineFactConflictException>(error).Message);
        Assert.Equal(!duplicateId, removedFullProof);
        Assert.Equal(duplicateId ? 1 : 2, conversation.PreparedReturnCount);
        Assert.Equal(1, conversation.ConfirmedRetentionCount);
        await AssertSticky(conversation, http, counter, provider, budget, usage, 2, error!);
    }

    /// <summary>Checks that helper preparation and native snapshot failures stay terminal.</summary>
    [Theory]
    [InlineData("bytes")]
    [InlineData("serialization")]
    [InlineData("counter-depth")]
    public async Task Real_helper_preparation_and_native_snapshot_failures_are_sticky(string failure)
    {
        var (state, output) = Fixture();
        if (failure != "bytes")
        {
            using var provenance = JsonDocument.Parse(new string('[', failure == "serialization" ? 70 : 35) + "0"
                + new string(']', failure == "serialization" ? 70 : 35), new() { MaxDepth = 128 });
            var response = TimelineFactGuidedResponse.Issue(state, 8, new() { Additions = [Addition()] },
                state.Anchor.Baseline.CandidateIds.Take(1), [new(0, [], [], [], provenance.RootElement)], []);
            state = Install(state, response);
            output = response.Outputs[0].Id;
        }
        var conversation = new TimelineFactGuidedToolConversation(state,
            failure == "bytes" ? new() { MaximumToolReplyBytes = 1 } : null);
        var counter = new TimelineFactReviewRequestCounter();
        using var provider = new Provider(turn => turn == 1 ? Message(Call(Args(output))) : FinalMessage());
        using var http = new HttpClient(provider);
        using var usage = AgentCostSession.Start();
        using var budget = Budget(counter);
        var error = await Record.ExceptionAsync(() => Run(conversation, http, counter));
        Assert.NotNull(error);
        Assert.Equal(0, conversation.ConfirmedRetentionCount);
        if (failure == "counter-depth") Assert.IsType<AgentInputBudgetException>(error);
        if (failure == "serialization") Assert.True(error is JsonException or InvalidOperationException, error?.ToString());
        await AssertSticky(conversation, http, counter, provider, budget, usage, 1, error!);
    }

    /// <summary>Distinguishes a staged tool result from admitted, retained evidence.</summary>
    [Theory]
    [InlineData("reservation")]
    [InlineData("overflow")]
    [InlineData("cancel")]
    public async Task Staging_before_admission_never_fabricates_success(string failure)
    {
        var (state, output) = Fixture();
        var counter = new TimelineFactReviewRequestCounter();
        var conversation = new TimelineFactGuidedToolConversation(state);
        using var cancellation = new CancellationTokenSource();
        counter.ActualRequest = (messages, _, _, _) =>
        {
            if (failure == "cancel" && messages.Any(x => x.Role == ChatRole.Tool)) cancellation.Cancel();
        };
        var callId = failure == "overflow" ? new string('c', 5000) : "opaque-call/1";
        using var provider = new Provider(turn => turn == 1 ? Message(Call(Args(output), callId)) : FinalMessage());
        using var http = new HttpClient(provider);
        using var usage = AgentCostSession.Start();
        using var budget = Budget(counter, max: failure == "reservation" ? 1 : 6, ct: cancellation.Token);
        // Overflow is from the actual retained opaque ID/raw metadata, never a fabricated count.
        var error = await Record.ExceptionAsync(() => Run(conversation, http, counter));
        Assert.NotNull(error);
        Assert.Equal(0, conversation.ConfirmedRetentionCount);
        if (failure is "reservation" or "overflow") Assert.Equal(1, conversation.LastStagedReturnCount);
        if (failure == "overflow") Assert.Equal(AgentInputBudgetReason.InputLimit, Assert.IsType<AgentInputBudgetException>(error).Reason);
        await AssertSticky(conversation, http, counter, provider, budget, usage, 1, error!);
    }

    /// <summary>Checks that a completed instance cannot run again and does not retain the native harness.</summary>
    [Fact]
    public async Task Completed_instance_cannot_run_twice_or_retain_native_harness()
    {
        var (state, _) = Fixture();
        var conversation = new TimelineFactGuidedToolConversation(state);
        var counter = new TimelineFactReviewRequestCounter();
        using var provider = new Provider(_ => FinalMessage());
        using var http = new HttpClient(provider);
        using var budget = Budget(counter);
        await Run(conversation, http, counter);
        await Assert.ThrowsAsync<ProjectTimeline.DataAccessLogic.TimelineFactConflictException>(() => Run(conversation, http, counter));
        Assert.Single(provider.Requests);
        Assert.Equal(1, budget.ProviderCallCount);
        Assert.DoesNotContain(typeof(TimelineFactGuidedToolConversation).GetFields(System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic), x => typeof(ICustomAgent).IsAssignableFrom(x.FieldType)
                || typeof(ICustomAgentClient).IsAssignableFrom(x.FieldType));
    }

    /// <summary>Checks an authorized sequence of source, answer, and withdrawn proof reads without persistence effects.</summary>
    [Fact]
    public async Task Authorized_native_chain_retains_original_sources_answers_and_withdrawn_proof_without_writes()
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true);
        var intended = f.Input.Select(f.Operation.Candidate);
        Assert.Equal("Clarification", intended.Candidate.SourceKind);
        Assert.Equal("  😀 Carol owns release. ", intended.Candidate.SourceQuote);
        Assert.Contains(intended.Passages, passage => passage.Field == "Answer" && passage.Text == intended.Candidate.SourceQuote);
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            var counter = new TimelineFactReviewRequestCounter();
            var turns = 0;
            var counts = new List<long>();
            var strict = CustomOpenAIClient.GetStrictJsonSchemaSetting(CustomOpenAIClient.StrictJsonSchemaOptions(
                TimelineFactGuidedReviewContract.NativeSchema, "timeline_fact_guided_review"))!.WireFormat;
            counter.ActualRequest = (messages, options, count, _) =>
            {
                TraceActual(3, ++turns, messages, options, count);
                counts.Add(count);
                Assert.Equal(strict.GetRawText(), CustomOpenAIClient.GetStrictJsonSchemaSetting(options)!.WireFormat.GetRawText());
                if (turns == 1) Assert.Equal(conversation.MeasuredInputCost, count);
                Assert.Equal(turns - 1, AgentExecutionBudget.Current!.ProviderCallCount); // Before reservation.
            };
            var selected = f.Catalogue.Entries.First(x => x.Reference.Candidate == f.Operation.Candidate);
            var calls = new[]
            {
                Call("{}", "discover", "discover_effective_state"),
                Call("{}", "current", "read_current_source"),
                Call("{}", "answers", "read_guided_answers"), // Filled only from an actual preceding HTTP tool result.
                Call(JsonSerializer.Serialize(new { factId = f.Input.Original.Facts.Single().Id, passageStart = 0, passageCount = 16 }),
                    "history", "read_historical_source"),
                Call(Args(f.Withdrawn), "virtual")
            };
            // Independent complete helper preparations are numeric diagnostics, not native retention.
            void HelperBytes<T>(string name, T payload) => log.WriteLine($"helper={name} defaultBytes={JsonSerializer.SerializeToUtf8Bytes(payload).Length} "
                + $"webBytes={JsonSerializer.SerializeToUtf8Bytes(payload, JsonSerializerOptions.Web).Length} "
                + $"maxBytes={Math.Max(JsonSerializer.SerializeToUtf8Bytes(payload).Length, JsonSerializer.SerializeToUtf8Bytes(payload, JsonSerializerOptions.Web).Length)}");
            await using (var db = f.Open())
                HelperBytes("current", (await new TimelineFactGuidedCurrentSourceDelivery(f.Input, f.Store, f.Handle)
                    .PrepareReturnAsync(db, f.Scope, f.Actor.Id, false, f.Operation)).Payload);
            await using (var db = f.Open())
                HelperBytes("answers", (await new TimelineFactGuidedAnswerDelivery(f.Input, f.Store, f.Handle)
                    .PrepareReturnAsync(db, f.Scope, f.Actor.Id, false, f.Operation, f.Catalogue,
                        [new(selected.Reference, 0, selected.Text.Length, selected.Text),
                            new(selected.Reference, 0, selected.Text.Length, selected.Text)])).Payload);
            await using (var db = f.Open())
            {
                var fact = f.Input.Original.Facts.Single();
                HelperBytes("history", (await new TimelineFactGuidedHistoricalSourceDelivery(f.Input, f.Store, f.Handle, f.State.Anchor)
                    .PrepareReturnAsync(db, f.Scope, f.Actor.Id, false, f.Operation, f.Catalogue, f.State,
                        new TimelineFactGuidedReference.Historical(new(fact.Id)), fact, 0, 16)).Payload);
            }
            HelperBytes("virtual", Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(new TimelineFactGuidedContextDelivery(f.State.Anchor)
                .PrepareReturn(f.State, new TimelineFactGuidedReference.Virtual(f.Withdrawn))).Payload);
            Provider? provider = null;
            using var http = new HttpClient(provider = new Provider(turn =>
            {
                if (turn == 3)
                {
                    var id = PacketPayload(provider!, "discover").GetProperty("guidedAnswers")[0].GetProperty("answerId").GetGuid();
                    return Message(Call(JsonSerializer.Serialize(new { answerIds = new[] { id, id } }), "answers", "read_guided_answers"));
                }
                return turn <= calls.Length ? Message(calls[turn - 1]) : FinalMessage();
            }));
            using var usage = AgentCostSession.Start();
            TimelineFactGuidedExecution? result = null;
            AgentExecutionBudget? observedBudget = null;
            var failure = await Record.ExceptionAsync(async () => result = await conversation.RunAuthorizedAsync(() =>
            {
                observedBudget = AgentExecutionBudget.Current!;
                Assert.Equal(0, observedBudget.ProviderCallCount);
                Assert.Equal(0, usage.GetSnapshot().Totals.CallCount);
                Assert.NotNull(conversation.MeasuredInputCost); // Native no-send precedes lazy construction.
                return CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http, new(false));
            }, new { data = "one authorized singleton" }, counter));
            TraceHttp(3, provider.Requests);
            Assert.True(failure is null, $"Authorized chain count={counter.LastInputCost}; prepared={conversation.PreparedReturnCount}; {failure}");
            Assert.Equal(6, provider.Requests.Count);
            Assert.Equal(6, turns);
            Assert.Equal(6, observedBudget!.ProviderCallCount);
            Assert.InRange(counts[^1], 0, 121856);
            Assert.All(provider.Requests, packet =>
            {
                Assert.Equal(strict.GetRawText(), packet.GetProperty("response_format").GetRawText());
                Assert.True(packet.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean());
                Assert.Equal(TimelineFactGuidedReviewContract.NativeSchema.GetRawText(), packet.GetProperty("response_format")
                    .GetProperty("json_schema").GetProperty("schema").GetRawText());
            });
            var expanded = CustomOpenAIClient.GetStrictJsonSchemaSetting(CustomOpenAIClient.StrictJsonSchemaOptions(
                TimelineFactGuidedReviewContract.Schema, "timeline_fact_guided_review"))!.WireFormat;
            log.WriteLine($"nativeSavingBytes={Encoding.UTF8.GetByteCount(expanded.GetRawText()) - Encoding.UTF8.GetByteCount(strict.GetRawText())} "
                + $"nativeSavingUnits={6L * (Encoding.UTF8.GetByteCount(expanded.GetRawText()) - Encoding.UTF8.GetByteCount(strict.GetRawText()))} "
                + $"prepared={conversation.PreparedReturnCount} retained={conversation.ConfirmedRetentionCount} reservations={observedBudget.ProviderCallCount}");
            Assert.Equal(5, result!.RetainedEvidence.Count);
            Assert.Equal(5, conversation.ConfirmedRetentionCount);
            Assert.Empty(result.UnadmittedResult.GetProperty("additions").EnumerateArray());
            for (var i = 0; i < result.RetainedEvidence.Count; i++)
            {
                var retained = result.RetainedEvidence[i];
                var packet = provider.Requests[i + 1];
                var tool = packet.GetProperty("messages").EnumerateArray()
                    .Last(x => x.GetProperty("role").GetString() == "tool");
                Assert.Equal(retained.CallId, tool.GetProperty("tool_call_id").GetString());
                Assert.True(JsonElement.DeepEquals(retained.Payload, OwnedJson(tool.GetProperty("content").GetString()!)));
            }
            var discovery = result.RetainedEvidence[0].Payload.GetRawText();
            Assert.DoesNotContain(f.Withdrawn.Value.ToString(), discovery);
            Assert.DoesNotContain("baseline", discovery, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("catalogue", discovery, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(selected.Text, discovery);
            var current = result.RetainedEvidence[1].Payload;
            Assert.Equal(f.Input.Select(f.Operation.Candidate).Passages,
                current.GetProperty("passages").Deserialize<TimelineFactReviewPassage[]>(JsonSerializerOptions.Web));
            var answers = result.RetainedEvidence[2].Payload.GetProperty("passages").EnumerateArray().ToArray();
            Assert.Equal(2, answers.Length);
            Assert.All(answers, span =>
            {
                Assert.Equal(selected.Text, span.GetProperty("text").GetString());
                Assert.Equal(selected.Reference, span.GetProperty("reference").Deserialize<TimelineFactGuidedAnswerReference>(JsonSerializerOptions.Web));
                Assert.Equal(f.Operation.Candidate, selected.Reference.Candidate);
            });
            Assert.Equal("CompletePrepared", result.RetainedEvidence[3].Payload.GetProperty("scope").GetString());
            Assert.NotEqual(JsonValueKind.Null, result.RetainedEvidence[4].Payload.GetProperty("proof").ValueKind);
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            for (var repeat = 0; repeat < 2; repeat++)
                Assert.Same(result, await conversation.RequireIssuedCompletionAsync(result, f.Input, f.Handle, f.Operation, f.State, f.Caller));
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(6, provider.Requests.Count);
            Assert.Equal(6, observedBudget.ProviderCallCount);
            Assert.Equal(6, usage.GetSnapshot().Totals.CallCount);
            Assert.Equal(60, usage.GetSnapshot().Totals.TotalTokenCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
            Assert.Equal(0, conversation.PendingRetentionCount);
            Assert.Null(conversation.Failure);
            Assert.All(f.Opened, db => Assert.Throws<ObjectDisposedException>(() => db.ChangeTracker.Entries().ToArray()));
        });
    }

    /// <summary>Checks that discovery cannot stand in for the full proof packet needed to authorize a virtual repeat.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("removed")]
    [InlineData("altered")]
    public async Task Mixed_discovery_full_virtual_and_repeat_require_the_original_retained_full_payload(string mutation)
    {
        using var f = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            var counter = new TimelineFactReviewRequestCounter();
            var mutated = false;
            counter.ActualRequest = (messages, _, _, _) =>
            {
                var results = messages.SelectMany(x => x.Contents).OfType<FunctionResultContent>().ToArray();
                if (results.Length != 3 || mutation == "none") return;
                Assert.False(((JsonElement)results[0].Result!).TryGetProperty("returnId", out _));
                var full = results[1];
                if (mutation == "removed") messages.Single(x => x.Contents.Contains(full)).Contents.Clear();
                else
                {
                    var changed = JsonNode.Parse(((JsonElement)full.Result!).GetRawText())!;
                    changed["proof"]!["addition"]!["claim"] = "altered original literal";
                    full.Result = OwnedJson(changed.ToJsonString());
                }
                mutated = true;
            };
            using var provider = new Provider(turn => turn switch
            {
                1 => Message(Call("{}", "discover", "discover_effective_state")),
                2 or 3 => Message(Call(Args(f.Withdrawn), "proof-" + turn)),
                _ => FinalMessage()
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            Task<TimelineFactGuidedExecution> Execute() => conversation.RunAuthorizedAsync(
                () => CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http, new(false)), new { data = "mixed proof" }, counter);
            TimelineFactGuidedExecution? result = null;
            var error = await Record.ExceptionAsync(async () => result = await Execute());
            Assert.Equal(3, conversation.PreparedReturnCount);
            Assert.Equal(mutation != "none", mutated);
            if (mutation == "none")
            {
                Assert.Null(error);
                var evidence = result!.RetainedEvidence;
                Assert.Equal(3, evidence.Count);
                Assert.Equal(evidence[1].Payload.GetProperty("returnId").GetGuid(), evidence[2].Payload.GetProperty("previousSuccessfulReturnId").GetGuid());
                Assert.Equal(JsonValueKind.Object, evidence[1].Payload.GetProperty("proof").ValueKind);
                Assert.Equal(JsonValueKind.Null, evidence[2].Payload.GetProperty("proof").ValueKind);
                var full = provider.Requests[3].GetProperty("messages").EnumerateArray().Single(x =>
                    x.TryGetProperty("tool_call_id", out var id) && id.GetString() == "proof-2");
                Assert.True(JsonElement.DeepEquals(evidence[1].Payload, OwnedJson(full.GetProperty("content").GetString()!)));
            }
            else
            {
                Assert.IsType<TimelineFactConflictException>(error);
                Assert.Same(error, conversation.Failure);
                Assert.Same(error, await Record.ExceptionAsync(Execute));
            }
            Assert.Equal(mutation == "none" ? 3 : 2, conversation.ConfirmedRetentionCount);
            Assert.Equal(mutation == "none" ? 4 : 3, provider.Requests.Count);
            Assert.Equal(provider.Requests.Count, usage.GetSnapshot().Totals.CallCount);
            Assert.Equal(provider.Requests.Count, f.ObservedBudget!.ProviderCallCount);
            Assert.Equal(10 * provider.Requests.Count, usage.GetSnapshot().Totals.TotalTokenCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
            Assert.Equal(0, conversation.PendingRetentionCount);
            Assert.All(f.Opened, db => Assert.Throws<ObjectDisposedException>(() => db.ChangeTracker.Entries().ToArray()));
        });
    }

    /// <summary>Checks terminal cancellation during preflight or native capture and disposal of fresh scopes.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Cancellation_at_preflight_or_captured_native_response_is_terminal_and_disposes_fresh_scopes(int cancelAfterSends)
    {
        using var f = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            using var cancellation = new CancellationTokenSource();
            using var provider = new Provider(_ => FinalMessage());
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var observedBudgetToken = default(CancellationToken);
            var conversation = f.Conversation(() =>
            {
                observedBudgetToken = AgentExecutionBudget.Current!.Token;
                if (provider.Requests.Count == cancelAfterSends) cancellation.Cancel();
                return f.Caller;
            });
            var counter = new TimelineFactReviewRequestCounter();
            var factories = 0;
            Task<TimelineFactGuidedExecution> Execute() => conversation.RunAuthorizedAsync(() =>
            {
                factories++;
                return CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http, new(false));
            }, new { data = "cancel singleton" }, counter, cancellation.Token);
            var error = await Record.ExceptionAsync(Execute);
            Assert.IsAssignableFrom<OperationCanceledException>(error);
            Assert.True(observedBudgetToken.IsCancellationRequested);
            Assert.NotEqual(cancellation.Token, observedBudgetToken);
            Assert.Same(error, conversation.Failure);
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            Assert.Same(error, await Record.ExceptionAsync(Execute));
            var scopes = f.Opened.Count;
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(null,
                f.Input, f.Handle, f.Operation, f.State, f.Caller)));
            Assert.Equal(scopes, f.Opened.Count);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(cancelAfterSends, f.ObservedBudget!.ProviderCallCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
            Assert.Equal(cancelAfterSends, factories);
            Assert.Equal(cancelAfterSends, provider.Requests.Count);
            Assert.Equal(cancelAfterSends, usage.GetSnapshot().Totals.CallCount);
            Assert.Equal(0, conversation.ConfirmedRetentionCount);
            Assert.All(f.Opened, db => Assert.Throws<ObjectDisposedException>(() => db.ChangeTracker.Entries().ToArray()));
        });
    }

    /// <summary>Reads a selected tool result from the most recent captured native request.</summary>
    private static JsonElement PacketPayload(Provider provider, string callId) => OwnedJson(provider.Requests[^1]
        .GetProperty("messages").EnumerateArray().Single(x => x.TryGetProperty("tool_call_id", out var id)
            && id.GetString() == callId).GetProperty("content").GetString()!);

    /// <summary>Discovers issued answer IDs and verifies that selected IDs return full literals in request order.</summary>
    [Fact]
    public async Task Issued_current_answer_ids_are_discovered_then_read_in_selected_order_with_full_literals()
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true);
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            var counter = new TimelineFactReviewRequestCounter();
            Guid[] ids = [];
            Provider? provider = null;
            using var http = new HttpClient(provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "discover", "discover_effective_state"));
                if (turn == 2)
                {
                    var entries = PacketPayload(provider!, "discover").GetProperty("guidedAnswers").EnumerateArray().ToArray();
                    Assert.Equal(2, entries.Length);
                    Assert.All(entries, entry => Assert.Equal("answerId", Assert.Single(entry.EnumerateObject()).Name));
                    ids = entries.Select(x => x.GetProperty("answerId").GetGuid()).ToArray();
                    return Message(Call(JsonSerializer.Serialize(new { answerIds = new[] { ids[1], ids[0], ids[1] } }),
                        "answers", "read_guided_answers"));
                }
                return FinalMessage();
            }));
            var result = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "discover actual current answers" }, counter);
            var discovery = result.RetainedEvidence[0].Payload.GetRawText();
            Assert.All(f.Catalogue.Entries, entry =>
            {
                Assert.DoesNotContain(entry.Question, discovery);
                Assert.DoesNotContain(entry.Text, discovery);
                if (entry.Reference.Candidate != f.Operation.Candidate)
                    Assert.DoesNotContain(entry.Reference.AnswerId.ToString(), discovery);
            });
            var passages = result.RetainedEvidence[1].Payload.GetProperty("passages").EnumerateArray().ToArray();
            Assert.Equal(3, passages.Length);
            foreach (var (passage, id) in passages.Zip(new[] { ids[1], ids[0], ids[1] }))
            {
                var original = f.Catalogue.Entries.Single(x => x.Reference.AnswerId == id);
                Assert.Equal(original.Reference, passage.GetProperty("reference").Deserialize<TimelineFactGuidedAnswerReference>(JsonSerializerOptions.Web));
                Assert.Equal(original.Question, passage.GetProperty("question").GetString());
                Assert.Equal(original.Text, passage.GetProperty("text").GetString());
                Assert.Equal(0, passage.GetProperty("start").GetInt32());
                Assert.Equal(original.Text.Length, passage.GetProperty("length").GetInt32());
            }
            Assert.Equal(3, provider.Requests.Count);
            Assert.Equal(2, conversation.ConfirmedRetentionCount);
        });
    }

    /// <summary>Serializes the selected guided answer IDs without changing their order.</summary>
    private static string AnswerIds(params Guid[] ids) => JsonSerializer.Serialize(new { answerIds = ids });


    /// <summary>Checks that a prior authorization failure remains terminal on replay.</summary>
    private static async Task<Exception> AssertAuthorizedSticky(SourceFixture f, TimelineFactGuidedToolConversation conversation,
        Provider provider, TimelineFactReviewRequestCounter counter, int attempts, object? envelope = null, bool unreportedUsage = false)
    {
        using var http = new HttpClient(provider);
        using var usage = AgentCostSession.Start();
        var factories = 0;
        Task<TimelineFactGuidedExecution> Execute() => conversation.RunAuthorizedAsync(() =>
        {
            factories++;
            return CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http, new(false));
        }, envelope ?? new { data = "negative authorized singleton" }, counter);
        var first = await Record.ExceptionAsync(Execute);
        Assert.NotNull(first);
        Assert.Same(first, conversation.Failure);
        var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
        Assert.Same(first, await Record.ExceptionAsync(Execute));
        var scopes = f.Opened.Count;
        Assert.Same(first, await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(null,
            f.Input, f.Handle, f.Operation, f.State, f.Caller)));
        Assert.Equal(scopes, f.Opened.Count);
        Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
        Assert.Equal(attempts == 0 ? 0 : 1, factories);
        Assert.Equal(attempts, provider.Requests.Count);
        if (f.ObservedBudget is { } budget) Assert.Equal(attempts, budget.ProviderCallCount);
        Assert.Equal(attempts, usage.GetSnapshot().Totals.CallCount);
        if (unreportedUsage) Assert.Null(usage.GetSnapshot().Totals.TotalTokenCount);
        else Assert.Equal(10 * attempts, usage.GetSnapshot().Totals.TotalTokenCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        Assert.Equal(0, conversation.PendingRetentionCount);
        return first!;
    }

    /// <summary>Rejects an administrator-only dispatch principal before opening a source helper context.</summary>
    [Theory]
    [InlineData("read_current_source")]
    [InlineData("read_historical_source")]
    [InlineData("read_guided_answers")]
    public async Task Transient_dispatch_administrator_is_rejected_before_any_source_helper_scope(string name)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true);
        var original = f.Caller;
        Assert.False(original.Administrator);
        await f.ReadOnlyAsync(async () =>
        {
            var prerequisite = name == "read_guided_answers" ? 1 : 0;
            var selectedResponse = false;
            var selectedReads = 0;
            var transientRead = 0;
            var scopesAtDispatch = -1;
            var reads = new List<TimelineFactGuidedCaller>();
            var conversation = f.Conversation(() =>
            {
                var snapshot = original;
                // After the selected native response: two reads guard that response, two guard
                // invocation revalidation, then the fifth captures helper-dispatch authority.
                if (selectedResponse && ++selectedReads == 5)
                {
                    transientRead = selectedReads;
                    scopesAtDispatch = f.Opened.Count;
                    snapshot = original with { Administrator = true };
                }
                reads.Add(snapshot);
                return snapshot; // Every subsequent getter immediately reverts to the original.
            });
            Provider? provider = null;
            provider = new Provider(turn =>
            {
                if (turn == 1 && prerequisite == 1) return Message(Call("{}", "discover", "discover_effective_state"));
                if (turn > prerequisite + 1) return FinalMessage();
                var args = name switch
                {
                    "read_guided_answers" => AnswerIds(PacketPayload(provider!, "discover").GetProperty("guidedAnswers")[0].GetProperty("answerId").GetGuid()),
                    "read_historical_source" => JsonSerializer.Serialize(new { factId = f.Input.Original.Facts.Single().Id, passageStart = 0, passageCount = 16 }),
                    _ => "{}"
                };
                selectedResponse = true;
                return Message(Call(args, "selected", name));
            });
            Exception? rejection = null;
            var assertion = await Record.ExceptionAsync(async () =>
            {
                rejection = await AssertAuthorizedSticky(f, conversation, provider, new(), prerequisite + 1);
            });
            Assert.Equal(5, transientRead); // A changed getter sequence cannot silently bypass the injection.
            Assert.Equal(original with { Administrator = true }, Assert.Single(reads, x => x.Administrator));
            Assert.All(reads.Where(x => !x.Administrator), snapshot => Assert.Equal(original, snapshot));
            log.WriteLine($"tool={name} transientRead={transientRead} getterReads={reads.Count} "
                + $"scopesAfterDispatch={f.Opened.Count - scopesAtDispatch} prepared={conversation.PreparedReturnCount} "
                + $"retained={conversation.ConfirmedRetentionCount} sends={provider.Requests.Count}");
            Assert.Equal(scopesAtDispatch, f.Opened.Count); // Reject BEFORE opening any helper or later scope.
            Assert.Equal(prerequisite, conversation.PreparedReturnCount);
            Assert.Equal(prerequisite, conversation.ConfirmedRetentionCount);
            Assert.Null(assertion);
            Assert.Equal("Invalid guided virtual-proof conversation.", Assert.IsType<TimelineFactConflictException>(rejection).Message);
        });
    }

    /// <summary>Rejects a mismatched authorization binding before constructing the native provider.</summary>
    [Theory]
    [InlineData("handle")]
    [InlineData("capability")]
    [InlineData("store")]
    [InlineData("operation")]
    [InlineData("catalogue")]
    [InlineData("copied-catalogue")]
    [InlineData("input")]
    [InlineData("recapture")]
    [InlineData("anchor-baseline")]
    [InlineData("anchor-session")]
    [InlineData("anchor-facts")]
    public async Task Authorized_binding_mismatch_fails_before_lazy_provider(string change)
    {
        using var f = await SourceFixture.CreateAsync();
        using var foreign = await SourceFixture.CreateAsync();
        var input = f.Input;
        if (change == "recapture")
        {
            await using var db = f.Open();
            input = await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, f.Actor.Id, false);
            Assert.True(input.Baseline.Matches(f.Input.Baseline));
        }
        var anchor = f.State.Anchor;
        var state = change.StartsWith("anchor-", StringComparison.Ordinal) ? TimelineFactGuidedEffectiveState.Empty(new(
            change == "anchor-session" ? foreign.Handle.Id : anchor.SessionId,
            change == "anchor-baseline" ? new(anchor.Baseline.Identity, anchor.Baseline.AdditionIds) : anchor.Baseline,
            change == "anchor-facts" ? [] : anchor.OriginalFacts)) : f.State;
        var catalogue = change == "catalogue" ? foreign.Catalogue : change == "copied-catalogue"
            ? new(f.Catalogue.SessionId, f.Catalogue.Baseline, f.Catalogue.Version, f.Catalogue.RequestingCandidate,
                f.Catalogue.Operation, f.Catalogue.Entries) : f.Catalogue;
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation(input: change == "input" ? foreign.Input : input,
                store: change == "store" ? foreign.Store : f.Store,
                handle: change == "handle" ? foreign.Handle : change == "capability" ? new(f.Handle.Id, "invalid-capability") : f.Handle,
                operation: change == "operation" ? foreign.Operation : f.Operation, catalogue: catalogue, state: state);
            using var provider = new Provider(_ => FinalMessage());
            Assert.IsType<TimelineFactConflictException>(await AssertAuthorizedSticky(f, conversation, provider, new(), 0));
            Assert.Equal(0, conversation.PreparedReturnCount);
        });
    }

    /// <summary>Enumerates caller, lifetime, and persisted evidence drift cases for revalidation.</summary>
    public static IEnumerable<object[]> AuthorityDriftCases() =>
        from change in new[] { "source", "generation", "history", "imported", "permission", "write-permission", "revision", "actor", "scope", "admin", "finished", "replaced", "session" }
        from boundary in new[] { "preflight", "read", "response", "helper-read" }
        where change != "admin" || boundary != "preflight" // Initial trusted admin is valid; only in-run drift is a mismatch.
        select new object[] { change, boundary };

    /// <summary>Rechecks original authority and live operation after reads and native responses.</summary>
    [Theory]
    [MemberData(nameof(AuthorityDriftCases))]
    public async Task Original_authority_and_live_operation_are_rechecked_across_reads_and_native_responses(string change, string boundary)
    {
        using var f = await SourceFixture.CreateAsync();
        var trusted = f.Caller;
        var conversation = f.Conversation(() => trusted);
        string? expectedRows = null, expectedProgress = null;
        async Task Drift()
        {
            if (change is "actor" or "scope" or "admin") trusted = change switch
            {
                "actor" => trusted with { ActorId = Guid.NewGuid() },
                "scope" => trusted with { Scope = trusted.Scope with { EntryId = Guid.NewGuid() } },
                _ => trusted with { Administrator = true }
            };
            else if (change == "session") Assert.True(f.Store.Cancel(f.Handle, f.Input.Baseline));
            else if (change is "finished" or "replaced")
            {
                Assert.True(f.Operation.TryComplete());
                if (change == "replaced") Assert.NotNull(f.Store.ReserveOperation(f.Handle, f.Input.Baseline,
                    f.Operation.Version, f.Operation.Candidate)); // Remains live until the owning store is disposed.
            }
            else await f.ChangeAsync(change);
            // Explicit expected post-fixture-mutation baselines, never attributed to execution.
            expectedRows = f.Image();
            expectedProgress = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
        }
        if (boundary == "preflight") await Drift();
        await f.ReadOnlyAsync(async () =>
        {
            using var provider = new Provider(turn => boundary == "helper-read" && turn == 1
                ? Message(Call("{}", "current", "read_current_source")) : FinalMessage());
            if (boundary == "response") provider.BeforeReply = Drift;
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void BlockRead() { entered.TrySetResult(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); }
            if (boundary == "read") f.OnRead = BlockRead;
            if (boundary == "helper-read")
            {
                var initialScopes = f.Opened.Count;
                // Two preflight scopes, native request/response guards, invocation guard, then helper.
                f.OnOpen = number => { if (number == initialScopes + 6) f.OnRead = BlockRead; };
            }
            var pending = Task.Run(() => AssertAuthorizedSticky(f, conversation, provider, new(), boundary is "response" or "helper-read" ? 1 : 0,
                unreportedUsage: change == "session" && boundary == "response"));
            try
            {
                if (boundary is "read" or "helper-read") { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); await Drift(); }
            }
            finally { f.OnOpen = null; f.OnRead = null; release.Set(); }
            var error = await pending;
            Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException or OperationCanceledException, error.ToString());
            Assert.InRange(conversation.PreparedReturnCount, 0, boundary == "helper-read" ? 1 : 0);
            Assert.Equal(0, conversation.ConfirmedRetentionCount);
        }, () => expectedRows!, () => expectedProgress!);
    }

    /// <summary>Requires answer IDs to pass closed validation together before preparing any result.</summary>
    [Theory]
    [InlineData("empty")]
    [InlineData("malformed")]
    [InlineData("not-array")]
    [InlineData("null")]
    [InlineData("number")]
    [InlineData("object")]
    [InlineData("empty-guid")]
    [InlineData("unknown")]
    [InlineData("foreign")]
    [InlineData("question")]
    [InlineData("persisted")]
    [InlineData("valid-then-invalid")]
    [InlineData("bad-guid")]
    [InlineData("missing")]
    [InlineData("old-selections")]
    [InlineData("duplicate-key")]
    [InlineData("quote")]
    [InlineData("start")]
    [InlineData("length")]
    [InlineData("namespace")]
    public async Task Answer_ID_admission_is_closed_and_atomic_before_helper_preparation(string change)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true);
        using var foreign = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            Provider? provider = null;
            provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "discover", "discover_effective_state"));
                if (turn > 2) return FinalMessage();
                var id = PacketPayload(provider!, "discover").GetProperty("guidedAnswers")[0].GetProperty("answerId").GetGuid();
                var raw = change switch
                {
                    "empty" => AnswerIds(), "malformed" => "{", "not-array" => "{\"answerIds\":42}",
                    "null" => "{\"answerIds\":[null]}", "number" => "{\"answerIds\":[42]}",
                    "object" => "{\"answerIds\":[{}]}", "empty-guid" => AnswerIds(Guid.Empty),
                    "unknown" => AnswerIds(Guid.NewGuid()), "foreign" => AnswerIds(foreign.Catalogue.Entries[0].Reference.AnswerId),
                    "question" => AnswerIds(f.Catalogue.Entries.First(x => x.Reference.AnswerId == id).Reference.QuestionId),
                    "persisted" => AnswerIds(f.PersistedAnswerId), "valid-then-invalid" => AnswerIds(id, Guid.NewGuid()),
                    "bad-guid" => "{\"answerIds\":[\"not-a-guid\"]}", "missing" => "{}", "old-selections" => "{\"selections\":[]}",
                    "duplicate-key" => AnswerIds(id).Replace("{", "{\"answerIds\":[],"),
                    _ => AnswerIds(id).Replace("{", "{\"" + change + "\":\"untrusted\",")
                };
                return Message(Call(raw, "answers", "read_guided_answers"));
            });
            var conversation = f.Conversation();
            await AssertAuthorizedSticky(f, conversation, provider, new(), 2);
            Assert.Equal(1, conversation.PreparedReturnCount); // Only discovery, not even one valid answer selection.
            Assert.Equal(1, conversation.ConfirmedRetentionCount);
        });
    }

    /// <summary>Supplies source tool and retained-packet mutations for the lossless retention matrix.</summary>
    public static IEnumerable<object[]> SourceRetentionCases() =>
        from tool in new[] { "discover_effective_state", "read_current_source", "read_guided_answers", "read_historical_source" }
        from mutation in new[] { "removed", "altered", "wrong-id", "order", "duplicate", "prepared-not-retained", "helper-failure" }
        select new object[] { tool, mutation };

    /// <summary>Requires exact ordered retention in the next native packet and treats helper failure as terminal.</summary>
    [Theory]
    [MemberData(nameof(SourceRetentionCases))]
    public async Task Every_source_return_needs_exact_ordered_native_retention_and_helper_failure_is_terminal(string name, string mutation)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true);
        await f.ReadOnlyAsync(async () =>
        {
            var prerequisite = name == "read_guided_answers" ? 1 : 0;
            var conversation = f.Conversation(limits: mutation == "helper-failure"
                ? new() { MaximumToolReplyBytes = name == "discover_effective_state" ? 1 : 512 } : null);
            var counter = new TimelineFactReviewRequestCounter();
            var mutated = false;
            counter.ActualRequest = (messages, _, _, _) =>
            {
                var results = messages.SelectMany(x => x.Contents).OfType<FunctionResultContent>().ToArray();
                if (results.Length != prerequisite + 1 || mutation == "helper-failure") return;
                var tool = messages.Single(x => x.Contents.Contains(results[^1]));
                var assistant = messages.Single(x => x.Contents.OfType<FunctionCallContent>().Any(c => c.CallId == "selected"));
                var call = assistant.Contents[0];
                switch (mutation)
                {
                    case "removed": tool.Contents.Clear(); break;
                    case "altered": results[^1].Result = OwnedJson("{\"altered\":true}"); break;
                    case "wrong-id": tool.Contents[0] = new FunctionResultContent("wrong", results[^1].Result); break;
                    case "order": assistant.Contents[0] = results[^1]; tool.Contents[0] = call; break;
                    case "duplicate": tool.Contents.Add(results[^1]); break;
                    case "prepared-not-retained": assistant.Contents.Clear(); tool.Contents.Clear(); break;
                }
                mutated = true;
            };
            Provider? provider = null;
            provider = new Provider(turn =>
            {
                if (turn == 1 && prerequisite == 1) return Message(Call("{}", "discover", "discover_effective_state"));
                if (turn > prerequisite + 1) return FinalMessage(); // SDK must not continue after a swallowed helper error.
                var args = name switch
                {
                    "read_guided_answers" => AnswerIds(PacketPayload(provider!, "discover").GetProperty("guidedAnswers")[0].GetProperty("answerId").GetGuid()),
                    "read_historical_source" => JsonSerializer.Serialize(new { factId = f.Input.Original.Facts.Single().Id, passageStart = 0, passageCount = 16 }),
                    _ => "{}"
                };
                return Message(Call(args, "selected", name));
            });
            var error = await AssertAuthorizedSticky(f, conversation, provider, counter, prerequisite + 1);
            Assert.IsType<TimelineFactConflictException>(error);
            Assert.Equal(mutation != "helper-failure", mutated);
            Assert.Equal(prerequisite + (mutation == "helper-failure" ? 0 : 1), conversation.PreparedReturnCount);
            Assert.Equal(prerequisite, conversation.ConfirmedRetentionCount);
        });
    }

    /// <summary>Checks that resource errors do not create retained evidence or a reusable execution.</summary>
    [Theory]
    [InlineData("serialization")]
    [InlineData("continuation-overflow")]
    [InlineData("oversize-envelope")]
    [InlineData("input-preflight")]
    public async Task Authorized_resource_failures_are_terminal_without_unearned_retention(string failure)
    {
        using var f = await SourceFixture.CreateAsync(proofDepth: failure == "serialization" ? 70 : 0);
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = new Provider(turn => turn == 1 ? Message(Call(Args(f.Withdrawn),
                failure == "continuation-overflow" ? new string('c', 180000) : "proof")) : FinalMessage());
            var beforeProvider = failure is "oversize-envelope" or "input-preflight";
            var error = await AssertAuthorizedSticky(f, conversation, provider, new(), beforeProvider ? 0 : 1,
                new { data = new string('x', failure == "oversize-envelope" ? 8 * 1024 * 1024 + 1 : failure == "input-preflight" ? 180000 : 1) });
            if (failure is "continuation-overflow" or "input-preflight") Assert.IsType<AgentInputBudgetException>(error);
            if (failure == "serialization") Assert.True(error is JsonException or InvalidOperationException, error.ToString());
            Assert.Equal(0, conversation.ConfirmedRetentionCount);
        });
    }

    /// <summary>Distinguishes active discovery from readability of original history and guided proof after withdrawal.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Active_discovery_excludes_withdrawals_but_original_history_and_GUIDED_proof_remain_readable(bool withdrawHistory)
    {
        using var f = await SourceFixture.CreateAsync(richState: true, withdrawHistory: withdrawHistory);
        await f.ReadOnlyAsync(async () =>
        {
            Provider? provider = null;
            using var http = new HttpClient(provider = new Provider(turn => turn switch
            {
                1 => Message(Call(Args(f.Withdrawn), "proof")),
                2 => Message(Call(AnswerIds(PacketPayload(provider!, "proof").GetProperty("proof").GetProperty("evidence")
                    .GetProperty("guidedOrigins")[0].GetProperty("reference").GetProperty("answerId").GetGuid()), "answers", "read_guided_answers")),
                3 => Message(Call("{}", "discover", "discover_effective_state")),
                4 => Message(Call(JsonSerializer.Serialize(new { factId = f.Input.Original.Facts.Single().Id, passageStart = 0, passageCount = 16 }), "history", "read_historical_source")),
                _ => FinalMessage()
            }));
            var result = await f.Conversation().RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "retained earlier GUIDED reference" }, new());
            var discovery = result.RetainedEvidence[2].Payload;
            Assert.Empty(discovery.GetProperty("guidedAnswers").EnumerateArray());
            Assert.Equal(withdrawHistory ? 0 : 1, discovery.GetProperty("historical").GetArrayLength());
            Assert.Equal(f.State.ActiveOutputs.Single().Id.Value, Assert.Single(discovery.GetProperty("virtual").EnumerateArray()).GetProperty("outputId").GetGuid());
            Assert.DoesNotContain(f.Withdrawn.Value.ToString(), discovery.GetRawText());
            var original = f.Catalogue.Entries.Single();
            Assert.Equal(original.Text, Assert.Single(result.RetainedEvidence[1].Payload.GetProperty("passages").EnumerateArray()).GetProperty("text").GetString());
            Assert.NotEqual(f.Operation.Candidate, original.Reference.Candidate);
            Assert.Equal("CompletePrepared", result.RetainedEvidence[3].Payload.GetProperty("scope").GetString());
            Assert.Equal(5, provider.Requests.Count);
        });
    }

    /// <summary>Checks repeatable readback of the exact issued instance without consuming the operation.</summary>
    [Fact]
    public async Task Issued_completion_exact_native_instance_is_repeatable_without_consuming_operation()
    {
        using var f = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = new Provider(turn => turn == 1 ? Message(Call("{}", "current", "read_current_source")) : FinalMessage());
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var result = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "owned completion" }, new());
            var budget = f.ObservedBudget!;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var json = result.UnadmittedResult.GetRawText();
            var evidence = JsonSerializer.Serialize(result.RetainedEvidence);
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            for (var repeat = 0; repeat < 2; repeat++)
            {
                var scopes = f.Opened.Count;
                Assert.Same(result, await conversation.RequireIssuedCompletionAsync(result, f.Input, f.Handle,
                    f.Operation, f.State, f.Caller with { })); // Whole trusted value, not caller-record identity.
                Assert.Equal(scopes + 1, f.Opened.Count);
                Assert.True(f.Operation.IsLive);
            }
            Assert.Equal(json, result.UnadmittedResult.GetRawText());
            Assert.Equal(evidence, JsonSerializer.Serialize(result.RetainedEvidence));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(2, provider.Requests.Count);
            Assert.Equal(2, budget.ProviderCallCount);
            Assert.Equal(1, conversation.PreparedReturnCount);
            Assert.Equal(1, conversation.ConfirmedRetentionCount);
            Assert.Null(conversation.Failure);
        });
    }

    /// <summary>Requires exact private completion identity before opening any read contexts.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("forged")]
    [InlineData("clone")]
    [InlineData("copied")]
    [InlineData("owner")]
    [InlineData("completion")]
    [InlineData("input")]
    [InlineData("recapture")]
    [InlineData("handle")]
    [InlineData("handle-copy")]
    [InlineData("operation")]
    [InlineData("predecessor")]
    [InlineData("predecessor-copy")]
    [InlineData("caller-actor")]
    [InlineData("caller-scope")]
    [InlineData("caller-admin")]
    public async Task Issued_completion_requires_exact_private_identity_before_opening_contexts(string change)
    {
        using var f = await SourceFixture.CreateAsync();
        using var foreign = change is "owner" or "completion" or "input" or "handle" or "operation" or "predecessor"
            ? await SourceFixture.CreateAsync() : null;
        async Task Exercise()
        {
            var conversation = f.Conversation();
            using var provider = new Provider(turn => turn % 2 == 1 ? Message(Call("{}", "current", "read_current_source")) : FinalMessage());
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            Task<TimelineFactGuidedExecution> Complete(TimelineFactGuidedToolConversation owner) => owner.RunAuthorizedAsync(
                () => CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http, new(false)), new { data = "exact issuance" }, new());
            var result = await Complete(conversation);
            var budget = f.ObservedBudget!;
            var target = conversation;
            var targetFixture = f;
            TimelineFactGuidedExecution? candidate = change switch
            {
                "null" => null,
                "forged" => new(result.UnadmittedResult, result.RetainedEvidence),
                "clone" => result with { },
                "copied" => new(result.UnadmittedResult.Clone(), Array.AsReadOnly(result.RetainedEvidence.Select(x =>
                    new TimelineFactGuidedRetainedTool(x.CallId, x.Tool, x.Arguments.Clone(), x.Payload.Clone())).ToArray())),
                _ => result
            };
            TimelineFactGuidedExecution owned = result;
            if (change is "owner" or "completion")
            {
                var other = foreign!.Conversation();
                var otherResult = await Complete(other);
                if (change == "owner") { target = other; targetFixture = foreign; owned = otherResult; }
                else candidate = otherResult;
            }
            var originalInput = change == "input" ? foreign!.Input : f.Input;
            if (change == "recapture")
            {
                await using var db = f.Open();
                originalInput = await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, f.Actor.Id, false);
                Assert.True(originalInput.Baseline.Matches(f.Input.Baseline));
            }
            var caller = change switch
            {
                "caller-actor" => f.Caller with { ActorId = Guid.NewGuid() },
                "caller-scope" => f.Caller with { Scope = f.Scope with { EntryId = Guid.NewGuid() } },
                "caller-admin" => f.Caller with { Administrator = true },
                _ => f.Caller
            };
            var questions = JsonSerializer.Serialize(new[] { f.Store.GetQuestions(f.Handle, f.Input.Baseline),
                foreign?.Store.GetQuestions(foreign.Handle, foreign.Input.Baseline) });
            var scopes = f.Opened.Count + (foreign?.Opened.Count ?? 0);
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var error = await Record.ExceptionAsync(() => target.RequireIssuedCompletionAsync(candidate, originalInput,
                change == "handle" ? foreign!.Handle : change == "handle-copy" ? new(f.Handle.Id, f.Handle.Capability) : f.Handle,
                change == "operation" ? foreign!.Operation : f.Operation,
                change == "predecessor" ? foreign!.State : change == "predecessor-copy" ? TimelineFactGuidedEffectiveState.Empty(f.State.Anchor) : f.State, caller));
            Assert.IsType<TimelineFactConflictException>(error);
            Assert.Same(error, target.Failure);
            Assert.Same(error, await Record.ExceptionAsync(() => target.RequireIssuedCompletionAsync(owned, targetFixture.Input,
                targetFixture.Handle, targetFixture.Operation, targetFixture.State, targetFixture.Caller)));
            Assert.Equal(scopes, f.Opened.Count + (foreign?.Opened.Count ?? 0));
            Assert.Equal(questions, JsonSerializer.Serialize(new[] { f.Store.GetQuestions(f.Handle, f.Input.Baseline),
                foreign?.Store.GetQuestions(foreign.Handle, foreign.Input.Baseline) }));
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(2, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
        }
        if (foreign is null) await f.ReadOnlyAsync(Exercise);
        else await f.ReadOnlyAsync(() => foreign.ReadOnlyAsync(Exercise));
    }

    /// <summary>Checks that a failed completion remains terminal and revokes earlier native capability.</summary>
    [Theory]
    [InlineData("before")]
    [InlineData("native-failure")]
    [InlineData("virtual-only")]
    [InlineData("cancelled")]
    [InlineData("cancel-during-read")]
    [InlineData("source")]
    [InlineData("finished")]
    [InlineData("operation-cancelled")]
    [InlineData("caller-actor")]
    [InlineData("caller-scope")]
    [InlineData("caller-admin")]
    [InlineData("caller-after-read")]
    [InlineData("authorized-rerun")]
    [InlineData("legacy-rerun")]
    public async Task Issued_completion_failure_is_sticky_and_revokes_previous_native_capability(string change)
    {
        using var f = await SourceFixture.CreateAsync();
        string? expectedRows = null, expectedProgress = null;
        await f.ReadOnlyAsync(async () =>
        {
            var trusted = f.Caller;
            var conversation = change == "virtual-only" ? new TimelineFactGuidedToolConversation(f.State) : f.Conversation(() => trusted);
            using var provider = new Provider(_ => change == "native-failure"
                ? Message(Call("{}", "unknown", "unknown_tool")) : FinalMessage());
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var counter = new TimelineFactReviewRequestCounter();
            Task<TimelineFactGuidedExecution> Execute() => conversation.RunAuthorizedAsync(
                () => CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http, new(false)), new { data = "terminal ownership" }, counter);
            TimelineFactGuidedExecution? result = null;
            Exception? prior = null;
            AgentExecutionBudget? budget = null;
            if (change == "virtual-only")
            {
                using var step = Budget(counter);
                await Run(conversation, http, counter);
                budget = step;
            }
            else if (change != "before")
            {
                prior = await Record.ExceptionAsync(async () => result = await Execute());
                Assert.Equal(change == "native-failure", prior is not null);
                budget = f.ObservedBudget;
            }
            using var cancellation = new CancellationTokenSource();
            if (change == "cancelled") cancellation.Cancel();
            if (change == "cancel-during-read") f.OnRead = cancellation.Cancel;
            if (change == "source") { await f.ChangeAsync("source"); expectedRows = f.Image(); }
            if (change == "finished") Assert.True(f.Operation.TryComplete());
            if (change == "operation-cancelled") f.Operation.Dispose();
            if (change is "finished" or "operation-cancelled")
                expectedProgress = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
            if (change == "caller-actor") trusted = trusted with { ActorId = Guid.NewGuid() };
            if (change == "caller-scope") trusted = trusted with { Scope = trusted.Scope with { EntryId = Guid.NewGuid() } };
            if (change == "caller-admin") trusted = trusted with { Administrator = true };
            if (change == "caller-after-read") f.OnRead = () => trusted = trusted with { Administrator = true };
            var scopes = f.Opened.Count;
            var sends = provider.Requests.Count;
            var reservations = budget?.ProviderCallCount;
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            if (change == "authorized-rerun") prior = await Record.ExceptionAsync(Execute);
            if (change == "legacy-rerun") prior = await Record.ExceptionAsync(() => Run(conversation, http, counter));
            var error = await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(result, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, cancellation.Token));
            Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
            if (change is "authorized-rerun" or "legacy-rerun") Assert.IsType<TimelineFactConflictException>(prior);
            if (prior is not null) Assert.Same(prior, error);
            Assert.Same(error, conversation.Failure);
            Assert.Equal(scopes + (change is "source" or "cancel-during-read" or "caller-after-read" ? 1 : 0), f.Opened.Count);
            trusted = f.Caller; // Restoring a transient caller cannot revive a poisoned capability.
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(result,
                f.Input, f.Handle, f.Operation, f.State, f.Caller)));
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(reservations, budget?.ProviderCallCount);
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
        }, () => expectedRows, () => expectedProgress);
    }

    /// <summary>Checks that drift in the last historical context blocks both admission and publication.</summary>
    [Theory]
    [InlineData(false, false, "historical-source")]
    [InlineData(false, true, "historical-source")]
    [InlineData(true, false, "historical-source")]
    [InlineData(true, true, "historical-source")]
    [InlineData(false, false, "historical-answer")]
    [InlineData(false, true, "historical-answer")]
    [InlineData(true, false, "historical-answer")]
    [InlineData(true, true, "historical-answer")]
    [InlineData(false, false, "historical-actual-answer")]
    [InlineData(false, true, "historical-actual-answer")]
    [InlineData(true, false, "historical-actual-answer")]
    [InlineData(true, true, "historical-actual-answer")]
    public async Task Native_historical_issuance_B1_rejects_drift_at_admission_and_publication_last_context(
        bool cached, bool publication, string change)
    {
        using var f = await SourceFixture.CreateAsync(historicalRecipe: change == "historical-actual-answer" ? "imported"
            : change == "historical-answer" ? "clarification" : "entry");
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = HistoricalIssuanceProvider();
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "late historical fence" }, new());
            var budget = f.ObservedBudget!;
            Task<TimelineFactGuidedResponse> Issue() => conversation.IssueHistoricalResponseAsync(execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            if (cached) Assert.NotNull(await Issue());
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var opened = f.Opened.Count;
            // The final comparison admission ends at +29/+15; publication's final context is +30/+16.
            // Keep these exact boundaries: removing opens or skipping the mutation must fail this test.
            var targetOpen = opened + (cached ? 16 : 30) - (publication ? 0 : 1);
            var firedAt = 0;
            f.OnOpen = count =>
            {
                if (count != targetOpen) return;
                firedAt = count;
                f.OnOpen = null;
                f.ChangeAsync(change).GetAwaiter().GetResult();
                expectedRows = f.Image();
            };
            var error = await Record.ExceptionAsync(Issue);
            f.OnOpen = null;
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
            Assert.Equal(targetOpen, firedAt);
            Assert.NotNull(expectedRows);
            log.WriteLine($"B1 cached={cached} publication={publication} change={change} firedAt={firedAt - opened} "
                + $"opens={f.Opened.Count - opened} error={error?.GetType().Name ?? "NONE"}");
            Assert.IsType<TimelineFactConflictException>(error);
            // ChangeAsync and Image each open one fixture-only context; no unchecked execution open follows.
            Assert.Equal(targetOpen + 2, f.Opened.Count);
            Assert.Same(error, conversation.Failure);
            Assert.Same(error, await Record.ExceptionAsync(Issue));
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.IssueOriginalResponseAsync(execution,
                f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)));
        }, () => expectedRows);
    }

    // Historical issuance fixtures derive target, source, quote and origin values from actual native packets.
    /// <summary>Scripts historical delivery and a final result with optional target and history evidence.</summary>
    private static Provider HistoricalIssuanceProvider(JsonElement? priorTarget = null, bool targets = true, bool readHistory = true)
    {
        Provider? provider = null;
        return provider = new Provider(turn =>
        {
            if (turn == 1) return Message(Call("{}", "discovery", "discover_effective_state"));
            if (turn == 2) return Message(Call("{}", "current", "read_current_source"));
            var target = priorTarget ?? PacketPayload(provider!, "discovery").GetProperty("historical")[0];
            if (turn == 3 && readHistory) return Message(Call(JsonSerializer.Serialize(new
                { factId = target.GetProperty("factId").GetGuid(), passageStart = 0, passageCount = 16 }), "history", "read_historical_source"));
            var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var p = current.Passages.First(x => x.Field == "Title");
            var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
            var addition = new TimelineFactGuidedWireAddition("  Duplicate model claim 🧭\r\n ", "owner", "Person", origin.Quote, [origin, origin]);
            var binding = new TimelineFactGuidedWireTarget("Historical", target.GetProperty("factId").GetGuid(),
                target.GetProperty("sourceFingerprint").GetString(), null, null);
            var passages = readHistory ? PacketPayload(provider!, "history")
                .Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!.Passages : [];
            var quote = passages.FirstOrDefault(x => x.Field == "Answer")?.Text
                ?? passages.FirstOrDefault(x => x.Field == "Content")?.Text ?? target.GetProperty("claim").GetString()!;
            var assessment = new TimelineFactGuidedWireAssessment(binding, 0, target.GetProperty("claim").GetString()!, quote,
                [], addition.Text, addition.SourceQuote, "Contradiction", true, " Original scope. ", "  Original explanation 🧭\r\n ");
            var authored = new TimelineFactGuidedReviewResult([addition, addition, addition], targets
                ? [new(binding, " First original reason. ", 2), new(binding, " Second original reason. ", 0)] : [],
                [new("  Unpublished historical question? ", " Original reason. ")], targets
                    ? [assessment, assessment with { InvalidatingAdditionIndex = 2, Relationship = "ExplicitSupersession" }] : []);
            return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(authored,
                new JsonSerializerOptions(TimelineFactGuidedReviewContract.Json) { WriteIndented = true }) };
        });
    }

    /// <summary>Checks that the historical route preserves alternative provenance and supports pure repeat readback.</summary>
    [Theory]
    [InlineData("entry")]
    [InlineData("direct")]
    [InlineData("clarification")]
    [InlineData("imported")]
    [InlineData("inactive")]
    public async Task Native_historical_issuance_preserves_lossless_alternatives_and_pure_readback(string recipe)
    {
        using var f = await SourceFixture.CreateAsync(richState: true, withdrawHistory: recipe == "inactive",
            historicalRecipe: recipe == "inactive" ? "entry" : recipe);
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            JsonElement? target = null;
            var warmSends = 0;
            if (recipe == "inactive")
            {
                using var warm = new Provider(turn => turn == 1 ? Message(Call("{}", "discovery", "discover_effective_state")) : FinalMessage());
                using var warmHttp = new HttpClient(warm);
                await f.Conversation(state: TimelineFactGuidedEffectiveState.Empty(f.State.Anchor)).RunAuthorizedAsync(
                    () => CustomOpenAIClient.CreateReviewClient("fake-offline-credential", warmHttp, new(false)), new { data = "original discovery" }, new());
                target = PacketPayload(warm, "discovery").GetProperty("historical")[0].Clone();
                warmSends = warm.Requests.Count;
                Assert.Empty(f.State.ActiveHistory);
            }
            var conversation = f.Conversation();
            using var provider = HistoricalIssuanceProvider(target);
            using var http = new HttpClient(provider);
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "historical originals", target }, new());
            var budget = f.ObservedBudget!;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedResponse> Issue() => conversation.IssueHistoricalResponseAsync(execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            var opened = f.Opened.Count;
            var response = await Issue();
            Assert.Equal(opened + 30, f.Opened.Count);
            var associationField = typeof(TimelineFactGuidedToolConversation).GetField("issuedResponse",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var association = associationField.GetValue(conversation)!;
            var admission = (TimelineFactGuidedReviewAdmission)association.GetType().GetProperty("Admission")!.GetValue(association)!;
            Assert.True(admission.IsHistoricalFor(f.State));
            Assert.False(admission.IsOriginalFor(f.State));
            Assert.Equal(2, admission.OriginalEvidence.GetProperty("Historical").GetArrayLength());
            var copy = (TimelineFactGuidedEffectiveState)typeof(object).GetMethod("MemberwiseClone",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(f.State, null)!;
            Assert.Equal(f.State.Identity, copy.Identity);
            Assert.False(admission.IsHistoricalFor(copy));
            Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareHistorical(copy, admission));
            Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareOriginal(f.State, admission));
            Assert.Equal(execution.UnadmittedResult.GetRawText(), response.ParsedResponse.GetRawText());
            Assert.Equal(new[] { f.Operation.Candidate }, response.Assignments);
            Assert.Equal(3, response.Outputs.Count);
            Assert.Equal(3, response.Outputs.Select(x => x.Id).Distinct().Count());
            Assert.Equal(2, response.Intents.Count);
            Assert.Equal(new[] { 0, 1 }, response.Intents.Select(x => x.Id.LocalIndex));
            Assert.Equal(new[] { response.Outputs[2].Id, response.Outputs[0].Id }, response.Intents.Select(x => x.Cause));
            Assert.All(response.Intents, intent => Assert.Equal(Historical(f.State.Anchor.OriginalFacts.Single()), intent.Target));
            var original = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
            foreach (var intent in response.Intents)
            {
                var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                Assert.Equal(original.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                Assert.Equal(1 - intent.Id.LocalIndex, native.AssessmentIndex); // Reordered assessments, not intent positions.
                Assert.Equal(JsonSerializer.Serialize(original.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                Assert.Equal(native.Invalidation.Target, native.Assessment.Target);
                Assert.Equal(native.Invalidation.InvalidatingAdditionIndex, native.Assessment.InvalidatingAdditionIndex);
                Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)native.Assessment.TargetOrigins).Clear());
            }
            foreach (var output in response.Outputs)
            {
                Assert.Equal(original.Additions[output.LocalIndex].Text, output.Addition.Claim);
                Assert.Equal(original.Additions[output.LocalIndex].Origins, output.Evidence.NativeOrigins);
                Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)output.Evidence.NativeOrigins!).Clear());
            }
            // The value union also freezes nonempty origin sequences; this is not admission of that unsupported subset.
            var mutableOrigins = original.Additions[0].Origins.ToList();
            var frozen = new TimelineFactGuidedIntentOriginal.Native(original.Invalidations[0],
                original.InvalidationAssessments[1] with { TargetOrigins = mutableOrigins }, 1);
            mutableOrigins.Clear();
            Assert.Equal(2, frozen.Assessment.TargetOrigins.Count);
            Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)frozen.Assessment.TargetOrigins).Clear());
            Assert.Same(response, await Issue());
            Assert.Same(response, await Issue());
            Assert.Same(association, associationField.GetValue(conversation));
            Assert.Equal(opened + 62, f.Opened.Count); // Two full historical reauthentications, no proof replacement.
            var active = response.Outputs.Select(x => x.Id).ToArray();
            Assert.Throws<ArgumentException>(() => f.State.Prepare(f.State.Anchor, f.State.Identity, [response], active, response.Intents.Select(x => x.Id)));
            Assert.Throws<ArgumentException>(() => f.State.Prepare(f.State.Anchor, f.State.Identity, [response], [response.Outputs[0].Id], [response.Intents[0].Id]));
            var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], active, [response.Intents[0].Id]).Next;
            Assert.Empty(next.ActiveHistory);
            var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
            Assert.Equal(f.State.Anchor.OriginalFacts, withdrawn.ActiveHistory);
            var reselected = withdrawn.Prepare(withdrawn.Anchor, withdrawn.Identity, [], [response.Outputs[0].Id], [response.Intents[1].Id]).Next;
            Assert.Equal(response.Intents[1], Assert.Single(reselected.SelectedIntents));
            var delivery = new TimelineFactGuidedContextDelivery(next.Anchor);
            foreach (var output in response.Outputs)
            {
                var reference = new TimelineFactGuidedReference.Virtual(output.Id);
                Assert.DoesNotContain(reference, TimelineFactGuidedContextResolver.Discover(withdrawn, withdrawn.Anchor));
                var resolved = Assert.IsType<TimelineFactGuidedContext.VirtualProof>(TimelineFactGuidedContextResolver.Resolve(withdrawn, withdrawn.Anchor, reference));
                Assert.Same(response, resolved.OriginalResponse);
                var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                var repeat = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                Assert.Equal(response.ParsedResponse.GetRawText(), full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                Assert.Equal(response.Outputs.Select(x => new TimelineFactGuidedOutputMapping(x.LocalIndex, x.Id)), full.Proof.OriginalResponse.OutputMappings);
                Assert.Equal(response.Intents.Select(x => new TimelineFactGuidedIntentMapping(x.Id.LocalIndex,
                    new("Historical", f.State.Anchor.OriginalFacts.Single().Id, null), x.Cause)), full.Proof.OriginalResponse.IntentMappings);
                Assert.Null(repeat.Proof);
                Assert.Equal(full.ReturnId, repeat.PreviousSuccessfulReturnId);
            }
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(4, provider.Requests.Count);
            Assert.Equal(4, budget.ProviderCallCount);
            Assert.Equal(4 + warmSends, usage.GetSnapshot().Totals.CallCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Checks that both targetless route orders reuse the same issued response.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Native_historical_issuance_targetless_routes_share_one_response_in_both_orders(bool historicalFirst)
    {
        using var f = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = HistoricalIssuanceProvider(targets: false);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "targetless routes" }, new());
            var budget = f.ObservedBudget!;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedResponse> Issue(bool historical) => historical
                ? conversation.IssueHistoricalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)
                : conversation.IssueOriginalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            var first = await Issue(historicalFirst);
            var ids = first.Outputs.Select(x => x.Id).ToArray();
            Assert.Empty(first.Intents);
            Assert.Same(first, await Issue(!historicalFirst));
            Assert.Same(first, await Issue(historicalFirst));
            Assert.Equal(ids, (await Issue(!historicalFirst)).Outputs.Select(x => x.Id));
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(4, provider.Requests.Count);
            Assert.Equal(4, budget.ProviderCallCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Rejects historical readback from the wrong route, owner, or lifetime.</summary>
    [Theory]
    [InlineData("clone")]
    [InlineData("foreign-execution")]
    [InlineData("foreign-input")]
    [InlineData("foreign-handle")]
    [InlineData("handle-copy")]
    [InlineData("foreign-operation")]
    [InlineData("predecessor-copy")]
    [InlineData("foreign-predecessor")]
    [InlineData("foreign-caller")]
    [InlineData("foreign-store")]
    [InlineData("catalogue-copy")]
    [InlineData("unretained")]
    [InlineData("original-route")]
    [InlineData("repeat-original-route")]
    [InlineData("poison")]
    [InlineData("authorized-rerun")]
    [InlineData("legacy-rerun")]
    [InlineData("pre-cancel")]
    [InlineData("repeat-cancel")]
    [InlineData("pre-source")]
    [InlineData("repeat-source")]
    [InlineData("pre-history")]
    [InlineData("repeat-history")]
    [InlineData("pre-historical-source")]
    [InlineData("repeat-historical-source")]
    [InlineData("pre-historical-answer")]
    [InlineData("repeat-historical-answer")]
    [InlineData("pre-historical-actual-answer")]
    [InlineData("repeat-historical-actual-answer")]
    [InlineData("final-cancel")]
    [InlineData("repeat-final-cancel")]
    [InlineData("final-source")]
    [InlineData("repeat-final-source")]
    [InlineData("final-post-read-historical-source")]
    [InlineData("repeat-final-post-read-historical-source")]
    [InlineData("final-post-read-historical-answer")]
    [InlineData("repeat-final-post-read-historical-answer")]
    [InlineData("final-post-read-historical-actual-answer")]
    [InlineData("repeat-final-post-read-historical-actual-answer")]
    [InlineData("final-caller-at-open")]
    public async Task Native_historical_issuance_rejects_wrong_route_foreign_stale_cancelled_and_revoked_reads(string mode)
    {
        var recipe = mode.EndsWith("historical-actual-answer", StringComparison.Ordinal) ? "imported"
            : mode.EndsWith("historical-answer", StringComparison.Ordinal) ? "clarification" : "entry";
        using var f = await SourceFixture.CreateAsync(historicalRecipe: recipe);
        using var foreign = await SourceFixture.CreateAsync();
        string? expectedRows = null;
        await f.ReadOnlyAsync(() => foreign.ReadOnlyAsync(async () =>
        {
            var trusted = f.Caller;
            var conversation = f.Conversation(() => trusted);
            using var provider = HistoricalIssuanceProvider(readHistory: mode != "unretained");
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            using var cancellation = new CancellationTokenSource();
            var counter = new TimelineFactReviewRequestCounter();
            Task<TimelineFactGuidedExecution> Execute() => conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "historical issuance gates" }, counter);
            var execution = await Execute();
            var budget = f.ObservedBudget!;
            var otherExecution = execution;
            if (mode == "foreign-execution")
            {
                using var otherProvider = new Provider(_ => FinalMessage());
                using var otherHttp = new HttpClient(otherProvider);
                otherExecution = await foreign.Conversation().RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", otherHttp, new(false)), new { data = "foreign execution" }, new());
            }
            var copy = (TimelineFactGuidedEffectiveState)typeof(object).GetMethod("MemberwiseClone",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(f.State, null)!;
            Assert.Equal(f.State.Identity, copy.Identity);
            Task<TimelineFactGuidedResponse> Issue() => conversation.IssueHistoricalResponseAsync(mode == "clone" ? execution with { } : otherExecution,
                mode == "foreign-input" ? foreign.Input : f.Input,
                mode == "foreign-handle" ? foreign.Handle : mode == "handle-copy" ? new(f.Handle.Id, f.Handle.Capability) : f.Handle,
                mode == "foreign-operation" ? foreign.Operation : f.Operation,
                mode == "predecessor-copy" ? copy : mode == "foreign-predecessor" ? foreign.State : f.State,
                mode == "foreign-caller" ? foreign.Caller : f.Caller, mode == "foreign-store" ? foreign.Store : f.Store,
                mode == "catalogue-copy" ? new(f.Handle.Id, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate,
                    f.Operation, f.Catalogue.Entries) : f.Catalogue, cancellation.Token);
            var repeated = mode.StartsWith("repeat-", StringComparison.Ordinal);
            if (repeated || mode is "poison" or "authorized-rerun" or "legacy-rerun") Assert.NotNull(await Issue());
            async Task Drift()
            {
                if (mode.EndsWith("cancel", StringComparison.Ordinal)) cancellation.Cancel();
                else if (mode == "final-caller-at-open") trusted = trusted with { Administrator = true };
                else
                {
                    var change = mode[(mode.IndexOf('-') + 1)..];
                    if (change.StartsWith("final-", StringComparison.Ordinal)) change = change["final-".Length..];
                    if (change.StartsWith("post-read-", StringComparison.Ordinal)) change = change["post-read-".Length..];
                    await f.ChangeAsync(change);
                    expectedRows = f.Image();
                }
            }
            if (mode.StartsWith("pre-", StringComparison.Ordinal) || repeated && !mode.Contains("final-", StringComparison.Ordinal) && mode != "repeat-original-route") await Drift();
            var opened = f.Opened.Count;
            if (mode.Contains("final-", StringComparison.Ordinal))
            {
                // Two original assessments: 14 context opens per admission. Drift AFTER the final
                // comparison's first history read must be caught by its subsequent historical checks.
                var offset = repeated ? 16 : 30;
                if (mode.Contains("post-read-", StringComparison.Ordinal)) offset = repeated ? 6 : 19;
                if (mode == "final-caller-at-open") offset = 18;
                f.OnOpen = count => { if (count == opened + offset) Drift().GetAwaiter().GetResult(); };
            }
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Exception? prior = null;
            if (mode.EndsWith("original-route", StringComparison.Ordinal)) prior = await Record.ExceptionAsync(() => conversation.IssueOriginalResponseAsync(
                execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue));
            if (mode == "poison") prior = await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(execution with { }, f.Input,
                f.Handle, f.Operation, f.State, f.Caller));
            if (mode == "authorized-rerun") prior = await Record.ExceptionAsync(Execute);
            if (mode == "legacy-rerun") prior = await Record.ExceptionAsync(() => Run(conversation, http, counter));
            var error = await Record.ExceptionAsync(Issue);
            f.OnOpen = null;
            Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
            Assert.Same(error, conversation.Failure);
            if (prior is not null) Assert.Same(prior, error);
            trusted = f.Caller;
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.IssueHistoricalResponseAsync(execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)));
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.IssueOriginalResponseAsync(execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)));
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }), () => expectedRows);
    }

    /// <summary>Checks preservation of native original values, stable output identifiers, and read-only readback.</summary>
    [Theory]
    [InlineData("Current")]
    [InlineData("Original")]
    [InlineData("Imported")]
    [InlineData("GUIDED")]
    [InlineData("empty")]
    public async Task Native_original_issuance_preserves_native_values_stable_ids_and_pure_readback(string primary)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true);
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            TimelineFactGuidedReviewResult? authored = null;
            string? nativeText = null;
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                if (turn == 2) return Message(Call("{}", "discovery", "discover_effective_state"));
                if (turn == 3)
                {
                    var id = PacketPayload(provider!, "discovery").GetProperty("guidedAnswers")[0].GetProperty("answerId").GetGuid();
                    return Message(Call(JsonSerializer.Serialize(new { answerIds = new[] { id } }), "answers", "read_guided_answers"));
                }
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var title = current.Passages.First(x => x.Field == "Title");
                var imported = current.Passages.First(x => x.Field == "Answer");
                TimelineFactGuidedWireOrigin Source(string ns, TimelineFactReviewPassage p) => new(ns,
                    new(current.CandidateId, current.SourceFingerprint, p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
                var answer = PacketPayload(provider!, "answers").Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web)!.Passages[0];
                TimelineFactGuidedWireOrigin[] all = [Source("Current", title), Source("Original", title), Source("Imported", imported),
                    new("GUIDED", null, answer.Reference, answer.Start, answer.Length, answer.Text)];
                var first = primary == "empty" ? all[0] : all.Single(x => x.Namespace == primary);
                var origins = new List<TimelineFactGuidedWireOrigin> { first, first };
                origins.AddRange(all);
                var addition = new TimelineFactGuidedWireAddition("  Identical unverified claim 🧭\r\n ", "owner", "Person", first.Quote, origins);
                authored = new(primary == "empty" ? [] : new List<TimelineFactGuidedWireAddition>
                    { addition, addition with { Origins = origins.AsEnumerable().Reverse().ToList() }, addition }, [],
                    [new("  Unpublished?\r\n 🧭e\u0301 ", " Literal reason. ")], []);
                nativeText = JsonSerializer.Serialize(authored, new JsonSerializerOptions(TimelineFactGuidedReviewContract.Json) { WriteIndented = true });
                return new JsonObject { ["role"] = "assistant", ["content"] = nativeText };
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var counter = new TimelineFactReviewRequestCounter();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "native additions only" }, counter);
            Assert.Equal(nativeText, execution.UnadmittedResult.GetRawText());
            var budget = f.ObservedBudget!;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var response = await conversation.IssueOriginalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State,
                f.Caller, f.Store, f.Catalogue);
            Assert.Equal(execution.UnadmittedResult.GetRawText(), response.ParsedResponse.GetRawText());
            Assert.Equal(new[] { f.Operation.Candidate }, response.Assignments);
            Assert.Empty(response.Intents);
            Assert.NotEqual(Guid.Empty, response.Id);
            Assert.Same(f.State.Anchor, response.Anchor);
            Assert.Equal(primary == "empty" ? 0 : 3, response.Outputs.Count);
            Assert.Equal(response.Outputs.Count, response.Outputs.Select(x => x.Id).Distinct().Count());
            foreach (var output in response.Outputs)
            {
                var original = authored!.Additions[output.LocalIndex];
                Assert.Equal(response.Id, output.ResponseId);
                Assert.Equal(f.Handle.Id, output.Id.SessionId);
                Assert.Equal(original.Text, output.Addition.Claim);
                Assert.Equal(original.SourceQuote, output.Addition.SourceQuote);
                Assert.Equal("NativeModel", output.Addition.SourceKind);
                Assert.Equal(original.Origins.ToArray(), output.Evidence.NativeOrigins!.ToArray());
                Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)output.Evidence.NativeOrigins!).Clear());
                Assert.Null(output.Evidence.ExistingProvenance);
                Assert.Empty(output.Evidence.OriginalOrigins);
                Assert.Empty(output.Evidence.ImportedOrigins);
            }
            for (var repeat = 0; repeat < 2; repeat++)
                Assert.Same(response, await conversation.IssueOriginalResponseAsync(execution, f.Input, f.Handle,
                    f.Operation, f.State, f.Caller, f.Store, f.Catalogue));
            var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), []).Next;
            Assert.Equal(response.Outputs.Count, next.ActiveOutputs.Count);
            Assert.Throws<ArgumentException>(() => next.Prepare(next.Anchor, next.Identity, [response], [], []));
            Assert.Empty(f.State.ActiveOutputs); // Neither store nor predecessor was installed/mutated.
            var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
            Assert.Empty(TimelineFactGuidedContextResolver.Discover(withdrawn, withdrawn.Anchor)
                .OfType<TimelineFactGuidedReference.Virtual>());
            var delivery = new TimelineFactGuidedContextDelivery(next.Anchor);
            foreach (var output in response.Outputs)
            {
                var reference = new TimelineFactGuidedReference.Virtual(output.Id);
                Assert.Contains(reference, TimelineFactGuidedContextResolver.Discover(next, next.Anchor));
                var resolved = Assert.IsType<TimelineFactGuidedContext.VirtualProof>(
                    TimelineFactGuidedContextResolver.Resolve(withdrawn, withdrawn.Anchor, reference));
                Assert.Same(response, resolved.OriginalResponse);
                var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                var repeat = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                Assert.Equal(response.ParsedResponse.GetRawText(), full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                Assert.Equal(response.Outputs.Select(x => new TimelineFactGuidedOutputMapping(x.LocalIndex, x.Id)), full.Proof.OriginalResponse.OutputMappings);
                Assert.Empty(full.Proof.OriginalResponse.IntentMappings);
                Assert.Equal(output.Evidence.NativeOrigins, full.Proof.Evidence.NativeOrigins);
                Assert.Null(repeat.Proof);
                Assert.Equal(full.ReturnId, repeat.PreviousSuccessfulReturnId);
                Assert.Equal(output.Id, repeat.OutputId);
            }
            if (response.Outputs.Count != 0) ((IList<TimelineFactGuidedWireOrigin>)authored!.Additions[0].Origins).Clear();
            Assert.Equal(execution.UnadmittedResult.GetRawText(), response.ParsedResponse.GetRawText());
            Assert.Equal("  Unpublished?\r\n 🧭e\u0301 ", response.ParsedResponse.GetProperty("questions")[0].GetProperty("question").GetString());
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(4, provider.Requests.Count);
            Assert.Equal(4, budget.ProviderCallCount);
            Assert.Equal(4, usage.GetSnapshot().Totals.CallCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Rejects original issuance from foreign or stale input and from an execution that failed admission.</summary>
    [Theory]
    [InlineData("clone")]
    [InlineData("foreign-input")]
    [InlineData("foreign-execution")]
    [InlineData("foreign-handle")]
    [InlineData("foreign-caller")]
    [InlineData("recapture")]
    [InlineData("handle-copy")]
    [InlineData("foreign-operation")]
    [InlineData("predecessor-copy")]
    [InlineData("foreign-predecessor")]
    [InlineData("foreign-store")]
    [InlineData("catalogue-copy")]
    [InlineData("invalid-duplicate")]
    [InlineData("targets")]
    [InlineData("pre-cancel")]
    [InlineData("pre-source")]
    [InlineData("final-cancel")]
    [InlineData("final-source")]
    [InlineData("repeat-cancel")]
    [InlineData("repeat-source")]
    [InlineData("repeat-final-cancel")]
    [InlineData("repeat-final-source")]
    [InlineData("poison")]
    [InlineData("authorized-rerun")]
    [InlineData("legacy-rerun")]
    public async Task Native_original_issuance_rejects_foreign_stale_poisoned_and_invalid_originals(string mode)
    {
        using var f = await SourceFixture.CreateAsync();
        using var foreign = await SourceFixture.CreateAsync();
        string? expectedRows = null;
        await f.ReadOnlyAsync(() => foreign.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                if (turn == 2 && mode == "targets") return Message(Call("{}", "discovery", "discover_effective_state"));
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var p = current.Passages.First(x => x.Field == "Title");
                var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                    p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
                var addition = new TimelineFactGuidedWireAddition("Unverified claim", "owner", "Person", origin.Quote, [origin]);
                var authored = new TimelineFactGuidedReviewResult([addition, addition with { Origins = mode == "invalid-duplicate"
                    ? [origin, origin with { Quote = new string('x', origin.Length) }] : [origin] }], [], [], []);
                if (mode == "targets")
                {
                    var fact = PacketPayload(provider!, "discovery").GetProperty("historical")[0];
                    var target = new TimelineFactGuidedWireTarget("Historical", fact.GetProperty("factId").GetGuid(),
                        fact.GetProperty("sourceFingerprint").GetString(), null, null);
                    authored = authored with { Invalidations = [new(target, "Unverified reason", 0)], InvalidationAssessments =
                        [new(target, 0, fact.GetProperty("claim").GetString()!, "Past delivery.", [], addition.Text, addition.SourceQuote,
                            "ExplicitSupersession", true, "Model scope", "Model explanation")] };
                }
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(authored, TimelineFactGuidedReviewContract.Json) };
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            using var cancellation = new CancellationTokenSource();
            var counter = new TimelineFactReviewRequestCounter();
            Task<TimelineFactGuidedExecution> Execute() => conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "native issuance gates" }, counter);
            var execution = await Execute();
            var budget = f.ObservedBudget!;
            var input = f.Input;
            if (mode == "recapture")
            {
                await using var db = f.Open();
                input = await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, f.Actor.Id, false);
                Assert.True(input.Baseline.Matches(f.Input.Baseline));
            }
            var otherExecution = execution;
            if (mode == "foreign-execution")
            {
                using var otherProvider = new Provider(_ => FinalMessage());
                using var otherHttp = new HttpClient(otherProvider);
                otherExecution = await foreign.Conversation().RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", otherHttp, new(false)), new { data = "foreign execution" }, new());
            }
            var predecessorCopy = (TimelineFactGuidedEffectiveState)typeof(object).GetMethod("MemberwiseClone",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(f.State, null)!;
            Assert.Equal(f.State.Identity, predecessorCopy.Identity);
            Task<TimelineFactGuidedResponse> Issue() => conversation.IssueOriginalResponseAsync(mode == "clone" ? execution with { } : otherExecution,
                mode == "foreign-input" ? foreign.Input : input,
                mode == "foreign-handle" ? foreign.Handle : mode == "handle-copy" ? new(f.Handle.Id, f.Handle.Capability) : f.Handle,
                mode == "foreign-operation" ? foreign.Operation : f.Operation,
                mode == "predecessor-copy" ? predecessorCopy : mode == "foreign-predecessor" ? foreign.State : f.State,
                mode == "foreign-caller" ? foreign.Caller : f.Caller, mode == "foreign-store" ? foreign.Store : f.Store, mode == "catalogue-copy"
                    ? new(f.Handle.Id, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation, f.Catalogue.Entries) : f.Catalogue,
                cancellation.Token);
            if (mode.StartsWith("repeat-", StringComparison.Ordinal) || mode is "poison" or "authorized-rerun" or "legacy-rerun")
                Assert.NotNull(await Issue());
            async Task Drift()
            {
                if (mode.EndsWith("cancel", StringComparison.Ordinal)) cancellation.Cancel();
                else { await f.ChangeAsync("source"); expectedRows = f.Image(); }
            }
            if (mode.StartsWith("pre-", StringComparison.Ordinal) || mode is "repeat-cancel" or "repeat-source") await Drift();
            // New issuance has admission entry/final gates, then its OWN final gate after all mappings.
            var scopes = f.Opened.Count;
            if (mode.Contains("final-", StringComparison.Ordinal))
                f.OnOpen = count => { if (count == scopes + (mode.StartsWith("repeat-", StringComparison.Ordinal) ? 2 : 4)) Drift().GetAwaiter().GetResult(); };
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Exception? prior = null;
            if (mode == "poison") prior = await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(execution with { },
                f.Input, f.Handle, f.Operation, f.State, f.Caller));
            if (mode == "authorized-rerun") prior = await Record.ExceptionAsync(Execute);
            if (mode == "legacy-rerun") prior = await Record.ExceptionAsync(() => Run(conversation, http, counter));
            var error = await Record.ExceptionAsync(Issue);
            f.OnOpen = null;
            Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
            Assert.Same(error, conversation.Failure);
            if (prior is not null) Assert.Same(prior, error);
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.IssueOriginalResponseAsync(execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)));
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }), () => expectedRows);
    }

    /// <summary>Requires private original admission and the exact predecessor for issuance.</summary>
    [Fact]
    public async Task Native_original_issuance_factory_requires_private_original_admission_and_exact_predecessor()
    {
        using var f = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = new Provider(_ => FinalMessage());
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "exact original admission" }, new());
            var budget = f.ObservedBudget!;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var original = await TimelineFactGuidedReviewAdmission.AdmitOriginalAsync(conversation, execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            var copy = (TimelineFactGuidedEffectiveState)typeof(object).GetMethod("MemberwiseClone",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(f.State, null)!;
            Assert.Equal(f.State.Identity, copy.Identity);
            Assert.True(original.IsOriginalFor(f.State));
            Assert.False(original.IsOriginalFor(copy));
            Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareOriginal(copy, original));
            var historical = await TimelineFactGuidedReviewAdmission.AdmitHistoricalAsync(conversation, execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue, f.Open);
            Assert.Equal(original.Response.GetRawText(), historical.Response.GetRawText());
            Assert.False(historical.IsOriginalFor(f.State)); // Equal JSON/scalars are NOT an original-admission capability.
            Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareOriginal(f.State, historical));
            Assert.All(typeof(TimelineFactGuidedReviewAdmission).GetConstructors(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic), constructor => Assert.True(constructor.IsPrivate));
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Single(provider.Requests);
            Assert.Equal(1, budget.ProviderCallCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Checks that current-source provenance remains frozen after native admission.</summary>
    [Fact]
    public async Task Admission_original_provenance_current_is_frozen()
    {
        using var f = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            TimelineFactGuidedReviewResult? authored = null;
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var passage = current.Passages.First(x => x.Field == "Title");
                var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                    passage.Id, passage.Field, passage.AnswerReference), null, passage.Start, passage.Length, passage.Text!);
                authored = new(new List<TimelineFactGuidedWireAddition> { new("Unverified claim", "owner", "Person", origin.Quote,
                    new List<TimelineFactGuidedWireOrigin> { origin, origin }) }, [],
                    [new(" Unpublished question? ", " Unverified reason ")], []);
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(authored, TimelineFactGuidedReviewContract.Json) };
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var result = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "original provenance" }, new());
            Assert.Single(TimelineFactGuidedReviewContract.Parse(result.UnadmittedResult.GetRawText()).Additions);
            Assert.Single(result.RetainedEvidence);
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var budget = f.ObservedBudget!;
            var proof = await TimelineFactGuidedReviewAdmission.AdmitOriginalAsync(conversation, result, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            Assert.True(JsonElement.DeepEquals(result.UnadmittedResult, proof.Response));
            var frozen = proof.Response.GetRawText();
            ((IList<TimelineFactGuidedWireAddition>)authored!.Additions).Clear();
            Assert.Equal(frozen, proof.Response.GetRawText());
            Assert.Equal(2, proof.Response.GetProperty("additions")[0].GetProperty("origins").GetArrayLength());
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(2, provider.Requests.Count);
            Assert.Equal(2, budget.ProviderCallCount);
        });
    }

    /// <summary>Compares original provenance forms against the actual admitted evidence.</summary>
    [Theory]
    [InlineData("Original")]
    [InlineData("Imported")]
    [InlineData("GUIDED")]
    [InlineData("earlier-GUIDED")]
    [InlineData("repeated-GUIDED")]
    [InlineData("repeated-source")]
    [InlineData("source-substring")]
    [InlineData("guided-substring")]
    [InlineData("guided-literal")]
    [InlineData("guided-offset")]
    [InlineData("guided-outside")]
    [InlineData("guided-surrogate-start")]
    [InlineData("guided-surrogate-end")]
    [InlineData("empty-additions")]
    [InlineData("candidate-entry")]
    [InlineData("candidate-generation")]
    [InlineData("candidate-addition")]
    [InlineData("fingerprint")]
    [InlineData("passage")]
    [InlineData("field")]
    [InlineData("answer-reference")]
    [InlineData("imported-generation")]
    [InlineData("imported-answer")]
    [InlineData("imported-as-current")]
    [InlineData("entry-as-imported")]
    [InlineData("literal")]
    [InlineData("offset")]
    [InlineData("outside")]
    [InlineData("surrogate-start")]
    [InlineData("surrogate-end")]
    [InlineData("normalization")]
    [InlineData("source-quote")]
    [InlineData("empty-origins")]
    [InlineData("invalid-duplicate")]
    [InlineData("cross-passage")]
    [InlineData("unretained-current")]
    [InlineData("unretained-GUIDED")]
    [InlineData("guided-owner")]
    [InlineData("guided-session")]
    [InlineData("guided-candidate")]
    [InlineData("guided-round")]
    [InlineData("guided-question")]
    [InlineData("guided-answer")]
    [InlineData("copied-catalogue")]
    [InlineData("foreign-catalogue")]
    [InlineData("foreign-store")]
    [InlineData("clone-execution")]
    [InlineData("invalidation-historical")]
    [InlineData("invalidation-virtual")]
    public async Task Admission_original_provenance_matrix(string mode)
    {
        var guided = mode.Contains("GUIDED", StringComparison.Ordinal) || mode.StartsWith("guided-", StringComparison.Ordinal);
        var imported = mode is "Imported" or "answer-reference" || mode.StartsWith("imported-", StringComparison.Ordinal);
        var target = mode.StartsWith("invalidation-", StringComparison.Ordinal);
        var earlier = mode is "earlier-GUIDED" or "unretained-GUIDED";
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, richState: true,
            entryCandidate: !guided && !imported && !target,
            title: mode == "normalization" ? "😀e\u0301 title" : null,
            content: mode == "cross-passage" ? "😀 " + new string('x', 277) : null);
        using var foreign = mode.StartsWith("foreign-", StringComparison.Ordinal) ? await SourceFixture.CreateAsync() : null;
        async Task Exercise()
        {
            using var usage = AgentCostSession.Start();
            TimelineFactGuidedCurrentSourcePayload? priorCurrent = null;
            if (mode == "unretained-current")
            {
                Provider? warm = null;
                using var warmProvider = warm = new Provider(turn => turn == 1
                    ? Message(Call("{}", "prior-current", "read_current_source")) : FinalMessage());
                using var warmHttp = new HttpClient(warmProvider);
                await f.Conversation().RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", warmHttp, new(false)), new { data = "different conversation" }, new());
                priorCurrent = PacketPayload(warm!, "prior-current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            }
            var conversation = f.Conversation();
            TimelineFactGuidedReviewResult? authored = null;
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", mode == "unretained-current" ? "discover_effective_state" : "read_current_source"));
                if (turn == 2 && (guided || target)) return earlier
                    ? Message(Call(Args(f.Withdrawn), "earlier")) : Message(Call("{}", "discovery", "discover_effective_state"));
                if (turn == 3 && guided && mode != "unretained-GUIDED")
                {
                    var metadata = PacketPayload(provider!, earlier ? "earlier" : "discovery");
                    var id = earlier ? metadata.GetProperty("proof").GetProperty("evidence").GetProperty("guidedOrigins")[0]
                        .GetProperty("reference").GetProperty("answerId").GetGuid() : metadata.GetProperty("guidedAnswers")[0].GetProperty("answerId").GetGuid();
                    return Message(Call(JsonSerializer.Serialize(new { answerIds = new[] { id, id } }), "answers", "read_guided_answers"));
                }
                var current = priorCurrent ?? PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var p = current.Passages.First(x => x.Field == (imported ? "Answer" : guided || target || mode == "normalization" ? "Title" : "Content"));
                var origin = new TimelineFactGuidedWireOrigin(imported ? "Imported" : mode == "Original" ? "Original" : "Current",
                    new(current.CandidateId, current.SourceFingerprint, p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
                if (guided)
                {
                    if (mode == "unretained-GUIDED")
                    {
                        var evidence = PacketPayload(provider!, "earlier").GetProperty("proof").GetProperty("evidence").GetProperty("guidedOrigins")[0]
                            .Deserialize<TimelineFactGuidedAnswerOrigin>(JsonSerializerOptions.Web)!;
                        origin = new("GUIDED", null, evidence.Reference, evidence.Start, evidence.Length, evidence.Quote);
                    }
                    else
                    {
                        var answer = PacketPayload(provider!, "answers").Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web)!.Passages[0];
                        origin = new("GUIDED", null, answer.Reference, answer.Start, answer.Length, answer.Text);
                    }
                }
                if (mode is "source-substring" or "guided-substring") origin = origin with
                    { Start = origin.Start + 4, Length = origin.Length - 4, Quote = origin.Quote[4..] };
                var changed = MutateAdmissionOrigin(origin, mode);
                var origins = new List<TimelineFactGuidedWireOrigin> { changed };
                if (mode is "repeated-source" or "repeated-GUIDED") origins.Add(origin);
                if (mode == "invalid-duplicate") origins.Insert(0, origin);
                if (mode == "empty-origins") origins.Clear();
                var addition = new TimelineFactGuidedWireAddition("Unverified claim", "owner", "Person",
                    mode == "source-quote" ? "Unmatched literal" : origin.Quote, origins);
                authored = new(new List<TimelineFactGuidedWireAddition> { addition }, [], [new(" Unpublished? ", " Model uncertainty ")], []);
                if (mode == "empty-additions") authored = authored with { Additions = [] };
                if (target)
                {
                    var discovery = PacketPayload(provider!, "discovery");
                    var item = discovery.GetProperty(mode == "invalidation-historical" ? "historical" : "virtual")[0];
                    var binding = mode == "invalidation-historical"
                        ? new TimelineFactGuidedWireTarget("Historical", item.GetProperty("factId").GetGuid(), item.GetProperty("sourceFingerprint").GetString(), null, null)
                        : new TimelineFactGuidedWireTarget("Virtual", null, null, item.GetProperty("sessionId").GetGuid(), item.GetProperty("outputId").GetGuid());
                    authored = authored with { Invalidations = [new(binding, "Unverified reason", 0)], InvalidationAssessments =
                        [new(binding, 0, "Prior claim", origin.Quote, [origin], addition.Text, addition.SourceQuote,
                            "ExplicitSupersession", true, "Unverified scope", "Model explanation")] };
                }
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(authored, TimelineFactGuidedReviewContract.Json) };
            });
            using var http = new HttpClient(provider);
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "provenance matrix" }, new());
            // All cases above passed the unchanged canonical parser and EXACT native ownership.
            var sends = provider.Requests.Count;
            var scopes = f.Opened.Count;
            var budget = f.ObservedBudget!;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var catalogue = mode == "copied-catalogue" ? new(f.Handle.Id, f.Input.Baseline, f.Operation.Version,
                f.Operation.Candidate, f.Operation, f.Catalogue.Entries) : mode == "foreign-catalogue" ? foreign!.Catalogue : f.Catalogue;
            TimelineFactGuidedReviewAdmission? proof = null;
            var error = await Record.ExceptionAsync(async () => proof = await TimelineFactGuidedReviewAdmission.AdmitOriginalAsync(conversation,
                mode == "clone-execution" ? execution with { } : execution, f.Input, f.Handle, f.Operation, f.State, f.Caller,
                mode == "foreign-store" ? foreign!.Store : f.Store, catalogue));
            var valid = mode is "Original" or "Imported" or "GUIDED" or "earlier-GUIDED" or "repeated-GUIDED"
                or "repeated-source" or "source-substring" or "guided-substring" or "empty-additions";
            if (valid)
            {
                Assert.Null(error);
                Assert.True(JsonElement.DeepEquals(execution.UnadmittedResult, proof!.Response));
                Assert.Equal(f.Operation.Candidate, proof.Candidate);
                Assert.Equal(f.Handle.Id, proof.SessionId);
                Assert.Equal(f.Operation.Version, proof.OperationVersion);
                Assert.Equal(JsonSerializer.Serialize(f.Input.Baseline.Identity), proof.OriginalEvidence.GetProperty("Identity").GetRawText());
                Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(execution.RetainedEvidence), proof.RetainedEvidence));
                if (mode == "Imported")
                {
                    var question = Assert.Single(f.Input.Original.Questions);
                    Assert.Equal(f.PersistedAnswerId, question.ExtractionAnswerId);
                    Assert.Contains($":generation:{question.ExtractionGenerationId:N}:answer:{question.ExtractionAnswerId:N}",
                        authored!.Additions[0].Origins[0].Source!.AnswerReference!);
                }
                Assert.Equal(scopes + 2, f.Opened.Count);
                if (mode == "earlier-GUIDED") Assert.NotEqual(f.Operation.Candidate, authored!.Additions[0].Origins[0].Guided!.Candidate);
                if (mode != "empty-additions") ((IList<TimelineFactGuidedWireOrigin>)authored!.Additions[0].Origins).Clear();
                Assert.True(JsonElement.DeepEquals(execution.UnadmittedResult, proof.Response));
            }
            else
            {
                Assert.IsType<TimelineFactConflictException>(error);
                Assert.Null(proof);
                if (target || mode is "empty-origins" or "cross-passage") Assert.StartsWith("Unsupported original provenance subset", error.Message);
            }
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(provider.Requests.Count, budget.ProviderCallCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
            Assert.Equal(provider.Requests.Count + (priorCurrent is null ? 0 : 2), usage.GetSnapshot().Totals.CallCount);
        }
        if (foreign is null) await f.ReadOnlyAsync(Exercise);
        else await f.ReadOnlyAsync(() => foreign.ReadOnlyAsync(Exercise));
    }

    /// <summary>Changes one provenance field in an otherwise matching origin for admission tests.</summary>
    private static TimelineFactGuidedWireOrigin MutateAdmissionOrigin(TimelineFactGuidedWireOrigin origin, string mode)
    {
        var source = origin.Source;
        if (source is not null) source = mode switch
        {
            "candidate-entry" => source with { CandidateId = source.CandidateId with { EntryId = Guid.NewGuid() } },
            "candidate-generation" => source with { CandidateId = source.CandidateId with { GenerationId = Guid.NewGuid() } },
            "candidate-addition" => source with { CandidateId = source.CandidateId with { AdditionId = Guid.NewGuid() } },
            "fingerprint" or "invalid-duplicate" => source with { SourceFingerprint = "wrong original fingerprint" },
            "passage" => source with { PassageId = "wrong passage" },
            "field" => source with { Field = "Title" },
            "answer-reference" or "imported-answer" => source with { AnswerReference = source.AnswerReference + ":changed" },
            "imported-generation" => source with { AnswerReference = source.AnswerReference!.Replace(":generation:", ":generation:changed") },
            _ => source
        };
        var reference = origin.Guided;
        if (reference is not null) reference = mode switch
        {
            "guided-owner" => reference with { OwnerId = Guid.NewGuid() },
            "guided-session" => reference with { SessionId = Guid.NewGuid() },
            "guided-candidate" => reference with { Candidate = reference.Candidate with { AdditionId = Guid.NewGuid() } },
            "guided-round" => reference with { Round = reference.Round + 1 },
            "guided-question" => reference with { QuestionId = Guid.NewGuid() },
            "guided-answer" => reference with { AnswerId = Guid.NewGuid() },
            _ => reference
        };
        origin = origin with { Source = source, Guided = reference };
        return mode switch
        {
            "entry-as-imported" => origin with { Namespace = "Imported" },
            "imported-as-current" => origin with { Namespace = "Current" },
            "literal" or "guided-literal" => origin with { Quote = new string('x', origin.Length) },
            "offset" or "guided-offset" => origin with { Start = origin.Start + 1 },
            "outside" or "guided-outside" => origin with { Start = int.MaxValue - origin.Length },
            "surrogate-start" => origin with { Start = 1, Length = 1, Quote = "x" },
            "surrogate-end" => origin with { Start = 0, Length = 1, Quote = "x" },
            "guided-surrogate-start" => origin with { Start = 3, Length = 1, Quote = "x" },
            "guided-surrogate-end" => origin with { Start = 2, Length = 1, Quote = "x" },
            "normalization" => origin with { Quote = origin.Quote.Normalize(), Length = origin.Quote.Normalize().Length },
            "cross-passage" => origin with { Start = origin.Start + origin.Length - 1, Length = 2, Quote = origin.Quote[^2..] },
            _ => origin
        };
    }

    /// <summary>Checks freshness at both original provenance admission boundaries.</summary>
    [Theory]
    [InlineData("pre-cancel")]
    [InlineData("post-cancel")]
    [InlineData("pre-caller")]
    [InlineData("post-caller")]
    [InlineData("pre-source")]
    [InlineData("post-source")]
    [InlineData("pre-imported")]
    [InlineData("post-imported")]
    public async Task Admission_original_provenance_rechecks_both_freshness_boundaries(string mode)
    {
        using var f = await SourceFixture.CreateAsync();
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            var trusted = f.Caller;
            var conversation = f.Conversation(() => trusted);
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var p = current.Passages.First(x => x.Field == "Answer");
                var origin = new TimelineFactGuidedWireOrigin("Imported", new(current.CandidateId, current.SourceFingerprint,
                    p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(new TimelineFactGuidedReviewResult(
                    [new("Unverified claim", "owner", "Person", origin.Quote, [origin])], [], [], []), TimelineFactGuidedReviewContract.Json) };
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            using var cancellation = new CancellationTokenSource();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "fresh admission" }, new());
            var budget = f.ObservedBudget!;
            async Task Drift()
            {
                if (mode.EndsWith("cancel", StringComparison.Ordinal)) cancellation.Cancel();
                else if (mode.EndsWith("caller", StringComparison.Ordinal)) trusted = trusted with { Administrator = true };
                else { await f.ChangeAsync(mode.EndsWith("source", StringComparison.Ordinal) ? "source" : "imported"); expectedRows = f.Image(); }
            }
            var scopes = f.Opened.Count;
            if (mode.StartsWith("pre-", StringComparison.Ordinal)) await Drift();
            else f.OnOpen = count => { if (count == scopes + 2) Drift().GetAwaiter().GetResult(); };
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var error = await Record.ExceptionAsync(() => TimelineFactGuidedReviewAdmission.AdmitOriginalAsync(conversation,
                execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue, cancellation.Token));
            Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
            f.OnOpen = null;
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(2, provider.Requests.Count);
            Assert.Equal(2, budget.ProviderCallCount);
        }, () => expectedRows);
    }

    /// <summary>Exercises actual native historical catalogue membership, including overlap and inactive facts.</summary>
    [Theory]
    [InlineData("complete")]
    [InlineData("overlap")]
    [InlineData("inactive")]
    [InlineData("direct")]
    [InlineData("clarification")]
    [InlineData("imported")]
    [InlineData("supersession")]
    [InlineData("missing-middle")]
    [InlineData("discovery-only")]
    [InlineData("unretained")]
    [InlineData("claim")]
    [InlineData("quote")]
    [InlineData("fingerprint")]
    [InlineData("source-kind")]
    [InlineData("question-only")]
    [InlineData("cross-passage")]
    [InlineData("virtual")]
    [InlineData("target-origins")]
    [InlineData("scope")]
    [InlineData("relationship")]
    [InlineData("addition-duplicate")]
    [InlineData("foreign-owner")]
    [InlineData("foreign-input")]
    [InlineData("foreign-catalogue")]
    [InlineData("foreign-store")]
    [InlineData("foreign-factory")]
    [InlineData("foreign-factoryscope")]
    [InlineData("clone-execution")]
    [InlineData("original-entrypoint")]
    [InlineData("pre-cancel")]
    [InlineData("post-cancel")]
    [InlineData("final-cancel")]
    [InlineData("pre-caller")]
    [InlineData("post-caller")]
    [InlineData("final-caller")]
    [InlineData("pre-source")]
    [InlineData("post-source")]
    [InlineData("pre-history")]
    [InlineData("post-history")]
    [InlineData("pre-historical-source")]
    [InlineData("post-historical-source")]
    [InlineData("pre-historical-answer")]
    [InlineData("post-historical-answer")]
    [InlineData("pre-historical-actual-answer")]
    [InlineData("post-historical-actual-answer")]
    [InlineData("pre-imported")]
    [InlineData("post-imported")]
    public async Task Admission_historical_original_native_catalogue(string mode)
    {
        var recipe = mode.EndsWith("historical-actual-answer", StringComparison.Ordinal) ? "imported"
            : mode is "direct" or "imported" ? mode : mode is "clarification" or "source-kind" or "question-only" or "missing-middle"
            || mode.EndsWith("historical-answer", StringComparison.Ordinal) ? "clarification" : "entry";
        using var f = await SourceFixture.CreateAsync(richState: true, withdrawHistory: mode == "inactive", historicalRecipe: recipe);
        using var foreign = mode.StartsWith("foreign-", StringComparison.Ordinal) ? await SourceFixture.CreateAsync() : null;
        string? expectedRows = null;
        async Task Exercise()
        {
            using var usage = AgentCostSession.Start();
            JsonElement? priorTarget = null;
            TimelineFactGuidedHistoricalPayload? priorHistory = null;
            var warmSends = 0;
            if (mode is "inactive" or "unretained")
            {
                Provider? warm = null;
                using var warmProvider = warm = new Provider(turn =>
                {
                    if (turn == 1) return Message(Call("{}", "discovery", "discover_effective_state"));
                    if (turn == 2 && mode == "unretained") return Message(Call(JsonSerializer.Serialize(new
                    {
                        factId = PacketPayload(warm!, "discovery").GetProperty("historical")[0].GetProperty("factId").GetGuid(),
                        passageStart = 0, passageCount = 16
                    }), "prior-history", "read_historical_source"));
                    return FinalMessage();
                });
                using var warmHttp = new HttpClient(warmProvider);
                await f.Conversation(state: TimelineFactGuidedEffectiveState.Empty(f.State.Anchor)).RunAuthorizedAsync(
                    () => CustomOpenAIClient.CreateReviewClient("fake-offline-credential", warmHttp, new(false)), new { data = "original discovery" }, new());
                priorTarget = PacketPayload(warm!, "discovery").GetProperty("historical")[0].Clone();
                if (mode == "unretained") priorHistory = PacketPayload(warm!, "prior-history").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
                warmSends = warm.Requests.Count;
            }
            var trusted = f.Caller;
            var conversation = f.Conversation(() => trusted);
            TimelineFactGuidedReviewResult? authored = null;
            Provider? provider = null;
            var noHistory = mode is "discovery-only" or "unretained";
            var counter = new TimelineFactReviewRequestCounter();
            using var scripted = provider = new Provider(turn =>
            {
                log.WriteLine($"Historical {mode} native send {turn}: input={counter.LastInputCost}");
                if (turn == 1) return Message(Call("{}", "discovery", "discover_effective_state"));
                if (turn == 2) return Message(Call("{}", "current", "read_current_source"));
                var target = priorTarget ?? PacketPayload(provider!, "discovery").GetProperty("historical")[0];
                if (!noHistory && (turn is 3 or 4 || turn == 5 && mode == "overlap"))
                    return Message(Call(JsonSerializer.Serialize(new { factId = target.GetProperty("factId").GetGuid(),
                        passageStart = turn == 4 ? mode == "missing-middle" ? 2 : 1 : 0, passageCount = turn == 4 ? 16 : 1 }),
                        "history-" + turn, "read_historical_source"));
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var p = current.Passages.First(x => x.Field == "Title");
                var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                    p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
                var history = noHistory ? priorHistory?.Passages.ToArray() ?? [] : new[] { "history-3", "history-4" }
                    .SelectMany(id => PacketPayload(provider!, id).Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!.Passages).ToArray();
                var quote = noHistory ? history.FirstOrDefault(x => x.Field == "Content")?.Text ?? target.GetProperty("claim").GetString()!
                    : history.First(x => x.Field == (recipe is "clarification" or "imported" && mode != "source-kind" ? "Answer" : "Content")).Text;
                if (mode == "question-only") quote = history.First(x => x.Field == "Answer").AnswerOrigin!.Question;
                if (mode == "quote") quote = "Invented target quote";
                if (mode == "cross-passage") quote = string.Concat(history.Take(2).Select(x => x.Text));
                var binding = new TimelineFactGuidedWireTarget("Historical", target.GetProperty("factId").GetGuid(),
                    mode == "fingerprint" ? "wrong fingerprint" : target.GetProperty("sourceFingerprint").GetString(), null, null);
                if (mode == "virtual")
                {
                    var item = PacketPayload(provider!, "discovery").GetProperty("virtual")[0];
                    binding = new("Virtual", null, null, item.GetProperty("sessionId").GetGuid(), item.GetProperty("outputId").GetGuid());
                }
                authored = new([new("Replacement assertion", "owner", "Person", origin.Quote,
                        mode == "addition-duplicate" ? [origin, origin with { Quote = new string('x', origin.Length) }] : [origin])],
                    [new(binding, "Model reason", 0)], [], [new(binding, 0, mode == "claim" ? "Wrong claim" : target.GetProperty("claim").GetString()!,
                        quote, mode == "target-origins" ? [origin] : [], "Replacement assertion", origin.Quote,
                        mode == "relationship" ? "Unrelated" : mode == "supersession" ? "ExplicitSupersession" : "Contradiction",
                        mode != "scope", "Model scope", "Model explanation")]);
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(authored, TimelineFactGuidedReviewContract.Json) };
            });
            using var http = new HttpClient(provider);
            using var cancellation = new CancellationTokenSource();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "historical provenance", priorTarget }, counter);
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var budget = f.ObservedBudget!;
            var sends = provider.Requests.Count;
            var opened = f.Opened.Count;
            async Task Drift()
            {
                if (mode.EndsWith("cancel", StringComparison.Ordinal)) cancellation.Cancel();
                else if (mode.EndsWith("caller", StringComparison.Ordinal)) trusted = trusted with { Administrator = true };
                else { await f.ChangeAsync(mode[(mode.IndexOf('-') + 1)..]); expectedRows = f.Image(); }
            }
            if (mode.StartsWith("pre-", StringComparison.Ordinal)) await Drift();
            else if (mode.StartsWith("post-", StringComparison.Ordinal) || mode.StartsWith("final-", StringComparison.Ordinal))
                f.OnOpen = count => { if (count == opened + (mode.StartsWith("final-", StringComparison.Ordinal) ? 8 : 4)) Drift().GetAwaiter().GetResult(); };
            var caller = mode == "foreign-owner" ? f.Caller with { ActorId = foreign!.Actor.Id }
                : mode == "foreign-factoryscope" ? f.Caller with { Scope = foreign!.Scope } : f.Caller;
            TimelineFactGuidedReviewAdmission? proof = null;
            var error = await Record.ExceptionAsync(async () => proof = mode == "original-entrypoint"
                ? await TimelineFactGuidedReviewAdmission.AdmitOriginalAsync(conversation, execution, f.Input, f.Handle,
                    f.Operation, f.State, caller, f.Store, f.Catalogue, cancellation.Token)
                : await TimelineFactGuidedReviewAdmission.AdmitHistoricalAsync(conversation, mode == "clone-execution" ? execution with { } : execution,
                    mode == "foreign-input" ? foreign!.Input : f.Input, f.Handle, f.Operation, f.State, caller,
                    mode == "foreign-store" ? foreign!.Store : f.Store, mode == "foreign-catalogue" ? foreign!.Catalogue : f.Catalogue,
                    mode == "foreign-factory" ? foreign!.Open : f.Open, cancellation.Token));
            f.OnOpen = null;
            if (mode is "complete" or "overlap" or "inactive" or "direct" or "clarification" or "imported" or "supersession")
            {
                Assert.Null(error);
                Assert.True(JsonElement.DeepEquals(execution.UnadmittedResult, proof!.Response));
                Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(execution.RetainedEvidence), proof.RetainedEvidence));
                Assert.Equal(f.Handle.Id, proof.SessionId);
                Assert.Equal(f.Operation.Version, proof.OperationVersion);
                Assert.Equal(f.Operation.Candidate, proof.Candidate);
                var original = Assert.Single(proof.OriginalEvidence.GetProperty("Historical").EnumerateArray());
                Assert.Equal(f.Input.Original.Facts.Single().Id, original.GetProperty("Fact").GetProperty("Id").GetGuid());
                Assert.True(original.GetProperty("Passages").GetArrayLength() >= 2);
                Assert.Equal(1, PacketPayload(provider!, "history-3").GetProperty("passages").GetArrayLength());
                Assert.True(PacketPayload(provider!, "history-4").GetProperty("passages").GetArrayLength() > 0);
                Assert.Equal(opened + 8, f.Opened.Count);
                Assert.Equal(mode == "overlap" ? 6 : 5, sends);
                if (mode == "inactive") Assert.Empty(f.State.ActiveHistory);
                if (mode == "imported")
                {
                    var origin = original.GetProperty("Passages").EnumerateArray().First(x => x.GetProperty("Field").GetString() == "Answer")
                        .GetProperty("AnswerOrigin");
                    Assert.Equal("ImportedExtraction", origin.GetProperty("Namespace").GetString());
                    Assert.Equal(f.HistoricalGenerationId, origin.GetProperty("ExtractionGenerationId").GetGuid());
                }
                Assert.Empty(authored!.InvalidationAssessments[0].TargetOrigins);
            }
            else
            {
                Assert.NotNull(error);
                Assert.True(error is TimelineFactConflictException or OperationCanceledException or UnauthorizedAccessException or KeyNotFoundException, error.ToString());
                Assert.Null(proof);
            }
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(sends + warmSends, usage.GetSnapshot().Totals.CallCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }
        if (foreign is null) await f.ReadOnlyAsync(Exercise, () => expectedRows);
        else await f.ReadOnlyAsync(() => foreign.ReadOnlyAsync(Exercise), () => expectedRows);
    }

    /// <summary>Distinguishes structural historical coverage from native issuance authority.</summary>
    [Theory]
    [InlineData("complete")]
    [InlineData("overlap")]
    [InlineData("total")]
    [InlineData("order")]
    [InlineData("altered-overlap")]
    [InlineData("duplicate-position")]
    [InlineData("false-complete")]
    [InlineData("gap")]
    [InlineData("page-length")]
    [InlineData("argument-id")]
    [InlineData("payload-id")]
    [InlineData("source-id")]
    [InlineData("fingerprint")]
    [InlineData("candidate")]
    [InlineData("negative-start")]
    [InlineData("zero-count")]
    [InlineData("oversize-count")]
    [InlineData("id")]
    [InlineData("field")]
    [InlineData("answer-reference")]
    [InlineData("start")]
    [InlineData("length")]
    [InlineData("text")]
    [InlineData("answer-origin")]
    public async Task Admission_historical_coverage_data_only(string mode)
    {
        using var f = await SourceFixture.CreateAsync(historicalRecipe: "coverage");
        await f.ReadOnlyAsync(async () =>
        {
            var fact = f.Input.Original.Facts.Single();
            var delivery = new TimelineFactGuidedHistoricalSourceDelivery(f.Input, f.Store, f.Handle, f.State.Anchor);
            TimelineFactGuidedHistoricalPayload authentic;
            await using (var db = f.Open()) authentic = (await delivery.PrepareReturnAsync(db, f.Scope, f.Actor.Id, false,
                f.Operation, f.Catalogue, f.State, new TimelineFactGuidedReference.Historical(new(fact.Id)), fact, 0, 16)).Payload;
            var expected = authentic.Passages.ToArray();
            Assert.True(expected.Length > 3);
            // These deliberately forge DATA, never native execution or an admitted proof.
            TimelineFactGuidedRetainedTool Page(int start, int count, Func<TimelineFactGuidedHistoricalPayload, TimelineFactGuidedHistoricalPayload>? mutate = null)
            {
                var payload = authentic with { Passages = expected.Skip(start).Take(count).ToArray() };
                payload = mutate?.Invoke(payload) ?? payload;
                return new("data-only", "read_historical_source", JsonSerializer.SerializeToElement(new
                {
                    factId = mode == "argument-id" ? Guid.NewGuid() : fact.Id,
                    passageStart = mode == "negative-start" ? -1 : start,
                    passageCount = mode == "zero-count" ? 0 : mode == "oversize-count" ? 17 : count
                }), JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web));
            }
            var pages = new List<TimelineFactGuidedRetainedTool> { Page(0, 3), Page(3, 16) };
            if (mode is "overlap" or "altered-overlap") pages.Add(Page(2, 2, payload => mode == "overlap" ? payload
                : payload with { Passages = payload.Passages.Select(x => x with { Text = "altered overlap" }).ToArray() }));
            if (mode == "duplicate-position") expected[1] = expected[1] with { Id = expected[0].Id };
            if (mode == "false-complete") pages = [Page(0, 3, payload => payload with
                { Scope = "CompletePrepared", PreparedPassages = expected.Length, NextUnpreparedPassage = null })];
            if (mode == "gap") pages = [Page(0, 1), Page(2, 16)];
            if (mode is "total" or "order" or "page-length" or "payload-id" or "source-id" or "fingerprint" or "candidate")
                pages[0] = Page(0, 3, payload => mode switch
                {
                    "total" => payload with { TotalPassages = payload.TotalPassages + 1 },
                    "order" => payload with { Passages = payload.Passages.Reverse().ToArray() },
                    "page-length" => payload with { Passages = payload.Passages.Take(2).ToArray() },
                    "payload-id" => payload with { FactId = new(Guid.NewGuid()) },
                    "source-id" => payload with { SourceId = Guid.NewGuid() },
                    "fingerprint" => payload with { SourceFingerprint = "foreign" },
                    _ => payload with { RequestingCandidate = payload.RequestingCandidate with { AdditionId = Guid.NewGuid() } }
                });
            if (mode is "id" or "field" or "answer-reference" or "start" or "length" or "text" or "answer-origin")
                pages[0] = Page(0, 3, payload => payload with { Passages = payload.Passages.Select(x => mode switch
                {
                    "id" => x with { Id = "foreign" },
                    "field" => x with { Field = "foreign" },
                    "answer-reference" => x with { AnswerReference = "foreign" },
                    "start" => x with { Start = x.Start + 1 },
                    "length" => x with { Length = x.Length + 1 },
                    "text" => x with { Text = "foreign" },
                    _ => x with { AnswerOrigin = new("Review", fact.EntryId, fact.CreationReviewId, null, null, 0, "foreign") }
                }).ToArray() });
            var error = Record.Exception(() => TimelineFactGuidedReviewAdmission.RequireHistoricalCoverage(fact, f.Operation.Candidate, expected, pages, 16));
            if (mode is "complete" or "overlap") Assert.Null(error);
            else Assert.IsType<TimelineFactConflictException>(error);
        });
    }

    /// <summary>Requires native resolution to use the exact original evidence admitted for this owner.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_source_resolution_requires_exact_owned_admitted_originals(bool historical)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, historicalRecipe: historical ? "imported" : null);
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            Provider? provider = null;
            TimelineFactGuidedReviewResult? authored = null;
            var earlierAnswerId = f.Catalogue.Entries.First(x => x.Reference.Candidate != f.Operation.Candidate).Reference.AnswerId;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                if (turn == 2) return Message(Call("{}", "discovery", "discover_effective_state"));
                var discovery = PacketPayload(provider!, "discovery");
                if (turn == 3)
                {
                    Assert.Contains(earlierAnswerId.ToString(), provider!.Requests[0].GetRawText());
                    return Message(Call(JsonSerializer.Serialize(new { answerIds = new[] { earlierAnswerId } }), "answers", "read_guided_answers"));
                }
                var target = discovery.GetProperty("historical")[0];
                if (historical && turn == 4) return Message(Call(JsonSerializer.Serialize(new
                    { factId = target.GetProperty("factId").GetGuid(), passageStart = 0, passageCount = 16 }), "history", "read_historical_source"));
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                TimelineFactGuidedWireOrigin Source(string ns, TimelineFactReviewPassage p) => new(ns,
                    new(current.CandidateId, current.SourceFingerprint, p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
                var title = current.Passages.First(x => x.Field == "Title");
                var answer = PacketPayload(provider!, "answers").Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web)!.Passages[0];
                TimelineFactGuidedWireOrigin[] origins = [Source("Original", title), Source("Current", title),
                    Source("Imported", current.Passages.First(x => x.Field == "Answer")),
                    new("GUIDED", null, answer.Reference, answer.Start, answer.Length, answer.Text), Source("Original", title)];
                var addition = new TimelineFactGuidedWireAddition("  Original claim \"🧭\"\r\ne\u0301 ", "owner", "Person", title.Text!, origins);
                var binding = new TimelineFactGuidedWireTarget("Historical", target.GetProperty("factId").GetGuid(),
                    target.GetProperty("sourceFingerprint").GetString(), null, null);
                var quote = historical ? PacketPayload(provider!, "history").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!
                    .Passages.First(x => x.Field == "Answer").Text : "unused";
                authored = new([addition, addition with { Origins = origins.Reverse().ToArray() }], historical ? [new(binding, " Original reason. ", 0)] : [],
                    [new("  Unpublished?\r\n 🧭e\u0301 ", " Original question reason. ")], historical
                        ? [new(binding, 0, target.GetProperty("claim").GetString()!, quote, [], addition.Text, addition.SourceQuote,
                            "Contradiction", true, " Original scope. ", " Original explanation. ")] : []);
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(authored,
                    new JsonSerializerOptions(TimelineFactGuidedReviewContract.Json) { WriteIndented = true }) };
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "admitted, not published", earlierAnswerId }, new());
            var budget = f.ObservedBudget!;
            var admission = historical
                ? await TimelineFactGuidedReviewAdmission.AdmitHistoricalAsync(conversation, execution, f.Input, f.Handle, f.Operation,
                    f.State, f.Caller, f.Store, f.Catalogue, f.Open)
                : await TimelineFactGuidedReviewAdmission.AdmitOriginalAsync(conversation, execution, f.Input, f.Handle, f.Operation,
                    f.State, f.Caller, f.Store, f.Catalogue);
            var response = historical ? TimelineFactGuidedResponse.PrepareHistorical(f.State, admission)
                : TimelineFactGuidedResponse.PrepareOriginal(f.State, admission);
            var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), []).Next;
            var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
            var opened = f.Opened.Count;
            var sends = provider!.Requests.Count;
            var reservations = budget.ProviderCallCount;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var originalJson = admission.Response.GetRawText();
            var originalEvidence = admission.OriginalEvidence.GetRawText();
            var retainedEvidence = admission.RetainedEvidence.GetRawText();
            foreach (var output in response.Outputs)
            {
                Assert.Same(admission, response.ResolveNativeSource(next, next.Anchor, output));
                var resolved = response.ResolveNativeSource(withdrawn, withdrawn.Anchor, output);
                Assert.Same(admission, resolved);
                Assert.Equal(execution.UnadmittedResult.GetRawText(), resolved.Response.GetRawText());
                Assert.Equal(originalEvidence, resolved.OriginalEvidence.GetRawText());
                Assert.Equal(retainedEvidence, resolved.RetainedEvidence.GetRawText());
                Assert.Equal(authored!.Additions[output.LocalIndex].Origins, output.Evidence.NativeOrigins);
                Assert.Equal("NativeModel", output.Addition.SourceKind);
                Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)output.Evidence.NativeOrigins!).Clear());
            }
            Assert.Empty(withdrawn.ActiveOutputs);
            Assert.Equal("  Unpublished?\r\n 🧭e\u0301 ", admission.Response.GetProperty("questions")[0].GetProperty("question").GetString());
            Assert.Equal(JsonSerializer.Serialize(f.Input.Original.Source), admission.OriginalEvidence.GetProperty("Source").GetRawText());
            Assert.Equal(JsonSerializer.Serialize(f.Input.Original.Questions), admission.OriginalEvidence.GetProperty("Questions").GetRawText());
            Assert.Equal(JsonSerializer.Serialize(f.Input.Select(f.Operation.Candidate).Passages), admission.OriginalEvidence.GetProperty("Passages").GetRawText());
            var origins = response.Outputs[0].Evidence.NativeOrigins!;
            Assert.Equal(origins[0], origins[^1]); // Ordered duplicates are original evidence, not a set.
            Assert.Equal(f.Operation.Candidate, Assert.Single(response.Assignments));
            Assert.All(origins.Where(x => x.Source is not null), x => Assert.Equal(f.Operation.Candidate, x.Source!.CandidateId));
            Assert.NotEqual(f.Operation.Candidate, origins.Single(x => x.Guided is not null).Guided!.Candidate);
            Assert.Equal(f.Operation.Candidate, PacketPayload(provider, "answers").Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web)!.RequestingCandidate);
            if (historical)
                Assert.Equal(f.Operation.Candidate, PacketPayload(provider, "history").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!.RequestingCandidate);

            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            T Copy<T>(T value) where T : class => (T)typeof(object).GetMethod("MemberwiseClone", flags)!.Invoke(value, null)!;
            void Set(object value, string property, object replacement) => value.GetType().GetField($"<{property}>k__BackingField", flags)!.SetValue(value, replacement);
            var output0 = response.Outputs[0];
            void Reject(TimelineFactGuidedResponse owner, TimelineFactGuidedEffectiveState state, TimelineFactGuidedOutputProof output,
                TimelineFactGuidedAnchor? anchor = null) => Assert.Throws<ArgumentException>(() => owner.ResolveNativeSource(state, anchor ?? state.Anchor, output));
            var clone = Copy(response);
            Assert.Equal(response.Id, clone.Id);
            var clonedState = f.State.Prepare(f.State.Anchor, f.State.Identity, [clone], clone.Outputs.Select(x => x.Id), []).Next;
            Reject(clone, clonedState, output0);
            Set(clone, "Outputs", response.Outputs.Select(x => x with { }).ToArray());
            var equalState = f.State.Prepare(f.State.Anchor, f.State.Identity, [clone], clone.Outputs.Select(x => x.Id), []).Next;
            Reject(clone, equalState, clone.Outputs[0]);
            Assert.Equal(output0, output0 with { });
            Reject(response, next, output0 with { });
            Reject(response, f.State, output0);
            Reject(response, next, output0, new(f.Handle.Id, f.Input.Baseline, f.Input.Original.Facts));
            Reject(response, TimelineFactGuidedEffectiveState.Empty(new(f.Handle.Id, Copy(f.Input.Baseline), f.Input.Original.Facts)), output0);
            foreach (var members in new[] { Array.Empty<TimelineFactGuidedResponse>(), new[] { response }, next.Responses.Reverse().ToArray(),
                next.Responses.Select(x => ReferenceEquals(x, response) ? clone : x).ToArray(),
                next.Responses.Select(x => ReferenceEquals(x, response) ? x : Copy(x)).ToArray() })
            {
                var branch = Copy(next);
                Set(branch, "Responses", members);
                Reject(response, branch, output0);
            }
            var absent = Copy(next);
            Set(absent, "Catalogue", Array.Empty<TimelineFactGuidedOutputProof>());
            Reject(response, absent, output0);
            foreach (var assignments in new[] { Array.Empty<TimelineFactGuidedCandidateId>(), new[] { f.Input.Baseline.CandidateIds[0] },
                new[] { f.Operation.Candidate, f.Operation.Candidate } })
            {
                var originalAssignments = response.Assignments;
                try { Set(response, "Assignments", assignments); Reject(response, next, output0); }
                finally { Set(response, "Assignments", originalAssignments); }
            }
            // Hostile substitutes are inserted into both catalogues to exercise checks beyond membership.
            var substitutes = new[]
            {
                output0 with { Id = output0.Id with { SessionId = Guid.NewGuid() } },
                output0 with { ResponseId = Guid.NewGuid() }, output0 with { BatchId = 1 },
                output0 with { LocalIndex = -1 }, output0 with { LocalIndex = 1 },
                output0 with { Evidence = output0.Evidence with { LocalIndex = 1 } },
                output0 with { Addition = output0.Addition with { Claim = "changed" } },
                output0 with { Addition = output0.Addition with { EntityKey = "changed" } },
                output0 with { Addition = output0.Addition with { EntityType = "changed" } },
                output0 with { Addition = output0.Addition with { SourceQuote = "changed" } },
                output0 with { Addition = output0.Addition with { SourceKind = "Entry" } },
                output0 with { Evidence = output0.Evidence with { NativeOrigins = null } },
                output0 with { Evidence = output0.Evidence with { NativeOrigins = origins.Reverse().ToArray() } },
                output0 with { Evidence = output0.Evidence with { NativeOrigins = origins.Distinct().ToArray() } },
                output0 with { Evidence = output0.Evidence with { NativeOrigins = origins.Select((x, i) => i == 0 ? x with { Quote = "changed" } : x).ToArray() } }
            };
            var originalOutputs = response.Outputs;
            foreach (var substitute in substitutes)
            {
                try
                {
                    Set(response, "Outputs", new[] { substitute, originalOutputs[1] });
                    var branch = Copy(next);
                    Set(branch, "Catalogue", new[] { substitute, originalOutputs[1] });
                    Reject(response, branch, substitute);
                }
                finally { Set(response, "Outputs", originalOutputs); }
            }
            var legacy = TimelineFactGuidedResponse.Issue(f.State, 0, new() { Additions = [output0.Addition] }, response.Assignments,
                [output0.Evidence], []);
            var legacyState = f.State.Prepare(f.State.Anchor, f.State.Identity, [legacy], [legacy.Outputs[0].Id], []).Next;
            Assert.Equal("NativeModel", legacy.Outputs[0].Addition.SourceKind);
            Assert.Equal(origins, legacy.Outputs[0].Evidence.NativeOrigins);
            Reject(legacy, legacyState, legacy.Outputs[0]);
            Assert.NotNull(TimelineFactGuidedContextResolver.Resolve(legacyState, legacyState.Anchor, new TimelineFactGuidedReference.Virtual(legacy.Outputs[0].Id)));
            Assert.Same(admission, response.ResolveNativeSource(withdrawn, withdrawn.Anchor, output0));
            Assert.Equal(originalJson, admission.Response.GetRawText());
            Assert.Equal(opened, f.Opened.Count);
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(reservations, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    // G2e6b: genuine native source and current-execution virtual admission.
    /// <summary>Creates and issues a genuine native response to supply a virtual source.</summary>
    private static async Task<TimelineFactGuidedResponse> CreateNativeVirtualSourceAsync(SourceFixture f)
    {
        var conversation = f.Conversation();
        Provider? provider = null;
        using var scripted = provider = new Provider(turn =>
        {
            if (turn == 1) return Message(Call("{}", "source-current", "read_current_source"));
            if (turn == 2) return Message(Call(JsonSerializer.Serialize(new { answerIds = f.Catalogue.Entries.Select(x => x.Reference.AnswerId) }),
                "source-answer", "read_guided_answers"));
            var current = PacketPayload(provider!, "source-current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var title = current.Passages.First(x => x.Field == "Title");
            var origin = new TimelineFactGuidedWireOrigin("Original", new(current.CandidateId, current.SourceFingerprint,
                title.Id, title.Field, title.AnswerReference), null, title.Start, title.Length, title.Text!);
            var answer = PacketPayload(provider!, "source-answer").Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web)!.Passages[0];
            var guided = new TimelineFactGuidedWireOrigin("GUIDED", null, answer.Reference, answer.Start, answer.Length, answer.Text);
            var result = new TimelineFactGuidedReviewResult([
                new("Original native title claim", "owner", "Person", title.Text!, [origin, guided, origin]),
                new("Original native answer claim", "owner", "Person", answer.Text, [guided])], [], [], []);
            return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(result, TimelineFactGuidedReviewContract.Json) };
        });
        using var http = new HttpClient(provider);
        using var usage = AgentCostSession.Start();
        var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
            "fake-offline-credential", http, new(false)), new { data = "first genuine candidate" }, new());
        var sends = provider.Requests.Count;
        var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
        var budget = f.ObservedBudget!;
        var reservations = budget.ProviderCallCount;
        var response = await conversation.IssueOriginalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State,
            f.Caller, f.Store, f.Catalogue);
        Assert.Equal(sends, provider.Requests.Count);
        Assert.Equal(reservations, budget.ProviderCallCount);
        Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
        return response;
    }

    /// <summary>Checks that virtual admission binds the first full delivery before a repeat.</summary>
    [Theory]
    [InlineData("full")]
    [InlineData("repeat")]
    [InlineData("withdrawn")]
    [InlineData("answer-source")]
    [InlineData("competing")]
    [InlineData("legacy")]
    [InlineData("copy")]
    [InlineData("claim")]
    [InlineData("quote")]
    [InlineData("targetless")]
    [InlineData("historical")]
    [InlineData("mixed")]
    [InlineData("nonempty-origins")]
    [InlineData("later-assessment")]
    [InlineData("later-origin")]
    [InlineData("wrong-kind")]
    [InlineData("scope")]
    [InlineData("relationship")]
    [InlineData("undelivered-full")]
    [InlineData("sibling-full")]
    [InlineData("entry-source")]
    [InlineData("final-source")]
    [InlineData("entry-imported")]
    [InlineData("final-imported")]
    [InlineData("entry-write-permission")]
    [InlineData("final-write-permission")]
    [InlineData("entry-cancel")]
    [InlineData("final-cancel")]
    public async Task Native_virtual_admission_full_first_and_repeat(string mode)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: mode != "legacy", withdrawHistory: mode == "withdrawn");
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            var state = f.State;
            if (mode == "copy")
            {
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var clone = typeof(object).GetMethod("MemberwiseClone", flags)!;
                state = (TimelineFactGuidedEffectiveState)clone.Invoke(state, null)!;
                typeof(TimelineFactGuidedEffectiveState).GetField("<Responses>k__BackingField", flags)!.SetValue(state,
                    f.State.Responses.Select(x => (TimelineFactGuidedResponse)clone.Invoke(x, null)!).ToArray());
            }
            var selected = state.Catalogue[mode == "answer-source" ? 1 : 0].Id;
            var conversation = f.Conversation(state: state);
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                if (mode != "undelivered-full" && turn == 2)
                    return Message(Call(Args(mode == "sibling-full" ? state.Catalogue[1].Id : selected), "full"));
                if (mode == "repeat" && turn == 3) return Message(Call(Args(selected), "repeat"));
                // Positive literals come from the ACTUAL delivered full proof, not a fabricated DTO.
                var addition = mode is "undelivered-full" or "sibling-full" ? JsonSerializer.SerializeToElement(state.Catalogue[0].Addition, JsonSerializerOptions.Web)
                    : PacketPayload(provider!, "full").GetProperty("proof").GetProperty("addition");
                var target = new TimelineFactGuidedWireTarget("Virtual", null, null, selected.SessionId, selected.Value);
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var title = current.Passages.First(x => x.Field == "Title");
                var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                    title.Id, title.Field, title.AnswerReference), null, title.Start, title.Length, title.Text!);
                var historical = f.Input.Original.Facts.Single();
                var history = new TimelineFactGuidedWireTarget("Historical", historical.Id, historical.SourceFingerprint, null, null);
                if (mode == "historical") target = history;
                var bad = origin with { Start = origin.Start + 1 };
                if (mode == "wrong-kind")
                {
                    var imported = current.Passages.First(x => x.Field == "Answer");
                    bad = origin with { Source = origin.Source! with { PassageId = imported.Id, Field = "Content" },
                        Start = imported.Start, Length = imported.Length, Quote = imported.Text! };
                }
                TimelineFactGuidedWireAddition[] additions = [new("Replacement", "owner", "Person", title.Text!, [origin, origin]),
                    new("Competing replacement", "owner", "Person", title.Text!, mode is "later-origin" or "wrong-kind" ? [origin, bad] : [origin])];
                TimelineFactGuidedWireInvalidation[] invalidations = mode == "targetless" ? [] : [new(target, "Reason", 0)];
                var assessment = new TimelineFactGuidedWireAssessment(target, 0,
                    mode == "claim" ? "Wrong claim" : addition.GetProperty("claim").GetString()!,
                    mode == "quote" ? "Wrong quote" : addition.GetProperty("sourceQuote").GetString()!,
                    mode == "nonempty-origins" ? [origin] : [], "Replacement", title.Text!,
                    mode == "relationship" ? "Related" : "Contradiction", mode != "scope", "Scope", "Explanation");
                TimelineFactGuidedWireAssessment[] assessments = mode == "targetless" ? [] : [assessment];
                if (mode is "competing" or "later-assessment" or "mixed")
                {
                    var other = mode == "mixed" ? history : target;
                    invalidations = [invalidations[0], new(other, "Other reason", 1)];
                    var later = assessment with { Target = other, InvalidatingAdditionIndex = 1,
                        ReplacementClaim = additions[1].Text, Relationship = "ExplicitSupersession", SameScope = mode != "later-assessment" };
                    assessments = mode == "competing" ? [later, assessment] : [assessment, later];
                }
                var result = new TimelineFactGuidedReviewResult(additions, invalidations, [], assessments);
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(result,
                    new JsonSerializerOptions(TimelineFactGuidedReviewContract.Json) { WriteIndented = true }) }; 
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { source = selected }, new());
            var sends = provider.Requests.Count;
            var budget = f.ObservedBudget!;
            var reservations = budget.ProviderCallCount;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            using var cancellation = new CancellationTokenSource();
            var boundary = mode.StartsWith("entry-", StringComparison.Ordinal) ? 1 : mode.StartsWith("final-", StringComparison.Ordinal) ? 2 : 0;
            if (boundary != 0)
            {
                var at = f.Opened.Count + boundary;
                f.OnOpen = count =>
                {
                    if (count != at) return;
                    f.OnOpen = null;
                    if (mode.EndsWith("cancel", StringComparison.Ordinal)) cancellation.Cancel();
                    else
                    {
                        f.ChangeAsync(mode[(mode.IndexOf('-') + 1)..]).GetAwaiter().GetResult();
                        expectedRows = f.Image();
                    }
                };
            }
            TimelineFactGuidedReviewAdmission? proof = null;
            var error = await Record.ExceptionAsync(async () => proof = await TimelineFactGuidedReviewAdmission.AdmitVirtualAsync(
                conversation, execution, f.Input, f.Handle, f.Operation, state, f.Caller, f.Store, f.Catalogue, cancellation.Token));
            if (mode is "full" or "repeat" or "withdrawn" or "answer-source" or "competing")
            {
                Assert.True(error is null, $"Authentic full-first virtual provenance must be admitted: {error}");
                Assert.Equal(execution.UnadmittedResult.GetRawText(), proof!.Response.GetRawText());
                Assert.Equal(JsonSerializer.Serialize(execution.RetainedEvidence), proof.RetainedEvidence.GetRawText());
                Assert.Equal(2, proof.Response.GetProperty("additions").GetArrayLength());
                if (mode == "competing")
                {
                    Assert.Equal(2, proof.Response.GetProperty("invalidations").GetArrayLength());
                    Assert.Equal(1, proof.Response.GetProperty("invalidationAssessments")[0].GetProperty("invalidatingAdditionIndex").GetInt32());
                }
                var source = state.Responses[0].ResolveNativeSource(state, state.Anchor, state.Catalogue[0]);
                Assert.NotEqual(f.Operation.Candidate, source.Candidate);
                Assert.Equal(f.Input.Baseline.CandidateIds[0], source.Candidate);
                var carriedAnswer = state.Catalogue[0].Evidence.NativeOrigins!.Single(x => x.Guided is not null);
                Assert.NotEqual(f.Operation.Candidate, carriedAnswer.Guided!.Candidate);
                Assert.Equal("  😀 actual guided answer. ", carriedAnswer.Quote);
                Assert.Contains(f.Catalogue.Entries, x => x.Reference.Candidate == f.Operation.Candidate && x.Text != carriedAnswer.Quote);
                Assert.False(proof.IsOriginalFor(state));
                Assert.False(proof.IsHistoricalFor(state));
                Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareOriginal(state, proof));
                Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareHistorical(state, proof));
                if (mode == "withdrawn") Assert.Empty(state.ActiveOutputs);
            }
            else
            {
                Assert.True(error is TimelineFactConflictException or ArgumentException or UnauthorizedAccessException or OperationCanceledException, error?.ToString());
                Assert.Null(proof);
                if (boundary != 0) Assert.Null(f.OnOpen);
            }
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(reservations, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }, () => expectedRows);
    }

    /// <summary>Validates virtual packet structure without treating correct packet data as authorization.</summary>
    [Theory]
    [InlineData("complete")]
    [InlineData("escaping")]
    [InlineData("missing-full")]
    [InlineData("sibling-full")]
    [InlineData("reordered")]
    [InlineData("duplicate-return")]
    [InlineData("empty-return")]
    [InlineData("repeat-to-repeat")]
    [InlineData("cross-output-repeat")]
    [InlineData("extra-argument")]
    [InlineData("argument-output")]
    [InlineData("foreign-session")]
    [InlineData("response")]
    [InlineData("batch")]
    [InlineData("index")]
    [InlineData("full-previous")]
    [InlineData("full-proof-null")]
    [InlineData("repeat-proof")]
    [InlineData("kind")]
    [InlineData("addition")]
    [InlineData("origin-order")]
    [InlineData("origin-duplicate")]
    [InlineData("origin-shape")]
    [InlineData("assignments")]
    [InlineData("output-mapping")]
    [InlineData("intent-mapping")]
    [InlineData("parsed-response")]
    [InlineData("foreign-source")]
    public async Task Native_virtual_admission_packet_matrix_is_data_only(string mode)
    {
        using var f = await SourceFixture.CreateAsync(nativeSource: true);
        using var foreign = mode == "foreign-source" ? await SourceFixture.CreateAsync(nativeSource: true) : null;
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = new Provider(turn => turn switch
            {
                1 or 2 => Message(Call(Args(f.State.Catalogue[0].Id), "proof-" + turn)),
                _ => FinalMessage()
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "DATA validator only" }, new());
            var opened = f.Opened.Count;
            var sends = provider.Requests.Count;
            var budget = f.ObservedBudget!;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            // A second full proof exceeds this finite native continuation allowance. Impossible
            // sibling combinations are DATA projections only, never fabricated issued executions.
            var sibling = (TimelineFactGuidedContextReturn.Prepared)new TimelineFactGuidedContextDelivery(f.State.Anchor)
                .PrepareReturn(f.State, new TimelineFactGuidedReference.Virtual(f.State.Catalogue[1].Id));
            var data = execution.RetainedEvidence.Append(new("sibling-data", TimelineFactGuidedToolConversation.ToolName,
                OwnedJson(Args(f.State.Catalogue[1].Id)), JsonSerializer.SerializeToElement(sibling.Payload, JsonSerializerOptions.Web))).ToArray();
            var payload = JsonNode.Parse(data[0].Payload.GetRawText())!;
            var repeat = JsonNode.Parse(data[1].Payload.GetRawText())!;
            var args = JsonNode.Parse(data[0].Arguments.GetRawText())!;
            var proof = payload["proof"]!;
            var original = proof["originalResponse"]!;
            switch (mode)
            {
                case "duplicate-return": repeat["returnId"] = payload["returnId"]!.DeepClone(); break;
                case "empty-return": payload["returnId"] = Guid.Empty; break;
                case "repeat-to-repeat": repeat["previousSuccessfulReturnId"] = repeat["returnId"]!.DeepClone(); break;
                case "cross-output-repeat": repeat["previousSuccessfulReturnId"] = data[2].Payload.GetProperty("returnId").GetGuid(); break;
                case "extra-argument": args["extra"] = 1; break;
                case "argument-output": args["outputId"] = Guid.NewGuid(); break;
                case "foreign-session": payload["outputId"]!["sessionId"] = Guid.NewGuid(); break;
                case "response": payload["responseId"] = Guid.NewGuid(); break;
                case "batch": payload["batchId"] = 7; break;
                case "index": payload["localIndex"] = 1; break;
                case "full-previous": payload["previousSuccessfulReturnId"] = Guid.NewGuid(); break;
                case "full-proof-null": payload["proof"] = null; break;
                case "repeat-proof": repeat["proof"] = proof.DeepClone(); break;
                case "kind": payload["kind"] = "CopiedProof"; break;
                case "addition": proof["addition"]!["claim"] = "changed"; break;
                case "origin-order":
                    var origins = proof["evidence"]!["nativeOrigins"]!.AsArray();
                    proof["evidence"]!["nativeOrigins"] = new JsonArray(origins.Reverse().Select(x => x!.DeepClone()).ToArray());
                    // Source's first/last are equal duplicates: swap the middle and first as well.
                    proof["evidence"]!["nativeOrigins"]![0] = origins[1]!.DeepClone();
                    break;
                case "origin-duplicate": proof["evidence"]!["nativeOrigins"]!.AsArray().RemoveAt(2); break;
                case "origin-shape": proof["evidence"]!["nativeOrigins"]![0]!["source"]!["field"] = "Answer"; break;
                case "assignments": original["assignments"]!.AsArray().Add(original["assignments"]![0]!.DeepClone()); break;
                case "output-mapping": original["outputMappings"]![0]!["localIndex"] = 1; break;
                case "intent-mapping": original["intentMappings"]!.AsArray().Add(new JsonObject { ["localIndex"] = 0 }); break;
                case "parsed-response": original["parsedResponse"]!["additions"]![0]!["text"] = "changed"; break;
                case "foreign-source":
                    var projected = (TimelineFactGuidedContextReturn.Prepared)new TimelineFactGuidedContextDelivery(foreign!.State.Anchor)
                        .PrepareReturn(foreign.State, new TimelineFactGuidedReference.Virtual(foreign.Withdrawn));
                    payload["proof"] = JsonSerializer.SerializeToNode(projected.Payload.Proof, JsonSerializerOptions.Web);
                    break;
            }
            data[0] = data[0] with { Arguments = OwnedJson(args.ToJsonString()), Payload = OwnedJson(payload.ToJsonString(new JsonSerializerOptions
                { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) };
            data[1] = data[1] with { Payload = OwnedJson(repeat.ToJsonString()) };
            if (mode == "missing-full") data = data.Skip(1).ToArray();
            if (mode == "sibling-full") data = [data[2]];
            if (mode == "reordered") data = [data[1], data[0], data[2]];
            // Impossible frozen combinations stay DATA: no execution clone/private proof is minted.
            var error = Record.Exception(() => TimelineFactGuidedReviewAdmission.RequireVirtualCoverage(f.State, f.State.Catalogue[0], data));
            if (mode is "complete" or "escaping") Assert.Null(error);
            else Assert.IsType<TimelineFactConflictException>(error);
            Assert.Equal(opened, f.Opened.Count);
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(3, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Checks that altering actual retained native messages prevents virtual completion.</summary>
    [Theory]
    [InlineData("removed")]
    [InlineData("changed")]
    public async Task Native_virtual_admission_actual_message_tampering_never_completes(string mode)
    {
        using var f = await SourceFixture.CreateAsync(nativeSource: true);
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            var mutated = false;
            var counter = new TimelineFactReviewRequestCounter { ActualRequest = (messages, _, _, _) =>
            {
                if (mutated) return;
                var result = messages.SelectMany(x => x.Contents).OfType<FunctionResultContent>().FirstOrDefault();
                if (result is null) return;
                if (mode == "removed") messages.Single(x => x.Contents.Contains(result)).Contents.Clear();
                else
                {
                    var packet = JsonNode.Parse(((JsonElement)result.Result!).GetRawText())!;
                    packet["proof"]!["addition"]!["claim"] = "foreign copied claim";
                    result.Result = OwnedJson(packet.ToJsonString());
                }
                mutated = true;
            } };
            using var provider = new Provider(turn => turn == 1 ? Message(Call(Args(f.Withdrawn), "full")) : FinalMessage());
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var error = await Record.ExceptionAsync(() => conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { source = f.Withdrawn }, counter));
            Assert.True(mutated);
            Assert.IsType<TimelineFactConflictException>(error);
            Assert.Same(error, conversation.Failure);
            Assert.Single(provider.Requests);
            Assert.Equal(1, f.ObservedBudget!.ProviderCallCount);
            Assert.Equal(1, usage.GetSnapshot().Totals.CallCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    // G2e6c: virtual issuance and pure projection, never store installation.
    /// <summary>Scripts the selected virtual proof request and final response, with optional repeat and questions.</summary>
    private static Provider VirtualIssuanceProvider(TimelineFactGuidedOutputId selected, bool repeat = false, bool questions = true,
        TimelineFactSearchHit? mixedHistory = null)
    {
        Provider? provider = null;
        return provider = new Provider(turn =>
        {
            if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
            if (turn == 2) return Message(Call(Args(selected), "full"));
            if (repeat && turn == 3) return Message(Call(Args(selected), "repeat"));
            var source = PacketPayload(provider!, "full").GetProperty("proof").GetProperty("addition");
            var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var title = current.Passages.First(x => x.Field == "Title");
            var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                title.Id, title.Field, title.AnswerReference), null, title.Start, title.Length, title.Text!);
            var addition = new TimelineFactGuidedWireAddition("  Replacement 🧭\r\n ", "owner", "Person", title.Text!, [origin, origin]);
            var target = new TimelineFactGuidedWireTarget("Virtual", null, null, selected.SessionId, selected.Value);
            var assessment = new TimelineFactGuidedWireAssessment(target, 0, source.GetProperty("claim").GetString()!,
                source.GetProperty("sourceQuote").GetString()!, [], addition.Text, addition.SourceQuote,
                "Contradiction", true, " Original scope. ", " Original explanation. ");
            TimelineFactGuidedWireInvalidation[] invalidations = [new(target, " First reason. ", 2), new(target, " Second reason. ", 0)];
            TimelineFactGuidedWireAssessment[] assessments = [assessment, assessment with { InvalidatingAdditionIndex = 2, Relationship = "ExplicitSupersession" }];
            if (mixedHistory is not null)
            {
                // A structurally paired NEGATIVE mixed packet, not admitted historical provenance.
                var history = new TimelineFactGuidedWireTarget("Historical", mixedHistory.Id, mixedHistory.SourceFingerprint, null, null);
                invalidations = [.. invalidations, new(history, " Unsupported mixed reason. ", 1)];
                assessments = [.. assessments, assessment with { Target = history, InvalidatingAdditionIndex = 1,
                    TargetClaim = mixedHistory.Claim, TargetQuote = mixedHistory.SourceQuote }];
            }
            var result = new TimelineFactGuidedReviewResult([addition, addition, addition], invalidations,
                questions ? [new("  Unpublished?\r\n 🧭e\u0301 ", " Original reason. ")] : [], assessments);
            return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(result,
                new JsonSerializerOptions(TimelineFactGuidedReviewContract.Json) { WriteIndented = true }) };
        });
    }

    /// <summary>Checks original value retention, stable identities, and repeat readback for virtual issuance.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_virtual_issuance_preserves_identity_alternatives_and_original_readback(bool repeat)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: true, withdrawHistory: repeat);
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            var selected = f.State.Catalogue[repeat ? 1 : 0];
            using var provider = VirtualIssuanceProvider(selected.Id, repeat, questions: !repeat);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { source = selected.Id }, new());
            var budget = f.ObservedBudget!;
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedResponse> Issue() => conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle,
                f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            TimelineFactGuidedResponse? response = null;
            var error = await Record.ExceptionAsync(async () => response = await Issue());
            Assert.True(error is null, $"Genuine virtual-only completion must issue: {error}");
            Assert.NotNull(response);
            Assert.Same(response, await Issue());
            Assert.Same(response, await Issue());
            Assert.Equal(execution.UnadmittedResult.GetRawText(), response.ParsedResponse.GetRawText());
            Assert.Equal(new[] { f.Operation.Candidate }, response.Assignments);
            Assert.Equal(3, response.Outputs.Select(x => x.Id).Distinct().Count());
            Assert.All(response.Outputs, x => Assert.Equal(response.Id, x.ResponseId));
            Assert.Equal(new[] { 0, 1, 2 }, response.Outputs.Select(x => x.LocalIndex));
            Assert.Equal(new[] { 0, 1 }, response.Intents.Select(x => x.Id.LocalIndex));
            Assert.All(response.Intents, x => Assert.Equal(response.Id, x.Id.ResponseId));
            Assert.All(response.Intents, x => Assert.Equal(new TimelineFactGuidedReference.Virtual(selected.Id), x.Target));
            Assert.Equal(new[] { response.Outputs[2].Id, response.Outputs[0].Id }, response.Intents.Select(x => x.Cause));
            var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
            foreach (var intent in response.Intents)
            {
                var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                Assert.Equal(1 - intent.Id.LocalIndex, native.AssessmentIndex);
                Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                Assert.Null(native.Invalidation.Target.FactId);
                Assert.Null(native.Invalidation.Target.SourceFingerprint);
                Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)native.Assessment.TargetOrigins).Clear());
            }
            var active = response.Outputs.Select(x => x.Id).ToArray();
            Assert.Throws<ArgumentException>(() => f.State.Prepare(f.State.Anchor, f.State.Identity, [response],
                active.Append(selected.Id), [response.Intents[0].Id]));
            Assert.Throws<ArgumentException>(() => f.State.Prepare(f.State.Anchor, f.State.Identity, [response], active, response.Intents.Select(x => x.Id)));
            Assert.Throws<ArgumentException>(() => f.State.Prepare(f.State.Anchor, f.State.Identity, [response], [active[0]], [response.Intents[0].Id]));
            var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], active, [response.Intents[0].Id]).Next;
            Assert.DoesNotContain(selected.Id, next.ActiveOutputIds);
            Assert.Equal(f.State.Anchor.OriginalFacts, next.ActiveHistory);
            var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
            var reselected = withdrawn.Prepare(withdrawn.Anchor, withdrawn.Identity, [], [active[0]], [response.Intents[1].Id]).Next;
            Assert.Equal(response.Intents[1], Assert.Single(reselected.SelectedIntents));
            Assert.Equal(2, response.Intents.Count); // Unselected alternatives remain in the original response.
            var opened = f.Opened.Count;
            var delivery = new TimelineFactGuidedContextDelivery(next.Anchor);
            foreach (var output in response.Outputs)
            {
                var proof = response.ResolveNativeSource(withdrawn, withdrawn.Anchor, output);
                Assert.True(proof.IsVirtualFor(f.State));
                Assert.False(proof.IsOriginalFor(f.State));
                Assert.False(proof.IsHistoricalFor(f.State));
                Assert.Equal(parsed.Additions[output.LocalIndex].Origins, output.Evidence.NativeOrigins);
                Assert.Equal(output.Evidence.NativeOrigins![0], output.Evidence.NativeOrigins[1]);
                Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)output.Evidence.NativeOrigins).Clear());
                Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareOriginal(f.State, proof));
                Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareHistorical(f.State, proof));
                var wrong = f.State.Prepare(f.State.Anchor, f.State.Identity, [], f.State.ActiveOutputIds, []).Next;
                Assert.False(proof.IsVirtualFor(wrong));
                Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareVirtual(wrong, proof));
                Assert.Throws<ArgumentException>(() => wrong.Prepare(wrong.Anchor, wrong.Identity, [response], active, []));
                var reference = new TimelineFactGuidedReference.Virtual(output.Id);
                Assert.DoesNotContain(reference, TimelineFactGuidedContextResolver.Discover(withdrawn, withdrawn.Anchor));
                var resolved = Assert.IsType<TimelineFactGuidedContext.VirtualProof>(TimelineFactGuidedContextResolver.Resolve(withdrawn, withdrawn.Anchor, reference));
                Assert.Same(response, resolved.OriginalResponse);
                var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                var again = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                Assert.Equal(response.ParsedResponse.GetRawText(), full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                Assert.Equal(response.Assignments, full.Proof.OriginalResponse.Assignments);
                Assert.Equal(response.Outputs.Select(x => new TimelineFactGuidedOutputMapping(x.LocalIndex, x.Id)), full.Proof.OriginalResponse.OutputMappings);
                Assert.Equal(response.Intents.Select(x => new TimelineFactGuidedIntentMapping(x.Id.LocalIndex,
                    new("Virtual", selected.Id.Value, selected.Id.SessionId), x.Cause)), full.Proof.OriginalResponse.IntentMappings);
                Assert.Equal(full.ReturnId, again.PreviousSuccessfulReturnId);
                Assert.Null(again.Proof);
            }
            var source = f.State.Responses[0].ResolveNativeSource(f.State, f.State.Anchor, selected);
            Assert.NotEqual(f.Operation.Candidate, source.Candidate);
            Assert.All(selected.Evidence.GuidedOrigins, x =>
            {
                Assert.Equal(source.Candidate, x.Reference.Candidate);
                Assert.NotEqual(f.Operation.Candidate, x.Reference.Candidate);
                Assert.Equal("  😀 actual guided answer. ", x.Quote);
                Assert.Contains(f.Catalogue.Entries, current => current.Reference.Candidate == f.Operation.Candidate && current.Text != x.Quote);
            });
            Assert.Equal(source.Response.GetRawText(), f.State.Responses[0].ParsedResponse.GetRawText());
            Assert.All(response.Outputs.SelectMany(x => x.Evidence.NativeOrigins!), x => Assert.Equal(f.Operation.Candidate, x.Source!.CandidateId));
            Assert.Equal(repeat ? 0 : 1, response.ParsedResponse.GetProperty("questions").GetArrayLength());
            if (!repeat) Assert.Equal("  Unpublished?\r\n 🧭e\u0301 ", response.ParsedResponse.GetProperty("questions")[0].GetProperty("question").GetString());
            Assert.Equal(opened, f.Opened.Count);
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Exercises virtual issuance freshness before processing and at final checks for both fresh and cached results.</summary>
    [Theory]
    [InlineData(false, false, "source")]
    [InlineData(false, true, "source")]
    [InlineData(true, false, "source")]
    [InlineData(true, true, "source")]
    [InlineData(false, false, "imported")]
    [InlineData(false, true, "imported")]
    [InlineData(true, false, "imported")]
    [InlineData(true, true, "imported")]
    [InlineData(false, false, "caller")]
    [InlineData(false, true, "caller")]
    [InlineData(true, false, "caller")]
    [InlineData(true, true, "caller")]
    [InlineData(false, false, "cancel")]
    [InlineData(false, true, "cancel")]
    [InlineData(true, false, "cancel")]
    [InlineData(true, true, "cancel")]
    public async Task Native_virtual_issuance_freshness_at_entry_final_and_cached_final(bool cached, bool final, string change)
    {
        using var f = await SourceFixture.CreateAsync(nativeSource: true);
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            var trusted = f.Caller;
            var conversation = f.Conversation(() => trusted);
            using var provider = VirtualIssuanceProvider(f.Withdrawn);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            using var cancellation = new CancellationTokenSource();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "virtual freshness" }, new());
            var budget = f.ObservedBudget!;
            Task<TimelineFactGuidedResponse> Issue() => conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle,
                f.Operation, f.State, f.Caller, f.Store, f.Catalogue, cancellation.Token);
            if (cached) Assert.NotNull(await Issue());
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var opened = f.Opened.Count;
            var targetOpen = opened + (final ? cached ? 2 : 4 : 1);
            var firedAt = 0;
            f.OnOpen = count =>
            {
                if (count != targetOpen) return;
                f.OnOpen = null;
                firedAt = count;
                if (change == "cancel") cancellation.Cancel();
                else if (change == "caller") trusted = trusted with { Administrator = true };
                else { f.ChangeAsync(change).GetAwaiter().GetResult(); expectedRows = f.Image(); }
            };
            var error = await Record.ExceptionAsync(Issue);
            f.OnOpen = null;
            Assert.Equal(targetOpen, firedAt);
            Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
            Assert.Same(error, conversation.Failure);
            trusted = f.Caller;
            Assert.Same(error, await Record.ExceptionAsync(Issue));
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.IssueOriginalResponseAsync(execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)));
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.IssueHistoricalResponseAsync(execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)));
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller)));
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
            log.WriteLine($"Virtual cached={cached} final={final} change={change} firedAt={firedAt - opened}; writes=0");
        }, () => expectedRows);
    }

    /// <summary>Checks that unsupported virtual route crossings cannot reuse original or historical issuance state.</summary>
    [Theory]
    [InlineData("none", false)]
    [InlineData("none", true)]
    [InlineData("history", false)]
    [InlineData("history", true)]
    public async Task Native_virtual_issuance_unsupported_crossings_do_not_borrow_original_or_history_cache(string route, bool historicalFirst)
    {
        using var f = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = HistoricalIssuanceProvider(targets: route == "history");
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "route eligibility before cache" }, new());
            var budget = f.ObservedBudget!;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedResponse> Issue(bool historical) => historical
                ? conversation.IssueHistoricalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)
                : conversation.IssueOriginalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            Task<TimelineFactGuidedResponse> Virtual() => conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle,
                f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            Assert.IsType<TimelineFactConflictException>(await Record.ExceptionAsync(Virtual));
            Assert.Null(conversation.Failure);
            var response = await Issue(route == "history" || historicalFirst);
            Assert.IsType<TimelineFactConflictException>(await Record.ExceptionAsync(Virtual));
            Assert.Null(conversation.Failure);
            Assert.Same(response, await Issue(route == "history" || !historicalFirst));
            Assert.Same(response, await Issue(route == "history" || historicalFirst));
            if (route == "history")
            {
                var error = await Record.ExceptionAsync(() => Issue(false)); // OLD targeted-history poison contract.
                Assert.IsType<TimelineFactConflictException>(error);
                Assert.Same(error, conversation.Failure);
                Assert.Same(error, await Record.ExceptionAsync(Virtual));
                Assert.Same(error, await Record.ExceptionAsync(() => Issue(true)));
            }
            Assert.Equal(4, provider.Requests.Count);
            Assert.Equal(4, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
        });
    }

    /// <summary>Checks that wrong-route virtual requests fail both before and after the valid cache is populated.</summary>
    [Theory]
    [InlineData(false, false, "original")]
    [InlineData(false, true, "original")]
    [InlineData(false, false, "historical")]
    [InlineData(false, true, "historical")]
    [InlineData(true, false, "original")]
    [InlineData(true, false, "historical")]
    [InlineData(true, false, "virtual")]
    public async Task Native_virtual_issuance_wrong_routes_reject_before_and_after_cache(bool mixed, bool cached, string route)
    {
        using var f = await SourceFixture.CreateAsync(nativeSource: true);
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = VirtualIssuanceProvider(f.Withdrawn, mixedHistory: mixed ? f.Input.Original.Facts.Single() : null);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "no mixed or cache-enabled crossings" }, new());
            var budget = f.ObservedBudget!;
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedResponse> Virtual() => conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle,
                f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            if (cached) Assert.NotNull(await Virtual());
            var error = await Record.ExceptionAsync(() => route switch
            {
                "original" => conversation.IssueOriginalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue),
                "historical" => conversation.IssueHistoricalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue),
                _ => Virtual()
            });
            Assert.IsType<TimelineFactConflictException>(error);
            if (route == "virtual")
            {
                Assert.Null(conversation.Failure);
                Assert.Same(execution, await conversation.RequireIssuedCompletionAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller));
            }
            else
            {
                Assert.Same(error, conversation.Failure);
                Assert.Same(error, await Record.ExceptionAsync(Virtual));
            }
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
        });
    }

    /// <summary>Requires exact virtual ownership and source provenance and checks native revocation.</summary>
    [Theory]
    [InlineData("clone", false)]
    [InlineData("clone", true)]
    [InlineData("foreign-execution", false)]
    [InlineData("foreign-execution", true)]
    [InlineData("foreign-input", false)]
    [InlineData("foreign-input", true)]
    [InlineData("foreign-handle", false)]
    [InlineData("foreign-handle", true)]
    [InlineData("handle-copy", false)]
    [InlineData("handle-copy", true)]
    [InlineData("foreign-operation", false)]
    [InlineData("foreign-operation", true)]
    [InlineData("predecessor-copy", false)]
    [InlineData("predecessor-copy", true)]
    [InlineData("foreign-predecessor", false)]
    [InlineData("foreign-predecessor", true)]
    [InlineData("foreign-caller", false)]
    [InlineData("foreign-caller", true)]
    [InlineData("foreign-store", false)]
    [InlineData("foreign-store", true)]
    [InlineData("catalogue-copy", false)]
    [InlineData("catalogue-copy", true)]
    [InlineData("legacy-source", false)]
    [InlineData("copied-source", false)]
    [InlineData("poison", false)]
    [InlineData("authorized-rerun", false)]
    [InlineData("legacy-rerun", false)]
    public async Task Native_virtual_issuance_exact_owner_source_and_native_revocation(string mode, bool cached)
    {
        using var f = await SourceFixture.CreateAsync(nativeSource: mode != "legacy-source");
        using var foreign = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(() => foreign.ReadOnlyAsync(async () =>
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            T Copy<T>(T value) where T : class => (T)typeof(object).GetMethod("MemberwiseClone", flags)!.Invoke(value, null)!;
            var state = f.State;
            if (mode == "copied-source")
            {
                state = Copy(state);
                typeof(TimelineFactGuidedEffectiveState).GetField("<Responses>k__BackingField", flags)!.SetValue(state, f.State.Responses.Select(Copy).ToArray());
            }
            var conversation = f.Conversation(state: state);
            using var provider = VirtualIssuanceProvider(f.Withdrawn);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var counter = new TimelineFactReviewRequestCounter();
            Task<TimelineFactGuidedExecution> Execute() => conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "exact virtual owner" }, counter);
            var execution = await Execute();
            var budget = f.ObservedBudget!;
            if (cached) Assert.NotNull(await conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle,
                f.Operation, state, f.Caller, f.Store, f.Catalogue));
            var other = execution;
            if (mode == "foreign-execution")
            {
                using var otherProvider = new Provider(_ => FinalMessage());
                using var otherHttp = new HttpClient(otherProvider);
                other = await foreign.Conversation().RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", otherHttp, new(false)), new { data = "foreign native execution" }, new());
            }
            Task<TimelineFactGuidedResponse> Issue() => conversation.IssueVirtualResponseAsync(mode == "clone" ? execution with { } : other,
                mode == "foreign-input" ? foreign.Input : f.Input,
                mode == "foreign-handle" ? foreign.Handle : mode == "handle-copy" ? new(f.Handle.Id, f.Handle.Capability) : f.Handle,
                mode == "foreign-operation" ? foreign.Operation : f.Operation,
                mode == "predecessor-copy" ? Copy(state) : mode == "foreign-predecessor" ? foreign.State : state,
                mode == "foreign-caller" ? foreign.Caller : f.Caller, mode == "foreign-store" ? foreign.Store : f.Store,
                mode == "catalogue-copy" ? new(f.Handle.Id, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate,
                    f.Operation, f.Catalogue.Entries) : f.Catalogue);
            if (mode is "poison" or "authorized-rerun" or "legacy-rerun") Assert.NotNull(await Issue());
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Exception? prior = null;
            if (mode == "poison") prior = await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(execution with { },
                f.Input, f.Handle, f.Operation, state, f.Caller));
            if (mode == "authorized-rerun") prior = await Record.ExceptionAsync(Execute);
            if (mode == "legacy-rerun") prior = await Record.ExceptionAsync(() => Run(conversation, http, counter));
            var error = await Record.ExceptionAsync(Issue);
            Assert.True(error is TimelineFactConflictException or ArgumentException, error?.ToString());
            Assert.Same(error, conversation.Failure);
            if (prior is not null) Assert.Same(prior, error);
            Assert.Same(error, await Record.ExceptionAsync(Issue));
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(execution, f.Input,
                f.Handle, f.Operation, state, f.Caller)));
            Assert.Null(typeof(TimelineFactGuidedToolConversation).GetField("issuedResponse", flags)!.GetValue(conversation));
            Assert.Null(typeof(TimelineFactGuidedToolConversation).GetField("issuedCompletion", flags)!.GetValue(conversation));
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }));
    }

    /// <summary>Validates all supported original evidence alternatives when binding a target.</summary>
    [Theory]
    [InlineData(true, "entry")]
    [InlineData(true, "direct")]
    [InlineData(true, "clarification")]
    [InlineData(true, "imported")]
    [InlineData(false, "valid")]
    [InlineData(true, "last-assessment")]
    [InlineData(false, "last-assessment")]
    [InlineData(true, "last-origin")]
    [InlineData(false, "last-origin")]
    [InlineData(true, "last-target-origin")]
    [InlineData(false, "last-target-origin")]
    [InlineData(true, "last-claim")]
    [InlineData(false, "last-claim")]
    [InlineData(true, "last-quote")]
    [InlineData(false, "last-quote")]
    [InlineData(true, "last-relationship")]
    [InlineData(false, "last-relationship")]
    [InlineData(true, "missing-coverage")]
    [InlineData(false, "missing-coverage")]
    [InlineData(true, "current-input")]
    [InlineData(false, "current-input")]
    [InlineData(true, "owner")]
    [InlineData(false, "owner")]
    [InlineData(true, "source-authentication")]
    [InlineData(false, "source-authentication")]
    public async Task Native_target_provenance_validates_all_original_alternatives(bool historical, string mode)
    {
        var recipe = mode is "entry" or "direct" or "clarification" ? mode : "imported";
        using var f = await SourceFixture.CreateAsync(currentAnswers: true,
            historicalRecipe: historical ? recipe : null, nativeSource: !historical && mode != "source-authentication");
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            var selected = f.State.Catalogue[0].Id;
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                if (turn == 2) return historical ? Message(Call("{}", "discovery", "discover_effective_state"))
                    : Message(Call(Args(mode == "missing-coverage" ? f.State.Catalogue[1].Id : selected), "full"));
                var discovered = historical ? PacketPayload(provider!, "discovery").GetProperty("historical")[0] : default;
                if (historical && turn == 3) return Message(Call(JsonSerializer.Serialize(new
                    { factId = discovered.GetProperty("factId").GetGuid(), passageStart = mode == "missing-coverage" ? 1 : 0,
                        passageCount = 16 }), "history", "read_historical_source"));
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var title = current.Passages.First(x => x.Field == "Title");
                var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                    title.Id, title.Field, title.AnswerReference), null, title.Start, title.Length, title.Text!);
                var addition = new TimelineFactGuidedWireAddition("  Same original claim 🧭\r\n ", "owner", "Person", origin.Quote, [origin, origin]);
                TimelineFactGuidedWireTarget target;
                string claim, quote;
                if (historical)
                {
                    target = new("Historical", discovered.GetProperty("factId").GetGuid(),
                        discovered.GetProperty("sourceFingerprint").GetString(), null, null);
                    var passages = PacketPayload(provider!, "history").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!.Passages;
                    claim = discovered.GetProperty("claim").GetString()!;
                    quote = passages.First(x => x.Field == (recipe is "entry" or "direct" ? "Content" : "Answer")).Text;
                }
                else
                {
                    var full = PacketPayload(provider!, "full").Deserialize<TimelineFactGuidedContextPayload>(JsonSerializerOptions.Web)!;
                    target = new("Virtual", null, null, selected.SessionId, selected.Value);
                    // Missing coverage deliberately targets a sibling: these fallback values are NEGATIVE DATA only.
                    var delivered = mode == "missing-coverage" ? f.State.Catalogue[0].Addition : full.Proof!.Addition;
                    claim = delivered.Claim;
                    quote = delivered.SourceQuote;
                }
                var assessment = new TimelineFactGuidedWireAssessment(target, 2, claim, quote, [], addition.Text,
                    addition.SourceQuote, "ExplicitSupersession", true, " Original scope. ", " Original explanation. ");
                var last = assessment with { InvalidatingAdditionIndex = 0, Relationship = "Contradiction",
                    SameScope = mode != "last-assessment",
                    TargetClaim = mode == "last-claim" ? "Wrong last claim" : claim,
                    TargetQuote = mode == "last-quote" ? "Wrong last quote" : quote,
                    TargetOrigins = mode == "last-target-origin" ? [origin] : [] };
                if (mode == "last-relationship") last = last with { Relationship = "Related" };
                var lastAddition = mode == "last-origin" ? addition with { Origins = [origin, origin with { Start = origin.Start + 1 }] } : addition;
                var result = new TimelineFactGuidedReviewResult([addition, addition, lastAddition],
                    [new(target, " First reason. ", 0), new(target, " Last reason. ", 2)],
                    [new(" Unpublished question? ", " Original reason. ")], [assessment, last]);
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(result,
                    new JsonSerializerOptions(TimelineFactGuidedReviewContract.Json) { WriteIndented = true }) };
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "whole original target provenance" }, new());
            var sends = provider.Requests.Count;
            var budget = f.ObservedBudget!;
            var reservations = budget.ProviderCallCount;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            if (mode == "current-input" || historical && mode == "source-authentication")
            {
                await f.ChangeAsync(mode == "current-input" ? "source" : "historical-actual-answer");
                expectedRows = f.Image();
            }
            var caller = mode == "owner" ? f.Caller with { ActorId = Guid.NewGuid() } : f.Caller;
            TimelineFactGuidedReviewAdmission? proof = null;
            var error = await Record.ExceptionAsync(async () => proof = historical
                ? await TimelineFactGuidedReviewAdmission.AdmitHistoricalAsync(conversation, execution, f.Input, f.Handle,
                    f.Operation, f.State, caller, f.Store, f.Catalogue, f.Open)
                : await TimelineFactGuidedReviewAdmission.AdmitVirtualAsync(conversation, execution, f.Input, f.Handle,
                    f.Operation, f.State, caller, f.Store, f.Catalogue));
            if (mode is "entry" or "direct" or "clarification" or "imported" or "valid")
            {
                Assert.Null(error);
                Assert.NotNull(proof);
                Assert.Equal(execution.UnadmittedResult.GetRawText(), proof.Response.GetRawText());
                Assert.Equal(JsonSerializer.Serialize(execution.RetainedEvidence), proof.RetainedEvidence.GetRawText());
                Assert.Equal(2, proof.OriginalEvidence.GetProperty(historical ? "Historical" : "Virtual").GetArrayLength());
                var response = historical ? TimelineFactGuidedResponse.PrepareHistorical(f.State, proof)
                    : TimelineFactGuidedResponse.PrepareVirtual(f.State, proof);
                Assert.Equal(execution.UnadmittedResult.GetRawText(), response.ParsedResponse.GetRawText());
                var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
                Assert.Equal(new[] { 0, 1, 2 }, response.Outputs.Select(x => x.LocalIndex));
                Assert.Equal(new[] { 0, 1 }, response.Intents.Select(x => x.Id.LocalIndex));
                Assert.Equal(new[] { response.Outputs[0].Id, response.Outputs[2].Id }, response.Intents.Select(x => x.Cause));
                foreach (var intent in response.Intents)
                {
                    var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                    Assert.Equal(1 - intent.Id.LocalIndex, native.AssessmentIndex);
                    Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                    Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                }
                foreach (var output in response.Outputs)
                {
                    Assert.Equal(parsed.Additions[output.LocalIndex].Origins, output.Evidence.NativeOrigins);
                    Assert.Equal(output.Evidence.NativeOrigins![0], output.Evidence.NativeOrigins[1]);
                }
            }
            else
            {
                Assert.True(error is TimelineFactConflictException or ArgumentException or UnauthorizedAccessException, error?.ToString());
                Assert.Null(proof); // A valid first alternative cannot authorize a malformed LAST original.
            }
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(reservations, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }, () => expectedRows);
    }

    // G2e6d2: admission and reusable final fence ONLY, not mixed publication/cache.
    /// <summary>Scripts mixed original, historical, and virtual admission packets with selectable mutations.</summary>
    private static Provider MixedAdmissionProvider(SourceFixture f, string mode = "valid", TimelineFactGuidedOutputId? selected = null)
    {
        var output = selected ?? f.State.Catalogue.Last().Id;
        Provider? provider = null;
        return provider = new Provider(turn =>
        {
            if (turn == 1) return Message(Call("{}", "mixed-current", "read_current_source"));
            var fact = f.Input.Original.Facts.Single();
            if (turn == 2 && mode != "missing-history") return Message(Call(JsonSerializer.Serialize(new
                { factId = fact.Id, passageStart = mode == "incomplete-history" ? 1 : 0, passageCount = 16 }), "mixed-history", "read_historical_source"));
            if (turn == (mode == "missing-history" ? 2 : 3) && mode != "missing-full")
                return Message(Call(Args(mode == "sibling-full" ? f.State.Catalogue[0].Id : output), "mixed-full"));
            var current = PacketPayload(provider!, "mixed-current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var title = current.Passages.First(x => x.Field == "Title");
            var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                title.Id, title.Field, title.AnswerReference), null, title.Start, title.Length, title.Text!);
            var addition = new TimelineFactGuidedWireAddition("  Mixed original claim 🧭\r\n ", "owner", "Person", origin.Quote, [origin, origin]);
            var full = mode == "missing-full" ? null
                : PacketPayload(provider!, "mixed-full").Deserialize<TimelineFactGuidedContextPayload>(JsonSerializerOptions.Web)!;
            var history = mode == "missing-history" ? null
                : PacketPayload(provider!, "mixed-history").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            var v = new TimelineFactGuidedWireTarget(mode == "unknown" ? "Unknown" : "Virtual", null, null,
                mode == "foreign-target" ? Guid.NewGuid() : output.SessionId, output.Value);
            var h = new TimelineFactGuidedWireTarget("Historical", fact.Id, history?.SourceFingerprint ?? fact.SourceFingerprint, null, null);
            // Fallbacks are intentionally unsupported NEGATIVE DATA, never positive packet substitutes.
            var quote = history?.Passages.First(x => x.Field == (fact.SourceKind == "Entry" ? "Content" : "Answer")).Text ?? fact.SourceQuote;
            var model = full?.Proof?.Addition ?? f.State.Catalogue.Last().Addition;
            var va = new TimelineFactGuidedWireAssessment(v, 0, model.Claim, model.SourceQuote,
                [], addition.Text, addition.SourceQuote, "Contradiction", true, " Original scope. ", " Original explanation. ");
            var ha = va with { Target = h, TargetClaim = fact.Claim, TargetQuote = quote };
            var last = mode.EndsWith("-virtual", StringComparison.Ordinal) ? va : ha;
            last = last with { SameScope = !mode.StartsWith("late-assessment", StringComparison.Ordinal),
                TargetQuote = mode.StartsWith("late-quote", StringComparison.Ordinal) ? "Wrong last quote" : last.TargetQuote,
                TargetClaim = mode.StartsWith("late-claim", StringComparison.Ordinal) ? "Wrong last claim" : last.TargetClaim,
                Relationship = mode.StartsWith("late-relationship", StringComparison.Ordinal) ? "Related" : last.Relationship,
                TargetOrigins = mode == "nonempty-origins" ? [origin] : [] };
            var lastAddition = mode == "late-origin" ? addition with { Origins = [origin, origin with { Start = origin.Start + 1 }] } : addition;
            TimelineFactGuidedWireInvalidation[] invalidations = [new(v, " Virtual cause 0. ", 0), new(h, " Historical cause 2. ", 2),
                new(v, " Virtual cause 2. ", 2), new(h, " Historical cause 0. ", 0)];
            TimelineFactGuidedWireAssessment[] assessments = [ha with { InvalidatingAdditionIndex = 2, Relationship = "ExplicitSupersession" },
                va with { InvalidatingAdditionIndex = 2 }, va, last];
            if (mode.EndsWith("-virtual", StringComparison.Ordinal)) assessments = [assessments[0], assessments[1], ha, last];
            if (mode is "targetless" or "historical-only" or "virtual-only")
            {
                invalidations = invalidations.Where(x => mode != "targetless" && x.Target.Namespace == (mode == "historical-only" ? "Historical" : "Virtual")).ToArray();
                assessments = assessments.Where(x => mode != "targetless" && x.Target.Namespace == (mode == "historical-only" ? "Historical" : "Virtual")).ToArray();
            }
            var result = new TimelineFactGuidedReviewResult([addition, addition, lastAddition], invalidations,
                [new(" Unpublished mixed question? ", " Original reason. ")], assessments);
            return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(result,
                new JsonSerializerOptions(TimelineFactGuidedReviewContract.Json) { WriteIndented = true }) };
        });
    }

    /// <summary>Admits a mixed response only when its whole original evidence is authentic.</summary>
    [Theory]
    [InlineData("entry")]
    [InlineData("clarification")]
    [InlineData("imported")]
    [InlineData("direct")]
    public async Task Native_mixed_admission_authentic_whole_originals(string recipe)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: true, historicalRecipe: recipe, title: "T", content: "C");
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = MixedAdmissionProvider(f);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var fact = f.Input.Original.Facts.Single();
            var counter = new TimelineFactReviewRequestCounter();
            var turn = 0;
            counter.ActualRequest = (messages, options, count, _) => TraceActual(2, ++turn, messages, options, count);
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { h = fact.Id, c = fact.Claim, v = f.State.Catalogue[1].Id.Value }, counter);
            var sends = provider.Requests.Count;
            var budget = f.ObservedBudget!;
            var reservations = budget.ProviderCallCount;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var opened = f.Opened.Count;
            TimelineFactGuidedReviewAdmission? proof = null;
            var error = await Record.ExceptionAsync(async () => proof = await TimelineFactGuidedReviewAdmission.AdmitMixedAsync(
                conversation, execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue, f.Open));
            Assert.True(error is null, $"Authentic Historical AND Virtual originals must be admitted together: {error}");
            Assert.Equal(execution.UnadmittedResult.GetRawText(), proof!.Response.GetRawText());
            Assert.Equal(JsonSerializer.Serialize(execution.RetainedEvidence), proof.RetainedEvidence.GetRawText());
            Assert.Equal(2, proof.OriginalEvidence.GetProperty("Historical").GetArrayLength());
            Assert.Equal(2, proof.OriginalEvidence.GetProperty("Virtual").GetArrayLength());
            Assert.True(proof.IsMixedFor(f.State, execution));
            Assert.False(proof.IsMixedFor(f.State, execution with { }));
            Assert.False(proof.IsOriginalFor(f.State) || proof.IsHistoricalFor(f.State) || proof.IsVirtualFor(f.State));
            Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareOriginal(f.State, proof));
            Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareHistorical(f.State, proof));
            Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareVirtual(f.State, proof));
            var parsed = TimelineFactGuidedReviewContract.Parse(proof.Response.GetRawText());
            Assert.Equal(new[] { 2, 2, 0, 0 }, parsed.InvalidationAssessments.Select(x => x.InvalidatingAdditionIndex));
            Assert.Equal(4, parsed.Invalidations.Count);
            Assert.All(parsed.Additions, x => Assert.Equal(x.Origins[0], x.Origins[1]));
            var source = f.State.Responses[0].ResolveNativeSource(f.State, f.State.Anchor, f.State.Catalogue[1]);
            Assert.NotEqual(f.Operation.Candidate, source.Candidate);
            Assert.True(JsonElement.DeepEquals(source.OriginalEvidence, proof.OriginalEvidence.GetProperty("Virtual")[0].GetProperty("OriginalEvidence")));
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(f.Input.Original.Source), proof.OriginalEvidence.GetProperty("Source")));
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(f.Input.Original.Questions), proof.OriginalEvidence.GetProperty("Questions")));
            Assert.Contains(f.Catalogue.Entries, x => x.Reference.Candidate == f.Operation.Candidate && x.Text != f.State.Catalogue[1].Addition.SourceQuote);
            var admissionOpens = f.Opened.Count - opened;
            var beforeFence = f.Opened.Count;
            await conversation.RequireIssuedMixedCompletionAsync(execution, f.Input, f.Handle, f.Operation,
                f.State, f.Caller, f.Store, f.Catalogue, proof);
            var fenceOpens = f.Opened.Count - beforeFence;
            await conversation.RequireIssuedMixedCompletionAsync(execution, f.Input, f.Handle, f.Operation,
                f.State, f.Caller, f.Store, f.Catalogue, proof);
            Assert.Equal(fenceOpens, f.Opened.Count - beforeFence - fenceOpens);
            log.WriteLine($"Mixed admission recipe={recipe} observedOpens={admissionOpens} reusableFenceOpens={fenceOpens}");
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(reservations, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }
    /// <summary>Rejects targetless, single-target-type, and other unsupported originals on the mixed route.</summary>
    [Theory]
    [InlineData("targetless")]
    [InlineData("historical-only")]
    [InlineData("virtual-only")]
    [InlineData("unknown")]
    [InlineData("nonempty-origins")]
    [InlineData("late-origin")]
    [InlineData("late-assessment-historical")]
    [InlineData("late-assessment-virtual")]
    [InlineData("late-quote-historical")]
    [InlineData("late-quote-virtual")]
    [InlineData("late-claim-historical")]
    [InlineData("late-claim-virtual")]
    [InlineData("late-relationship-historical")]
    [InlineData("late-relationship-virtual")]
    [InlineData("incomplete-history")]
    [InlineData("missing-history")]
    [InlineData("missing-full")]
    [InlineData("sibling-full")]
    [InlineData("legacy")]
    [InlineData("copy")]
    [InlineData("foreign-target")]
    [InlineData("same-candidate")]
    public async Task Native_mixed_admission_rejects_every_unsupported_original(string mode)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: mode != "legacy",
            historicalRecipe: "entry", title: "T", content: "C");
        await f.ReadOnlyAsync(async () =>
        {
            var state = f.State;
            if (mode == "copy")
            {
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var clone = typeof(object).GetMethod("MemberwiseClone", flags)!;
                state = (TimelineFactGuidedEffectiveState)clone.Invoke(state, null)!;
                typeof(TimelineFactGuidedEffectiveState).GetField("<Responses>k__BackingField", flags)!.SetValue(state,
                    f.State.Responses.Select(x => (TimelineFactGuidedResponse)clone.Invoke(x, null)!).ToArray());
            }
            if (mode == "same-candidate")
            {
                var native = await CreateNativeVirtualSourceAsync(f);
                state = state.Prepare(state.Anchor, state.Identity, [native], native.Outputs.Select(x => x.Id), []).Next;
            }
            var selected = state.Catalogue.Last().Id;
            var conversation = f.Conversation(state: state);
            using var provider = MixedAdmissionProvider(f, mode, selected);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            TimelineFactGuidedExecution? execution = null;
            var nativeError = await Record.ExceptionAsync(async () => execution = await conversation.RunAuthorizedAsync(
                () => CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http, new(false)),
                new { h = f.Input.Original.Facts.Single().Id, c = f.Input.Original.Facts.Single().Claim, v = selected.Value }, new()));
            if (mode == "unknown") { Assert.IsType<TimelineFactConflictException>(nativeError); Assert.Null(execution); return; }
            Assert.Null(nativeError); // Missing delivery and poisoned originals must reach ADMISSION, not fail the fixture.
            var budget = f.ObservedBudget!;
            var sends = provider.Requests.Count;
            var reservations = budget.ProviderCallCount;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var error = await Record.ExceptionAsync(() => TimelineFactGuidedReviewAdmission.AdmitMixedAsync(conversation,
                execution!, f.Input, f.Handle, f.Operation, state, f.Caller, f.Store, f.Catalogue, f.Open));
            Assert.True(error is TimelineFactConflictException or ArgumentException, error?.ToString());
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(reservations, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Rejects late context drift for both mixed admission and reusable-repeat checks.</summary>
    [Theory]
    [InlineData(false, "historical-source")]
    [InlineData(true, "historical-source")]
    [InlineData(false, "historical-answer")]
    [InlineData(true, "historical-answer")]
    [InlineData(false, "historical-actual-answer")]
    [InlineData(true, "historical-actual-answer")]
    [InlineData(false, "source")]
    [InlineData(true, "source")]
    [InlineData(false, "write-permission")]
    [InlineData(true, "write-permission")]
    [InlineData(false, "imported")]
    [InlineData(true, "imported")]
    [InlineData(false, "caller")]
    [InlineData(true, "caller")]
    [InlineData(false, "cancel")]
    [InlineData(true, "cancel")]
    public async Task Native_mixed_final_fence_admission_and_reusable_repeat_reject_last_context_drift(bool repeatFence, string change)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: true, title: "T", content: "C",
            historicalRecipe: change == "historical-actual-answer" ? "imported" : change == "historical-answer" ? "clarification" : "entry");
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            var trusted = f.Caller;
            var conversation = f.Conversation(() => trusted);
            using var provider = MixedAdmissionProvider(f);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { h = f.Input.Original.Facts.Single().Id,
                    c = f.Input.Original.Facts.Single().Claim, v = f.State.Catalogue[1].Id.Value }, new());
            var budget = f.ObservedBudget!;
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            using var cancellation = new CancellationTokenSource();
            Task<TimelineFactGuidedReviewAdmission> Admit() => TimelineFactGuidedReviewAdmission.AdmitMixedAsync(conversation,
                execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue, f.Open, cancellation.Token);
            var beforeAdmission = f.Opened.Count;
            var proof = await Admit();
            var admissionOpens = f.Opened.Count - beforeAdmission;
            var raw = proof.OriginalEvidence.GetRawText();
            Task Fence() => conversation.RequireIssuedMixedCompletionAsync(execution, f.Input, f.Handle, f.Operation,
                f.State, f.Caller, f.Store, f.Catalogue, proof, cancellation.Token);
            var beforeFence = f.Opened.Count;
            await Fence();
            var fenceOpens = f.Opened.Count - beforeFence;
            await Fence();
            Assert.Equal(fenceOpens * 2, f.Opened.Count - beforeFence);
            // Derive BOTH injection boundaries from these observed valid traces, not old B1 offsets.
            var opened = f.Opened.Count;
            var boundary = repeatFence ? fenceOpens : admissionOpens;
            Assert.True(boundary > 0);
            var targetOpen = opened + boundary;
            var firedAt = 0;
            f.OnOpen = count =>
            {
                if (count != targetOpen) return;
                firedAt = count;
                f.OnOpen = null;
                if (change == "cancel") cancellation.Cancel();
                else if (change == "caller") trusted = trusted with { Administrator = true };
                else { f.ChangeAsync(change).GetAwaiter().GetResult(); expectedRows = f.Image(); }
            };
            Task Attempt() => repeatFence ? Fence() : Admit();
            var error = await Record.ExceptionAsync(Attempt);
            f.OnOpen = null;
            log.WriteLine($"Mixed final repeatFence={repeatFence} change={change} observedAdmission={admissionOpens} "
                + $"observedFence={fenceOpens} firedAt={firedAt - opened} opens={f.Opened.Count - opened} error={error?.GetType().Name ?? "NONE"}");
            Assert.Equal(targetOpen, firedAt);
            Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException or OperationCanceledException, error?.ToString());
            Assert.Equal(targetOpen + (change is "caller" or "cancel" ? 0 : 2), f.Opened.Count);
            Assert.Equal(raw, proof.OriginalEvidence.GetRawText());
            Assert.Same(error, conversation.Failure);
            Assert.Same(error, await Record.ExceptionAsync(Attempt));
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }, () => expectedRows);
    }
    /// <summary>Requires the exact mixed route and private owner identities at the final fence.</summary>
    [Theory]
    [InlineData("execution-copy")]
    [InlineData("input-copy")]
    [InlineData("handle-copy")]
    [InlineData("predecessor-copy")]
    [InlineData("foreign-input")]
    [InlineData("foreign-handle")]
    [InlineData("foreign-operation")]
    [InlineData("foreign-predecessor")]
    [InlineData("foreign-store")]
    [InlineData("foreign-catalogue")]
    [InlineData("foreign-caller")]
    [InlineData("foreign-conversation")]
    [InlineData("proof-route")]
    [InlineData("proof-execution")]
    [InlineData("historical-entry")]
    public async Task Native_mixed_final_fence_requires_exact_closed_route_and_owners(string mode)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: true, historicalRecipe: "entry", title: "T", content: "C");
        using var foreign = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(() => foreign.ReadOnlyAsync(async () =>
        {
            static T Copy<T>(T value) => (T)typeof(object).GetMethod("MemberwiseClone",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(value, null)!;
            var conversation = f.Conversation();
            using var provider = MixedAdmissionProvider(f);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var envelope = new { h = f.Input.Original.Facts.Single().Id, c = f.Input.Original.Facts.Single().Claim, v = f.State.Catalogue[1].Id.Value };
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), envelope, new());
            var budget = f.ObservedBudget!;
            var reservations = budget.ProviderCallCount;
            var proof = await TimelineFactGuidedReviewAdmission.AdmitMixedAsync(conversation, execution, f.Input,
                f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue, f.Open);
            using var siblingProvider = MixedAdmissionProvider(f);
            using var siblingHttp = new HttpClient(siblingProvider);
            AgentExecutionBudget? siblingBudget = null;
            if (mode == "proof-execution")
            {
                conversation = f.Conversation();
                execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", siblingHttp, new(false)), envelope, new());
                siblingBudget = f.ObservedBudget!;
                Assert.Equal(proof.Response.GetRawText(), execution.UnadmittedResult.GetRawText());
            }
            if (mode == "foreign-conversation") conversation = foreign.Conversation();
            if (mode == "proof-route") proof = f.State.Responses[0].ResolveNativeSource(f.State, f.State.Anchor, f.State.Catalogue[1]);
            var opens = f.Opened.Count + foreign.Opened.Count;
            var sends = provider.Requests.Count + siblingProvider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(new[] { f.Store.GetQuestions(f.Handle, f.Input.Baseline), foreign.Store.GetQuestions(foreign.Handle, foreign.Input.Baseline) });
            Task Attempt() => mode == "historical-entry"
                ? conversation.RequireIssuedHistoricalCompletionAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, proof, default)
                : conversation.RequireIssuedMixedCompletionAsync(mode == "execution-copy" ? execution with { } : execution,
                    mode == "input-copy" ? Copy(f.Input) : mode == "foreign-input" ? foreign.Input : f.Input,
                    mode == "handle-copy" ? new(f.Handle.Id, f.Handle.Capability) : mode == "foreign-handle" ? foreign.Handle : f.Handle,
                    mode == "foreign-operation" ? foreign.Operation : f.Operation,
                    mode == "predecessor-copy" ? Copy(f.State) : mode == "foreign-predecessor" ? foreign.State : f.State,
                    mode == "foreign-caller" ? foreign.Caller : f.Caller, mode == "foreign-store" ? foreign.Store : f.Store,
                    mode == "foreign-catalogue" ? foreign.Catalogue : f.Catalogue, proof);
            var error = await Record.ExceptionAsync(Attempt);
            Assert.IsType<TimelineFactConflictException>(error);
            Assert.Same(error, conversation.Failure);
            Assert.Same(error, await Record.ExceptionAsync(Attempt));
            Assert.Equal(opens, f.Opened.Count + foreign.Opened.Count);
            Assert.Equal(sends, provider.Requests.Count + siblingProvider.Requests.Count);
            Assert.Equal(reservations, budget.ProviderCallCount);
            if (siblingBudget is not null) Assert.Equal(siblingProvider.Requests.Count, siblingBudget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(new[] { f.Store.GetQuestions(f.Handle, f.Input.Baseline), foreign.Store.GetQuestions(foreign.Handle, foreign.Input.Baseline) }));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }));
    }
    // End G2e6d2 mixed tests.

    // G2e6d3: native Mixed publication and pure readback.
    /// <summary>Requests mixed response issuance under the original fixture binding.</summary>
    private static Task<TimelineFactGuidedResponse> IssueMixed(TimelineFactGuidedToolConversation conversation,
        TimelineFactGuidedExecution execution, SourceFixture f, CancellationToken ct = default)
        => conversation.IssueMixedResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue, ct);

    /// <summary>Executes the mixed operation through the real authorized native path.</summary>
    private static Task<TimelineFactGuidedExecution> ExecuteMixed(TimelineFactGuidedToolConversation conversation,
        HttpClient http, SourceFixture f) => conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
            "fake-offline-credential", http, new(false)), new { h = f.Input.Original.Facts.Single().Id,
                c = f.Input.Original.Facts.Single().Claim, v = f.State.Catalogue.Last().Id.Value }, new());

    /// <summary>Checks lossless mixed proof projection and stable identity on repeated readback.</summary>
    [Theory]
    [InlineData("entry")]
    [InlineData("imported")]
    [InlineData("clarification")]
    [InlineData("direct")]
    public async Task Native_mixed_issuance_lossless_stable_projection_and_readback(string recipe)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: true,
            historicalRecipe: recipe, title: "T", content: "C");
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = MixedAdmissionProvider(f);
            using var http = new HttpClient(new MixedQuestionlessHandler(provider, recipe == "direct"));
            using var usage = AgentCostSession.Start();
            var execution = await ExecuteMixed(conversation, http, f);
            var budget = f.ObservedBudget!;
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var opened = f.Opened.Count;
            TimelineFactGuidedResponse? response = null;
            var error = await Record.ExceptionAsync(async () => response = await IssueMixed(conversation, execution, f));
            Assert.True(error is null, $"Genuine Mixed completion must publish: {error}");
            Assert.NotNull(response);
            var missOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            Assert.Same(response, await IssueMixed(conversation, execution, f));
            var hitOpens = f.Opened.Count - opened;
            Assert.Same(response, await IssueMixed(conversation, execution, f));
            Assert.Equal(hitOpens * 2, f.Opened.Count - opened);
            log.WriteLine($"Mixed publication recipe={recipe} measuredMiss={missOpens} measuredHit={hitOpens}");
            Assert.Equal(execution.UnadmittedResult.GetRawText(), response.ParsedResponse.GetRawText());
            Assert.Equal(new[] { f.Operation.Candidate }, response.Assignments);
            Assert.Equal(3, response.Outputs.Select(x => x.Id).Distinct().Count());
            Assert.All(response.Outputs, x => Assert.Equal(response.Id, x.ResponseId));
            Assert.Equal(new[] { 0, 1, 2 }, response.Outputs.Select(x => x.LocalIndex));
            Assert.Equal(new[] { 0, 1, 2, 3 }, response.Intents.Select(x => x.Id.LocalIndex));
            Assert.All(response.Intents, x => Assert.Equal(response.Id, x.Id.ResponseId));
            var selected = f.State.Catalogue[1];
            var historical = new TimelineFactGuidedReference.Historical(new(f.Input.Original.Facts.Single().Id));
            var virtualTarget = new TimelineFactGuidedReference.Virtual(selected.Id);
            Assert.Equal(new TimelineFactGuidedReference[] { virtualTarget, historical, virtualTarget, historical }, response.Intents.Select(x => x.Target));
            var active = response.Outputs.Select(x => x.Id).ToArray();
            Assert.Equal(new[] { active[0], active[2], active[2], active[0] }, response.Intents.Select(x => x.Cause));
            var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
            foreach (var intent in response.Intents)
            {
                var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                Assert.Equal(new[] { 2, 0, 1, 3 }[intent.Id.LocalIndex], native.AssessmentIndex);
                Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
            }
            Assert.Throws<ArgumentException>(() => f.State.Prepare(f.State.Anchor, f.State.Identity, [response], active, response.Intents.Select(x => x.Id)));
            Assert.Throws<ArgumentException>(() => f.State.Prepare(f.State.Anchor, f.State.Identity, [response], [active[0]], [response.Intents[1].Id]));
            Assert.Throws<ArgumentException>(() => f.State.Prepare(f.State.Anchor, f.State.Identity, [response], active.Append(selected.Id), [response.Intents[0].Id]));
            var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], active, response.Intents.Take(2).Select(x => x.Id)).Next;
            Assert.Empty(next.ActiveHistory);
            Assert.DoesNotContain(selected.Id, next.ActiveOutputIds);
            var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
            Assert.Equal(f.State.Anchor.OriginalFacts, withdrawn.ActiveHistory);
            var reselected = withdrawn.Prepare(withdrawn.Anchor, withdrawn.Identity, [], active, response.Intents.Skip(2).Select(x => x.Id)).Next;
            Assert.Equal(response.Intents.Skip(2), reselected.SelectedIntents);
            Assert.Empty(reselected.ActiveHistory);
            Assert.Equal(4, response.Intents.Count);
            opened = f.Opened.Count;
            var delivery = new TimelineFactGuidedContextDelivery(next.Anchor);
            foreach (var output in response.Outputs)
            {
                var proof = response.ResolveNativeSource(withdrawn, withdrawn.Anchor, output);
                Assert.True(proof.IsMixedFor(f.State, execution));
                Assert.False(proof.IsMixedFor(f.State, execution with { }));
                Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareOriginal(f.State, proof));
                Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareHistorical(f.State, proof));
                Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareVirtual(f.State, proof));
                var wrong = f.State.Prepare(f.State.Anchor, f.State.Identity, [], f.State.ActiveOutputIds, []).Next;
                Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareMixed(wrong, proof));
                Assert.Throws<ArgumentException>(() => wrong.Prepare(wrong.Anchor, wrong.Identity, [response], active, []));
                Assert.Throws<ArgumentException>(() => TimelineFactGuidedResponse.PrepareMixed(f.State,
                    f.State.Responses[0].ResolveNativeSource(f.State, f.State.Anchor, selected)));
                Assert.Equal(parsed.Additions[output.LocalIndex].Origins, output.Evidence.NativeOrigins);
                Assert.Equal(output.Evidence.NativeOrigins![0], output.Evidence.NativeOrigins[1]);
                var reference = new TimelineFactGuidedReference.Virtual(output.Id);
                Assert.DoesNotContain(reference, TimelineFactGuidedContextResolver.Discover(withdrawn, withdrawn.Anchor));
                var resolved = Assert.IsType<TimelineFactGuidedContext.VirtualProof>(TimelineFactGuidedContextResolver.Resolve(withdrawn, withdrawn.Anchor, reference));
                Assert.Same(response, resolved.OriginalResponse);
                var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                var repeat = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                Assert.Equal(response.ParsedResponse.GetRawText(), full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                Assert.Equal(response.Assignments, full.Proof.OriginalResponse.Assignments);
                Assert.Equal(response.Outputs.Select(x => new TimelineFactGuidedOutputMapping(x.LocalIndex, x.Id)), full.Proof.OriginalResponse.OutputMappings);
                Assert.Equal(response.Intents.Select(x => new TimelineFactGuidedIntentMapping(x.Id.LocalIndex,
                    x.Target is TimelineFactGuidedReference.Historical h ? new("Historical", h.Id.Value, null)
                        : new("Virtual", selected.Id.Value, selected.Id.SessionId), x.Cause)), full.Proof.OriginalResponse.IntentMappings);
                Assert.Equal(full.ReturnId, repeat.PreviousSuccessfulReturnId);
                Assert.Null(repeat.Proof);
            }
            Assert.Equal(opened, f.Opened.Count);
            Assert.Equal(recipe == "direct" ? 0 : 1, response.ParsedResponse.GetProperty("questions").GetArrayLength());
            if (recipe != "direct") Assert.Equal(" Unpublished mixed question? ", response.ParsedResponse.GetProperty("questions")[0].GetProperty("question").GetString());
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }
    /// <summary>Adapts the scripted mixed completion for tests that require no question in the result.</summary>
    /// <param name="inner">The underlying transport.</param>
    /// <param name="questionless">Whether to remove the scripted questions.</param>
    private sealed class MixedQuestionlessHandler(HttpMessageHandler inner, bool questionless) : DelegatingHandler(inner)
    {
        /// <summary>Forwards native requests and optionally removes questions from a terminal reply.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (!questionless) return response;
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
            var message = body["choices"]![0]!["message"]!;
            if (message["content"] is JsonValue content)
            {
                var result = JsonNode.Parse(content.GetValue<string>())!;
                result["questions"] = new JsonArray();
                message["content"] = result.ToJsonString(new() { WriteIndented = true });
                response.Content.Dispose();
                response.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            }
            return response;
        }
    }

    /// <summary>Locates the final publication context by counting opens on both initial issuance and cache readback.</summary>
    private async Task<(int Miss, int Hit)> MeasureMixedPublication(SourceFixture f)
    {
        var conversation = f.Conversation();
        using var provider = MixedAdmissionProvider(f);
        using var http = new HttpClient(provider);
        using var usage = AgentCostSession.Start();
        var execution = await ExecuteMixed(conversation, http, f);
        var budget = f.ObservedBudget!;
        var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
        var sends = provider.Requests.Count;
        var before = f.Opened.Count;
        var response = await IssueMixed(conversation, execution, f);
        var miss = f.Opened.Count - before;
        before = f.Opened.Count;
        Assert.Same(response, await IssueMixed(conversation, execution, f));
        var hit = f.Opened.Count - before;
        Assert.True(miss > hit && hit > 0);
        Assert.Equal(sends, provider.Requests.Count);
        Assert.Equal(sends, budget.ProviderCallCount);
        Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
        Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        log.WriteLine($"Measured valid Mixed publication miss={miss} hit={hit}");
        return (miss, hit);
    }

    /// <summary>Introduces drift in the last mixed publication context and checks that all associated issuance is revoked.</summary>
    [Theory]
    [InlineData(false, "historical-source")]
    [InlineData(true, "historical-source")]
    [InlineData(false, "historical-answer")]
    [InlineData(true, "historical-answer")]
    [InlineData(false, "historical-actual-answer")]
    [InlineData(true, "historical-actual-answer")]
    [InlineData(false, "source")]
    [InlineData(true, "source")]
    [InlineData(false, "imported")]
    [InlineData(true, "imported")]
    [InlineData(false, "caller")]
    [InlineData(true, "caller")]
    [InlineData(false, "cancel")]
    [InlineData(true, "cancel")]
    public async Task Native_mixed_issuance_last_publication_context_drift_revokes_all(bool cached, string change)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: true, title: "T", content: "C",
            historicalRecipe: change == "historical-actual-answer" ? "imported" : change == "historical-answer" ? "clarification" : "entry");
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            var measured = await MeasureMixedPublication(f);
            var trusted = f.Caller;
            var conversation = f.Conversation(() => trusted);
            using var provider = MixedAdmissionProvider(f);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            using var cancellation = new CancellationTokenSource();
            var execution = await ExecuteMixed(conversation, http, f);
            var budget = f.ObservedBudget!;
            if (cached) Assert.NotNull(await IssueMixed(conversation, execution, f));
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var before = f.Opened.Count;
            var target = before + (cached ? measured.Hit : measured.Miss);
            var fired = 0;
            f.OnOpen = count =>
            {
                if (count != target) return;
                fired = count;
                f.OnOpen = null;
                if (change == "cancel") cancellation.Cancel();
                else if (change == "caller") trusted = trusted with { Administrator = true };
                else { f.ChangeAsync(change).GetAwaiter().GetResult(); expectedRows = f.Image(); }
            };
            var error = await Record.ExceptionAsync(() => IssueMixed(conversation, execution, f, cancellation.Token));
            f.OnOpen = null;
            log.WriteLine($"Mixed PUB cached={cached} change={change} measuredMiss={measured.Miss} measuredHit={measured.Hit} firedAt={fired - before} opens={f.Opened.Count - before} error={error?.GetType().Name ?? "NONE"}");
            Assert.Equal(target, fired);
            Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException or OperationCanceledException, error?.ToString());
            trusted = f.Caller;
            AssertMixedRevoked(conversation);
            Assert.Same(error, conversation.Failure);
            Assert.Same(error, await Record.ExceptionAsync(() => IssueMixed(conversation, execution, f)));
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(execution,
                f.Input, f.Handle, f.Operation, f.State, f.Caller)));
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }, () => expectedRows);
    }

    /// <summary>Checks that mixed authority is no longer available after revocation.</summary>
    private static void AssertMixedRevoked(TimelineFactGuidedToolConversation conversation)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        Assert.Null(typeof(TimelineFactGuidedToolConversation).GetField("issuedResponse", flags)!.GetValue(conversation));
        Assert.Null(typeof(TimelineFactGuidedToolConversation).GetField("issuedCompletion", flags)!.GetValue(conversation));
    }
    /// <summary>Checks that unsupported mixed issuance routes cannot borrow or poison the valid cache.</summary>
    [Theory]
    [InlineData("targetless", false)]
    [InlineData("targetless", true)]
    [InlineData("historical-only", false)]
    [InlineData("virtual-only", false)]
    public async Task Native_mixed_issuance_unsupported_routes_never_borrow_or_poison_cache(string mode, bool historicalFirst)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: true, historicalRecipe: "entry", title: "T", content: "C");
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = MixedAdmissionProvider(f, mode);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await ExecuteMixed(conversation, http, f);
            var budget = f.ObservedBudget!;
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedResponse> Canonical(bool historical) => mode == "virtual-only"
                ? conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)
                : historical || mode == "historical-only"
                    ? conversation.IssueHistoricalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)
                    : conversation.IssueOriginalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            Assert.IsType<TimelineFactConflictException>(await Record.ExceptionAsync(() => IssueMixed(conversation, execution, f)));
            Assert.Null(conversation.Failure);
            var response = await Canonical(historicalFirst);
            Assert.IsType<TimelineFactConflictException>(await Record.ExceptionAsync(() => IssueMixed(conversation, execution, f)));
            Assert.Null(conversation.Failure);
            Assert.Same(response, await Canonical(!historicalFirst));
            Assert.Same(response, await Canonical(historicalFirst));
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Checks that incompatible crossings into older issuance routes still enforce their terminal failure policy.</summary>
    [Theory]
    [InlineData(false, "original")]
    [InlineData(true, "original")]
    [InlineData(false, "historical")]
    [InlineData(true, "historical")]
    [InlineData(false, "virtual")]
    [InlineData(true, "virtual")]
    public async Task Native_mixed_issuance_old_route_crossings_keep_their_poison_contract(bool cached, string route)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: true, historicalRecipe: "entry", title: "T", content: "C");
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation();
            using var provider = MixedAdmissionProvider(f);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await ExecuteMixed(conversation, http, f);
            var budget = f.ObservedBudget!;
            if (cached) Assert.NotNull(await IssueMixed(conversation, execution, f));
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var error = await Record.ExceptionAsync(() => route switch
            {
                "original" => conversation.IssueOriginalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue),
                "historical" => conversation.IssueHistoricalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue),
                _ => conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue)
            });
            Assert.IsType<TimelineFactConflictException>(error);
            if (route == "virtual")
            {
                Assert.Null(conversation.Failure);
                Assert.NotNull(await IssueMixed(conversation, execution, f));
            }
            else
            {
                Assert.Same(error, conversation.Failure);
                AssertMixedRevoked(conversation);
                Assert.Same(error, await Record.ExceptionAsync(() => IssueMixed(conversation, execution, f)));
            }
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Checks exact mixed owner and source binding and revocation after publication.</summary>
    [Theory]
    [InlineData("execution-copy", false)]
    [InlineData("execution-copy", true)]
    [InlineData("input-copy", false)]
    [InlineData("input-copy", true)]
    [InlineData("handle-copy", false)]
    [InlineData("handle-copy", true)]
    [InlineData("predecessor-copy", false)]
    [InlineData("predecessor-copy", true)]
    [InlineData("foreign-input", false)]
    [InlineData("foreign-input", true)]
    [InlineData("foreign-handle", false)]
    [InlineData("foreign-handle", true)]
    [InlineData("foreign-operation", false)]
    [InlineData("foreign-operation", true)]
    [InlineData("foreign-predecessor", false)]
    [InlineData("foreign-predecessor", true)]
    [InlineData("foreign-store", false)]
    [InlineData("foreign-store", true)]
    [InlineData("catalogue-copy", false)]
    [InlineData("catalogue-copy", true)]
    [InlineData("foreign-caller", false)]
    [InlineData("foreign-caller", true)]
    [InlineData("legacy", false)]
    [InlineData("source-copy", false)]
    [InlineData("cache-execution", true)]
    [InlineData("cache-proof-execution", true)]
    [InlineData("late-origin", false)]
    [InlineData("late-assessment-historical", false)]
    [InlineData("late-assessment-virtual", false)]
    [InlineData("missing-history", false)]
    [InlineData("missing-full", false)]
    [InlineData("native-rerun", true)]
    [InlineData("legacy-rerun", true)]
    public async Task Native_mixed_issuance_exact_owner_cache_source_and_postpublication_revocation(string mode, bool cached)
    {
        using var f = await SourceFixture.CreateAsync(currentAnswers: true, nativeSource: mode != "legacy", historicalRecipe: "entry", title: "T", content: "C");
        using var foreign = await SourceFixture.CreateAsync();
        await f.ReadOnlyAsync(() => foreign.ReadOnlyAsync(async () =>
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            static T Copy<T>(T value) => (T)typeof(object).GetMethod("MemberwiseClone",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(value, null)!;
            var state = f.State;
            if (mode == "source-copy")
            {
                state = Copy(state);
                typeof(TimelineFactGuidedEffectiveState).GetField("<Responses>k__BackingField", flags)!.SetValue(state, f.State.Responses.Select(Copy).ToArray());
            }
            var conversation = f.Conversation(state: state);
            using var provider = MixedAdmissionProvider(f, mode);
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await ExecuteMixed(conversation, http, f);
            var budget = f.ObservedBudget!;
            if (cached) Assert.NotNull(await conversation.IssueMixedResponseAsync(execution, f.Input, f.Handle,
                f.Operation, state, f.Caller, f.Store, f.Catalogue));
            using var siblingProvider = MixedAdmissionProvider(f);
            using var siblingHttp = new HttpClient(siblingProvider);
            AgentExecutionBudget? siblingBudget = null;
            if (mode.StartsWith("cache-", StringComparison.Ordinal))
            {
                var sibling = f.Conversation();
                var other = await ExecuteMixed(sibling, siblingHttp, f);
                siblingBudget = f.ObservedBudget!;
                Assert.NotSame(execution, other);
                Assert.Equal(execution.UnadmittedResult.GetRawText(), other.UnadmittedResult.GetRawText());
                var response = await IssueMixed(sibling, other, f);
                var proof = response.ResolveNativeSource(f.State.Prepare(f.State.Anchor, f.State.Identity, [response],
                    response.Outputs.Select(x => x.Id), []).Next, f.State.Anchor, response.Outputs[0]);
                var field = typeof(TimelineFactGuidedToolConversation).GetField("issuedResponse", flags)!;
                field.SetValue(conversation, mode == "cache-execution" ? field.GetValue(sibling)
                    : Activator.CreateInstance(field.FieldType, execution, proof, response));
            }
            var sends = provider.Requests.Count + siblingProvider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Exception? prior = null;
            if (mode == "native-rerun") prior = await Record.ExceptionAsync(() => ExecuteMixed(conversation, http, f));
            if (mode == "legacy-rerun") prior = await Record.ExceptionAsync(() => Run(conversation, http, new()));
            Task<TimelineFactGuidedResponse> Attempt() => conversation.IssueMixedResponseAsync(mode == "execution-copy" ? execution with { } : execution,
                mode == "input-copy" ? Copy(f.Input) : mode == "foreign-input" ? foreign.Input : f.Input,
                mode == "handle-copy" ? new(f.Handle.Id, f.Handle.Capability) : mode == "foreign-handle" ? foreign.Handle : f.Handle,
                mode == "foreign-operation" ? foreign.Operation : f.Operation,
                mode == "predecessor-copy" ? Copy(state) : mode == "foreign-predecessor" ? foreign.State : state,
                mode == "foreign-caller" ? foreign.Caller : f.Caller, mode == "foreign-store" ? foreign.Store : f.Store,
                mode == "catalogue-copy" ? new(f.Handle.Id, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate,
                    f.Operation, f.Catalogue.Entries) : f.Catalogue);
            var error = await Record.ExceptionAsync(Attempt);
            Assert.True(error is TimelineFactConflictException or ArgumentException, error?.ToString());
            if (prior is not null) Assert.Same(prior, error);
            Assert.Same(error, conversation.Failure);
            AssertMixedRevoked(conversation);
            Assert.Same(error, await Record.ExceptionAsync(Attempt));
            Assert.Same(error, await Record.ExceptionAsync(() => conversation.RequireIssuedCompletionAsync(execution,
                f.Input, f.Handle, f.Operation, state, f.Caller)));
            Assert.Equal(sends, provider.Requests.Count + siblingProvider.Requests.Count);
            Assert.Equal(provider.Requests.Count, budget.ProviderCallCount);
            if (siblingBudget is not null) Assert.Equal(siblingProvider.Requests.Count, siblingBudget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }));
    }
    // End G2e6d3 Mixed tests.

    // G2e6e1: original entry positions, not the requester's equal-valued source packet.
    /// <summary>Authenticates original field provenance when the selected target is virtual.</summary>
    [Theory]
    [InlineData("Current", "Title", "valid")]
    [InlineData("Original", "Title", "valid")]
    [InlineData("Current", "Content", "valid")]
    [InlineData("Original", "Content", "valid")]
    [InlineData("Current", "Content", "valid-emoji")]
    [InlineData("Original", "Content", "valid-emoji")]
    [InlineData("Current", "Title", "requester")]
    [InlineData("Original", "Title", "requester-packet")]
    [InlineData("Original", "Title", "foreign-carrier")]
    [InlineData("Original", "Title", "fingerprint")]
    [InlineData("Original", "Title", "passage")]
    [InlineData("Original", "Title", "field")]
    [InlineData("Original", "Title", "answer-reference")]
    [InlineData("Current", "Title", "caller-answer")]
    [InlineData("Original", "Title", "caller-answer")]
    [InlineData("Imported", "Title", "unsupported")]
    [InlineData("GUIDED", "Title", "guided-owner")]
    [InlineData("Original", "Content", "surrogate-start")]
    [InlineData("Original", "Content", "surrogate-end")]
    [InlineData("Original", "Content", "range")]
    [InlineData("Original", "Content", "containment")]
    [InlineData("Original", "Content", "quote")]
    [InlineData("Original", "Title", "late-origin")]
    [InlineData("Original", "Title", "late-assessment")]
    [InlineData("Original", "Title", "missing-full")]
    [InlineData("Original", "Title", "sibling-full")]
    public async Task Native_virtual_target_origins_authenticate_original_fields(string ns, string field, string mode)
    {
        using var f = await SourceFixture.CreateAsync(nativeSource: true,
            content: mode == "containment" ? "😀 Alice owns delivery." + new string('x', 277) : null);
        await f.ReadOnlyAsync(async () =>
        {
            var selected = f.State.Catalogue[0];
            var original = f.State.Responses[0].ResolveNativeSource(f.State, f.State.Anchor, selected);
            var sourceTools = original.RetainedEvidence.Deserialize<TimelineFactGuidedRetainedTool[]>()!;
            var sourcePacket = sourceTools.Single(x => x.Tool == "read_current_source").Payload
                .Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            Assert.Equal(original.Candidate, sourcePacket.CandidateId);
            Assert.NotEqual(f.Operation.Candidate, sourcePacket.CandidateId);
            Assert.Equal(original.OriginalEvidence.GetProperty("Identity").GetProperty("SourceFingerprint").GetString(), sourcePacket.SourceFingerprint);
            Assert.Equal(original.OriginalEvidence.GetProperty("Passages").Deserialize<TimelineFactReviewPassage[]>(), sourcePacket.Passages);
            var passage = sourcePacket.Passages.First(x => x.Field == field);
            var offset = field == "Content" && mode != "valid-emoji" ? passage.Text!.IndexOf("Alice", StringComparison.Ordinal) : 0;
            Assert.True(offset >= 0);
            var quote = mode == "valid-emoji" ? passage.Text![..2] : field == "Content" ? "Alice" : passage.Text!;
            if (mode.StartsWith("surrogate-", StringComparison.Ordinal) || mode == "valid-emoji")
            {
                Assert.True(char.IsHighSurrogate(passage.Text![0]));
                Assert.True(char.IsLowSurrogate(passage.Text[1]));
            }
            var asserted = new TimelineFactGuidedWireOrigin(ns, new(sourcePacket.CandidateId, sourcePacket.SourceFingerprint,
                passage.Id, passage.Field, null), null, passage.Start + offset, quote.Length, quote);
            if (field == "Content") Assert.DoesNotContain(asserted, selected.Evidence.NativeOrigins!);
            var conversation = f.Conversation();
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                if (turn == 2 && mode != "missing-full") return Message(Call(Args(mode == "sibling-full" ? f.State.Catalogue[1].Id : selected.Id), "full"));
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var title = current.Passages.First(x => x.Field == "Title");
                var replacementOrigin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                    title.Id, title.Field, null), null, title.Start, title.Length, title.Text!);
                Assert.Equal(sourcePacket.Passages.First(x => x.Field == "Title").Text, title.Text);
                var alleged = mode switch
                {
                    "requester" => asserted with { Source = asserted.Source! with { CandidateId = current.CandidateId } },
                    "requester-packet" => replacementOrigin,
                    "foreign-carrier" => asserted with { Source = asserted.Source! with { CandidateId = sourcePacket.CandidateId with { AdditionId = Guid.NewGuid() } } },
                    "fingerprint" => asserted with { Source = asserted.Source! with { SourceFingerprint = "foreign" } },
                    "passage" => asserted with { Source = asserted.Source! with { PassageId = "foreign" } },
                    "field" => asserted with { Source = asserted.Source! with { Field = "Content" } },
                    "answer-reference" => asserted with { Source = asserted.Source! with { Field = "Answer", AnswerReference = "foreign" } },
                    "surrogate-start" => asserted with { Start = passage.Start + 1, Length = 1, Quote = "?" },
                    "surrogate-end" => asserted with { Start = passage.Start, Length = 1, Quote = "?" },
                    "range" => asserted with { Start = passage.Start + passage.Length },
                    "containment" => asserted with { Start = passage.Start + passage.Length, Length = 1,
                        Quote = f.Entry.Content.Substring(passage.Start + passage.Length, 1) },
                    "quote" => asserted with { Quote = new string('x', asserted.Length) },
                    _ => asserted
                };
                if (mode == "caller-answer" || ns == "Imported")
                {
                    var answer = current.Passages.First(x => x.Field == "Answer");
                    alleged = new(ns, new(current.CandidateId, current.SourceFingerprint, answer.Id, answer.Field, answer.AnswerReference),
                        null, answer.Start, answer.Length, answer.Text!);
                }
                if (ns == "GUIDED")
                {
                    alleged = selected.Evidence.NativeOrigins!.Single(x => x.Guided is not null);
                    if (mode == "guided-owner") alleged = alleged with { Guided = alleged.Guided! with { OwnerId = Guid.NewGuid() } };
                }
                var actualTarget = mode is "missing-full" or "sibling-full" ? JsonSerializer.SerializeToElement(selected.Addition, JsonSerializerOptions.Web)
                    : PacketPayload(provider!, "full").GetProperty("proof").GetProperty("addition");
                var target = new TimelineFactGuidedWireTarget("Virtual", null, null, selected.Id.SessionId, selected.Id.Value);
                TimelineFactGuidedWireAddition[] additions = [new("Replacement", "owner", "Person", title.Text!, [replacementOrigin]),
                    new("Alternative", "owner", "Person", title.Text!, [replacementOrigin, replacementOrigin])];
                var assessment = new TimelineFactGuidedWireAssessment(target, 0, actualTarget.GetProperty("claim").GetString()!,
                    actualTarget.GetProperty("sourceQuote").GetString()!, [alleged, alleged], additions[0].Text, title.Text!,
                    "Contradiction", true, "Scope", "Original positions are assertions, not semantic approval.");
                var bad = asserted with { Source = asserted.Source! with { CandidateId = current.CandidateId } };
                if (mode == "late-origin") assessment = assessment with { TargetOrigins = [asserted, asserted, bad] };
                var alternative = assessment with { InvalidatingAdditionIndex = 1,
                    ReplacementClaim = additions[1].Text, Relationship = "ExplicitSupersession" };
                TimelineFactGuidedWireAssessment[] assessments = mode == "late-assessment"
                    ? [assessment, alternative with { TargetOrigins = [asserted, asserted, bad] }] : [alternative, assessment];
                var result = new TimelineFactGuidedReviewResult(additions, [new(target, "Reason", 0), new(target, "Alternative reason", 1)],
                    [new("Unpublished?", "Raw value only")], assessments);
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(result,
                    new JsonSerializerOptions(TimelineFactGuidedReviewContract.Json) { WriteIndented = true }) };
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var execution = await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "actual old source plus actual full virtual proof", mode }, new());
            var sends = provider.Requests.Count;
            var budget = f.ObservedBudget!;
            var reservations = budget.ProviderCallCount;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            if (!mode.StartsWith("valid", StringComparison.Ordinal))
            {
                var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => TimelineFactGuidedReviewAdmission.AdmitVirtualAsync(
                    conversation, execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue));
                Assert.StartsWith(ns == "Imported" || ns == "GUIDED" && mode != "guided-owner" || mode == "containment"
                    ? "Unsupported original provenance subset" : "Invalid original guided provenance", error.Message);
                await Assert.ThrowsAsync<TimelineFactConflictException>(() => conversation.IssueVirtualResponseAsync(execution, f.Input,
                    f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue));
            }
            else
            {
                var proof = await TimelineFactGuidedReviewAdmission.AdmitVirtualAsync(conversation, execution, f.Input, f.Handle,
                    f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
                Assert.Equal(execution.UnadmittedResult.GetRawText(), proof.Response.GetRawText());
                var response = await conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle, f.Operation,
                    f.State, f.Caller, f.Store, f.Catalogue);
                Assert.Same(response, await conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle, f.Operation,
                    f.State, f.Caller, f.Store, f.Catalogue));
                Assert.Equal(execution.UnadmittedResult.GetRawText(), response.ParsedResponse.GetRawText());
                var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
                Assert.Equal(2, response.Intents.Count);
                foreach (var intent in response.Intents)
                {
                    var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                    Assert.Equal(1 - intent.Id.LocalIndex, native.AssessmentIndex);
                    Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                    Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                    Assert.Equal(new[] { asserted, asserted }, native.Assessment.TargetOrigins);
                    Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)native.Assessment.TargetOrigins).Clear());
                }
                var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), [response.Intents[0].Id]).Next;
                var opened = f.Opened.Count;
                var delivery = new TimelineFactGuidedContextDelivery(next.Anchor);
                var reference = new TimelineFactGuidedReference.Virtual(response.Outputs[0].Id);
                var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(next, reference)).Payload;
                Assert.Equal(execution.UnadmittedResult.GetRawText(), full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                Assert.Equal(full.ReturnId, Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(next, reference)).Payload.PreviousSuccessfulReturnId);
                Assert.Equal(opened, f.Opened.Count);
                Assert.Equal(1, response.ParsedResponse.GetProperty("questions").GetArrayLength());
            }
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(reservations, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }
    // End G2e6e1 target origin tests.

    // G2e6e2: Imported answers must originate in an actual earlier native source read.
    /// <summary>Authenticates original answer spans for a virtual target without accepting equal text from a different requester.</summary>
    [Theory]
    [InlineData("valid-full")]
    [InlineData("valid-subspan")]
    [InlineData("valid-emoji")]
    [InlineData("equaltext-requester")]
    [InlineData("foreign-carrier")]
    [InlineData("generation")]
    [InlineData("answer-id")]
    [InlineData("reference-case")]
    [InlineData("reference-index")]
    [InlineData("reference-null")]
    [InlineData("fingerprint")]
    [InlineData("passage")]
    [InlineData("field")]
    [InlineData("current-answer")]
    [InlineData("original-answer")]
    [InlineData("question-prefix")]
    [InlineData("surrogate-start")]
    [InlineData("surrogate-end")]
    [InlineData("range")]
    [InlineData("containment")]
    [InlineData("quote")]
    [InlineData("late-origin")]
    [InlineData("late-assessment")]
    [InlineData("missing-origin-answer")]
    [InlineData("missing-full")]
    [InlineData("sibling-full")]
    [InlineData("guided-owner")]
    [InlineData("admission-final-imported")]
    [InlineData("issue-final-imported")]
    [InlineData("cached-final-imported")]
    public async Task Native_virtual_answer_target_origins_authenticate_original_answers(string mode)
    {
        using var f = await SourceFixture.CreateAsync(nativeSource: true, importedSourceFirst: mode != "missing-origin-answer");
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            var selected = f.State.Catalogue[0];
            var original = f.State.Responses[0].ResolveNativeSource(f.State, f.State.Anchor, selected);
            var sourcePacket = original.RetainedEvidence.Deserialize<TimelineFactGuidedRetainedTool[]>()!
                .Single(x => x.Tool == "read_current_source").Payload
                .Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var source = original.OriginalEvidence.GetProperty("Source").Deserialize<TimelineExtractionSource>()!;
            var questions = original.OriginalEvidence.GetProperty("Questions").Deserialize<TimelineFactQuestion[]>()!;
            var question = Assert.Single(questions);
            var answer = question.Answer!;
            Assert.NotEqual(Guid.Empty, question.ExtractionGenerationId);
            Assert.Equal(f.PersistedAnswerId, question.ExtractionAnswerId);
            Assert.Equal(f.Input.Original.Questions.Single(), question);
            Assert.Equal(mode == "missing-origin-answer" ? "Entry" : "Clarification", sourcePacket.Candidate.SourceKind);
            Assert.Equal(original.Candidate, sourcePacket.CandidateId);
            Assert.NotEqual(f.Operation.Candidate, sourcePacket.CandidateId);
            var fingerprint = original.OriginalEvidence.GetProperty("Identity").GetProperty("SourceFingerprint").GetString();
            Assert.Equal(fingerprint, sourcePacket.SourceFingerprint);
            Assert.Equal(original.OriginalEvidence.GetProperty("Passages").Deserialize<TimelineFactReviewPassage[]>(), sourcePacket.Passages);
            // Only the missing-delivery NEGATIVE may use catalogue availability instead of delivery.
            if (mode == "missing-origin-answer") Assert.DoesNotContain(sourcePacket.Passages, x => x.Field == "Answer");
            var passage = mode == "missing-origin-answer"
                ? TimelineFactReviewCurrentSource.Catalogue(f.Input.Original).Single(x => x.Field == "Answer")
                : sourcePacket.Passages.Single(x => x.Field == "Answer");
            var answerReference = $"current:{source.Id:N}:{fingerprint}:question:0:generation:{question.ExtractionGenerationId:N}:answer:{question.ExtractionAnswerId:N}";
            Assert.Equal(answerReference, passage.AnswerReference);
            Assert.Equal(answer.Substring(passage.Start, passage.Length), passage.Text);
            var emoji = answer.IndexOf("😀", StringComparison.Ordinal);
            Assert.True(emoji >= 0 && char.IsHighSurrogate(answer[emoji]) && char.IsLowSurrogate(answer[emoji + 1]));
            var offset = mode == "valid-subspan" ? answer.IndexOf("Carol", StringComparison.Ordinal)
                : mode == "valid-emoji" ? emoji : passage.Start;
            var quote = mode == "valid-subspan" ? "Carol" : mode == "valid-emoji" ? answer.Substring(emoji, 2) : passage.Text!;
            var asserted = new TimelineFactGuidedWireOrigin("Imported", new(sourcePacket.CandidateId, sourcePacket.SourceFingerprint,
                passage.Id, passage.Field, passage.AnswerReference), null, offset, quote.Length, quote);
            Assert.DoesNotContain(asserted, selected.Evidence.NativeOrigins!);
            var title = sourcePacket.Passages.Single(x => x.Field == "Title");
            var currentOrigin = new TimelineFactGuidedWireOrigin("Current", new(sourcePacket.CandidateId, sourcePacket.SourceFingerprint,
                title.Id, title.Field, null), null, title.Start, title.Length, title.Text!);
            var conversation = f.Conversation();
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                if (turn == 2 && mode != "missing-full")
                    return Message(Call(Args(mode == "sibling-full" ? f.State.Catalogue[1].Id : selected.Id), "full"));
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var currentTitle = current.Passages.Single(x => x.Field == "Title");
                Assert.Equal(title.Text, currentTitle.Text);
                Assert.Equal(answer, f.Input.Original.Questions.Single().Answer);
                var replacementOrigin = currentOrigin with { Source = currentOrigin.Source! with { CandidateId = current.CandidateId } };
                var alleged = mode switch
                {
                    "equaltext-requester" => asserted with { Source = asserted.Source! with { CandidateId = current.CandidateId } },
                    "foreign-carrier" => asserted with { Source = asserted.Source! with { CandidateId = sourcePacket.CandidateId with { AdditionId = Guid.NewGuid() } } },
                    "generation" => asserted with { Source = asserted.Source! with { AnswerReference = answerReference.Replace(
                        $"generation:{question.ExtractionGenerationId:N}", $"generation:{Guid.NewGuid():N}", StringComparison.Ordinal) } },
                    "answer-id" => asserted with { Source = asserted.Source! with { AnswerReference = answerReference.Replace(
                        $"answer:{question.ExtractionAnswerId:N}", $"answer:{Guid.NewGuid():N}", StringComparison.Ordinal) } },
                    "reference-case" => asserted with { Source = asserted.Source! with { AnswerReference = answerReference.Replace("current:", "CURRENT:", StringComparison.Ordinal) } },
                    "reference-index" => asserted with { Source = asserted.Source! with { AnswerReference = answerReference.Replace("question:0:", "question:1:", StringComparison.Ordinal) } },
                    "reference-null" => asserted with { Source = asserted.Source! with { AnswerReference = null } },
                    "fingerprint" => asserted with { Source = asserted.Source! with { SourceFingerprint = "foreign" } },
                    "passage" => asserted with { Source = asserted.Source! with { PassageId = "foreign" } },
                    "field" => asserted with { Source = asserted.Source! with { Field = "Content" } },
                    "current-answer" => asserted with { Namespace = "Current" },
                    "original-answer" => asserted with { Namespace = "Original" },
                    "question-prefix" => asserted with { Quote = question.Question + ": " + answer, Length = question.Question.Length + 2 + answer.Length },
                    "surrogate-start" => asserted with { Start = emoji + 1, Length = 1, Quote = "?" },
                    "surrogate-end" => asserted with { Start = emoji, Length = 1, Quote = "?" },
                    "range" => asserted with { Start = answer.Length },
                    "containment" => asserted with { Start = passage.Start + passage.Length - 1, Length = 2, Quote = answer[^1] + "x" },
                    "quote" => asserted with { Quote = new string('x', asserted.Length) },
                    "guided-owner" => selected.Evidence.NativeOrigins!.Single(x => x.Guided is not null) with
                        { Guided = selected.Evidence.NativeOrigins!.Single(x => x.Guided is not null).Guided! with { OwnerId = Guid.NewGuid() } },
                    _ => asserted
                };
                var actual = mode is "missing-full" or "sibling-full" ? JsonSerializer.SerializeToElement(selected.Addition, JsonSerializerOptions.Web)
                    : PacketPayload(provider!, "full").GetProperty("proof").GetProperty("addition");
                var target = new TimelineFactGuidedWireTarget("Virtual", null, null, selected.Id.SessionId, selected.Id.Value);
                TimelineFactGuidedWireAddition[] additions = [new("Replacement", "owner", "Person", title.Text!, [replacementOrigin]),
                    new("Alternative", "owner", "Person", title.Text!, [replacementOrigin, replacementOrigin])];
                var assessment = new TimelineFactGuidedWireAssessment(target, 0, actual.GetProperty("claim").GetString()!,
                    actual.GetProperty("sourceQuote").GetString()!, [currentOrigin, alleged, alleged], additions[0].Text, title.Text!,
                    "Contradiction", true, "Scope", "Imported positions are provenance, not semantic approval.");
                var bad = asserted with { Source = asserted.Source! with { CandidateId = current.CandidateId } };
                if (mode == "late-origin") assessment = assessment with { TargetOrigins = [currentOrigin, asserted, asserted, bad] };
                var alternative = assessment with { InvalidatingAdditionIndex = 1,
                    ReplacementClaim = additions[1].Text, Relationship = "ExplicitSupersession" };
                TimelineFactGuidedWireAssessment[] assessments = mode == "late-assessment"
                    ? [assessment, alternative with { TargetOrigins = [currentOrigin, asserted, asserted, bad] }] : [alternative, assessment];
                var result = new TimelineFactGuidedReviewResult(additions, [new(target, "Reason", 0), new(target, "Alternative reason", 1)],
                    [new("Unpublished?", "Raw value only")], assessments);
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(result,
                    new JsonSerializerOptions(TimelineFactGuidedReviewContract.Json) { WriteIndented = true }) };
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var questionsAtStart = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedExecution> Run() => conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "actual originating Imported answer and full virtual proof", mode }, new());
            if (mode is "field" or "reference-null")
            {
                // These are rejected by the existing wire contract BEFORE any completion is issued.
                var error = await Assert.ThrowsAsync<TimelineFactConflictException>(Run);
                Assert.Equal("Invalid unadmitted guided review wire.", error.Message);
                Assert.Same(error, conversation.Failure);
                Assert.Equal(provider.Requests.Count, f.ObservedBudget!.ProviderCallCount);
                Assert.Equal(questionsAtStart, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
                Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
                log.WriteLine($"Imported {mode}: rejected before completion; writes=0");
                return;
            }
            var execution = await Run();
            var sends = provider.Requests.Count;
            var budget = f.ObservedBudget!;
            var reservations = budget.ProviderCallCount;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questionsBefore = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedReviewAdmission> Admit() => TimelineFactGuidedReviewAdmission.AdmitVirtualAsync(conversation,
                execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            Task<TimelineFactGuidedResponse> Issue() => conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle,
                f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
            if (mode.EndsWith("-imported", StringComparison.Ordinal))
            {
                if (mode == "cached-final-imported") Assert.NotNull(await Issue());
                var openedBefore = f.Opened.Count;
                var offsetToFinal = mode == "issue-final-imported" ? 4 : 2;
                var firedAt = 0;
                f.OnOpen = count =>
                {
                    if (count != openedBefore + offsetToFinal) return;
                    f.OnOpen = null;
                    firedAt = count;
                    f.ChangeAsync("imported").GetAwaiter().GetResult();
                    expectedRows = f.Image(); // Deliberate drift is the ONLY expected row change.
                };
                var error = mode == "admission-final-imported" ? await Record.ExceptionAsync(Admit) : await Record.ExceptionAsync(Issue);
                f.OnOpen = null;
                Assert.Equal(openedBefore + offsetToFinal, firedAt);
                Assert.IsType<TimelineFactConflictException>(error);
                Assert.Same(error, conversation.Failure);
                Assert.Same(error, await Record.ExceptionAsync(Issue));
                log.WriteLine($"Imported {mode}: late hook firedAt={firedAt - openedBefore}; deliberate drift snapshot; writes=0");
            }
            else if (!mode.StartsWith("valid-", StringComparison.Ordinal))
            {
                var error = await Assert.ThrowsAsync<TimelineFactConflictException>(Admit);
                Assert.StartsWith(mode == "missing-origin-answer"
                    ? "Unsupported original provenance subset" : "Invalid original guided provenance", error.Message);
                await Assert.ThrowsAsync<TimelineFactConflictException>(Issue);
            }
            else
            {
                var proof = await Admit();
                Assert.Equal(execution.UnadmittedResult.GetRawText(), proof.Response.GetRawText());
                var response = await Issue();
                Assert.Same(response, await Issue());
                Assert.Equal(execution.UnadmittedResult.GetRawText(), response.ParsedResponse.GetRawText());
                var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
                Assert.Equal(2, response.Intents.Count);
                foreach (var intent in response.Intents)
                {
                    var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                    Assert.Equal(1 - intent.Id.LocalIndex, native.AssessmentIndex);
                    Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                    Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                    Assert.Equal(new[] { currentOrigin, asserted, asserted }, native.Assessment.TargetOrigins);
                    Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)native.Assessment.TargetOrigins).Clear());
                }
                var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), [response.Intents[0].Id]).Next;
                var opened = f.Opened.Count;
                var delivery = new TimelineFactGuidedContextDelivery(next.Anchor);
                var reference = new TimelineFactGuidedReference.Virtual(response.Outputs[0].Id);
                var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(next, reference)).Payload;
                Assert.Equal(execution.UnadmittedResult.GetRawText(), full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                Assert.Equal(full.ReturnId, Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(next, reference)).Payload.PreviousSuccessfulReturnId);
                Assert.Equal(opened, f.Opened.Count);
                Assert.Equal(1, response.ParsedResponse.GetProperty("questions").GetArrayLength());
            }
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(reservations, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questionsBefore, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
            log.WriteLine($"Imported {mode}: reference={answerReference}; answer={answer}; span={offset}+{quote.Length}; writes=0");
        }, () => expectedRows);
    }
    // End G2e6e2 answer target origin tests.

    // G2e6e3: answer originator, source carrier and later requester are different roles.
    /// <summary>Authenticates guided answer evidence for virtual targets against the actual retained answer return.</summary>
    [Theory]
    [InlineData("valid-full")]
    [InlineData("valid-subspan")]
    [InlineData("valid-emoji")]
    [InlineData("valid-independent")]
    [InlineData("namespace")]
    [InlineData("owner")]
    [InlineData("session")]
    [InlineData("candidate")]
    [InlineData("generation")]
    [InlineData("entry")]
    [InlineData("round")]
    [InlineData("question")]
    [InlineData("answer")]
    [InlineData("empty-owner")]
    [InlineData("empty-session")]
    [InlineData("empty-question")]
    [InlineData("empty-answer")]
    [InlineData("requester")]
    [InlineData("equaltext-later-answer")]
    [InlineData("surrogate-start")]
    [InlineData("surrogate-end")]
    [InlineData("range")]
    [InlineData("quote")]
    [InlineData("question-prefix")]
    [InlineData("late-origin")]
    [InlineData("late-assessment")]
    [InlineData("missing-full")]
    [InlineData("sibling-full")]
    [InlineData("retained-missing")]
    [InlineData("retained-partial")]
    [InlineData("retained-reference-only")]
    [InlineData("retained-carrier")]
    [InlineData("retained-requester")]
    [InlineData("retained-kind")]
    [InlineData("retained-length")]
    [InlineData("retained-owner")]
    [InlineData("retained-session")]
    [InlineData("retained-identity")]
    [InlineData("repeat-question")]
    [InlineData("repeat-text")]
    [InlineData("repeat-partial")]
    public async Task Native_virtual_guided_target_origins_authenticate_original_retention(string mode)
    {
        using var f = await SourceFixture.CreateAsync(nativeSource: true);
        var selected = f.State.Catalogue[mode == "valid-full" ? 1 : 0];
        var source = f.State.Responses[0].ResolveNativeSource(f.State, f.State.Anchor, selected);
        var tools = source.RetainedEvidence.Deserialize<TimelineFactGuidedRetainedTool[]>()!;
        var retainedTool = tools.Single(x => x.Tool == "read_guided_answers");
        var packet = retainedTool.Payload.Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web)!;
        var answer = Assert.Single(packet.Passages);
        Assert.Equal("SelectedGUIDEDAnswerPassages", packet.Kind);
        Assert.Equal(source.Candidate, packet.RequestingCandidate);
        Assert.Equal(source.Candidate, answer.Reference.Candidate); // Existing two-candidate fixture only.
        Assert.NotEqual(f.Operation.Candidate, packet.RequestingCandidate);
        Assert.Equal(f.Input.Baseline.Identity.OwnerId, answer.Reference.OwnerId);
        Assert.Equal(f.Handle.Id, answer.Reference.SessionId);
        Assert.Equal(0, answer.Start);
        Assert.Equal("  😀 actual guided answer. ", answer.Text);
        Assert.Equal(answer.Text.Length, answer.Length);
        Assert.Equal("Who owns release?", answer.Question);
        var offset = mode == "valid-subspan" ? answer.Text.IndexOf("actual", StringComparison.Ordinal)
            : mode == "valid-independent" ? answer.Text.IndexOf("answer", StringComparison.Ordinal)
            : mode is "valid-emoji" or "retained-partial" ? 2 : 0;
        var quote = mode == "valid-subspan" ? "actual" : mode == "valid-independent" ? "answer"
            : mode is "valid-emoji" or "retained-partial" ? "😀" : answer.Text;
        var asserted = new TimelineFactGuidedWireOrigin("GUIDED", null, answer.Reference, offset, quote.Length, quote);
        if (offset > 0) Assert.DoesNotContain(asserted, selected.Evidence.NativeOrigins!);
        if (mode.StartsWith("retained-", StringComparison.Ordinal) || mode.StartsWith("repeat-", StringComparison.Ordinal))
        {
            // Corrupt only a genuine proof's frozen DATA for fail-closed tests; never mint authority.
            var changed = mode switch
            {
                "retained-partial" or "repeat-partial" => answer with { Start = 2, Length = 2, Text = "😀" },
                "retained-reference-only" => answer with { Length = 0, Text = "" },
                "repeat-question" => answer with { Question = "Different question" },
                "repeat-text" => answer with { Text = new string('x', answer.Length) },
                "retained-length" => answer with { Length = answer.Length - 1 },
                "retained-owner" => answer with { Reference = answer.Reference with { OwnerId = Guid.NewGuid() } },
                "retained-session" => answer with { Reference = answer.Reference with { SessionId = Guid.NewGuid() } },
                "retained-identity" => answer with { Reference = answer.Reference with { AnswerId = Guid.Empty } },
                _ => answer
            };
            var altered = packet with { Passages = [changed] };
            if (mode == "retained-carrier") altered = altered with { RequestingCandidate = source.Candidate with { AdditionId = Guid.NewGuid() } };
            if (mode == "retained-requester") altered = altered with { RequestingCandidate = f.Operation.Candidate };
            if (mode == "retained-kind") altered = altered with { Kind = "PreviousSuccessfulGUIDEDAnswerReturn" };
            var replacement = retainedTool with { Payload = JsonSerializer.SerializeToElement(altered, JsonSerializerOptions.Web) };
            var changedTools = mode == "retained-missing" ? tools.Where(x => x != retainedTool).ToArray()
                : mode.StartsWith("repeat-", StringComparison.Ordinal) ? [.. tools, replacement]
                : tools.Select(x => x == retainedTool ? replacement : x).ToArray();
            typeof(TimelineFactGuidedReviewAdmission).GetField("<RetainedEvidence>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(source, JsonSerializer.SerializeToElement(changedTools));
        }
        // Equal text in a genuinely answered LATER round cannot replace the originating identity.
        if (mode == "equaltext-later-answer")
        {
            Assert.True(f.Store.PublishTrustedQuestions(f.Handle, f.Input.Baseline, f.Operation.Version,
                f.Operation.Candidate, f.Operation, [answer.Question]));
            f.Operation.Dispose();
            var questions = f.Store.GetQuestions(f.Handle, f.Input.Baseline)!;
            Assert.True(f.Store.SubmitAnswers(f.Handle, f.Input.Baseline, questions.Version, f.Operation.Candidate,
                [new(questions.UnansweredRound!.Questions.Single().Id, answer.Text)]));
        }
        var progress = f.Store.GetProgress(f.Handle, f.Input.Baseline)!;
        using var later = mode == "equaltext-later-answer"
            ? f.Store.ReserveOperation(f.Handle, f.Input.Baseline, progress.Version, f.Operation.Candidate)! : null;
        var operation = later ?? f.Operation;
        var catalogue = later is null ? f.Catalogue
            : f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, later.Version, later.Candidate, later)!;
        await f.ReadOnlyAsync(async () =>
        {
            var conversation = f.Conversation(operation: operation, catalogue: catalogue);
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                if (turn == 2 && mode != "missing-full")
                    return Message(Call(Args(mode == "sibling-full" ? f.State.Catalogue[1].Id : selected.Id), "full"));
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var title = current.Passages.First(x => x.Field == "Title");
                var replacementOrigin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                    title.Id, title.Field, null), null, title.Start, title.Length, title.Text!);
                var reference = answer.Reference;
                var alleged = mode switch
                {
                    "namespace" => asserted with { Guided = reference with { Namespace = "Imported" } },
                    "owner" => asserted with { Guided = reference with { OwnerId = Guid.NewGuid() } },
                    "session" => asserted with { Guided = reference with { SessionId = Guid.NewGuid() } },
                    "candidate" => asserted with { Guided = reference with { Candidate = reference.Candidate with { AdditionId = Guid.NewGuid() } } },
                    "generation" => asserted with { Guided = reference with { Candidate = reference.Candidate with { GenerationId = Guid.NewGuid() } } },
                    "entry" => asserted with { Guided = reference with { Candidate = reference.Candidate with { EntryId = Guid.NewGuid() } } },
                    "round" => asserted with { Guided = reference with { Round = reference.Round + 1 } },
                    "question" => asserted with { Guided = reference with { QuestionId = Guid.NewGuid() } },
                    "answer" => asserted with { Guided = reference with { AnswerId = Guid.NewGuid() } },
                    "empty-owner" => asserted with { Guided = reference with { OwnerId = Guid.Empty } },
                    "empty-session" => asserted with { Guided = reference with { SessionId = Guid.Empty } },
                    "empty-question" => asserted with { Guided = reference with { QuestionId = Guid.Empty } },
                    "empty-answer" => asserted with { Guided = reference with { AnswerId = Guid.Empty } },
                    "requester" => asserted with { Guided = reference with { Candidate = operation.Candidate } },
                    "equaltext-later-answer" => asserted with { Guided = catalogue.Entries.Single(x => x.Reference.Candidate == operation.Candidate).Reference },
                    "surrogate-start" => asserted with { Start = 3, Length = 1, Quote = "?" },
                    "surrogate-end" => asserted with { Start = 2, Length = 1, Quote = "?" },
                    "range" => asserted with { Start = answer.Length },
                    "quote" => asserted with { Quote = new string('x', asserted.Length) },
                    "question-prefix" => asserted with { Length = answer.Question.Length + 2 + answer.Length, Quote = answer.Question + ": " + answer.Text },
                    _ => asserted
                };
                var target = new TimelineFactGuidedWireTarget("Virtual", null, null, selected.Id.SessionId, selected.Id.Value);
                TimelineFactGuidedWireAddition[] additions = [new("Replacement", "owner", "Person", title.Text!, [replacementOrigin]),
                    new("Alternative", "owner", "Person", title.Text!, [replacementOrigin, replacementOrigin])];
                var assessment = new TimelineFactGuidedWireAssessment(target, 0, selected.Addition.Claim, selected.Addition.SourceQuote,
                    [alleged, alleged], additions[0].Text, title.Text!, "Contradiction", true, "Scope", "Provenance only.");
                var bad = asserted with { Guided = reference with { AnswerId = Guid.NewGuid() } };
                if (mode == "late-origin") assessment = assessment with { TargetOrigins = [asserted, asserted, bad] };
                var alternative = assessment with { InvalidatingAdditionIndex = 1, ReplacementClaim = additions[1].Text,
                    Relationship = "ExplicitSupersession" };
                TimelineFactGuidedWireAssessment[] assessments = mode == "late-assessment"
                    ? [assessment, alternative with { TargetOrigins = [asserted, asserted, bad] }] : [alternative, assessment];
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(
                    new TimelineFactGuidedReviewResult(additions, [new(target, "Reason", 0), new(target, "Alternative", 1)],
                        [new("Unpublished?", "Raw value only")], assessments),
                    new JsonSerializerOptions(TimelineFactGuidedReviewContract.Json) { WriteIndented = true }) };
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            var questionsAtStart = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedExecution> Run() => conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "genuine originating guided packet", mode }, new());
            if (mode.StartsWith("empty-", StringComparison.Ordinal) || mode == "namespace")
            {
                var error = await Assert.ThrowsAsync<TimelineFactConflictException>(Run);
                Assert.Equal("Invalid unadmitted guided review wire.", error.Message);
                Assert.Same(error, conversation.Failure);
                Assert.Equal(provider.Requests.Count, f.ObservedBudget!.ProviderCallCount);
                Assert.Equal(questionsAtStart, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
                Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
                return; // The unchanged parser rejects these before any completion/admission exists.
            }
            var execution = await Run();
            var sends = provider.Requests.Count;
            var budget = f.ObservedBudget!;
            var reservations = budget.ProviderCallCount;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questionsBefore = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedReviewAdmission> Admit() => TimelineFactGuidedReviewAdmission.AdmitVirtualAsync(conversation,
                execution, f.Input, f.Handle, operation, f.State, f.Caller, f.Store, catalogue);
            Task<TimelineFactGuidedResponse> Issue() => conversation.IssueVirtualResponseAsync(execution, f.Input, f.Handle,
                operation, f.State, f.Caller, f.Store, catalogue);
            if (!mode.StartsWith("valid-", StringComparison.Ordinal))
            {
                var error = await Assert.ThrowsAsync<TimelineFactConflictException>(Admit);
                Assert.StartsWith("Invalid original guided provenance", error.Message);
                await Assert.ThrowsAsync<TimelineFactConflictException>(Issue);
            }
            else
            {
                var proof = await Admit();
                Assert.Equal(execution.UnadmittedResult.GetRawText(), proof.Response.GetRawText());
                var response = await Issue();
                Assert.Same(response, await Issue());
                Assert.Equal(execution.UnadmittedResult.GetRawText(), response.ParsedResponse.GetRawText());
                var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
                Assert.Equal(2, response.Intents.Count);
                foreach (var intent in response.Intents)
                {
                    var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                    Assert.Equal(1 - intent.Id.LocalIndex, native.AssessmentIndex);
                    Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                    Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                    Assert.Equal(new[] { asserted, asserted }, native.Assessment.TargetOrigins);
                    Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)native.Assessment.TargetOrigins).Clear());
                }
                var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), [response.Intents[0].Id]).Next;
                var opened = f.Opened.Count;
                var delivery = new TimelineFactGuidedContextDelivery(next.Anchor);
                var reference = new TimelineFactGuidedReference.Virtual(response.Outputs[0].Id);
                var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(next, reference)).Payload;
                Assert.Equal(execution.UnadmittedResult.GetRawText(), full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                Assert.Equal(full.ReturnId, Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(next, reference)).Payload.PreviousSuccessfulReturnId);
                Assert.Equal(opened, f.Opened.Count);
                Assert.Equal(1, response.ParsedResponse.GetProperty("questions").GetArrayLength());
            }
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(reservations, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questionsBefore, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
            log.WriteLine($"GUIDED {mode}: originator={answer.Reference.Candidate}; carrier={packet.RequestingCandidate}; requester={operation.Candidate}; span={offset}+{quote.Length}; writes=0");
        });
    }
    // End G2e6e3 GUIDED target origin tests.

    /// <summary>Seeds current and historical evidence and supplies a live scope for native delivery and issuance.</summary>
    private sealed class SourceFixture : IDisposable
    {
        private readonly string database = Guid.NewGuid().ToString();
        private readonly InMemoryDatabaseRoot root = new();
        private readonly SourceWriteGuard guard = new();

        /// <summary>Owns the test project and supplies the default trusted caller.</summary>
        internal User Actor { get; } = new() { Email = "owner@example.test", DisplayName = "Owner", PasswordHash = "synthetic" };
        /// <summary>Defines the authorization scope for source reads.</summary>
        internal Project Project { get; } = new() { Code = "P", Name = "Project" };
        /// <summary>Holds the historical and current source entries.</summary>
        internal Timeline Timeline { get; } = new() { Code = "T", Name = "Timeline" };
        /// <summary>Supplies the current source for the owned candidate.</summary>
        internal TimelineEntry Entry { get; } = new() { EntryNumber = 2, Title = "Original title", Content = "😀 Alice owns delivery." };
        /// <summary>Owns the registration and read-only guided accounting.</summary>
        internal TimelineFactGuidedSessionStore Store { get; } = new(8, TimeSpan.FromHours(1));
        /// <summary>Retains the exact original input acquired from the source fixture.</summary>
        internal TimelineFactGuidedReviewInput Input { get; private set; } = null!;
        /// <summary>Holds the capability issued for the original session.</summary>
        internal TimelineFactGuidedSessionHandle Handle { get; private set; } = null!;
        /// <summary>Holds the active lease used for native tool authorization.</summary>
        internal TimelineFactGuidedOperation Operation { get; private set; } = null!;
        /// <summary>Holds the issued answer catalogue bound to the active lease.</summary>
        internal TimelineFactGuidedAnswerCatalogue Catalogue { get; private set; } = null!;
        /// <summary>Supplies the original or prospective view from which the conversation reads proof.</summary>
        internal TimelineFactGuidedEffectiveState State { get; private set; } = null!;
        /// <summary>Identifies the first retained output used by withdrawal scenarios.</summary>
        internal TimelineFactGuidedOutputId Withdrawn => State.Catalogue[0].Id;
        /// <summary>Identifies the current source's actual persisted extraction answer.</summary>
        internal Guid PersistedAnswerId { get; private set; }
        /// <summary>Identifies the historical extraction generation when the recipe includes one.</summary>
        internal Guid? HistoricalGenerationId { get; private set; }
        /// <summary>Identifies the historical actual answer when the recipe includes one.</summary>
        internal Guid? HistoricalAnswerId { get; private set; }
        /// <summary>Captures the ambient budget at a native caller check for later counter assertions.</summary>
        internal AgentExecutionBudget? ObservedBudget { get; private set; }
        private static readonly SourceReadHook ReadHook = new();

        /// <summary>Exposes the next materialization callback for the current async flow.</summary>
        internal Action? OnRead { get => ReadHook.Once.Value; set => ReadHook.Once.Value = value; }
        /// <summary>Runs on each context open with its one-based ordinal.</summary>
        internal Action<int>? OnOpen { get; set; }
        /// <summary>Tracks opened contexts so the tests can confirm that each is disposed.</summary>
        internal List<ProjectTimelineDbContext> Opened { get; } = [];
        private Exception? seedFailure;
        private bool importedSourceFirst;

        /// <summary>Returns the exact project, timeline, and current entry identifiers.</summary>
        internal TimelineFactScope Scope => new(Project.Id, Timeline.Id, Entry.Id);
        /// <summary>Builds the ordinary owner principal without administrator privileges.</summary>
        internal TimelineFactGuidedCaller Caller => new(Scope, Actor.Id, false);

        /// <summary>Opens an instrumented context and fixes fixture addition IDs before their provenance is bound.</summary>
        internal ProjectTimelineDbContext Open()
        {
            var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
                .UseInMemoryDatabase(database, root).AddInterceptors(guard, ReadHook).Options);
            // Stabilize NEW synthetic IDs before child tracking. CompleteGeneratedAsync builds
            // support references AFTER Add returns; retain all evidence and the fuller singleton.
            db.ChangeTracker.Tracked += (_, tracked) =>
            {
                if (tracked.FromQuery || tracked.Entry.Entity is not TimelineFactProposal { Status: "Generated" } proposal
                    || proposal.Additions.Count != 2 || proposal.EntryId != Entry.Id) return;
                try
                {
                    var ids = proposal.Additions.ToDictionary(x => x.Id, x => Guid.Parse(x.SourceKind == "Entry"
                        ? (importedSourceFirst ? "20000000-0000-0000-0000-000000000002" : "10000000-0000-0000-0000-000000000001")
                        : (importedSourceFirst ? "10000000-0000-0000-0000-000000000001" : "20000000-0000-0000-0000-000000000002")));
                    Assert.Equal(2, ids.Values.Distinct().Count());
                    foreach (var addition in proposal.Additions)
                    {
                        Assert.Equal(EntityState.Detached, db.Entry(addition).State);
                        addition.Id = ids[addition.Id];
                    }
                    // The service will bind the original spans/CandidateIndex to these IDs.
                }
                catch (Exception error) { seedFailure = error; throw; }
            };
            Opened.Add(db);
            OnOpen?.Invoke(Opened.Count);
            return db;
        }

        /// <summary>Builds a native conversation with the retained owner binding unless a test overrides a component.</summary>
        internal TimelineFactGuidedToolConversation Conversation(Func<TimelineFactGuidedCaller>? caller = null,
            TimelineFactGuidedReviewInput? input = null, TimelineFactGuidedSessionStore? store = null,
            TimelineFactGuidedSessionHandle? handle = null, TimelineFactGuidedOperation? operation = null,
            TimelineFactGuidedAnswerCatalogue? catalogue = null, TimelineFactGuidedEffectiveState? state = null,
            TimelineFactReviewOptions? limits = null) => new(input ?? Input, store ?? Store, handle ?? Handle, operation ?? Operation,
                catalogue ?? Catalogue, state ?? State, () =>
                {
                    ObservedBudget = AgentExecutionBudget.Current;
                    return caller?.Invoke() ?? Caller;
                }, Open, limits);

        /// <summary>Builds requested source and proof variants, registers the capture, and acquires an operation.</summary>
        internal static async Task<SourceFixture> CreateAsync(bool currentAnswers = false, bool richState = false,
            bool withdrawHistory = false, int proofDepth = 0, bool entryCandidate = false, string? title = null, string? content = null,
            string? historicalRecipe = null, bool nativeSource = false, bool importedSourceFirst = false)
        {
            var f = new SourceFixture { importedSourceFirst = importedSourceFirst };
            if (title is not null) f.Entry.Title = title;
            if (content is not null) f.Entry.Content = content;
            f.Project.OwnerId = f.Actor.Id;
            f.Timeline.ProjectId = f.Project.Id;
            f.Entry.TimelineId = f.Timeline.Id;
            f.Entry.AuthorId = f.Actor.Id;
            var past = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 1,
                Title = "History", Content = "Past delivery." };
            await using var db = f.Open();
            db.AddRange(f.Actor, f.Project, f.Timeline, f.Entry, past);
            await db.SaveChangesAsync();
            var scope = f.Scope with { EntryId = past.Id };
            if (historicalRecipe is null)
            {
                var service = new TimelineFactService(db);
                var proposal = await service.PrepareAsync(scope, f.Actor.Id, false, 0,
                    new([new("Past delivery.", "delivery", "Work", "Past delivery.")], [], []));
                await service.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
            }
            else await f.SeedHistoricalAsync(past, scope, historicalRecipe);
            var worker = new TimelineFactProcessing(f.Open, new SourceProvider());
            var first = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
            Assert.Equal("AwaitingClarification", await worker.ProcessAsync(first, "synthetic"));
            await using var answering = f.Open();
            var question = await answering.TimelineEntryClarifications.SingleAsync(x => x.GenerationId == first);
            f.PersistedAnswerId = question.Id;
            await new TimelineEntryClarificationService(answering).AnswerAsync(f.Scope, first, question.Id, f.Actor.Id, false,
                "  😀 Carol owns release. ");
            var generation = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false, true, first);
            var completed = await worker.ProcessAsync(generation, "synthetic");
            Assert.True(completed == "Completed", $"Synthetic completion={completed}; seed failure={f.seedFailure}");
            await using var capture = f.Open();
            f.Input = await TimelineFactGuidedReviewInput.CaptureAsync(capture, f.Scope, f.Actor.Id, false);
            f.Handle = f.Store.Register(f.Input.Baseline);
            var candidate = f.Input.Baseline.CandidateIds[0];
            if (entryCandidate)
            {
                f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, 0, candidate)!;
                f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, candidate, f.Operation)!;
                f.State = TimelineFactGuidedEffectiveState.Empty(new(f.Handle.Id, f.Input.Baseline, f.Input.Original.Facts));
                return f;
            }
            using (var operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, 0, candidate, default)!)
                Assert.True(f.Store.PublishTrustedQuestions(f.Handle, f.Input.Baseline, operation.Version, candidate, operation, ["Who owns release?"]));
            var view = f.Store.GetQuestions(f.Handle, f.Input.Baseline)!;
            Assert.True(f.Store.SubmitAnswers(f.Handle, f.Input.Baseline, view.Version, candidate,
                [new(view.UnansweredRound!.Questions.Single().Id, "  😀 actual guided answer. ")]));
            TimelineFactGuidedEffectiveState? nativeState = null;
            using (var operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, view.Version + 1, candidate, default)!)
            {
                if (nativeSource)
                {
                    f.Operation = operation;
                    f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, operation.Version, candidate, operation)!;
                    f.State = TimelineFactGuidedEffectiveState.Empty(new(f.Handle.Id, f.Input.Baseline, f.Input.Original.Facts));
                    var rows = f.Image();
                    var progressBefore = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
                    f.guard.Armed = true;
                    try
                    {
                        var issued = await CreateNativeVirtualSourceAsync(f);
                        nativeState = f.State.Prepare(f.State.Anchor, f.State.Identity, [issued], issued.Outputs.Select(x => x.Id), []).Next;
                    }
                    finally { f.guard.Armed = false; }
                    Assert.Equal(0, f.guard.Attempts);
                    Assert.Equal(rows, f.Image());
                    Assert.Equal(progressBefore, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline)));
                }
                Assert.True(f.Store.PublishTrustedOutcome(f.Handle, f.Input.Baseline, operation.Version, candidate, operation,
                    TimelineFactGuidedTrustedOutcome.Resolved));
            }
            var progress = f.Store.GetProgress(f.Handle, f.Input.Baseline)!;
            var current = f.Input.Baseline.CandidateIds[1];
            if (currentAnswers)
            {
                using var asking = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, progress.Version, current)!;
                Assert.True(f.Store.PublishTrustedQuestions(f.Handle, f.Input.Baseline, asking.Version, current, asking,
                    ["  Current question?\r\n 🧭e\u0301 ", " Second question? "]));
                var questions = f.Store.GetQuestions(f.Handle, f.Input.Baseline)!;
                Assert.True(f.Store.SubmitAnswers(f.Handle, f.Input.Baseline, questions.Version, current,
                    questions.UnansweredRound!.Questions.Select((q, i) => new TimelineFactGuidedAnswerInput(q.Id,
                        i == 0 ? "  😀 literal\r\ne\u0301 answer. " : " Other full answer. ")).ToArray()));
                progress = f.Store.GetProgress(f.Handle, f.Input.Baseline)!;
            }
            f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, progress.Version, current, default)!;
            f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation)!;
            if (nativeState is not null)
            {
                f.State = withdrawHistory ? nativeState.Prepare(nativeState.Anchor, nativeState.Identity, [], [], []).Next : nativeState;
                return f;
            }
            var empty = TimelineFactGuidedEffectiveState.Empty(new(f.Handle.Id, f.Input.Baseline, f.Input.Original.Facts));
            var earlier = f.Catalogue.Entries[0];
            var origins = richState ? new[] { f.Store.ResolveAnswerEvidence(f.Handle, f.Input.Baseline, f.Operation.Version,
                current, f.Operation, f.Catalogue, earlier.Reference, 0, earlier.Text.Length, earlier.Text)! } : [];
            Assert.All(origins, origin => Assert.NotNull(origin));
            using var deep = JsonDocument.Parse(new string('[', proofDepth) + "0" + new string(']', proofDepth), new() { MaxDepth = 128 });
            var provenance = proofDepth == 0 ? (JsonElement?)null : deep.RootElement;
            var response = TimelineFactGuidedResponse.Issue(empty, 0, new() { Additions = [new("v", "e", "t", "q")] },
                [candidate], [new(0, [], [], origins, provenance)], []);
            var installed = Install(empty, response);
            f.State = installed.Prepare(installed.Anchor, installed.Identity, [], [], []).Next;
            if (richState)
            {
                var fact = f.Input.Original.Facts.Single();
                var active = TimelineFactGuidedResponse.Issue(f.State, 1, new()
                {
                    Additions = [new("active", "e", "t", "q")],
                    Invalidations = withdrawHistory ? [new(fact.Id, "synthetic withdrawal", 0)] : [],
                    InvalidationAssessments = withdrawHistory ? [Assessment(fact.Id)] : []
                }, [candidate], [new(0, [], [], [], null)], withdrawHistory ? [new(0, Historical(fact))] : []);
                f.State = f.State.Prepare(f.State.Anchor, f.State.Identity, [active], [active.Outputs[0].Id],
                    active.Intents.Select(x => x.Id)).Next;
            }
            return f;
        }
        /// <summary>Seeds the past entry with the requested kind of historical provenance.</summary>
        private async Task SeedHistoricalAsync(TimelineEntry past, TimelineFactScope scope, string recipe)
        {
            if (recipe == "coverage")
            {
                await using var raw = Raw();
                var entry = await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == past.Id);
                entry.Content = past.Content = new string('a', 255) + "😀 historical body " + new string('界', 600);
                await raw.SaveChangesAsync();
            }
            if (recipe == "direct")
            {
                await using var raw = Raw();
                var job = TimelineFactProcessing.NewExtractionJob(past);
                // This is an already-effective legacy direct extraction, not a newly generated Draft.
                var fact = new TimelineFact { EntryId = past.Id, ExtractionJobId = job.Id, Claim = "Past delivery.",
                    EntityKey = "delivery", EntityType = "Work", SourceQuote = past.Content, SourceFingerprint = job.SourceFingerprint,
                    Status = "Accepted" };
                fact.CandidateKey = TimelineFactEvidence.CandidateKey(fact);
                job.State = "Completed";
                job.ExtractionResultHash = TimelineFactEvidence.ResultHash([fact]);
                raw.AddRange(job, fact, new TimelineFactJob { EntryId = past.Id, FactId = fact.Id, Kind = "Embedding",
                    WorkKey = $"embedding:{fact.Id:N}", SourceFingerprint = job.SourceFingerprint });
                await raw.SaveChangesAsync();
                await using var verified = Open();
                var effective = await TimelineFactEvidence.Effective(verified, past.TimelineId, past.EntryNumber)
                    .AsNoTracking().SingleAsync(x => x.Id == fact.Id);
                Assert.Equal("Accepted", effective.Status);
                Assert.Equal(job.Id, effective.ExtractionJobId);
                Assert.Equal(past.Content, effective.SourceQuote);
                return;
            }
            TimelineFactQuestion[] questions = recipe is "entry" or "coverage" ? [] : [new("Who owned historical delivery?", "  Original historical answer. ")];
            if (recipe == "imported")
            {
                var worker = new TimelineFactProcessing(Open, new SourceProvider());
                var first = await worker.RequestGenerationAsync(scope, Actor.Id, false);
                Assert.Equal("AwaitingClarification", await worker.ProcessAsync(first, "synthetic"));
                await using (var answering = Open())
                {
                    var question = await answering.TimelineEntryClarifications.SingleAsync(x => x.GenerationId == first);
                    await new TimelineEntryClarificationService(answering).AnswerAsync(scope, first, question.Id, Actor.Id, false,
                        "  Original historical answer. ");
                }
                var generation = await worker.RequestGenerationAsync(scope, Actor.Id, false, true, first);
                Assert.Equal("Completed", await worker.ProcessAsync(generation, "synthetic"));
                await using var capture = Open();
                var original = await TimelineFactGuidedReviewInput.CaptureAsync(capture, scope, Actor.Id, false);
                HistoricalGenerationId = original.Original.Generation!.Id;
                questions = original.Original.Questions.ToArray();
                var imported = Assert.Single(questions);
                Assert.Equal(generation, imported.ExtractionGenerationId);
                Assert.Equal(generation, HistoricalGenerationId);
                HistoricalAnswerId = imported.ExtractionAnswerId;
                var draft = await capture.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == past.Id
                    && x.CreationReviewId == generation && x.SourceKind == "Clarification");
                Assert.Equal("Draft", draft.Status);
                Assert.Equal(imported.Answer, draft.SourceQuote);
                await using var reconcile = Open();
                var draftRevision = await reconcile.Timelines.AsNoTracking().Where(x => x.Id == past.TimelineId).Select(x => x.FactRevision).SingleAsync();
                await reconcile.StageFactReconciliationAsync(draft.Id, Actor.Id, false, draft.Version, draftRevision,
                    draft.SourceFingerprint, ReconciliationVerdict.Accepted());
                await reconcile.SaveChangesAsync();
                var accepted = await reconcile.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id);
                Assert.Equal("Accepted", accepted.Status);
                Assert.Equal(draft.Id, accepted.AdditionId);
                Assert.Equal(generation, accepted.CreationReviewId);
                Assert.Equal(imported.Answer, accepted.SourceQuote);
                Assert.Equal("Generated", (await reconcile.TimelineFactProposals.AsNoTracking().SingleAsync(x => x.Id == generation)).Status);
                return;
            }
            await using var accepting = Open();
            var revision = await accepting.Timelines.Select(x => x.FactRevision).SingleAsync();
            var service = new TimelineFactService(accepting);
            var proposal = await service.PrepareAsync(scope, Actor.Id, false, revision,
                new([new("Past delivery.", "delivery", "Work", recipe is "entry" or "coverage" ? past.Content[..Math.Min(100, past.Content.Length)] : questions[0].Answer!,
                    recipe is "entry" or "coverage" ? "Entry" : "Clarification")], [], questions));
            await service.AcceptAsync(scope, proposal.Id, Actor.Id, false);
        }

        // Begin H4a single-target factory.
        /// <summary>Builds the H4a fixture for mixed historical entry or clarification provenance.</summary>
        internal static async Task<SourceFixture> CreateH4aAsync(string kind, bool imported = false)
        {
            var f = new SourceFixture();
            f.Entry.Title = "T";
            f.Entry.Content = "C";
            f.Project.OwnerId = f.Actor.Id;
            f.Timeline.ProjectId = f.Project.Id;
            f.Entry.TimelineId = f.Timeline.Id;
            f.Entry.AuthorId = f.Actor.Id;
            var past = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 1,
                Title = "Historical 😀 owner", Content = "Past delivery." };
            await using (var db = f.Open())
            {
                db.AddRange(f.Actor, f.Project, f.Timeline, f.Entry, past);
                await db.SaveChangesAsync();
                var scope = f.Scope with { EntryId = past.Id };
                if (imported) await f.SeedHistoricalAsync(past, scope, "imported");
                else
                {
                    var service = new TimelineFactService(db);
                    var proposal = await service.PrepareAsync(scope, f.Actor.Id, false, 0, new(
                        [new("H4a historical claim", "delivery", "Work", kind == "Entry" ? past.Content : "  😀 actual answer. ", kind)], [],
                        [new("Who owned delivery?", "  😀 actual answer. ")]));
                    await service.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
                }
            }
            var worker = new TimelineFactProcessing(f.Open, new SourceProvider());
            var first = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
            Assert.Equal("AwaitingClarification", await worker.ProcessAsync(first, "synthetic"));
            await using (var db = f.Open())
            {
                var question = await db.TimelineEntryClarifications.SingleAsync(x => x.GenerationId == first);
                await new TimelineEntryClarificationService(db).AnswerAsync(f.Scope, first, question.Id, f.Actor.Id, false, "Current actual answer.");
            }
            var generation = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false, true, first);
            Assert.Equal("Completed", await worker.ProcessAsync(generation, "synthetic"));
            await using (var db = f.Open()) f.Input = await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, f.Actor.Id, false);
            f.Handle = f.Store.Register(f.Input.Baseline);
            f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, 0, f.Input.Baseline.CandidateIds[0])!;
            f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation)!;
            f.State = TimelineFactGuidedEffectiveState.Empty(new(f.Handle.Id, f.Input.Baseline, f.Input.Original.Facts));
            var owner = f.Conversation();
            using var provider = H4aProvider(f, "Title", "source");
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            await f.ReadOnlyAsync(async () =>
            {
                var execution = await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", http, new(false)), new { data = "H4a genuine single-output source" }, new());
                var response = await owner.IssueOriginalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
                f.State = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), []).Next;
            });
            Assert.True(f.Store.PublishTrustedOutcome(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate,
                f.Operation, TimelineFactGuidedTrustedOutcome.Resolved));
            f.Operation.Dispose();
            var progress = f.Store.GetProgress(f.Handle, f.Input.Baseline)!;
            f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, progress.Version, f.Input.Baseline.CandidateIds[1])!;
            f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation)!;
            Assert.Single(f.Input.Original.Facts);
            Assert.Single(f.State.Catalogue);
            return f;
        }
        // End H4a single-target factory.

        // Begin H4b2 single answer producer fixture.
        /// <summary>Builds the H4b2 fixture for mixed original answer provenance.</summary>
        internal static async Task<SourceFixture> CreateH4b2Async()
        {
            var f = await CreateAsync(entryCandidate: true, importedSourceFirst: true,
                historicalRecipe: "imported", title: "T", content: "C");
            var candidate = f.Operation.Candidate;
            Assert.True(f.Store.PublishTrustedQuestions(f.Handle, f.Input.Baseline, f.Operation.Version,
                candidate, f.Operation, ["Who owns release?"]));
            f.Operation.Dispose();
            var questions = f.Store.GetQuestions(f.Handle, f.Input.Baseline)!;
            Assert.True(f.Store.SubmitAnswers(f.Handle, f.Input.Baseline, questions.Version, candidate,
                [new(questions.UnansweredRound!.Questions.Single().Id, "  😀 actual guided answer. ")]));
            f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, questions.Version + 1, candidate)!;
            f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, candidate, f.Operation)!;
            Provider? provider = null;
            using var scripted = provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "h4b2-source", "read_current_source"));
                if (turn == 2) return Message(Call(JsonSerializer.Serialize(new { answerIds = f.Catalogue.Entries.Select(x => x.Reference.AnswerId) }),
                    "h4b2-answer", "read_guided_answers"));
                var current = PacketPayload(provider!, "h4b2-source").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var passage = current.Passages.Single(x => x.Field == "Answer");
                var imported = new TimelineFactGuidedWireOrigin("Imported", new(current.CandidateId, current.SourceFingerprint,
                    passage.Id, passage.Field, passage.AnswerReference), null, passage.Start, passage.Length, passage.Text!);
                var answer = PacketPayload(provider!, "h4b2-answer").Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web)!.Passages.Single();
                var guided = new TimelineFactGuidedWireOrigin("GUIDED", null, answer.Reference, answer.Start, answer.Length, answer.Text);
                return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(new TimelineFactGuidedReviewResult(
                    [new("Earlier answer claim", "delivery", "Work", passage.Text!, [imported, guided])], [], [], []), TimelineFactGuidedReviewContract.Json) };
            });
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            await f.ReadOnlyAsync(async () =>
            {
                var owner = f.Conversation();
                var execution = await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", http, new(false)), new { data = "H4b2 single genuine answer producer" }, new());
                var response = await owner.IssueOriginalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
                f.State = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), []).Next;
            });
            Assert.True(f.Store.PublishTrustedOutcome(f.Handle, f.Input.Baseline, f.Operation.Version, candidate,
                f.Operation, TimelineFactGuidedTrustedOutcome.Resolved));
            f.Operation.Dispose();
            var progress = f.Store.GetProgress(f.Handle, f.Input.Baseline)!;
            f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, progress.Version, f.Input.Baseline.CandidateIds[1])!;
            f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation)!;
            Assert.Single(f.Input.Original.Facts);
            Assert.Single(f.State.Catalogue);
            return f;
        }
        // End H4b2 single answer producer fixture.

        // Begin H4b1 producer fixture.
        /// <summary>Builds the H4b1 fixture for mixed whole-source virtual evidence.</summary>
        internal static async Task<SourceFixture> CreateH4b1Async()
        {
            var f = new SourceFixture();
            f.Entry.Title = "T😀";
            f.Entry.Content = "C😀";
            f.Project.OwnerId = f.Actor.Id;
            f.Timeline.ProjectId = f.Project.Id;
            f.Entry.TimelineId = f.Timeline.Id;
            f.Entry.AuthorId = f.Actor.Id;
            var past = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 1,
                Title = "Historical 😀 owner", Content = "Past delivery." };
            await using (var db = f.Open())
            {
                db.AddRange(f.Actor, f.Project, f.Timeline, f.Entry, past);
                await db.SaveChangesAsync();
                await f.SeedHistoricalAsync(past, f.Scope with { EntryId = past.Id }, "imported");
            }
            var worker = new TimelineFactProcessing(f.Open, new SourceProvider());
            var first = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
            Assert.Equal("AwaitingClarification", await worker.ProcessAsync(first, "synthetic"));
            await using (var db = f.Open())
            {
                var question = await db.TimelineEntryClarifications.SingleAsync(x => x.GenerationId == first);
                await new TimelineEntryClarificationService(db).AnswerAsync(f.Scope, first, question.Id, f.Actor.Id, false, "Current actual answer.");
            }
            var generation = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false, true, first);
            Assert.Equal("Completed", await worker.ProcessAsync(generation, "synthetic"));
            await using (var db = f.Open()) f.Input = await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, f.Actor.Id, false);
            f.Handle = f.Store.Register(f.Input.Baseline);
            f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, 0, f.Input.Baseline.CandidateIds[0])!;
            f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation)!;
            f.State = TimelineFactGuidedEffectiveState.Empty(new(f.Handle.Id, f.Input.Baseline, f.Input.Original.Facts));
            var owner = f.Conversation();
            using var provider = H4aProvider(f, "Title", "source");
            using var http = new HttpClient(provider);
            using var usage = AgentCostSession.Start();
            await f.ReadOnlyAsync(async () =>
            {
                var execution = await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", http, new(false)), new { data = "H4b1 earlier full source" }, new());
                var response = await owner.IssueOriginalResponseAsync(execution, f.Input, f.Handle, f.Operation, f.State, f.Caller, f.Store, f.Catalogue);
                f.State = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), []).Next;
            });
            Assert.True(f.Store.PublishTrustedOutcome(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate,
                f.Operation, TimelineFactGuidedTrustedOutcome.Resolved));
            f.Operation.Dispose();
            var progress = f.Store.GetProgress(f.Handle, f.Input.Baseline)!;
            f.Operation = f.Store.ReserveOperation(f.Handle, f.Input.Baseline, progress.Version, f.Input.Baseline.CandidateIds[1])!;
            f.Catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Input.Baseline, f.Operation.Version, f.Operation.Candidate, f.Operation)!;
            Assert.Single(f.Input.Original.Facts);
            Assert.Single(f.State.Catalogue);
            return f;
        }
        // End H4b1 producer fixture.

        /// <summary>Opens the shared model for snapshots and controlled drift with optional write instrumentation.</summary>
        private DbContext Raw(bool guarded = true)
        {
            using var db = Open();
            var options = new DbContextOptionsBuilder().UseInMemoryDatabase(database, root).UseModel(db.Model);
            if (guarded) options.AddInterceptors(guard);
            return new(options.Options);
        }

        /// <summary>Applies the selected persisted drift independently of the execution's read context.</summary>
        internal async Task ChangeAsync(string change)
        {
            // Deliberate test-fixture drift ONLY, not an execution context or execution write.
            await using var db = Raw(guarded: false);
            switch (change)
            {
                case "source": (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == Entry.Id)).Content += " changed"; break;
                case "generation": (await db.Set<TimelineFactJob>().SingleAsync(x => x.Id == Input.Baseline.Identity.GenerationId)).ExtractionResultHash = "changed"; break;
                case "history": (await db.Set<TimelineFact>().SingleAsync(x => x.Id == Input.Original.Facts.Single().Id)).SourceQuote += " changed"; break;
                case "historical-source": (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == Input.Original.Facts.Single().EntryId)).Content += " changed"; break;
                case "historical-answer": (await db.Set<TimelineFactProposal>().SingleAsync(x => x.Id == Input.Original.Facts.Single().CreationReviewId)).QuestionsJson = "[]"; break;
                case "historical-actual-answer":
                    var historicalAnswerId = HistoricalAnswerId ?? throw new InvalidOperationException("Imported answer identity missing.");
                    (await db.Set<TimelineEntryClarification>().SingleAsync(x => x.Id == historicalAnswerId)).Answer += " changed";
                    break;
                case "imported": (await db.Set<TimelineEntryClarification>().SingleAsync()).Answer += " changed"; break;
                case "permission": (await db.Set<User>().SingleAsync()).IsActive = false; break;
                case "write-permission": (await db.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid(); break;
                case "revision": (await db.Set<Timeline>().SingleAsync()).FactRevision++; break;
                default: throw new ArgumentException("Unknown synthetic drift.");
            }
            await db.SaveChangesAsync();
        }

        /// <summary>Serializes all stored scalar rows in stable order for no-effects assertions.</summary>
        internal string Image()
        {
            using var db = Raw();
            var set = typeof(DbContext).GetMethods().Single(x => x.Name == "Set" && x.IsGenericMethod && x.GetParameters().Length == 0);
            return JsonSerializer.Serialize(db.Model.GetEntityTypes().OrderBy(x => x.Name).Select(type => new
            {
                type.Name, Rows = ((IEnumerable)set.MakeGenericMethod(type.ClrType).Invoke(db, null)!).Cast<object>()
                    .Select(row => JsonSerializer.Serialize(type.GetProperties().OrderBy(p => p.Name)
                        .Select(p => new { p.Name, Value = db.Entry(row).Property(p.Name).CurrentValue }))).Order().ToArray()
            }));
        }

        /// <summary>Checks for unexpected writes, changes to rows or accounting, and leaked contexts.</summary>
        internal async Task ReadOnlyAsync(Func<Task> action, Func<string?>? expectedRows = null, Func<string?>? expectedProgress = null)
        {
            var before = Image();
            var progress = JsonSerializer.Serialize(Store.GetProgress(Handle, Input.Baseline));
            guard.Armed = true;
            try { await action(); }
            finally
            {
                guard.Armed = false;
                Assert.Equal(0, guard.Attempts);
                Assert.Equal(expectedRows?.Invoke() ?? before, Image());
                Assert.Equal(expectedProgress?.Invoke() ?? progress, JsonSerializer.Serialize(Store.GetProgress(Handle, Input.Baseline)));
                Assert.All(Opened, db => Assert.Throws<ObjectDisposedException>(() => db.ChangeTracker.Entries().ToArray()));
            }
        }

        /// <summary>Releases the operation before disposing the session store.</summary>
        public void Dispose()
        {
            Operation.Dispose();
            Store.Dispose();
        }
    }

    /// <summary>Lets the test introduce drift during source materialization.</summary>
    private sealed class SourceReadHook : IMaterializationInterceptor
    {
        /// <summary>Stores the one-shot callback in the current asynchronous flow.</summary>
        internal AsyncLocal<Action?> Once { get; } = new();

        /// <summary>Clears and invokes the callback without modifying the materialized entity.</summary>
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        {
            var action = Once.Value;
            Once.Value = null;
            action?.Invoke();
            return entity;
        }
    }

    /// <summary>Detects writes during source delivery and issuance.</summary>
    private sealed class SourceWriteGuard : SaveChangesInterceptor
    {
        internal bool Armed;
        internal int Attempts;

        /// <summary>Records and rejects a write when the read-only assertion is active.</summary>
        private void Check()
        {
            if (Armed)
            {
                Attempts++;
                throw new InvalidOperationException("Unexpected write.");
            }
        }

        /// <summary>Applies the guard to synchronous saves.</summary>
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Check();
            return result;
        }

        /// <summary>Applies the guard to asynchronous saves.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Check();
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Supplies offline extraction outcomes used to create original source evidence.</summary>
    private sealed class SourceProvider : ITimelineFactProvider
    {
        /// <summary>Identifies the offline fixture extractor in generation provenance.</summary>
        public string ExtractionModel => "offline";

        /// <summary>Disallows extraction without the explicit outcome and support contract.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Disallows embedding in this source fixture.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Requests an answer or returns the original body and answer candidates with exact support spans.</summary>
        public Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            var spans = TimelineFactSourceEvidence.Create(source);
            var answer = spans.FirstOrDefault(x => x.SourceKind == "Clarification");
            if (answer is null) return Task.FromResult(new TimelineFactExtractionOutcome([], [new("owner", "Who owns release?")], []));
            // Preserve the whole original body and every support span, including multi-passage fixtures.
            var body = spans.Where(x => x.Source == "Content").ToArray();
            return Task.FromResult(new TimelineFactExtractionOutcome(
                [new("Alice owns delivery.", "owner", "Person", string.Concat(body.Select(x => x.Text))),
                 new("Carol owns release.", "owner", "Person", answer.Text, answer.SourceKind)], [],
                [new(0, body[0].Id, body), new(1, answer.Id, [answer])]));
        }
    }

    // H2a: genuine SDK packets first; all subsequent mutations compare DATA only, never authority.
    /// <summary>Resolves historical originals by literal field and UTF-16 span, including multibyte and surrogate-pair cases.</summary>
    [Theory]
    [InlineData("title")]
    [InlineData("content")]
    [InlineData("subspan")]
    [InlineData("emoji")]
    [InlineData("duplicate-order")]
    [InlineData("second-root")]
    [InlineData("identical-repeat")]
    [InlineData("opaque-id")]
    [InlineData("missing-return")]
    [InlineData("empty-return")]
    [InlineData("unretained")]
    [InlineData("prior-id")]
    [InlineData("sibling-id")]
    [InlineData("prepared-id")]
    [InlineData("cross-fact")]
    [InlineData("unknown-passage")]
    [InlineData("arguments")]
    [InlineData("requester")]
    [InlineData("target-fact")]
    [InlineData("target-fingerprint")]
    [InlineData("packet-fact")]
    [InlineData("source")]
    [InlineData("fingerprint")]
    [InlineData("kind")]
    [InlineData("conflicting-return")]
    [InlineData("conflicting-arguments")]
    [InlineData("full-record")]
    [InlineData("foreign-answer-origin")]
    [InlineData("answer-metadata")]
    [InlineData("answer-origin")]
    [InlineData("field")]
    [InlineData("wrong-literal")]
    [InlineData("negative-start")]
    [InlineData("overflow")]
    [InlineData("outside")]
    [InlineData("cross-passage")]
    [InlineData("surrogate-start")]
    [InlineData("surrogate-end")]
    [InlineData("trailing-invalid")]
    public async Task Historical_origin_data_resolves_every_original(string mode)
    {
        using var f = await SourceFixture.CreateAsync();
        var input = await HistoricalOriginInputAsync(f);
        var facts = input.Original.Facts.Where(x => x.Claim.StartsWith("H2a ", StringComparison.Ordinal)).OrderBy(x => x.Claim).ToArray();
        Assert.Equal(2, facts.Length);
        Assert.Equal(facts[0].EntryId, facts[1].EntryId);
        var handle = f.Store.Register(input.Baseline);
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
        var catalogue = f.Store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!;
        var state = TimelineFactGuidedEffectiveState.Empty(new(handle.Id, input.Baseline, input.Original.Facts));
        var conversation = f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state);
        var fact = facts[mode == "second-root" ? 1 : 0];
        string? authored = null;
        async Task<TimelineFactGuidedExecution> Execute(TimelineFactGuidedToolConversation owner)
        {
            Provider? provider = null;
            using var http = new HttpClient(provider = new Provider(turn =>
            {
                if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
                if (turn is 2 or 3) return Message(Call(JsonSerializer.Serialize(new
                    { factId = facts[turn - 2].Id, passageStart = 0, passageCount = 16 }),
                    turn == 2 ? "root-a" : "root-b", "read_historical_source"));
                var root = PacketPayload(provider!, fact.Id == facts[0].Id ? "root-a" : "root-b")
                    .Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
                var title = root.Passages.First(x => x.Field == "Title");
                var body = root.Passages.First(x => x.Field == "Content" && x.Start > 0 && x.Text.Contains("😀", StringComparison.Ordinal));
                var emoji = body.Text.IndexOf("😀", StringComparison.Ordinal);
                var positions = new[] { (title, title.Start, title.Length, title.Text),
                    (body, body.Start, body.Length, body.Text), (body, body.Start + emoji, 2, "😀"),
                    (body, body.Start + emoji + 3, 4, body.Text.Substring(emoji + 3, 4)),
                    (title, title.Start, title.Length, title.Text) };
                var origins = positions.Select(x => new TimelineFactGuidedWireOrigin("Historical", null, null,
                    x.Item2, x.Item3, x.Item4, new(root.ReturnId, x.Item1.Id))).ToArray();
                var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
                var p = current.Passages.First(x => x.Field == "Title");
                var addition = new TimelineFactGuidedWireAddition("H2a replacement", "delivery", "Work", p.Text!,
                    [new("Current", new(current.CandidateId, current.SourceFingerprint, p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!)]);
                var target = new TimelineFactGuidedWireTarget("Historical", fact.Id, fact.SourceFingerprint, null, null);
                var assessment = new TimelineFactGuidedWireAssessment(target, 0, fact.Claim, title.Text, origins,
                    addition.Text, addition.SourceQuote, "Contradiction", true, "same scope", "data comparison only");
                var json = JsonSerializer.SerializeToNode(new TimelineFactGuidedReviewResult([addition, addition],
                    [new(target, "first reason", 1), new(target, "second reason", 0)], [],
                    [assessment, assessment with { InvalidatingAdditionIndex = 1 }]), TimelineFactGuidedReviewContract.Json)!;
                foreach (var a in json["invalidationAssessments"]!.AsArray())
                    a!["targetOrigins"] = new JsonArray(positions.Select(x => (JsonNode?)JsonValue.Create(JsonSerializer.Serialize(
                        new object[] { root.ReturnId, x.Item1.Id, x.Item2, x.Item3, x.Item4 }))).ToArray());
                authored = json.ToJsonString(new() { WriteIndented = true });
                return new JsonObject { ["role"] = "assistant", ["content"] = authored };
            }));
            var counter = new TimelineFactReviewRequestCounter();
            return await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "H2a original historical roots" }, counter);
        }
        await f.ReadOnlyAsync(async () =>
        {
            TimelineFactGuidedHistoricalPayload? absent = null;
            if (mode is "prior-id" or "sibling-id")
            {
                var earlier = await Execute(f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state));
                absent = earlier.RetainedEvidence.First(x => x.Tool == "read_historical_source").Payload
                    .Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            }
            if (mode == "prepared-id")
            {
                var delivery = new TimelineFactGuidedHistoricalSourceDelivery(input, f.Store, handle, state.Anchor);
                await using var db = f.Open();
                absent = (await delivery.PrepareReturnAsync(db, f.Scope, f.Actor.Id, false, operation, catalogue, state,
                    new TimelineFactGuidedReference.Historical(new(fact.Id)), fact, 0, 16)).Payload;
            }
            var execution = await Execute(conversation);
            Assert.Equal(authored, execution.UnadmittedResult.GetRawText());
            var parsed = TimelineFactGuidedReviewContract.Parse(authored!);
            Assert.Equal(new[] { 0, 1 }, parsed.InvalidationAssessments.Select(x => x.InvalidatingAdditionIndex));
            Assert.Equal(new[] { 1, 0 }, parsed.Invalidations.Select(x => x.InvalidatingAdditionIndex));
            var retained = execution.RetainedEvidence.ToList();
            var rootIndex = retained.FindIndex(x => x.Tool == "read_historical_source" && x.Payload.GetProperty("factId").GetProperty("value").GetGuid() == fact.Id);
            var tool = retained[rootIndex];
            var root = tool.Payload.Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            var other = retained.Single(x => x.Tool == "read_historical_source" && x != tool).Payload
                .Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            Assert.NotEqual(root.ReturnId, other.ReturnId);
            Assert.Equal(root.Passages.Select(x => x.Id), other.Passages.Select(x => x.Id));
            var expected = root.Passages.ToArray();
            TimelineFactGuidedReviewAdmission.RequireHistoricalCoverage(fact, operation.Candidate, expected, retained, 16);
            var assessment = parsed.InvalidationAssessments[0];
            var origins = assessment.TargetOrigins.ToArray();
            Assert.Equal(origins[0], origins[^1]);
            var selected = mode switch { "content" => 1, "emoji" => 2, "subspan" => 3, _ => 0 };
            if (mode is not ("duplicate-order" or "trailing-invalid")) origins = [origins[selected]];
            var origin = origins[0];
            var reference = origin.HistoricalSource!;
            var passage = expected.Single(x => x.Id == reference.PassageId);
            if (mode is "missing-return" or "prior-id" or "sibling-id" or "prepared-id" or "empty-return" or "cross-fact")
                origins[0] = origin with { HistoricalSource = reference with { ReturnId = mode == "empty-return" ? Guid.Empty
                    : mode == "cross-fact" ? other.ReturnId : absent?.ReturnId ?? Guid.NewGuid() } };
            if (mode == "unretained") retained.RemoveAt(rootIndex);
            if (mode == "unknown-passage") origins[0] = origin with { HistoricalSource = reference with { PassageId = reference.PassageId + "?" } };
            if (mode == "wrong-literal") origins[0] = origin with { Quote = new string('x', origin.Length) };
            if (mode == "negative-start") origins[0] = origin with { Start = -1 };
            if (mode == "overflow") origins[0] = origin with { Start = int.MaxValue, Length = int.MaxValue };
            if (mode == "outside") origins[0] = origin with { Start = passage.Start + passage.Length };
            if (mode == "cross-passage") origins[0] = assessment.TargetOrigins[1] with
                { Length = assessment.TargetOrigins[1].Length + 1, Quote = assessment.TargetOrigins[1].Quote + "x" };
            if (mode is "surrogate-start" or "surrogate-end")
            {
                var emoji = assessment.TargetOrigins[2];
                origins[0] = emoji with { Start = emoji.Start + (mode == "surrogate-start" ? 1 : 0), Length = 1,
                    Quote = mode == "surrogate-start" ? "\uDE00" : "\uD83D" };
            }
            if (mode == "trailing-invalid") origins[^1] = origins[^1] with { HistoricalSource = reference with { ReturnId = Guid.NewGuid() } };
            if (mode == "foreign-answer-origin")
            {
                var answer = expected.First(x => x.Field == "Answer");
                origins[0] = new("Historical", null, null, answer.Start, answer.Length, answer.Text, new(Guid.NewGuid(), answer.Id));
            }
            if (mode == "target-fact") assessment = assessment with { Target = assessment.Target with { FactId = other.FactId.Value } };
            if (mode == "target-fingerprint") assessment = assessment with { Target = assessment.Target with { SourceFingerprint = "different" } };
            if (mode == "arguments") retained[rootIndex] = tool with { Arguments = JsonSerializer.SerializeToElement(new { factId = other.FactId.Value, passageStart = 0, passageCount = 16 }) };
            if (mode is "requester" or "packet-fact" or "source" or "fingerprint" or "kind" or "full-record" or "answer-metadata" or "answer-origin" or "field" or "opaque-id")
            {
                var changed = mode switch
                {
                    "requester" => root with { RequestingCandidate = operation.Candidate with { AdditionId = Guid.NewGuid() } },
                    "packet-fact" => root with { FactId = other.FactId },
                    "source" => root with { SourceId = Guid.NewGuid() },
                    "fingerprint" => root with { SourceFingerprint = "different" },
                    "kind" => root with { Kind = "PreviousSuccessfulReturn" },
                    _ => root with { Passages = root.Passages.Select(x => x.Id != passage.Id ? x : mode switch
                    {
                        "answer-metadata" => x with { AnswerReference = "unexpected" },
                        "answer-origin" => x with { AnswerOrigin = new("Review", fact.EntryId, fact.CreationReviewId, null, null, 0, "unexpected") },
                        "field" => x with { Field = "Unknown" },
                        "opaque-id" => x with { Id = "Answer:opaque/Content|not-a-field" },
                        _ => x with { Text = new string('x', x.Length) }
                    }).ToArray() }
                };
                retained[rootIndex] = tool with { Payload = JsonSerializer.SerializeToElement(changed, JsonSerializerOptions.Web) };
                if (mode is "answer-metadata" or "answer-origin" or "field" or "opaque-id") expected = changed.Passages.ToArray();
                if (mode == "opaque-id") origins[0] = origin with { HistoricalSource = reference with { PassageId = expected.Single(x => x.Field == "Title").Id } };
            }
            if (mode is "identical-repeat" or "conflicting-return" or "conflicting-arguments") retained.Add(tool with
            {
                CallId = "data-only-repeat",
                Arguments = mode == "conflicting-arguments" ? JsonSerializer.SerializeToElement(new
                    { factId = fact.Id, passageStart = 0, passageCount = 15 }) : tool.Arguments,
                Payload = mode == "conflicting-return" ? JsonSerializer.SerializeToElement(root with { SourceId = Guid.NewGuid() }, JsonSerializerOptions.Web) : tool.Payload
            });
            var before = execution.UnadmittedResult.GetRawText();
            var opens = f.Opened.Count;
            var error = Record.Exception(() => TimelineFactGuidedReviewAdmission.RequireHistoricalOriginData(
                assessment.Target, fact, operation.Candidate, expected, retained, origins));
            Assert.Equal(opens, f.Opened.Count);
            Assert.Equal(before, execution.UnadmittedResult.GetRawText());
            Assert.Equal(5, parsed.InvalidationAssessments[1].TargetOrigins.Count);
            if (mode is "title" or "content" or "emoji" or "subspan" or "duplicate-order" or "second-root" or "identical-repeat" or "opaque-id") Assert.Null(error);
            else
            {
                var conflict = Assert.IsType<TimelineFactConflictException>(error);
                if (mode == "foreign-answer-origin") Assert.StartsWith("Invalid", conflict.Message);
            }
        });
    }

    /// <summary>Captures the review input used for the historical original admission cases.</summary>
    private static async Task<TimelineFactGuidedReviewInput> HistoricalOriginInputAsync(SourceFixture f)
    {
        await using var db = f.Open();
        var past = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 0,
            Title = "  Historical 😀 title  ", Content = new string('a', 255) + "😀 Past shared delivery. " + new string('b', 20) };
        db.Add(past);
        await db.SaveChangesAsync();
        var scope = f.Scope with { EntryId = past.Id };
        var revision = await db.Timelines.Select(x => x.FactRevision).SingleAsync();
        var service = new TimelineFactService(db);
        var proposal = await service.PrepareAsync(scope, f.Actor.Id, false, revision, new(
            [new("H2a first claim", "first", "Work", "Past shared delivery."), new("H2a second claim", "second", "Work", "Past shared delivery.")],
            [], [new("Historical question?", "  😀 actual historical answer. ")]));
        await service.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
        return await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, f.Actor.Id, false);
    }
    // End H2a historical origin DATA tests.

    // H2b: native-issued Historical TARGET origins; no installed or semantic authority.
    /// <summary>Scripts historical payload delivery followed by original-origin claims in the native result.</summary>
    private static Provider HistoricalOriginAdmissionProvider(IReadOnlyList<TimelineFactSearchHit> facts,
        string mode = "title", Guid? foreignRoot = null, Action<string>? authored = null)
    {
        Provider? provider = null;
        return provider = new Provider(turn =>
        {
            if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
            if (turn <= facts.Count + 1) return Message(Call(JsonSerializer.Serialize(new
                { factId = facts[turn - 2].Id, passageStart = 0, passageCount = 16 }), $"root-{turn - 2}", "read_historical_source"));
            var selected = mode == "second-root" ? 1 : 0;
            var fact = facts[selected];
            var roots = Enumerable.Range(0, facts.Count).Select(i => PacketPayload(provider!, $"root-{i}")
                .Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!).ToArray();
            var root = roots[selected];
            var title = root.Passages.First(x => x.Field == "Title");
            var body = root.Passages.First(x => x.Field == "Content" && x.Start > 0 && x.Text.Contains("😀", StringComparison.Ordinal));
            TimelineFactGuidedWireOrigin Origin(TimelineFactGuidedHistoricalPassage p) => new("Historical", null, null,
                p.Start, p.Length, p.Text, new(root.ReturnId, p.Id));
            var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var p = current.Passages.First(x => x.Field == "Title");
            var currentOrigin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
            var addition = new TimelineFactGuidedWireAddition(" H2b replacement 😀 ", "delivery", "Work", p.Text!, [currentOrigin, currentOrigin]);
            var origins = new[] { Origin(mode == "content" ? body : title) };
            var emoji = body.Text.IndexOf("😀", StringComparison.Ordinal);
            var subspan = Origin(body) with { Start = body.Start + emoji, Length = 2, Quote = "😀" };
            if (mode == "subspan") origins = [Origin(title) with
                { Start = title.Start + title.Text.IndexOf("😀", StringComparison.Ordinal), Length = 2, Quote = "😀" }];
            if (mode is "duplicate-order" or "trailing-invalid") origins = [Origin(title), Origin(body), subspan, Origin(title)];
            if (mode is "unretained" or "prior" or "sibling" or "cross-fact-root") origins[0] = origins[0] with
                { HistoricalSource = origins[0].HistoricalSource! with { ReturnId = mode == "cross-fact-root" ? roots[1].ReturnId : foreignRoot ?? Guid.NewGuid() } };
            if (mode == "foreign-answer-root") origins = [Origin(root.Passages.First(x => x.Field == "Answer")) with
                { HistoricalSource = new(roots[1].ReturnId, root.Passages.First(x => x.Field == "Answer").Id) }];
            if (mode == "trailing-invalid") origins[^1] = origins[^1] with
                { HistoricalSource = origins[^1].HistoricalSource! with { ReturnId = Guid.NewGuid() } };
            if (mode == "current-requester") origins = [currentOrigin];
            var target = new TimelineFactGuidedWireTarget("Historical", fact.Id, fact.SourceFingerprint, null, null);
            var assessment = new TimelineFactGuidedWireAssessment(target, 0, fact.Claim, title.Text, origins,
                addition.Text, addition.SourceQuote, "Contradiction", true, "same original scope", " H2b original explanation ");
            var assessments = new List<TimelineFactGuidedWireAssessment> { assessment,
                assessment with { InvalidatingAdditionIndex = 1, Relationship = "ExplicitSupersession" } };
            var invalidations = new List<TimelineFactGuidedWireInvalidation> { new(target, " second original reason ", 1), new(target, " first original reason ", 0) };
            if (mode == "invalid-alternative") assessments[1] = assessments[1] with
                { TargetOrigins = [origins[0] with { HistoricalSource = origins[0].HistoricalSource! with { ReturnId = Guid.NewGuid() } }] };
            if (mode == "fence")
            {
                // The late-fence recipe declares ONE Entry and the imported actual-answer target up front.
                for (var i = 1; i < facts.Count; i++)
                {
                    var other = new TimelineFactGuidedWireTarget("Historical", facts[i].Id, facts[i].SourceFingerprint, null, null);
                    var quote = roots[i].Passages.First(x => x.Field == (facts[i].SourceKind == "Entry" ? "Title" : "Answer")).Text;
                    assessments.Add(assessment with { Target = other, TargetClaim = facts[i].Claim, TargetQuote = quote,
                        TargetOrigins = facts[i].SourceKind == "Entry" ? [new("Historical", null, null,
                            roots[i].Passages[0].Start, roots[i].Passages[0].Length, roots[i].Passages[0].Text,
                            new(roots[i].ReturnId, roots[i].Passages[0].Id))] : [] });
                    invalidations.Add(new(other, " final original ", 0));
                }
            }
            var json = JsonSerializer.SerializeToNode(new TimelineFactGuidedReviewResult([addition, addition], invalidations,
                [new(" Unpublished H2b question? ", " original reason ")], assessments), TimelineFactGuidedReviewContract.Json)!;
            for (var i = 0; i < assessments.Count; i++)
                json["invalidationAssessments"]![i]!["targetOrigins"] = new JsonArray(assessments[i].TargetOrigins.Select(o =>
                    o.HistoricalSource is { } h ? (JsonNode?)JsonValue.Create(JsonSerializer.Serialize(new object[]
                        { h.ReturnId, h.PassageId, o.Start, o.Length, o.Quote })) : JsonSerializer.SerializeToNode(o, TimelineFactGuidedReviewContract.Json)).ToArray());
            var raw = json.ToJsonString(new() { WriteIndented = true });
            authored?.Invoke(raw);
            return new JsonObject { ["role"] = "assistant", ["content"] = raw };
        });
    }

    /// <summary>Authenticates original historical spans and preserves native values, duplicates, and ordering.</summary>
    [Theory]
    [InlineData("title")]
    [InlineData("content")]
    [InlineData("subspan")]
    [InlineData("duplicate-order")]
    [InlineData("alternatives")]
    [InlineData("second-root")]
    [InlineData("unretained")]
    [InlineData("prior")]
    [InlineData("sibling")]
    [InlineData("copied-execution")]
    [InlineData("swapped-execution")]
    [InlineData("cross-fact-root")]
    [InlineData("foreign-answer-root")]
    [InlineData("trailing-invalid")]
    [InlineData("invalid-alternative")]
    [InlineData("current-requester")]
    public async Task Historical_origin_admission_authenticates_originals_and_preserves_native_values(string mode)
    {
        using var f = await SourceFixture.CreateAsync();
        var input = await HistoricalOriginInputAsync(f);
        var facts = input.Original.Facts.Where(x => x.Claim.StartsWith("H2a ", StringComparison.Ordinal)).OrderBy(x => x.Claim).ToArray();
        var handle = f.Store.Register(input.Baseline);
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
        var catalogue = f.Store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!;
        var state = TimelineFactGuidedEffectiveState.Empty(new(handle.Id, input.Baseline, input.Original.Facts));
        var conversation = f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state);
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            async Task<TimelineFactGuidedExecution> Execute(TimelineFactGuidedToolConversation owner, Provider replies)
            {
                using var http = new HttpClient(replies);
                return await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", http, new(false)), new { data = "H2b authenticated historical origins" }, new());
            }
            TimelineFactGuidedExecution? foreign = null;
            if (mode is "prior" or "sibling" or "swapped-execution")
            {
                var priorHandle = mode == "prior" ? f.Store.Register(input.Baseline) : handle;
                using var priorOperation = mode == "prior"
                    ? f.Store.ReserveOperation(priorHandle, input.Baseline, 0, input.Baseline.CandidateIds[0])! : null;
                var otherOperation = priorOperation ?? operation;
                var priorCatalogue = mode == "prior" ? f.Store.IssueAnswerCatalogue(priorHandle, input.Baseline,
                    otherOperation.Version, otherOperation.Candidate, otherOperation)! : catalogue;
                var priorState = mode == "prior" ? TimelineFactGuidedEffectiveState.Empty(new(priorHandle.Id, input.Baseline, input.Original.Facts)) : state;
                using var otherProvider = HistoricalOriginAdmissionProvider(facts);
                foreign = await Execute(f.Conversation(input: input, handle: priorHandle, operation: otherOperation,
                    catalogue: priorCatalogue, state: priorState), otherProvider);
            }
            var absent = foreign?.RetainedEvidence.First(x => x.Tool == "read_historical_source").Payload
                .Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!.ReturnId;
            string? raw = null;
            using var provider = HistoricalOriginAdmissionProvider(facts, mode, absent, text => raw = text);
            var execution = await Execute(conversation, provider);
            var budget = f.ObservedBudget!;
            Assert.Equal(raw, execution.UnadmittedResult.GetRawText());
            var parsed = TimelineFactGuidedReviewContract.Parse(raw!);
            var rootA = PacketPayload(provider, "root-0").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            var rootB = PacketPayload(provider, "root-1").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            Assert.NotEqual(rootA.ReturnId, rootB.ReturnId);
            Assert.Equal(rootA.SourceId, rootB.SourceId);
            Assert.Equal(rootA.Passages.Select(x => x.Id), rootB.Passages.Select(x => x.Id));
            var chosen = parsed.InvalidationAssessments[0].TargetOrigins[0];
            if (mode == "second-root") Assert.Equal(rootB.ReturnId, chosen.HistoricalSource!.ReturnId);
            if (mode == "subspan")
            {
                var passage = rootA.Passages.Single(x => x.Id == chosen.HistoricalSource!.PassageId);
                Assert.Equal(rootA.ReturnId, chosen.HistoricalSource!.ReturnId);
                Assert.Equal("Title", passage.Field);
                Assert.Equal("😀", chosen.Quote);
                Assert.Equal(2, chosen.Length);
                Assert.Equal(passage.Start + passage.Text.IndexOf("😀", StringComparison.Ordinal), chosen.Start);
                Assert.Equal(chosen.Quote, passage.Text.Substring(chosen.Start - passage.Start, chosen.Length));
                Assert.True(chosen.Start > passage.Start);
                Assert.True(chosen.Start + chosen.Length < passage.Start + passage.Length);
            }
            if (mode == "duplicate-order") Assert.Equal(parsed.InvalidationAssessments[0].TargetOrigins[0], parsed.InvalidationAssessments[0].TargetOrigins[^1]);
            if (mode is "unretained" or "prior" or "sibling") Assert.DoesNotContain(execution.RetainedEvidence,
                x => x.Tool == "read_historical_source" && x.Payload.GetProperty("returnId").GetGuid() == chosen.HistoricalSource!.ReturnId);
            var sends = provider.Requests.Count;
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline));
            var supplied = mode == "copied-execution" ? execution with { } : mode == "swapped-execution" ? foreign! : execution;
            Task<TimelineFactGuidedResponse> Issue() => conversation.IssueHistoricalResponseAsync(supplied, input, handle,
                operation, state, f.Caller, f.Store, catalogue);
            var opened = f.Opened.Count;
            var valid = mode is "title" or "content" or "subspan" or "duplicate-order" or "alternatives" or "second-root";
            if (!valid)
            {
                var error = Assert.IsType<TimelineFactConflictException>(await Record.ExceptionAsync(Issue));
                if (mode == "current-requester") Assert.StartsWith("Unsupported", error.Message);
                else if (mode is "copied-execution" or "swapped-execution")
                {
                    Assert.Equal("Invalid guided virtual-proof conversation.", error.Message);
                    Assert.Equal(opened, f.Opened.Count); // EXACT owner rejects before source acquisition/comparison.
                }
                else Assert.StartsWith("Invalid original guided provenance", error.Message);
                if (mode == "current-requester") Assert.Equal(opened + 2, f.Opened.Count); // Preserve EARLY unsupported gate.
                Assert.Same(error, conversation.Failure);
                Assert.Same(error, await Record.ExceptionAsync(Issue));
            }
            else
            {
                var response = await Issue();
                Assert.Equal(raw, response.ParsedResponse.GetRawText());
                Assert.Equal(new[] { response.Outputs[1].Id, response.Outputs[0].Id }, response.Intents.Select(x => x.Cause));
                Assert.Equal(2, response.Outputs.Select(x => x.Id).Distinct().Count());
                foreach (var intent in response.Intents)
                {
                    var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                    Assert.Equal(1 - intent.Id.LocalIndex, native.AssessmentIndex);
                    Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                    Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                    Assert.Equal(parsed.InvalidationAssessments[native.AssessmentIndex].TargetOrigins, native.Assessment.TargetOrigins);
                    Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)native.Assessment.TargetOrigins).Clear());
                }
                Assert.Same(response, await Issue());
                Assert.Same(response, await Issue());
                var active = response.Outputs.Select(x => x.Id).ToArray();
                var next = state.Prepare(state.Anchor, state.Identity, [response], active, [response.Intents[0].Id]).Next;
                var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
                Assert.Equal(state.ActiveHistory, withdrawn.ActiveHistory);
                var reselected = withdrawn.Prepare(withdrawn.Anchor, withdrawn.Identity, [], [response.Outputs[0].Id], [response.Intents[1].Id]).Next;
                Assert.Equal(response.Intents[1], Assert.Single(reselected.SelectedIntents));
                var pureOpens = f.Opened.Count;
                var delivery = new TimelineFactGuidedContextDelivery(state.Anchor);
                foreach (var output in response.Outputs)
                {
                    var reference = new TimelineFactGuidedReference.Virtual(output.Id);
                    var proof = Assert.IsType<TimelineFactGuidedContext.VirtualProof>(TimelineFactGuidedContextResolver.Resolve(withdrawn, state.Anchor, reference));
                    Assert.Same(response, proof.OriginalResponse);
                    var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                    Assert.Equal(raw, full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                    Assert.Equal(full.ReturnId, Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload.PreviousSuccessfulReturnId);
                }
                Assert.Equal(pureOpens, f.Opened.Count);
                Assert.Single(response.ParsedResponse.GetProperty("questions").EnumerateArray());
            }
            Assert.Equal(4, sends);
            Assert.Equal(sends, provider.Requests.Count);
            Assert.Equal(sends, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Introduces the selected fixture drift between historical delivery and final admission.</summary>
    private static async Task HistoricalOriginAdmissionChangeAsync(SourceFixture f, TimelineFactSearchHit fact, string change)
    {
        if (change == "actual-answer") { await f.ChangeAsync("historical-actual-answer"); return; }
        // Reuse the unchanged fixture's explicit unguarded drift seam, never an execution-owned context.
        await using var db = (DbContext)typeof(SourceFixture).GetMethod("Raw",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(f, [false])!;
        (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == fact.EntryId)).Content += " H2b drift";
        await db.SaveChangesAsync();
    }

    /// <summary>Rejects historical origin admission or publication when the final context observes source or answer drift.</summary>
    [Theory]
    [InlineData(false, false, "source")]
    [InlineData(false, true, "source")]
    [InlineData(true, false, "source")]
    [InlineData(true, true, "source")]
    [InlineData(false, false, "actual-answer")]
    [InlineData(false, true, "actual-answer")]
    [InlineData(true, false, "actual-answer")]
    [InlineData(true, true, "actual-answer")]
    public async Task Historical_origin_admission_final_owned_context_rejects_drift(bool cached, bool publication, string change)
    {
        using var f = await SourceFixture.CreateAsync(historicalRecipe: "imported");
        var input = await HistoricalOriginInputAsync(f);
        var facts = input.Original.Facts.Where(x => x.Claim.StartsWith("H2a ", StringComparison.Ordinal)).OrderBy(x => x.Claim).Take(1)
            .Concat(input.Original.Facts.Where(x => x.SourceKind == "Clarification")).ToArray();
        Assert.Equal(2, facts.Length);
        Assert.Equal("Entry", facts[0].SourceKind);
        Assert.Equal("Clarification", facts[1].SourceKind);
        var handle = f.Store.Register(input.Baseline);
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
        var catalogue = f.Store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!;
        var state = TimelineFactGuidedEffectiveState.Empty(new(handle.Id, input.Baseline, input.Original.Facts));
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            async Task<(TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution)> Execute()
            {
                var owner = f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state);
                string? raw = null;
                using var provider = HistoricalOriginAdmissionProvider(facts, "fence", authored: text => raw = text);
                using var http = new HttpClient(provider);
                var result = await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", http, new(false)), new { data = "H2b same-recipe final context" }, new());
                Assert.Equal(4, provider.Requests.Count);
                Assert.Equal(raw, result.UnadmittedResult.GetRawText());
                var parsed = TimelineFactGuidedReviewContract.Parse(raw!);
                Assert.Equal(facts.Select(x => (Guid?)x.Id), parsed.InvalidationAssessments.Select(x => x.Target.FactId).Distinct());
                Assert.NotEmpty(parsed.InvalidationAssessments[0].TargetOrigins);
                Assert.Equal(3, result.RetainedEvidence.Count);
                for (var i = 0; i < facts.Length; i++)
                {
                    var packet = PacketPayload(provider, $"root-{i}");
                    var retained = result.RetainedEvidence.Single(x => x.Tool == "read_historical_source"
                        && x.Payload.GetProperty("factId").GetProperty("value").GetGuid() == facts[i].Id);
                    Assert.True(JsonElement.DeepEquals(packet, retained.Payload));
                }
                return (owner, result);
            }
            Task<TimelineFactGuidedResponse> Issue((TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution) run)
                => run.Owner.IssueHistoricalResponseAsync(run.Execution, input, handle, operation, state, f.Caller, f.Store, catalogue);
            var control = await Execute();
            var beforeAdmission = f.Opened.Count;
            var proof = await TimelineFactGuidedReviewAdmission.AdmitHistoricalAsync(control.Owner, control.Execution, input,
                handle, operation, state, f.Caller, f.Store, catalogue, f.Open);
            var admissionOpens = f.Opened.Count - beforeAdmission;
            var beforeCold = f.Opened.Count;
            var stable = await Issue(control);
            var coldOpens = f.Opened.Count - beforeCold;
            var beforeCached = f.Opened.Count;
            Assert.Same(stable, await Issue(control));
            var cachedOpens = f.Opened.Count - beforeCached;
            Assert.Equal(2 * admissionOpens + 2, coldOpens);
            Assert.Equal(admissionOpens + 2, cachedOpens);
            Assert.Equal(3, proof.OriginalEvidence.GetProperty("Historical").GetArrayLength());
            Assert.True(JsonElement.DeepEquals(control.Execution.UnadmittedResult, proof.Response));
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(control.Execution.RetainedEvidence), proof.RetainedEvidence));
            Assert.Equal(facts.Select(x => x.Id), proof.OriginalEvidence.GetProperty("Historical").EnumerateArray()
                .Select(x => x.GetProperty("Fact").GetProperty("Id").GetGuid()).Distinct());
            Console.WriteLine($"H2b clean cached={cached} publication={publication} change={change} controlAdmission={admissionOpens} "
                + $"controlCold={coldOpens} controlCached={cachedOpens}");
            var run = await Execute();
            var budget = f.ObservedBudget!;
            var cachedResponse = cached ? await Issue(run) : null;
            var original = run.Execution.UnadmittedResult.GetRawText();
            var stableJson = cachedResponse?.ParsedResponse.GetRawText();
            var stableIds = cachedResponse?.Outputs.Select(x => x.Id).ToArray();
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline));
            var opened = f.Opened.Count;
            var boundary = (cached ? cachedOpens : coldOpens) - (publication ? 0 : 1);
            var targetOpen = opened + boundary;
            var firedAt = 0;
            f.OnOpen = count =>
            {
                if (count != targetOpen) return;
                firedAt = count;
                f.OnOpen = null;
                HistoricalOriginAdmissionChangeAsync(f, facts[0], change).GetAwaiter().GetResult();
                expectedRows = f.Image();
            };
            var error = await Record.ExceptionAsync(() => Issue(run));
            f.OnOpen = null;
            // A prior rejection is NOT fence evidence: require the exact measured hook to have FIRED first.
            Assert.Equal(targetOpen, firedAt);
            Assert.NotNull(expectedRows);
            Console.WriteLine($"H2b cached={cached} publication={publication} change={change} controlAdmission={admissionOpens} "
                + $"controlCold={coldOpens} controlCached={cachedOpens} injectedFIRED={firedAt - opened} opens={f.Opened.Count - opened}");
            Assert.IsType<TimelineFactConflictException>(error);
            Assert.Equal(targetOpen + 2, f.Opened.Count); // Drift + Image only; no unchecked execution open afterward.
            Assert.Same(error, run.Owner.Failure);
            Assert.Same(error, await Record.ExceptionAsync(() => Issue(run)));
            Assert.Same(error, await Record.ExceptionAsync(() => run.Owner.RequireIssuedCompletionAsync(run.Execution,
                input, handle, operation, state, f.Caller)));
            Assert.Equal(original, run.Execution.UnadmittedResult.GetRawText());
            if (cachedResponse is not null)
            {
                Assert.Equal(stableJson, cachedResponse.ParsedResponse.GetRawText());
                Assert.Equal(stableIds, cachedResponse.Outputs.Select(x => x.Id));
            }
            Assert.Equal(4, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }, () => expectedRows);
    }
    // End H2b authenticated Historical TARGET origin tests.

    // H3a: Answer origins authenticate structure, not G3 semantics or installed state.
    /// <summary>Captures the input used to compare original historical answer provenance.</summary>
    private static async Task<TimelineFactGuidedReviewInput> HistoricalAnswerInputAsync(SourceFixture f)
    {
        await using var db = f.Open();
        var past = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 0,
            Title = "Historical answer owner", Content = "Past delivery." };
        db.Add(past);
        await db.SaveChangesAsync();
        var scope = f.Scope with { EntryId = past.Id };
        var revision = await db.Timelines.Select(x => x.FactRevision).SingleAsync();
        var service = new TimelineFactService(db);
        var proposal = await service.PrepareAsync(scope, f.Actor.Id, false, revision, new(
            [new("H3a Entry claim", "delivery", "Work", past.Content)], [],
            [new(" Who \"owned\"?\r\n 🧭 ", "  😀 literal \"answer\"\r\n e\u0301. ")]));
        await service.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
        return await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, f.Actor.Id, false);
    }

    /// <summary>Scripts source turns and result origins for the selected historical answer case.</summary>
    private static Provider HistoricalAnswerProvider(IReadOnlyList<TimelineFactSearchHit> facts, string mode)
    {
        Provider? provider = null;
        return provider = new Provider(turn =>
        {
            if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
            if (turn <= facts.Count + 1) return Message(Call(JsonSerializer.Serialize(new
                { factId = facts[turn - 2].Id, passageStart = 0, passageCount = 16 }), $"answer-{turn - 2}", "read_historical_source"));
            var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var p = current.Passages.First(x => x.Field == "Title");
            var addition = new TimelineFactGuidedWireAddition("H3a replacement", "delivery", "Work", p.Text!,
                [new("Current", new(current.CandidateId, current.SourceFingerprint, p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!)]);
            var assessments = new List<TimelineFactGuidedWireAssessment>();
            var invalidations = new List<TimelineFactGuidedWireInvalidation>();
            for (var i = 0; i < facts.Count; i++)
            {
                var fact = facts[i];
                var root = PacketPayload(provider!, $"answer-{i}").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
                var answer = root.Passages.First(x => x.Field == "Answer");
                var target = new TimelineFactGuidedWireTarget("Historical", fact.Id, fact.SourceFingerprint, null, null);
                var origin = new TimelineFactGuidedWireOrigin("Historical", null, null, answer.Start, answer.Length,
                    answer.Text, new(root.ReturnId, answer.Id));
                var origins = new[] { origin };
                if (mode == "ordered-subspan") origins = [origin, origin with
                    { Start = answer.Start + answer.Text.IndexOf("😀", StringComparison.Ordinal), Length = 2, Quote = "😀" }, origin];
                if (mode == "root") origins[0] = origin with { HistoricalSource = origin.HistoricalSource! with { ReturnId = Guid.NewGuid() } };
                if (mode == "reference") origins[0] = origin with { HistoricalSource = origin.HistoricalSource! with { PassageId = answer.Id + "?" } };
                if (mode == "literal") origins[0] = origin with { Quote = new string('x', origin.Length) };
                if (mode is "surrogate-start" or "surrogate-end") origins[0] = origin with
                    { Start = answer.Start + answer.Text.IndexOf("😀", StringComparison.Ordinal) + (mode == "surrogate-start" ? 1 : 0),
                        Length = 1, Quote = "x" }; // Lone surrogate strings cannot cross the strict wire codec.
                if (mode == "fence" && fact.SourceKind == "Clarification") origins = [];
                var quote = root.Passages.First(x => x.Field == (fact.SourceKind == "Entry" ? "Title" : "Answer")).Text;
                var assessment = new TimelineFactGuidedWireAssessment(target, 0, fact.Claim, quote, origins,
                    addition.Text, addition.SourceQuote, "Contradiction", true, "same scope", "H3a original explanation");
                assessments.Add(assessment);
                invalidations.Add(new(target, "first reason", 0));
                if (i != 0) continue;
                assessments.Add(assessment with { InvalidatingAdditionIndex = 1,
                    TargetOrigins = mode == "trailing-alternative" ? [origin, origin with
                        { HistoricalSource = origin.HistoricalSource! with { ReturnId = Guid.NewGuid() } }] : origins });
                invalidations.Insert(0, new(target, "competing reason", 1));
            }
            var json = JsonSerializer.SerializeToNode(new TimelineFactGuidedReviewResult([addition, addition], invalidations,
                [new("Unpublished H3a question?", "original reason")], assessments), TimelineFactGuidedReviewContract.Json)!;
            for (var i = 0; i < assessments.Count; i++)
                json["invalidationAssessments"]![i]!["targetOrigins"] = new JsonArray(assessments[i].TargetOrigins.Select(o =>
                    (JsonNode?)JsonValue.Create(JsonSerializer.Serialize(new object[]
                        { o.HistoricalSource!.ReturnId, o.HistoricalSource.PassageId, o.Start, o.Length, o.Quote }))).ToArray());
            return new JsonObject { ["role"] = "assistant", ["content"] = json.ToJsonString(new() { WriteIndented = true }) };
        });
    }

    /// <summary>Checks that native historical answer evidence preserves whole answers and exact original subspans.</summary>
    [Theory]
    [InlineData("whole")]
    [InlineData("ordered-subspan")]
    [InlineData("root")]
    [InlineData("reference")]
    [InlineData("literal")]
    [InlineData("surrogate-start")]
    [InlineData("surrogate-end")]
    [InlineData("trailing-alternative")]
    public async Task Historical_origin_answer_native_preserves_originals(string mode)
    {
        using var f = await SourceFixture.CreateAsync();
        var input = await HistoricalAnswerInputAsync(f);
        var facts = input.Original.Facts.Where(x => x.Claim == "H3a Entry claim").ToArray();
        var handle = f.Store.Register(input.Baseline);
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
        var catalogue = f.Store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!;
        var state = TimelineFactGuidedEffectiveState.Empty(new(handle.Id, input.Baseline, input.Original.Facts));
        var owner = f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state);
        await f.ReadOnlyAsync(async () =>
        {
            using var provider = HistoricalAnswerProvider(facts, mode);
            using var http = new HttpClient(provider);
            var execution = await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "H3a authentic Answer" }, new());
            var raw = execution.UnadmittedResult.GetRawText();
            var parsed = TimelineFactGuidedReviewContract.Parse(raw);
            var root = PacketPayload(provider, "answer-0").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            var answer = root.Passages.First(x => x.Field == "Answer");
            Assert.Equal("Review", answer.AnswerOrigin!.Namespace);
            Assert.Equal(facts[0].CreationReviewId, answer.AnswerOrigin.ReviewId);
            Assert.Equal(" Who \"owned\"?\r\n 🧭 ", answer.AnswerOrigin.Question);
            Assert.Equal("  😀 literal \"answer\"\r\n e\u0301. ", answer.Text);
            if (mode is "surrogate-start" or "surrogate-end")
            {
                var assessment = parsed.InvalidationAssessments[0];
                var origin = assessment.TargetOrigins[0];
                var opens = f.Opened.Count;
                // Typed DATA only: exact half-surrogate literals must fail without any wire normalization.
                Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewAdmission.RequireHistoricalOriginData(
                    assessment.Target, facts[0], operation.Candidate, root.Passages, execution.RetainedEvidence,
                    [origin with { Quote = answer.Text.Substring(origin.Start - answer.Start, 1) }]));
                Assert.Equal(opens, f.Opened.Count);
            }
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline));
            Task<TimelineFactGuidedResponse> Issue() => owner.IssueHistoricalResponseAsync(execution, input, handle,
                operation, state, f.Caller, f.Store, catalogue);
            if (mode is not ("whole" or "ordered-subspan"))
            {
                var error = Assert.IsType<TimelineFactConflictException>(await Record.ExceptionAsync(Issue));
                Assert.StartsWith("Invalid original guided provenance", error.Message);
                Assert.Same(error, owner.Failure);
                Assert.Same(error, await Record.ExceptionAsync(Issue));
            }
            else
            {
                var response = await Issue();
                Assert.Same(response, await Issue());
                Assert.Equal(raw, response.ParsedResponse.GetRawText());
                Assert.Equal(new[] { response.Outputs[1].Id, response.Outputs[0].Id }, response.Intents.Select(x => x.Cause));
                foreach (var intent in response.Intents)
                {
                    var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                    Assert.Equal(1 - intent.Id.LocalIndex, native.AssessmentIndex);
                    Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                    Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)native.Assessment.TargetOrigins).Clear());
                }
                var next = state.Prepare(state.Anchor, state.Identity, [response], response.Outputs.Select(x => x.Id), [response.Intents[0].Id]).Next;
                var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
                var opens = f.Opened.Count;
                foreach (var output in response.Outputs)
                {
                    var reference = new TimelineFactGuidedReference.Virtual(output.Id);
                    var proof = Assert.IsType<TimelineFactGuidedContext.VirtualProof>(TimelineFactGuidedContextResolver.Resolve(withdrawn, state.Anchor, reference));
                    Assert.Same(response, proof.OriginalResponse);
                    var delivery = new TimelineFactGuidedContextDelivery(state.Anchor);
                    var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                    Assert.Equal(raw, full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                }
                Assert.Equal(opens, f.Opened.Count);
                if (mode == "ordered-subspan")
                {
                    var origins = parsed.InvalidationAssessments[0].TargetOrigins;
                    Assert.Equal(origins[0], origins[2]);
                    Assert.Equal("😀", origins[1].Quote);
                    Assert.Equal(2, origins[1].Length);
                    Assert.True(origins[1].Start > origins[0].Start);
                    Assert.True(origins[1].Start + origins[1].Length < origins[0].Start + origins[0].Length);
                }
            }
            Assert.Equal(raw, execution.UnadmittedResult.GetRawText());
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline)));
            Assert.Equal(3, provider.Requests.Count);
        });
    }

    /// <summary>Reads the indexed original question from the historical fact's evidence.</summary>
    private static async Task<TimelineFactQuestion> OriginalHistoricalQuestionAsync(SourceFixture f, TimelineFactSearchHit fact, int index)
    {
        if (f.HistoricalGenerationId is not Guid generation || fact.CreationReviewId != generation)
            return JsonSerializer.Deserialize<TimelineFactQuestion[]>(fact.ClarificationEvidence)![index];
        await using var db = f.Open();
        var source = await db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == fact.EntryId);
        var (snapshot, additions) = await db.ReadReconciliationEvidenceAsync(source, generation);
        Assert.Equal("", fact.ClarificationEvidence);
        Assert.Equal("Generated", (await db.TimelineFactProposals.AsNoTracking().SingleAsync(x => x.Id == generation)).Status);
        Assert.Equal(fact.Id, Assert.Single(additions, x => x.Id == fact.Id).Id);
        var actual = snapshot!.Input.Answers[index];
        Assert.Equal(f.HistoricalAnswerId, actual.Id);
        return new(actual.Question, actual.Answer, generation, actual.Id);
    }

    /// <summary>Compares historical answer producer metadata without claiming that structural data authorizes issuance.</summary>
    [Theory]
    [InlineData("imported")]
    [InlineData("question")]
    [InlineData("index")]
    [InlineData("namespace")]
    [InlineData("entry")]
    [InlineData("review")]
    [InlineData("generation")]
    [InlineData("answer")]
    [InlineData("reference")]
    [InlineData("null-origin")]
    [InlineData("paired-equal")]
    [InlineData("negative-index-equal")]
    public async Task Historical_origin_answer_data_compares_producer_metadata_without_issuer_claim(string mode)
    {
        using var f = await SourceFixture.CreateAsync(historicalRecipe: mode == "imported" ? "imported" : null);
        var input = mode == "imported" ? f.Input : await HistoricalAnswerInputAsync(f);
        var fact = input.Original.Facts.Single(x => mode == "imported" ? x.SourceKind == "Clarification" : x.Claim == "H3a Entry claim");
        var handle = f.Store.Register(input.Baseline);
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
        var catalogue = f.Store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!;
        var state = TimelineFactGuidedEffectiveState.Empty(new(handle.Id, input.Baseline, input.Original.Facts));
        var owner = f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state);
        await f.ReadOnlyAsync(async () =>
        {
            using var provider = HistoricalAnswerProvider([fact], "whole");
            using var http = new HttpClient(provider);
            var execution = await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "H3a data, not issuer proof" }, new());
            var raw = execution.UnadmittedResult.GetRawText();
            var assessment = TimelineFactGuidedReviewContract.Parse(raw).InvalidationAssessments[0];
            var retained = execution.RetainedEvidence.ToArray();
            var index = Array.FindIndex(retained, x => x.Tool == "read_historical_source");
            var tool = retained[index];
            var root = tool.Payload.Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            var expected = root.Passages.ToArray();
            var answer = expected.First(x => x.Field == "Answer");
            var question = await OriginalHistoricalQuestionAsync(f, fact, answer.AnswerOrigin!.QuestionIndex);
            Assert.Equal(new TimelineFactGuidedHistoricalAnswerOrigin(mode == "imported" ? "ImportedExtraction" : "Review",
                fact.EntryId, mode == "imported" ? null : fact.CreationReviewId, question.ExtractionGenerationId, question.ExtractionAnswerId,
                answer.AnswerOrigin.QuestionIndex, question.Question), answer.AnswerOrigin);
            Assert.Equal(question.Answer, answer.Text); // ACTUAL answer, not the rendered question prefix.
            var opens = f.Opened.Count;
            TimelineFactGuidedReviewAdmission.RequireHistoricalCoverage(fact, operation.Candidate, expected, retained, 16);
            void Compare() => TimelineFactGuidedReviewAdmission.RequireHistoricalOriginData(assessment.Target, fact,
                operation.Candidate, expected, retained, assessment.TargetOrigins);
            Compare();
            if (mode == "imported")
            {
                Assert.Null(answer.AnswerOrigin.ReviewId); // A Generated proposal is not an Accepted review.
                Assert.Equal(f.HistoricalGenerationId, answer.AnswerOrigin.ExtractionGenerationId);
                Assert.Equal(f.HistoricalAnswerId, answer.AnswerOrigin.ExtractionAnswerId);
                // H3b: the unchanged genuine Imported execution now admits its complete originals.
                var proof = await TimelineFactGuidedReviewAdmission.AdmitHistoricalAsync(
                    owner, execution, input, handle, operation, state, f.Caller, f.Store, catalogue, f.Open);
                Assert.Equal(raw, proof.Response.GetRawText());
                Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(execution.RetainedEvidence), proof.RetainedEvidence));
                Assert.All(proof.OriginalEvidence.GetProperty("Historical").EnumerateArray(), original =>
                {
                    Assert.Equal(fact.Id, original.GetProperty("Fact").GetProperty("Id").GetGuid());
                    Assert.Equal(root.Passages, original.GetProperty("Passages").Deserialize<TimelineFactGuidedHistoricalPassage[]>()!);
                });
                var response = await owner.IssueHistoricalResponseAsync(execution, input, handle, operation, state, f.Caller, f.Store, catalogue);
                Assert.Same(response, await owner.IssueHistoricalResponseAsync(execution, input, handle, operation, state, f.Caller, f.Store, catalogue));
                Assert.Equal(raw, response.ParsedResponse.GetRawText());
                var parsed = TimelineFactGuidedReviewContract.Parse(raw);
                foreach (var intent in response.Intents)
                {
                    var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                    Assert.Equal(1 - intent.Id.LocalIndex, native.AssessmentIndex);
                    Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                    Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                }
            }
            else
            {
                var origin = answer.AnswerOrigin;
                var changed = mode switch
                {
                    "reference" => answer with { AnswerReference = answer.AnswerReference + "?" },
                    "null-origin" => answer with { AnswerOrigin = null },
                    _ => answer with { AnswerOrigin = mode switch
                    {
                        "question" => origin with { Question = origin.Question + "?" },
                        "index" => origin with { QuestionIndex = origin.QuestionIndex + 1 },
                        "namespace" => origin with { Namespace = "Unknown" },
                        "entry" => origin with { EntryId = Guid.NewGuid() },
                        "review" => origin with { ReviewId = Guid.NewGuid() },
                        "generation" or "paired-equal" => origin with { ExtractionGenerationId = Guid.NewGuid() },
                        "answer" => origin with { ExtractionAnswerId = Guid.NewGuid() },
                        _ => origin with { QuestionIndex = -1 }
                    } }
                };
                var packet = root with { Passages = root.Passages.Select(x => x.Id == answer.Id ? changed : x).ToArray() };
                retained[index] = tool with { Payload = JsonSerializer.SerializeToElement(packet, JsonSerializerOptions.Web) };
                // Deliberately forged equal DATA exercises local structure, never issued-execution authority.
                if (mode is "namespace" or "entry" or "review" or "paired-equal" or "negative-index-equal") expected = packet.Passages.ToArray();
                Assert.StartsWith("Invalid", Assert.Throws<TimelineFactConflictException>(Compare).Message);
                Assert.Equal(opens, f.Opened.Count);
            }
            Assert.Equal(raw, execution.UnadmittedResult.GetRawText());
            Assert.Equal(3, provider.Requests.Count);
        });
    }

    /// <summary>Locates the final owned read and verifies historical answer drift is rejected on fresh and cached paths.</summary>
    [Theory]
    [InlineData(false, false, "source")]
    [InlineData(false, true, "source")]
    [InlineData(true, false, "source")]
    [InlineData(true, true, "source")]
    [InlineData(false, false, "actual-answer")]
    [InlineData(false, true, "actual-answer")]
    [InlineData(true, false, "actual-answer")]
    [InlineData(true, true, "actual-answer")]
    public async Task Historical_origin_answer_final_owned_context_measures_and_fires(bool cached, bool publication, string change)
    {
        using var f = await SourceFixture.CreateAsync(historicalRecipe: "imported");
        var input = await HistoricalAnswerInputAsync(f);
        // Declare only the two targets UP FRONT; the imported root authenticates actual-answer drift.
        var facts = new[] { input.Original.Facts.Single(x => x.Claim == "H3a Entry claim"),
            input.Original.Facts.Single(x => x.SourceKind == "Clarification") };
        var handle = f.Store.Register(input.Baseline);
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
        var catalogue = f.Store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!;
        var state = TimelineFactGuidedEffectiveState.Empty(new(handle.Id, input.Baseline, input.Original.Facts));
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            async Task<(TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution)> Execute()
            {
                var owner = f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state);
                using var provider = HistoricalAnswerProvider(facts, "fence");
                using var http = new HttpClient(provider);
                var execution = await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", http, new(false)), new { data = "H3a measured final context" }, new());
                Assert.Equal(4, provider.Requests.Count);
                Assert.Equal(3, execution.RetainedEvidence.Count);
                for (var i = 0; i < facts.Length; i++) Assert.True(JsonElement.DeepEquals(PacketPayload(provider, $"answer-{i}"),
                    execution.RetainedEvidence.Single(x => x.Tool == "read_historical_source"
                        && x.Payload.GetProperty("factId").GetProperty("value").GetGuid() == facts[i].Id).Payload));
                return (owner, execution);
            }
            Task<TimelineFactGuidedResponse> Issue((TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution) run)
                => run.Owner.IssueHistoricalResponseAsync(run.Execution, input, handle, operation, state, f.Caller, f.Store, catalogue);
            var control = await Execute();
            var opened = f.Opened.Count;
            await TimelineFactGuidedReviewAdmission.AdmitHistoricalAsync(control.Owner, control.Execution, input,
                handle, operation, state, f.Caller, f.Store, catalogue, f.Open);
            var admissionOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            var stable = await Issue(control);
            var coldOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            Assert.Same(stable, await Issue(control));
            var cachedOpens = f.Opened.Count - opened;
            Assert.Equal(2 * admissionOpens + 2, coldOpens);
            Assert.Equal(admissionOpens + 2, cachedOpens);
            var run = await Execute();
            var prior = cached ? await Issue(run) : null;
            var priorJson = prior?.ParsedResponse.GetRawText();
            var ids = prior?.Outputs.Select(x => x.Id).ToArray();
            var raw = run.Execution.UnadmittedResult.GetRawText();
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline));
            opened = f.Opened.Count;
            var boundary = (cached ? cachedOpens : coldOpens) - (publication ? 0 : 1);
            var firedAt = 0;
            f.OnOpen = count =>
            {
                if (count != opened + boundary) return;
                firedAt = count;
                f.OnOpen = null;
                HistoricalOriginAdmissionChangeAsync(f, facts[0], change).GetAwaiter().GetResult();
                expectedRows = f.Image();
            };
            var error = await Record.ExceptionAsync(() => Issue(run));
            f.OnOpen = null;
            Assert.Equal(opened + boundary, firedAt);
            Assert.NotNull(expectedRows);
            Console.WriteLine($"H3a cached={cached} publication={publication} change={change} controlAdmission={admissionOpens} "
                + $"controlCold={coldOpens} controlCached={cachedOpens} injectedFIRED={firedAt - opened} opens={f.Opened.Count - opened}");
            Assert.IsType<TimelineFactConflictException>(error);
            Assert.Equal(firedAt + 2, f.Opened.Count);
            Assert.Same(error, run.Owner.Failure);
            Assert.Same(error, await Record.ExceptionAsync(() => Issue(run)));
            Assert.Same(error, await Record.ExceptionAsync(() => run.Owner.RequireIssuedCompletionAsync(run.Execution,
                input, handle, operation, state, f.Caller)));
            Assert.Equal(raw, run.Execution.UnadmittedResult.GetRawText());
            if (prior is not null)
            {
                Assert.Equal(priorJson, prior.ParsedResponse.GetRawText());
                Assert.Equal(ids, prior.Outputs.Select(x => x.Id));
            }
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }, () => expectedRows);
    }
    // End H3a Answer origin tests.

    // H3b Clarification origins: structural provenance only; the fact quote remains ACTUAL Answer.
    /// <summary>Scripts clarification-backed historical origin results for the selected field and provenance case.</summary>
    private static Provider HistoricalClarificationProvider(TimelineFactSearchHit fact, string field, string mode,
        Guid? foreignRoot = null, Action<string>? authored = null)
    {
        Provider? provider = null;
        return provider = new Provider(turn =>
        {
            if (turn == 1) return Message(Call("{}", "current", "read_current_source"));
            if (turn == 2) return Message(Call(JsonSerializer.Serialize(new
                { factId = fact.Id, passageStart = 0, passageCount = 16 }), "original", "read_historical_source"));
            var current = PacketPayload(provider!, "current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var p = current.Passages.First(x => x.Field == "Title");
            var addition = new TimelineFactGuidedWireAddition("H3b replacement", "delivery", "Work", p.Text!,
                [new("Current", new(current.CandidateId, current.SourceFingerprint, p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!)]);
            var root = PacketPayload(provider!, "original").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            var passage = root.Passages.First(x => x.Field == field);
            var answer = root.Passages.First(x => x.Field == "Answer");
            var target = new TimelineFactGuidedWireTarget("Historical", fact.Id, fact.SourceFingerprint, null, null);
            var origin = new TimelineFactGuidedWireOrigin("Historical", null, null, passage.Start, passage.Length,
                passage.Text, new(root.ReturnId, passage.Id));
            if (mode is "root" or "foreign-root") origin = origin with
                { HistoricalSource = origin.HistoricalSource! with { ReturnId = foreignRoot ?? Guid.NewGuid() } };
            if (mode == "reference") origin = origin with { HistoricalSource = origin.HistoricalSource! with { PassageId = answer.AnswerReference! } };
            if (mode == "literal") origin = origin with { Quote = new string('x', origin.Length) };
            TimelineFactGuidedWireOrigin[] origins = mode == "ordered-subspan" ? [origin, origin with
                { Start = passage.Start + passage.Text.IndexOf("😀", StringComparison.Ordinal), Length = 2, Quote = "😀" }, origin] : [origin];
            var quote = mode == "quote-title" ? root.Passages.First(x => x.Field == "Title").Text
                : mode == "quote-prefix" ? $"Question: {answer.AnswerOrigin!.Question}\nAnswer: {answer.Text}" : answer.Text;
            var assessment = new TimelineFactGuidedWireAssessment(target, 0, fact.Claim, quote, origins,
                addition.Text, addition.SourceQuote, "Contradiction", true, "same scope", "H3b original explanation");
            var alternative = assessment with { InvalidatingAdditionIndex = 1, TargetOrigins = mode == "trailing-alternative"
                ? [origin, origin with { HistoricalSource = origin.HistoricalSource! with { ReturnId = Guid.NewGuid() } }] : origins };
            var assessments = new[] { assessment, alternative };
            var json = JsonSerializer.SerializeToNode(new TimelineFactGuidedReviewResult([addition, addition],
                [new(target, "competing reason", 1), new(target, "first reason", 0)],
                [new("Unpublished H3b question?", "original reason")], assessments), TimelineFactGuidedReviewContract.Json)!;
            for (var i = 0; i < assessments.Length; i++)
                json["invalidationAssessments"]![i]!["targetOrigins"] = new JsonArray(assessments[i].TargetOrigins.Select(o =>
                    (JsonNode?)JsonValue.Create(JsonSerializer.Serialize(new object[]
                        { o.HistoricalSource!.ReturnId, o.HistoricalSource.PassageId, o.Start, o.Length, o.Quote }))).ToArray());
            var raw = json.ToJsonString(new() { WriteIndented = true });
            authored?.Invoke(raw);
            return new JsonObject { ["role"] = "assistant", ["content"] = raw };
        });
    }

    /// <summary>Captures historical clarification data used to exercise literal Unicode boundaries.</summary>
    private static async Task<TimelineFactGuidedReviewInput> HistoricalClarificationUnicodeInputAsync(SourceFixture f)
    {
        await using var db = f.Open();
        var past = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 0,
            Title = "Historical 😀 owner", Content = "Past delivery." };
        db.Add(past);
        await db.SaveChangesAsync();
        var revision = await db.Timelines.Select(x => x.FactRevision).SingleAsync();
        var service = new TimelineFactService(db);
        var scope = f.Scope with { EntryId = past.Id };
        var proposal = await service.PrepareAsync(scope, f.Actor.Id, false, revision, new(
            [new("H3b Unicode claim", "delivery", "Work", "  😀 literal \"answer\"\r\n e\u0301. ", "Clarification")], [],
            [new(" Who \"owned\"?\r\n 🧭 ", "  😀 literal \"answer\"\r\n e\u0301. ")]));
        await service.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
        return await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Scope, f.Actor.Id, false);
    }

    /// <summary>Checks that native clarification-backed origins retain the exact original literals and attribution.</summary>
    [Theory]
    [InlineData("clarification", "Title", "whole")]
    [InlineData("clarification", "Content", "whole")]
    [InlineData("clarification", "Answer", "whole")]
    [InlineData("imported", "Title", "whole")]
    [InlineData("imported", "Content", "whole")]
    [InlineData("imported", "Answer", "whole")]
    [InlineData("unicode", "Answer", "ordered-subspan")]
    [InlineData("imported", "Answer", "root")]
    [InlineData("imported", "Answer", "reference")]
    [InlineData("imported", "Answer", "literal")]
    [InlineData("imported", "Answer", "trailing-alternative")]
    [InlineData("imported", "Answer", "quote-title")]
    [InlineData("imported", "Answer", "quote-prefix")]
    [InlineData("imported", "Answer", "copied-execution")]
    [InlineData("imported", "Answer", "swapped-execution")]
    [InlineData("imported", "Answer", "foreign-root")]
    public async Task Historical_origin_clarification_native_preserves_originals(string recipe, string field, string mode)
    {
        using var f = await SourceFixture.CreateAsync(historicalRecipe: recipe == "unicode" ? "clarification" : recipe);
        var input = recipe == "unicode" ? await HistoricalClarificationUnicodeInputAsync(f) : f.Input;
        var fact = input.Original.Facts.Single(x => recipe == "unicode" ? x.Claim == "H3b Unicode claim" : x.SourceKind == "Clarification");
        var handle = f.Store.Register(input.Baseline);
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
        var catalogue = f.Store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!;
        var state = TimelineFactGuidedEffectiveState.Empty(new(handle.Id, input.Baseline, input.Original.Facts));
        var owner = f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state);
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            async Task<TimelineFactGuidedExecution> Execute(TimelineFactGuidedToolConversation conversation, Provider replies)
            {
                using var http = new HttpClient(replies);
                return await conversation.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", http, new(false)), new { data = "H3b authentic Clarification" }, new());
            }
            TimelineFactGuidedExecution? foreign = null;
            if (mode is "swapped-execution" or "foreign-root")
            {
                using var other = HistoricalClarificationProvider(fact, field, "whole");
                foreign = await Execute(f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state), other);
            }
            var foreignRoot = foreign?.RetainedEvidence.Single(x => x.Tool == "read_historical_source").Payload
                .Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!.ReturnId;
            string? raw = null;
            using var provider = HistoricalClarificationProvider(fact, field, mode, foreignRoot, text => raw = text);
            var execution = await Execute(owner, provider);
            var budget = f.ObservedBudget!;
            Assert.Equal(raw, execution.UnadmittedResult.GetRawText());
            var parsed = TimelineFactGuidedReviewContract.Parse(raw!);
            var root = PacketPayload(provider, "original").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            Assert.Equal(fact.EntryId, root.SourceId);
            Assert.Equal(fact.SourceFingerprint, root.SourceFingerprint);
            Assert.Equal(operation.Candidate, root.RequestingCandidate);
            Assert.Equal(root.TotalPassages, root.Passages.Count);
            Assert.Equal(2, execution.RetainedEvidence.Count);
            Assert.True(JsonElement.DeepEquals(PacketPayload(provider, "original"), execution.RetainedEvidence.Single(x => x.Tool == "read_historical_source").Payload));
            var answer = root.Passages.Single(x => x.Field == "Answer");
            TimelineFactQuestion question;
            if (recipe == "imported")
            {
                await using var provenance = f.Open();
                var historicalSource = await provenance.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == fact.EntryId);
                var (snapshot, additions) = await provenance.ReadReconciliationEvidenceAsync(historicalSource, f.HistoricalGenerationId!.Value);
                var actual = Assert.Single(snapshot!.Input.Answers);
                Assert.Equal(f.HistoricalAnswerId, actual.Id);
                Assert.Equal(f.HistoricalGenerationId, fact.CreationReviewId);
                Assert.Equal(fact.Id, Assert.Single(additions, x => x.Id == fact.Id).Id);
                Assert.Equal("", fact.ClarificationEvidence);
                Assert.Equal(0, answer.AnswerOrigin!.QuestionIndex);
                question = new(actual.Question, actual.Answer, f.HistoricalGenerationId, actual.Id);
            }
            else question = JsonSerializer.Deserialize<TimelineFactQuestion[]>(fact.ClarificationEvidence)![answer.AnswerOrigin!.QuestionIndex];
            Assert.Equal(new TimelineFactGuidedHistoricalAnswerOrigin(recipe == "imported" ? "ImportedExtraction" : "Review",
                fact.EntryId, recipe == "imported" ? null : fact.CreationReviewId, question.ExtractionGenerationId, question.ExtractionAnswerId,
                answer.AnswerOrigin!.QuestionIndex, question.Question), answer.AnswerOrigin);
            Assert.Equal(question.Answer, answer.Text);
            Assert.False(string.IsNullOrWhiteSpace(answer.AnswerReference));
            var chosen = parsed.InvalidationAssessments[0].TargetOrigins[0];
            if (mode is "whole" or "ordered-subspan")
            {
                Assert.Equal(root.ReturnId, chosen.HistoricalSource!.ReturnId);
                Assert.Equal(field, root.Passages.Single(x => x.Id == chosen.HistoricalSource.PassageId).Field);
                Assert.All(parsed.InvalidationAssessments, x => Assert.Equal(question.Answer, x.TargetQuote));
            }
            if (mode is "root" or "foreign-root") Assert.DoesNotContain(execution.RetainedEvidence,
                x => x.Tool == "read_historical_source" && x.Payload.GetProperty("returnId").GetGuid() == chosen.HistoricalSource!.ReturnId);
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline));
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var supplied = mode == "copied-execution" ? execution with { } : mode == "swapped-execution" ? foreign! : execution;
            Task<TimelineFactGuidedResponse> Issue() => owner.IssueHistoricalResponseAsync(supplied, input, handle,
                operation, state, f.Caller, f.Store, catalogue);
            var opens = f.Opened.Count;
            if (mode is not ("whole" or "ordered-subspan"))
            {
                var error = Assert.IsType<TimelineFactConflictException>(await Record.ExceptionAsync(Issue));
                if (mode is "copied-execution" or "swapped-execution")
                {
                    Assert.Equal("Invalid guided virtual-proof conversation.", error.Message);
                    Assert.Equal(opens, f.Opened.Count);
                }
                else Assert.StartsWith("Invalid original guided provenance", error.Message);
                Assert.Same(error, owner.Failure);
                Assert.Same(error, await Record.ExceptionAsync(Issue));
            }
            else
            {
                var proof = await TimelineFactGuidedReviewAdmission.AdmitHistoricalAsync(owner, execution, input,
                    handle, operation, state, f.Caller, f.Store, catalogue, f.Open);
                Assert.Equal(raw, proof.Response.GetRawText());
                Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(execution.RetainedEvidence), proof.RetainedEvidence));
                Assert.Equal(2, proof.OriginalEvidence.GetProperty("Historical").GetArrayLength());
                Assert.All(proof.OriginalEvidence.GetProperty("Historical").EnumerateArray(), original =>
                {
                    Assert.Equal(fact.Id, original.GetProperty("Fact").GetProperty("Id").GetGuid());
                    Assert.Equal(root.Passages, original.GetProperty("Passages").Deserialize<TimelineFactGuidedHistoricalPassage[]>()!);
                });
                var response = await Issue();
                var ids = response.Outputs.Select(x => x.Id).ToArray();
                Assert.Same(response, await Issue());
                Assert.Equal(ids, response.Outputs.Select(x => x.Id));
                Assert.Equal(2, ids.Distinct().Count());
                Assert.Equal(raw, response.ParsedResponse.GetRawText());
                Assert.Equal(new[] { ids[1], ids[0] }, response.Intents.Select(x => x.Cause));
                foreach (var intent in response.Intents)
                {
                    var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                    Assert.Equal(1 - intent.Id.LocalIndex, native.AssessmentIndex);
                    Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                    Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                    Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireOrigin>)native.Assessment.TargetOrigins).Clear());
                }
                var next = state.Prepare(state.Anchor, state.Identity, [response], ids, [response.Intents[0].Id]).Next;
                var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
                Assert.Equal(state.ActiveHistory, withdrawn.ActiveHistory);
                var reselected = withdrawn.Prepare(withdrawn.Anchor, withdrawn.Identity, [], [ids[0]], [response.Intents[1].Id]).Next;
                Assert.Equal(response.Intents[1], Assert.Single(reselected.SelectedIntents));
                opens = f.Opened.Count;
                var delivery = new TimelineFactGuidedContextDelivery(state.Anchor);
                foreach (var id in ids)
                {
                    var reference = new TimelineFactGuidedReference.Virtual(id);
                    var proofContext = Assert.IsType<TimelineFactGuidedContext.VirtualProof>(TimelineFactGuidedContextResolver.Resolve(withdrawn, state.Anchor, reference));
                    Assert.Same(response, proofContext.OriginalResponse);
                    var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                    Assert.Equal(raw, full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                    Assert.Equal(full.ReturnId, Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload.PreviousSuccessfulReturnId);
                }
                Assert.Equal(opens, f.Opened.Count);
                if (mode == "ordered-subspan")
                {
                    var origins = parsed.InvalidationAssessments[0].TargetOrigins;
                    Assert.Equal(origins[0], origins[2]);
                    Assert.Equal("😀", origins[1].Quote);
                    Assert.Equal(2, origins[1].Length);
                    Assert.Equal(answer.Start + answer.Text.IndexOf("😀", StringComparison.Ordinal), origins[1].Start);
                    Assert.True(origins[1].Start > answer.Start);
                    Assert.True(origins[1].Start + origins[1].Length < answer.Start + answer.Length);
                    Assert.Equal(origins[1].Quote, answer.Text.Substring(origins[1].Start - answer.Start, origins[1].Length));
                }
            }
            Assert.Equal(raw, execution.UnadmittedResult.GetRawText());
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline)));
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(3, provider.Requests.Count);
            Assert.Equal(3, budget.ProviderCallCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Rejects forged generation metadata even after the historical body was authentically delivered.</summary>
    [Theory]
    [InlineData("foreign-generation")]
    [InlineData("missing-generation")]
    [InlineData("forged-review")]
    [InlineData("generated-as-review")]
    [InlineData("missing-answer")]
    [InlineData("empty-answer")]
    [InlineData("foreign-entry")]
    [InlineData("foreign-addition")]
    [InlineData("foreign-answer-packet")]
    public async Task Generated_historical_origin_rejects_forged_metadata_after_authentic_delivery(string attack)
    {
        using var f = await SourceFixture.CreateAsync(historicalRecipe: "imported");
        var input = f.Input;
        var fact = input.Original.Facts.Single(x => x.SourceKind == "Clarification");
        var handle = f.Store.Register(input.Baseline);
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
        var catalogue = f.Store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!;
        var state = TimelineFactGuidedEffectiveState.Empty(new(handle.Id, input.Baseline, input.Original.Facts));
        var owner = f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state);
        await f.ReadOnlyAsync(async () =>
        {
            using var provider = HistoricalClarificationProvider(fact, "Answer", "whole");
            using var http = new HttpClient(provider);
            var execution = await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                "fake-offline-credential", http, new(false)), new { data = "authenticated generated answer" }, new());
            var packet = PacketPayload(provider, "original").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            var actual = packet.Passages.Single(x => x.Field == "Answer");
            var actualOrigin = Assert.IsType<TimelineFactGuidedHistoricalAnswerOrigin>(actual.AnswerOrigin);
            Assert.Equal("ImportedExtraction", actualOrigin.Namespace);
            Assert.Null(actualOrigin.ReviewId);
            Assert.Equal(f.HistoricalGenerationId, actualOrigin.ExtractionGenerationId);
            Assert.Equal(f.HistoricalAnswerId, actualOrigin.ExtractionAnswerId);
            var assessment = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText()).InvalidationAssessments[0];
            var forgedOrigin = attack switch
            {
                "foreign-generation" => actualOrigin with { ExtractionGenerationId = Guid.NewGuid() },
                "missing-generation" => actualOrigin with { ExtractionGenerationId = null },
                "forged-review" => actualOrigin with { ReviewId = Guid.NewGuid() },
                "generated-as-review" => actualOrigin with { ReviewId = fact.CreationReviewId },
                "missing-answer" => actualOrigin with { ExtractionAnswerId = null },
                "empty-answer" => actualOrigin with { ExtractionAnswerId = Guid.Empty },
                "foreign-entry" => actualOrigin with { EntryId = Guid.NewGuid() },
                "foreign-answer-packet" => actualOrigin with { ExtractionAnswerId = Guid.NewGuid() },
                _ => actualOrigin
            };
            var changedPassages = packet.Passages.Select(x => x.Id == actual.Id ? x with { AnswerOrigin = forgedOrigin } : x).ToArray();
            var forgedPacket = packet with { Passages = changedPassages };
            var retained = execution.RetainedEvidence.Select(x => x.Tool == "read_historical_source"
                ? x with { Payload = JsonSerializer.SerializeToElement(forgedPacket, JsonSerializerOptions.Web) } : x).ToArray();
            var expected = attack == "foreign-answer-packet" ? packet.Passages : changedPassages;
            var target = attack == "foreign-addition" ? fact with { AdditionId = Guid.NewGuid() } : fact;
            Assert.Throws<TimelineFactConflictException>(() =>
                TimelineFactGuidedReviewAdmission.RequireHistoricalOriginData(assessment.Target, target, operation.Candidate,
                    expected, retained, assessment.TargetOrigins));
            var issued = await owner.IssueHistoricalResponseAsync(execution, input, handle, operation, state, f.Caller, f.Store, catalogue);
            Assert.NotNull(issued);
            Assert.Equal(3, provider.Requests.Count);
        });
    }

    /// <summary>Locates and exercises the final freshness boundary for clarification-backed historical origins.</summary>
    [Theory]
    [InlineData(false, false, "source")]
    [InlineData(false, true, "source")]
    [InlineData(true, false, "source")]
    [InlineData(true, true, "source")]
    [InlineData(false, false, "actual-answer")]
    [InlineData(false, true, "actual-answer")]
    [InlineData(true, false, "actual-answer")]
    [InlineData(true, true, "actual-answer")]
    public async Task Historical_origin_clarification_final_owned_context_measures_and_fires(bool cached, bool publication, string change)
    {
        using var f = await SourceFixture.CreateAsync(historicalRecipe: "imported");
        var input = f.Input;
        var fact = input.Original.Facts.Single(x => x.SourceKind == "Clarification"); // ONE target declared up front.
        var handle = f.Store.Register(input.Baseline);
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
        var catalogue = f.Store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!;
        var state = TimelineFactGuidedEffectiveState.Empty(new(handle.Id, input.Baseline, input.Original.Facts));
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            async Task<(TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution)> Execute()
            {
                var owner = f.Conversation(input: input, handle: handle, operation: operation, catalogue: catalogue, state: state);
                using var provider = HistoricalClarificationProvider(fact, "Answer", "whole");
                using var http = new HttpClient(provider);
                var execution = await owner.RunAuthorizedAsync(() => CustomOpenAIClient.CreateReviewClient(
                    "fake-offline-credential", http, new(false)), new { data = "H3b measured single-target context" }, new());
                Assert.Equal(3, provider.Requests.Count);
                Assert.Equal(2, execution.RetainedEvidence.Count);
                var root = PacketPayload(provider, "original").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
                Assert.Equal(root.TotalPassages, root.Passages.Count);
                Assert.True(JsonElement.DeepEquals(PacketPayload(provider, "original"), execution.RetainedEvidence.Single(x => x.Tool == "read_historical_source").Payload));
                Assert.All(TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText()).InvalidationAssessments,
                    x => { Assert.Equal(fact.Id, x.Target.FactId); Assert.NotEmpty(x.TargetOrigins); });
                return (owner, execution);
            }
            Task<TimelineFactGuidedResponse> Issue((TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution) run)
                => run.Owner.IssueHistoricalResponseAsync(run.Execution, input, handle, operation, state, f.Caller, f.Store, catalogue);
            var control = await Execute();
            var opened = f.Opened.Count;
            await TimelineFactGuidedReviewAdmission.AdmitHistoricalAsync(control.Owner, control.Execution, input,
                handle, operation, state, f.Caller, f.Store, catalogue, f.Open);
            var admissionOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            var stable = await Issue(control);
            var coldOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            Assert.Same(stable, await Issue(control));
            var cachedOpens = f.Opened.Count - opened;
            Assert.Equal(2 * admissionOpens + 2, coldOpens);
            Assert.Equal(admissionOpens + 2, cachedOpens);
            var run = await Execute();
            var budget = f.ObservedBudget!;
            var prior = cached ? await Issue(run) : null;
            var priorJson = prior?.ParsedResponse.GetRawText();
            var ids = prior?.Outputs.Select(x => x.Id).ToArray();
            var raw = run.Execution.UnadmittedResult.GetRawText();
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline));
            opened = f.Opened.Count;
            var boundary = (cached ? cachedOpens : coldOpens) - (publication ? 0 : 1);
            var firedAt = 0;
            f.OnOpen = count =>
            {
                if (count != opened + boundary) return;
                firedAt = count;
                f.OnOpen = null;
                HistoricalOriginAdmissionChangeAsync(f, fact, change).GetAwaiter().GetResult();
                expectedRows = f.Image();
            };
            var error = await Record.ExceptionAsync(() => Issue(run));
            f.OnOpen = null;
            Assert.Equal(opened + boundary, firedAt);
            Assert.NotNull(expectedRows);
            Console.WriteLine($"H3b cached={cached} publication={publication} change={change} controlAdmission={admissionOpens} "
                + $"controlCold={coldOpens} controlCached={cachedOpens} injectedFIRED={firedAt - opened} opens={f.Opened.Count - opened}");
            Assert.IsType<TimelineFactConflictException>(error);
            Assert.Equal(firedAt + 2, f.Opened.Count);
            Assert.Same(error, run.Owner.Failure);
            Assert.Same(error, await Record.ExceptionAsync(() => Issue(run)));
            Assert.Same(error, await Record.ExceptionAsync(() => run.Owner.RequireIssuedCompletionAsync(run.Execution,
                input, handle, operation, state, f.Caller)));
            Assert.Equal(raw, run.Execution.UnadmittedResult.GetRawText());
            if (prior is not null)
            {
                Assert.Equal(priorJson, prior.ParsedResponse.GetRawText());
                Assert.Equal(ids, prior.Outputs.Select(x => x.Id));
            }
            Assert.Equal(3, budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(handle, input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }, () => expectedRows);
    }
    // End H3b Clarification origin tests.

    // Begin H4a Mixed Historical origins. Virtual target origins remain closed.
    /// <summary>Scripts mixed historical origin evidence with the requested field and optional foreign root.</summary>
    private static Provider H4aProvider(SourceFixture f, string field, string mode, Guid? foreignRoot = null)
    {
        Provider? provider = null;
        return provider = new Provider(turn =>
        {
            if (turn == 1) return Message(Call("{}", "h4-current", "read_current_source"));
            var current = PacketPayload(provider!, "h4-current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var p = current.Passages.First(x => x.Field == "Title");
            var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
            var addition = new TimelineFactGuidedWireAddition("H4a replacement", "delivery", "Work", p.Text!, [origin, origin]);
            if (mode == "source") return new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(
                new TimelineFactGuidedReviewResult([addition], [], [], []), TimelineFactGuidedReviewContract.Json) };
            var fact = f.Input.Original.Facts.Single();
            var output = f.State.Catalogue.Single();
            if (turn == 2) return Message(Call(JsonSerializer.Serialize(new { factId = fact.Id, passageStart = 0, passageCount = 16 }),
                "h4-history", "read_historical_source"));
            if (turn == 3) return Message(Call(Args(output.Id), "h4-virtual"));
            var root = PacketPayload(provider!, "h4-history").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            var full = PacketPayload(provider!, "h4-virtual").Deserialize<TimelineFactGuidedContextPayload>(JsonSerializerOptions.Web)!;
            var passage = root.Passages.First(x => x.Field == field);
            var h = new TimelineFactGuidedWireTarget("Historical", fact.Id, fact.SourceFingerprint, null, null);
            var v = new TimelineFactGuidedWireTarget("Virtual", null, null, output.Id.SessionId, output.Id.Value);
            var ho = new TimelineFactGuidedWireOrigin("Historical", null, null, passage.Start, passage.Length, passage.Text, new(root.ReturnId, passage.Id));
            if (mode is "root" or "foreign-root") ho = ho with { HistoricalSource = ho.HistoricalSource! with { ReturnId = foreignRoot ?? Guid.NewGuid() } };
            if (mode == "reference") ho = ho with { HistoricalSource = ho.HistoricalSource! with { PassageId = passage.AnswerReference! } };
            if (mode == "literal") ho = ho with { Quote = new string('x', ho.Length) };
            var quote = root.Passages.First(x => x.Field == (fact.SourceKind == "Entry" ? "Content" : "Answer")).Text;
            if (mode == "wrong-quote") quote = fact.SourceKind == "Entry" ? "not original" : root.Passages.First(x => x.Field == "Title").Text;
            var ha = new TimelineFactGuidedWireAssessment(h, 0, mode == "metadata" ? fact.Claim + "?" : fact.Claim, quote,
                mode == "subspan" ? [ho, ho with { Start = passage.Start + passage.Text.IndexOf("😀", StringComparison.Ordinal), Length = 2, Quote = "😀" }, ho] : [ho],
                addition.Text, addition.SourceQuote, "Contradiction", true, "same scope", "H4a original");
            var va = ha with { Target = v, TargetClaim = full.Proof!.Addition.Claim, TargetQuote = full.Proof.Addition.SourceQuote,
                TargetOrigins = mode == "virtual-origin" ? [origin] : [] };
            TimelineFactGuidedWireAssessment[] assessments = [ha with { InvalidatingAdditionIndex = 1 }, va,
                ha with { TargetOrigins = mode == "alternative" ? [ho, ho with { HistoricalSource = ho.HistoricalSource! with { ReturnId = Guid.NewGuid() } }] : ha.TargetOrigins }];
            var json = JsonSerializer.SerializeToNode(new TimelineFactGuidedReviewResult([addition, addition],
                [new(v, "virtual reason", 0), new(h, "first historical reason", 0), new(h, "alternative reason", 1)],
                [new("Unpublished H4a question?", "original reason")], assessments), TimelineFactGuidedReviewContract.Json)!;
            for (var i = 0; i < assessments.Length; i++)
                if (assessments[i].Target.Namespace == "Historical")
                    json["invalidationAssessments"]![i]!["targetOrigins"] = new JsonArray(assessments[i].TargetOrigins.Select(o =>
                        (JsonNode?)JsonValue.Create(JsonSerializer.Serialize(new object[]
                            { o.HistoricalSource!.ReturnId, o.HistoricalSource.PassageId, o.Start, o.Length, o.Quote }))).ToArray());
            return new JsonObject { ["role"] = "assistant", ["content"] = json.ToJsonString(new() { WriteIndented = true }) };
        });
    }

    /// <summary>Checks whole-source historical origins on the mixed historical route.</summary>
    [Theory]
    [InlineData("Entry", "Title", "whole")]
    [InlineData("Entry", "Content", "whole")]
    [InlineData("Entry", "Answer", "whole")]
    [InlineData("Clarification", "Title", "whole")]
    [InlineData("Clarification", "Content", "whole")]
    [InlineData("Clarification", "Answer", "whole")]
    [InlineData("Clarification", "Answer", "imported")]
    [InlineData("Clarification", "Answer", "subspan")]
    [InlineData("Clarification", "Answer", "root")]
    [InlineData("Clarification", "Answer", "foreign-root")]
    [InlineData("Clarification", "Answer", "reference")]
    [InlineData("Clarification", "Answer", "literal")]
    [InlineData("Clarification", "Answer", "metadata")]
    [InlineData("Clarification", "Answer", "wrong-quote")]
    [InlineData("Entry", "Answer", "wrong-quote")]
    [InlineData("Clarification", "Answer", "alternative")]
    [InlineData("Clarification", "Answer", "virtual-origin")]
    [InlineData("Clarification", "Answer", "copied-execution")]
    public async Task H4a_mixed_historical_originals(string kind, string field, string mode)
    {
        using var f = await SourceFixture.CreateH4aAsync(kind, mode == "imported");
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            Guid? foreignRoot = null;
            if (mode == "foreign-root")
            {
                using var other = H4aProvider(f, field, "whole");
                using var otherHttp = new HttpClient(other);
                var foreign = await ExecuteMixed(f.Conversation(), otherHttp, f);
                foreignRoot = foreign.RetainedEvidence.Single(x => x.Tool == "read_historical_source").Payload.GetProperty("returnId").GetGuid();
            }
            using var provider = H4aProvider(f, field, mode, foreignRoot);
            using var http = new HttpClient(provider);
            var owner = f.Conversation();
            var execution = await ExecuteMixed(owner, http, f);
            var raw = execution.UnadmittedResult.GetRawText();
            var parsed = TimelineFactGuidedReviewContract.Parse(raw);
            var root = PacketPayload(provider, "h4-history").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            Assert.Equal(root.TotalPassages, root.Passages.Count);
            Assert.Equal(3, execution.RetainedEvidence.Count);
            Assert.True(JsonElement.DeepEquals(PacketPayload(provider, "h4-history"), execution.RetainedEvidence.Single(x => x.Tool == "read_historical_source").Payload));
            Assert.Equal(f.Input.Original.Facts.Single().EntryId, root.SourceId);
            var answer = root.Passages.Single(x => x.Field == "Answer");
            var historicalQuestion = await OriginalHistoricalQuestionAsync(f, f.Input.Original.Facts.Single(), answer.AnswerOrigin!.QuestionIndex);
            Assert.Equal(historicalQuestion.Answer, answer.Text);
            Assert.Equal(historicalQuestion.ExtractionGenerationId, answer.AnswerOrigin.ExtractionGenerationId);
            Assert.Equal(historicalQuestion.ExtractionAnswerId, answer.AnswerOrigin.ExtractionAnswerId);
            Assert.All(parsed.InvalidationAssessments.Where(x => x.Target.Namespace == "Virtual" && mode != "virtual-origin"), x => Assert.Empty(x.TargetOrigins));
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            Task<TimelineFactGuidedResponse> Issue() => IssueMixed(owner, mode == "copied-execution" ? execution with { } : execution, f);
            if (mode is not ("whole" or "subspan" or "imported"))
            {
                var error = Assert.IsType<TimelineFactConflictException>(await Record.ExceptionAsync(Issue));
                Assert.StartsWith("Invalid", error.Message);
                Assert.Same(error, owner.Failure);
                Assert.Same(error, await Record.ExceptionAsync(Issue));
            }
            else
            {
                var proof = await TimelineFactGuidedReviewAdmission.AdmitMixedAsync(owner, execution, f.Input, f.Handle,
                    f.Operation, f.State, f.Caller, f.Store, f.Catalogue, f.Open);
                Assert.Equal(raw, proof.Response.GetRawText());
                Assert.True(proof.IsMixedFor(f.State, execution));
                Assert.False(proof.IsMixedFor(f.State, execution with { }));
                Assert.Equal(2, proof.OriginalEvidence.GetProperty("Historical").GetArrayLength());
                Assert.All(proof.OriginalEvidence.GetProperty("Historical").EnumerateArray(), x =>
                    Assert.Equal(root.Passages, x.GetProperty("Passages").Deserialize<TimelineFactGuidedHistoricalPassage[]>()!));
                Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(execution.RetainedEvidence), proof.RetainedEvidence));
                var response = await Issue();
                Assert.Same(response, await Issue());
                Assert.Equal(raw, response.ParsedResponse.GetRawText());
                Assert.Equal(new[] { 1, 2, 0 }, response.Intents.Select(x => Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(x.Original).AssessmentIndex));
                foreach (var intent in response.Intents)
                {
                    var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                    Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                    Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                    Assert.Equal(response.Outputs[native.Invalidation.InvalidatingAdditionIndex].Id, intent.Cause);
                }
                if (mode == "subspan")
                {
                    var origins = parsed.InvalidationAssessments[0].TargetOrigins;
                    Assert.Equal(origins[0], origins[2]);
                    Assert.Equal("😀", origins[1].Quote);
                    Assert.Equal(2, origins[1].Length);
                    Assert.True(origins[1].Start > answer.Start);
                }
                var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), [response.Intents[1].Id]).Next;
                var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
                Assert.Equal(f.State.ActiveHistory, withdrawn.ActiveHistory);
                var opened = f.Opened.Count;
                var delivery = new TimelineFactGuidedContextDelivery(f.State.Anchor);
                foreach (var output in response.Outputs)
                {
                    var reference = new TimelineFactGuidedReference.Virtual(output.Id);
                    var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                    Assert.Equal(raw, full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                    Assert.Equal(full.ReturnId, Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload.PreviousSuccessfulReturnId);
                }
                Assert.Equal(opened, f.Opened.Count);
            }
            Assert.Equal(raw, execution.UnadmittedResult.GetRawText());
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(4, provider.Requests.Count);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }
    /// <summary>Checks that mixed historical admission and publication revalidate the final context on fresh and cached paths.</summary>
    [Theory]
    [InlineData(false, false, "source")]
    [InlineData(false, true, "source")]
    [InlineData(true, false, "source")]
    [InlineData(true, true, "source")]
    [InlineData(false, false, "actual-answer")]
    [InlineData(false, true, "actual-answer")]
    [InlineData(true, false, "actual-answer")]
    [InlineData(true, true, "actual-answer")]
    public async Task H4a_mixed_final_owned_fences(bool cached, bool publication, string change)
    {
        using var f = await SourceFixture.CreateH4aAsync("Clarification", imported: true);
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            async Task<(TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution)> Execute()
            {
                var owner = f.Conversation();
                using var provider = H4aProvider(f, "Answer", "whole");
                using var http = new HttpClient(provider);
                var execution = await ExecuteMixed(owner, http, f);
                Assert.Equal(4, provider.Requests.Count);
                Assert.Equal(3, execution.RetainedEvidence.Count);
                return (owner, execution);
            }
            Task<TimelineFactGuidedReviewAdmission> Admit((TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution) run)
                => TimelineFactGuidedReviewAdmission.AdmitMixedAsync(run.Owner, run.Execution, f.Input, f.Handle,
                    f.Operation, f.State, f.Caller, f.Store, f.Catalogue, f.Open);
            Task<TimelineFactGuidedResponse> Issue((TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution) run)
                => IssueMixed(run.Owner, run.Execution, f);
            var control = await Execute();
            var opened = f.Opened.Count;
            await Admit(control);
            var admissionOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            var stable = await Issue(control);
            var coldOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            Assert.Same(stable, await Issue(control));
            var cachedOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            await Admit(control);
            var cachedAdmissionOpens = f.Opened.Count - opened;
            Assert.Equal(admissionOpens, cachedAdmissionOpens);
            Assert.Equal(admissionOpens + cachedOpens, coldOpens);
            Assert.True(cachedOpens > 0);
            var run = await Execute();
            var prior = cached ? await Issue(run) : null;
            var priorJson = prior?.ParsedResponse.GetRawText();
            var ids = prior?.Outputs.Select(x => x.Id).ToArray();
            var raw = run.Execution.UnadmittedResult.GetRawText();
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            opened = f.Opened.Count;
            // Cached Mixed issuance has no inner readmission. Exercise that admission fence explicitly
            // on the cached owner; publication cases use the real cold/hit IssueMixed path unchanged.
            var boundary = publication ? (cached ? cachedOpens : coldOpens) : (cached ? cachedAdmissionOpens : admissionOpens);
            var fired = 0;
            f.OnOpen = count =>
            {
                if (count != opened + boundary) return;
                fired = count;
                f.OnOpen = null;
                HistoricalOriginAdmissionChangeAsync(f, f.Input.Original.Facts.Single(), change).GetAwaiter().GetResult();
                expectedRows = f.Image();
            };
            var error = await Record.ExceptionAsync(async () => { if (publication) await Issue(run); else await Admit(run); });
            f.OnOpen = null;
            Assert.Equal(opened + boundary, fired);
            Assert.NotNull(expectedRows);
            Assert.Equal(fired + 2, f.Opened.Count); // Only the explicit drift and row-image seams open after injection.
            log.WriteLine($"H4a cached={cached} publication={publication} change={change} controlAdmission={admissionOpens} "
                + $"controlCachedAdmission={cachedAdmissionOpens} controlCold={coldOpens} controlCached={cachedOpens} FIRED={fired - opened} total={f.Opened.Count - opened}");
            Assert.IsType<TimelineFactConflictException>(error);
            Assert.Same(error, run.Owner.Failure);
            Assert.Same(error, await Record.ExceptionAsync(() => Issue(run)));
            Assert.Equal(raw, run.Execution.UnadmittedResult.GetRawText());
            if (prior is not null)
            {
                Assert.Equal(priorJson, prior.ParsedResponse.GetRawText());
                Assert.Equal(ids, prior.Outputs.Select(x => x.Id));
            }
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }, () => expectedRows);
    }
    // End H4a Mixed Historical origins.

    // Begin H4b1 Mixed Virtual origins.
    /// <summary>Scripts mixed virtual origins for the requested current or original field and test mode.</summary>
    private static Provider H4b1Provider(SourceFixture f, string ns, string field, string mode)
    {
        var output = f.State.Catalogue.Single();
        var source = f.State.Responses.Single().ResolveNativeSource(f.State, f.State.Anchor, output);
        var packet = source.RetainedEvidence.Deserialize<TimelineFactGuidedRetainedTool[]>()!
            .Single(x => x.Tool == "read_current_source").Payload.Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
        Assert.NotEqual(f.Operation.Candidate, packet.CandidateId);
        Assert.Equal(source.Candidate, packet.CandidateId);
        Assert.Equal(source.OriginalEvidence.GetProperty("Passages").Deserialize<TimelineFactReviewPassage[]>(), packet.Passages);
        var original = packet.Passages.Single(x => x.Field == field);
        var vo = new TimelineFactGuidedWireOrigin(ns, new(packet.CandidateId, packet.SourceFingerprint,
            original.Id, original.Field, original.AnswerReference), null, original.Start, original.Length, original.Text!);
        if (mode == "emoji") vo = vo with { Start = 1, Length = 2, Quote = "😀" };
        Provider? provider = null;
        return provider = new Provider(turn =>
        {
            if (turn == 1) return Message(Call("{}", "h4b-current", "read_current_source"));
            var fact = f.Input.Original.Facts.Single();
            if (turn == 2) return Message(Call(JsonSerializer.Serialize(new { factId = fact.Id, passageStart = 0, passageCount = 16 }),
                "h4b-history", "read_historical_source"));
            if (turn == 3 && mode != "missing-full") return Message(Call(Args(output.Id), "h4b-virtual"));
            var current = PacketPayload(provider!, "h4b-current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var p = current.Passages.First(x => x.Field == "Title");
            var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
            var addition = new TimelineFactGuidedWireAddition("H4b1 replacement", "delivery", "Work", p.Text!, [origin, origin]);
            var root = PacketPayload(provider!, "h4b-history").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            // Only missing-full's negative uses metadata without actual requester delivery.
            var claimed = mode == "missing-full" ? output.Addition
                : PacketPayload(provider!, "h4b-virtual").Deserialize<TimelineFactGuidedContextPayload>(JsonSerializerOptions.Web)!.Proof!.Addition;
            var alleged = mode switch
            {
                "requester" => vo with { Source = vo.Source! with { CandidateId = current.CandidateId } },
                "foreign-owner" => vo with { Source = vo.Source! with { CandidateId = packet.CandidateId with { AdditionId = Guid.NewGuid() } } },
                "fingerprint" => vo with { Source = vo.Source! with { SourceFingerprint = "foreign" } },
                "passage" => vo with { Source = vo.Source! with { PassageId = "foreign" } },
                "field" => vo with { Source = vo.Source! with { Field = "Content" } },
                "literal" => vo with { Quote = new string('x', vo.Length) },
                "surrogate" => vo with { Start = 2, Length = 1, Quote = "?" },
                "range" => vo with { Start = original.Start + original.Length },
                _ => vo
            };
            var title = root.Passages.Single(x => x.Field == "Title");
            var ho = new TimelineFactGuidedWireOrigin("Historical", null, null,
                title.Start + title.Text.IndexOf("😀", StringComparison.Ordinal), 2, "😀", new(root.ReturnId, title.Id));
            if (mode == "foreign-root") ho = ho with { HistoricalSource = ho.HistoricalSource! with { ReturnId = Guid.NewGuid() } };
            var h = new TimelineFactGuidedWireTarget("Historical", fact.Id, fact.SourceFingerprint, null, null);
            var v = new TimelineFactGuidedWireTarget("Virtual", null, null, output.Id.SessionId, output.Id.Value);
            var ha = new TimelineFactGuidedWireAssessment(h, 0, fact.Claim, root.Passages.Single(x => x.Field == "Answer").Text,
                [ho, ho], addition.Text, addition.SourceQuote, "Contradiction", true, "same scope", "H4b1 joint originals");
            var va = ha with { Target = v, TargetClaim = mode == "metadata" ? claimed.Claim + "?" : claimed.Claim,
                TargetQuote = mode == "quote" ? "not original" : claimed.SourceQuote, TargetOrigins = [vo, alleged, vo] };
            var bad = vo with { Source = vo.Source! with { CandidateId = current.CandidateId } };
            if (mode == "late-origin") va = va with { TargetOrigins = [vo, vo, bad] };
            var assessments = new[] { va with { InvalidatingAdditionIndex = 1 }, ha,
                mode == "late-alternative" ? va with { TargetOrigins = [vo, vo, bad] } : va };
            var json = JsonSerializer.SerializeToNode(new TimelineFactGuidedReviewResult([addition, addition],
                [new(v, "virtual reason", 0), new(h, "historical reason", 0), new(v, "virtual alternative", 1)],
                [new("Unpublished H4b1?", "original reason")], assessments), TimelineFactGuidedReviewContract.Json)!;
            json["invalidationAssessments"]![1]!["targetOrigins"] = new JsonArray(ha.TargetOrigins.Select(o =>
                (JsonNode?)JsonValue.Create(JsonSerializer.Serialize(new object[]
                    { o.HistoricalSource!.ReturnId, o.HistoricalSource.PassageId, o.Start, o.Length, o.Quote }))).ToArray());
            return new JsonObject { ["role"] = "assistant", ["content"] = json.ToJsonString(new() { WriteIndented = true }) };
        });
    }

    /// <summary>Checks whole-source current and original literals on the mixed virtual route.</summary>
    [Theory]
    [InlineData("Current", "Title", "whole")]
    [InlineData("Current", "Content", "whole")]
    [InlineData("Original", "Title", "whole")]
    [InlineData("Original", "Content", "whole")]
    [InlineData("Current", "Title", "emoji")]
    [InlineData("Original", "Content", "emoji")]
    public async Task H4b1_mixed_virtual_originals(string ns, string field, string mode)
    {
        using var f = await SourceFixture.CreateH4b1Async();
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            using var provider = H4b1Provider(f, ns, field, mode);
            using var http = new HttpClient(provider);
            var owner = f.Conversation();
            var execution = await ExecuteMixed(owner, http, f);
            var raw = execution.UnadmittedResult.GetRawText();
            var parsed = TimelineFactGuidedReviewContract.Parse(raw);
            Assert.All(parsed.InvalidationAssessments, a => Assert.NotEmpty(a.TargetOrigins));
            var root = PacketPayload(provider, "h4b-history").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            Assert.Equal(root.TotalPassages, root.Passages.Count);
            Assert.Equal(3, execution.RetainedEvidence.Count);
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var proof = await TimelineFactGuidedReviewAdmission.AdmitMixedAsync(owner, execution, f.Input, f.Handle,
                f.Operation, f.State, f.Caller, f.Store, f.Catalogue, f.Open);
            Assert.True(proof.IsMixedFor(f.State, execution));
            Assert.False(proof.IsMixedFor(f.State, execution with { }));
            Assert.Equal(raw, proof.Response.GetRawText());
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(execution.RetainedEvidence), proof.RetainedEvidence));
            Assert.Equal(1, proof.OriginalEvidence.GetProperty("Historical").GetArrayLength());
            Assert.Equal(2, proof.OriginalEvidence.GetProperty("Virtual").GetArrayLength());
            var response = await IssueMixed(owner, execution, f);
            Assert.Same(response, await IssueMixed(owner, execution, f));
            Assert.Equal(raw, response.ParsedResponse.GetRawText());
            Assert.Equal(new[] { 2, 1, 0 }, response.Intents.Select(x => Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(x.Original).AssessmentIndex));
            foreach (var intent in response.Intents)
            {
                var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                Assert.Equal(response.Outputs[native.Invalidation.InvalidatingAdditionIndex].Id, intent.Cause);
            }
            var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), [response.Intents[1].Id]).Next;
            var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
            Assert.Equal(f.State.ActiveHistory, withdrawn.ActiveHistory);
            var opened = f.Opened.Count;
            var delivery = new TimelineFactGuidedContextDelivery(f.State.Anchor);
            foreach (var output in response.Outputs)
            {
                var reference = new TimelineFactGuidedReference.Virtual(output.Id);
                var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                Assert.Equal(raw, full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                Assert.Equal(full.ReturnId, Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload.PreviousSuccessfulReturnId);
            }
            Assert.Equal(opened, f.Opened.Count);
            Assert.Equal(raw, execution.UnadmittedResult.GetRawText());
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(4, provider.Requests.Count);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }
    /// <summary>Rejects invalid original authority and provenance on the mixed virtual route.</summary>
    [Theory]
    [InlineData("requester")]
    [InlineData("foreign-owner")]
    [InlineData("fingerprint")]
    [InlineData("passage")]
    [InlineData("field")]
    [InlineData("literal")]
    [InlineData("surrogate")]
    [InlineData("range")]
    [InlineData("foreign-root")]
    [InlineData("metadata")]
    [InlineData("quote")]
    [InlineData("late-origin")]
    [InlineData("late-alternative")]
    [InlineData("missing-full")]
    [InlineData("copied-execution")]
    public async Task H4b1_mixed_virtual_rejects_every_original(string mode)
    {
        using var f = await SourceFixture.CreateH4b1Async();
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            using var provider = H4b1Provider(f, "Original", "Title", mode);
            using var http = new HttpClient(provider);
            var owner = f.Conversation();
            var execution = await ExecuteMixed(owner, http, f);
            var raw = execution.UnadmittedResult.GetRawText();
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var budget = f.ObservedBudget!;
            Task<TimelineFactGuidedResponse> Issue() => IssueMixed(owner, mode == "copied-execution" ? execution with { } : execution, f);
            var error = Assert.IsType<TimelineFactConflictException>(await Record.ExceptionAsync(Issue));
            Assert.StartsWith("Invalid", error.Message);
            Assert.Same(error, owner.Failure);
            Assert.Same(error, await Record.ExceptionAsync(Issue));
            Assert.Equal(raw, execution.UnadmittedResult.GetRawText());
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(mode == "missing-full" ? 3 : 4, provider.Requests.Count);
            Assert.Equal(provider.Requests.Count, budget.ProviderCallCount);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }

    /// <summary>Checks final source and answer freshness for mixed virtual admission and publication, with and without cache reuse.</summary>
    [Theory]
    [InlineData(false, false, "source")]
    [InlineData(false, true, "source")]
    [InlineData(true, false, "source")]
    [InlineData(true, true, "source")]
    [InlineData(false, false, "actual-answer")]
    [InlineData(false, true, "actual-answer")]
    [InlineData(true, false, "actual-answer")]
    [InlineData(true, true, "actual-answer")]
    public async Task H4b1_mixed_final_owned_fences(bool cached, bool publication, string change)
    {
        using var f = await SourceFixture.CreateH4b1Async();
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            async Task<(TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution)> Execute()
            {
                var owner = f.Conversation();
                using var provider = H4b1Provider(f, "Original", "Content", "whole");
                using var http = new HttpClient(provider);
                var execution = await ExecuteMixed(owner, http, f);
                Assert.Equal(4, provider.Requests.Count);
                Assert.Equal(3, execution.RetainedEvidence.Count);
                return (owner, execution);
            }
            Task<TimelineFactGuidedReviewAdmission> Admit((TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution) run)
                => TimelineFactGuidedReviewAdmission.AdmitMixedAsync(run.Owner, run.Execution, f.Input, f.Handle,
                    f.Operation, f.State, f.Caller, f.Store, f.Catalogue, f.Open);
            Task<TimelineFactGuidedResponse> Issue((TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution) run)
                => IssueMixed(run.Owner, run.Execution, f);
            var control = await Execute();
            var opened = f.Opened.Count;
            await Admit(control);
            var admissionOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            var stable = await Issue(control);
            var coldOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            Assert.Same(stable, await Issue(control));
            var cachedOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            await Admit(control);
            var cachedAdmissionOpens = f.Opened.Count - opened;
            Assert.Equal(admissionOpens, cachedAdmissionOpens);
            Assert.Equal(admissionOpens + cachedOpens, coldOpens);
            Assert.True(cachedOpens > 0);
            var run = await Execute();
            var prior = cached ? await Issue(run) : null;
            var priorJson = prior?.ParsedResponse.GetRawText();
            var ids = prior?.Outputs.Select(x => x.Id).ToArray();
            var raw = run.Execution.UnadmittedResult.GetRawText();
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            opened = f.Opened.Count;
            // Explicit cached-owner admission is NOT the native Mixed cache-hit path.
            var boundary = publication ? (cached ? cachedOpens : coldOpens) : (cached ? cachedAdmissionOpens : admissionOpens);
            var fired = 0;
            f.OnOpen = count =>
            {
                if (count != opened + boundary) return;
                fired = count;
                f.OnOpen = null;
                HistoricalOriginAdmissionChangeAsync(f, f.Input.Original.Facts.Single(), change).GetAwaiter().GetResult();
                expectedRows = f.Image();
            };
            var error = await Record.ExceptionAsync(async () => { if (publication) await Issue(run); else await Admit(run); });
            f.OnOpen = null;
            Assert.Equal(opened + boundary, fired);
            Assert.NotNull(expectedRows);
            Assert.Equal(fired + 2, f.Opened.Count);
            log.WriteLine($"H4b1 cached={cached} publication={publication} change={change} controlAdmission={admissionOpens} "
                + $"controlCachedAdmission={cachedAdmissionOpens} controlCold={coldOpens} controlCached={cachedOpens} FIRED={fired - opened} total={f.Opened.Count - opened}");
            Assert.IsType<TimelineFactConflictException>(error);
            Assert.Same(error, run.Owner.Failure);
            Assert.Same(error, await Record.ExceptionAsync(() => Issue(run)));
            Assert.Equal(raw, run.Execution.UnadmittedResult.GetRawText());
            if (prior is not null)
            {
                Assert.Equal(priorJson, prior.ParsedResponse.GetRawText());
                Assert.Equal(ids, prior.Outputs.Select(x => x.Id));
            }
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }, () => expectedRows);
    }
    // End H4b1 Mixed Virtual origins.

    // Begin H4b2 Mixed answer origins.
    /// <summary>Scripts mixed answer origins under the selected namespace and test mode.</summary>
    private static Provider H4b2Provider(SourceFixture f, string ns, string mode)
    {
        var output = Assert.Single(f.State.Catalogue);
        var source = Assert.Single(f.State.Responses).ResolveNativeSource(f.State, f.State.Anchor, output);
        var tools = source.RetainedEvidence.Deserialize<TimelineFactGuidedRetainedTool[]>()!;
        var original = tools.Single(x => x.Tool == "read_current_source").Payload.Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
        var question = Assert.Single(source.OriginalEvidence.GetProperty("Questions").Deserialize<TimelineFactQuestion[]>()!);
        var passage = original.Passages.Single(x => x.Field == "Answer");
        Assert.Equal("Clarification", original.Candidate.SourceKind);
        Assert.Equal(source.Candidate, original.CandidateId);
        Assert.NotEqual(f.Operation.Candidate, source.Candidate);
        Assert.Equal(source.OriginalEvidence.GetProperty("Passages").Deserialize<TimelineFactReviewPassage[]>(), original.Passages);
        var entry = source.OriginalEvidence.GetProperty("Source").Deserialize<TimelineExtractionSource>()!;
        Assert.Equal($"current:{entry.Id:N}:{original.SourceFingerprint}:question:0:generation:{question.ExtractionGenerationId:N}:answer:{question.ExtractionAnswerId:N}", passage.AnswerReference);
        Assert.Equal(f.PersistedAnswerId, question.ExtractionAnswerId);
        Assert.NotEqual(Guid.Empty, question.ExtractionGenerationId);
        Assert.Equal(question.Answer!.Substring(passage.Start, passage.Length), passage.Text);
        var retained = tools.Single(x => x.Tool == "read_guided_answers").Payload.Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web)!;
        var answer = Assert.Single(retained.Passages);
        Assert.Equal(source.Candidate, retained.RequestingCandidate);
        Assert.Equal(source.Candidate, answer.Reference.Candidate);
        Assert.Equal(f.Handle.Id, answer.Reference.SessionId);
        Assert.Equal(f.Input.Baseline.Identity.OwnerId, answer.Reference.OwnerId);
        Assert.Equal("SelectedGUIDEDAnswerPassages", retained.Kind);
        Assert.Equal(0, answer.Start);
        Assert.Equal(answer.Text.Length, answer.Length);
        if (mode == "missing-answer")
        {
            // Corrupt genuine frozen DATA only for a fail-closed negative; never mint authority.
            var incomplete = tools.Where(x => x.Tool != (ns == "Imported" ? "read_current_source" : "read_guided_answers")).ToArray();
            typeof(TimelineFactGuidedReviewAdmission).GetField("<RetainedEvidence>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(source, JsonSerializer.SerializeToElement(incomplete));
        }
        Provider? provider = null;
        return provider = new Provider(turn =>
        {
            if (turn == 1) return Message(Call("{}", "h4b2-current", "read_current_source"));
            var fact = f.Input.Original.Facts.Single();
            if (turn == 2) return Message(Call(JsonSerializer.Serialize(new { factId = fact.Id, passageStart = 0, passageCount = 16 }),
                "h4b2-history", "read_historical_source"));
            if (turn == 3) return Message(Call(Args(output.Id), "h4b2-full"));
            var full = PacketPayload(provider!, "h4b2-full");
            var guided = full.GetProperty("proof").GetProperty("evidence").GetProperty("guidedOrigins")[0]
                .GetProperty("reference").Deserialize<TimelineFactGuidedAnswerReference>(JsonSerializerOptions.Web)!;
            Assert.Equal(answer.Reference, guided);
            var imported = new TimelineFactGuidedWireOrigin("Imported", new(original.CandidateId, original.SourceFingerprint,
                passage.Id, passage.Field, passage.AnswerReference), null, passage.Start, passage.Length, passage.Text!);
            var go = new TimelineFactGuidedWireOrigin("GUIDED", null, guided, answer.Start, answer.Length, answer.Text);
            var vo = ns == "GUIDED" ? go : imported;
            if (mode == "emoji") vo = vo with { Start = vo.Quote.IndexOf("😀", StringComparison.Ordinal) + vo.Start, Length = 2, Quote = "😀" };
            var current = PacketPayload(provider!, "h4b2-current").Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            var p = current.Passages.Single(x => x.Field == "Title");
            var origin = new TimelineFactGuidedWireOrigin("Current", new(current.CandidateId, current.SourceFingerprint,
                p.Id, p.Field, p.AnswerReference), null, p.Start, p.Length, p.Text!);
            var bad = mode switch
            {
                "reference" => vo with { Source = vo.Source! with { AnswerReference = "foreign" } },
                "generation" => vo with { Source = vo.Source! with { AnswerReference = passage.AnswerReference!.Replace(
                    $"generation:{question.ExtractionGenerationId:N}", $"generation:{Guid.NewGuid():N}", StringComparison.Ordinal) } },
                "namespace" => ns == "Imported" ? vo with { Namespace = "Original" } : vo with { Guided = guided with { Namespace = "Imported" } },
                "owner" => vo with { Guided = guided with { OwnerId = Guid.NewGuid() } },
                "session" => vo with { Guided = guided with { SessionId = Guid.NewGuid() } },
                "question" => vo with { Guided = guided with { QuestionId = Guid.NewGuid() } },
                "answer" => vo with { Guided = guided with { AnswerId = Guid.NewGuid() } },
                "entry" => vo with { Guided = guided with { Candidate = guided.Candidate with { EntryId = Guid.NewGuid() } } },
                "requester" => ns == "Imported" ? vo with { Source = vo.Source! with { CandidateId = current.CandidateId } }
                    : vo with { Guided = guided with { Candidate = current.CandidateId } },
                "quote" => vo with { Quote = new string('x', vo.Length) },
                "surrogate" => vo with { Start = vo.Start + vo.Quote.IndexOf("😀", StringComparison.Ordinal) + 1, Length = 1, Quote = "?" },
                "range" => vo with { Start = vo.Start + vo.Length },
                _ => vo
            };
            var root = PacketPayload(provider!, "h4b2-history").Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web)!;
            Assert.Equal(root.TotalPassages, root.Passages.Count);
            var hp = root.Passages.Single(x => x.Field == "Title");
            var ho = new TimelineFactGuidedWireOrigin("Historical", null, null, hp.Start, hp.Length, hp.Text!, new(root.ReturnId, hp.Id));
            if (mode == "root") ho = ho with { HistoricalSource = ho.HistoricalSource! with { ReturnId = Guid.NewGuid() } };
            var h = new TimelineFactGuidedWireTarget("Historical", fact.Id, fact.SourceFingerprint, null, null);
            var v = new TimelineFactGuidedWireTarget("Virtual", null, null, output.Id.SessionId, output.Id.Value);
            var addition = new TimelineFactGuidedWireAddition("Mixed answer replacement", "delivery", "Work", p.Text!, [origin, origin]);
            var claimed = full.Deserialize<TimelineFactGuidedContextPayload>(JsonSerializerOptions.Web)!.Proof!.Addition;
            var ha = new TimelineFactGuidedWireAssessment(h, 0, fact.Claim, root.Passages.Single(x => x.Field == "Answer").Text,
                [ho], addition.Text, addition.SourceQuote, "Contradiction", true, "same scope", "H4b2 genuine originals");
            var va = ha with { Target = v, TargetClaim = mode == "metadata" ? claimed.Claim + "?" : claimed.Claim,
                TargetQuote = claimed.SourceQuote, TargetOrigins = ns == "Both" ? [imported, go, imported] : [vo, bad, vo] };
            var alternative = va with { InvalidatingAdditionIndex = 1 };
            if (mode == "late-alternative") alternative = alternative with { TargetOrigins = [vo, vo, vo with { Quote = new string('x', vo.Length) }] };
            var json = JsonSerializer.SerializeToNode(new TimelineFactGuidedReviewResult([addition, addition],
                [new(v, "virtual", 0), new(h, "historical", 0), new(v, "alternative", 1)], [], [va, ha, alternative]), TimelineFactGuidedReviewContract.Json)!;
            json["invalidationAssessments"]![1]!["targetOrigins"] = new JsonArray(JsonValue.Create(JsonSerializer.Serialize(
                new object[] { ho.HistoricalSource!.ReturnId, ho.HistoricalSource.PassageId, ho.Start, ho.Length, ho.Quote })));
            return new JsonObject { ["role"] = "assistant", ["content"] = json.ToJsonString(new() { WriteIndented = true }) };
        });
    }

    /// <summary>Checks exact original answer provenance for the mixed route.</summary>
    [Theory]
    [InlineData("Imported", "whole")]
    [InlineData("GUIDED", "whole")]
    [InlineData("Both", "whole")]
    [InlineData("Imported", "emoji")]
    [InlineData("GUIDED", "emoji")]
    [InlineData("Imported", "reference")]
    [InlineData("Imported", "generation")]
    [InlineData("Imported", "namespace")]
    [InlineData("GUIDED", "namespace")]
    [InlineData("GUIDED", "owner")]
    [InlineData("GUIDED", "session")]
    [InlineData("GUIDED", "question")]
    [InlineData("GUIDED", "answer")]
    [InlineData("GUIDED", "entry")]
    [InlineData("Imported", "requester")]
    [InlineData("GUIDED", "requester")]
    [InlineData("Imported", "quote")]
    [InlineData("GUIDED", "quote")]
    [InlineData("Imported", "surrogate")]
    [InlineData("GUIDED", "surrogate")]
    [InlineData("Imported", "range")]
    [InlineData("GUIDED", "range")]
    [InlineData("Imported", "root")]
    [InlineData("GUIDED", "metadata")]
    [InlineData("Imported", "late-alternative")]
    [InlineData("GUIDED", "late-alternative")]
    [InlineData("Imported", "missing-answer")]
    [InlineData("GUIDED", "missing-answer")]
    public async Task H4b2_mixed_answer_originals(string ns, string mode)
    {
        using var f = await SourceFixture.CreateH4b2Async();
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            using var provider = H4b2Provider(f, ns, mode);
            using var http = new HttpClient(provider);
            var owner = f.Conversation();
            if (ns == "GUIDED" && mode == "namespace")
            {
                // The typed namespace is rejected by the wire contract before completion.
                var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => ExecuteMixed(owner, http, f));
                Assert.Equal("Invalid unadmitted guided review wire.", error.Message);
                Assert.Same(error, owner.Failure);
                Assert.Equal(4, provider.Requests.Count);
                Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
                return;
            }
            var execution = await ExecuteMixed(owner, http, f);
            var raw = execution.UnadmittedResult.GetRawText();
            var parsed = TimelineFactGuidedReviewContract.Parse(raw);
            Assert.All(parsed.InvalidationAssessments, a => Assert.NotEmpty(a.TargetOrigins));
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            if (mode is not ("whole" or "emoji"))
            {
                var error = Assert.IsType<TimelineFactConflictException>(await Record.ExceptionAsync(() => IssueMixed(owner, execution, f)));
                Assert.Same(error, owner.Failure);
                Assert.Same(error, await Record.ExceptionAsync(() => IssueMixed(owner, execution, f)));
            }
            else
            {
                var response = await IssueMixed(owner, execution, f);
                Assert.Same(response, await IssueMixed(owner, execution, f));
                Assert.Equal(raw, response.ParsedResponse.GetRawText());
                Assert.Equal(new[] { 0, 1, 2 }, response.Intents.Select(x => Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(x.Original).AssessmentIndex));
                foreach (var intent in response.Intents)
                {
                    var native = Assert.IsType<TimelineFactGuidedIntentOriginal.Native>(intent.Original);
                    Assert.Equal(parsed.Invalidations[intent.Id.LocalIndex], native.Invalidation);
                    Assert.Equal(JsonSerializer.Serialize(parsed.InvalidationAssessments[native.AssessmentIndex]), JsonSerializer.Serialize(native.Assessment));
                    Assert.Equal(response.Outputs[native.Invalidation.InvalidatingAdditionIndex].Id, intent.Cause);
                }
                var next = f.State.Prepare(f.State.Anchor, f.State.Identity, [response], response.Outputs.Select(x => x.Id), [response.Intents[1].Id]).Next;
                var withdrawn = next.Prepare(next.Anchor, next.Identity, [], [], []).Next;
                var opened = f.Opened.Count;
                var delivery = new TimelineFactGuidedContextDelivery(withdrawn.Anchor);
                var reference = new TimelineFactGuidedReference.Virtual(response.Outputs[0].Id);
                var full = Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload;
                Assert.Equal(raw, full.Proof!.OriginalResponse.ParsedResponse.GetRawText());
                Assert.Equal(full.ReturnId, Assert.IsType<TimelineFactGuidedContextReturn.Prepared>(delivery.PrepareReturn(withdrawn, reference)).Payload.PreviousSuccessfulReturnId);
                Assert.Equal(opened, f.Opened.Count);
            }
            Assert.Equal(raw, execution.UnadmittedResult.GetRawText());
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(4, provider.Requests.Count);
            Assert.Equal(3, execution.RetainedEvidence.Count);
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        });
    }
    // End H4b2 Mixed answer origins.

    // Begin H4b2 joint answer freshness.
    /// <summary>Introduces targeted freshness drift for the joint answer route.</summary>
    private static async Task H4b2FreshnessChangeAsync(SourceFixture f, string change)
    {
        if (change == "source") { await f.ChangeAsync("source"); return; }
        // Mutate the producer's ACTUAL persisted answer, not the Historical target's answer.
        var original = Assert.Single(f.Input.Original.Questions);
        Assert.Equal(f.PersistedAnswerId, original.ExtractionAnswerId);
        await using var db = (DbContext)typeof(SourceFixture).GetMethod("Raw",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(f, [false])!;
        var answer = await db.Set<TimelineEntryClarification>().SingleAsync(x => x.Id == original.ExtractionAnswerId);
        // The completed snapshot carries a predecessor's answer; their generation IDs need not equal.
        Assert.Equal(f.Input.Original.Generation!.Id, original.ExtractionGenerationId);
        Assert.Equal(original.Question, answer.Question);
        Assert.Equal(original.Answer, answer.Answer);
        answer.Answer += " H4b2 actual answer drift";
        await db.SaveChangesAsync();
    }

    /// <summary>Checks final revalidation of joint answer evidence across admission, publication, and cache reuse.</summary>
    [Theory]
    [InlineData(false, false, "source")]
    [InlineData(false, true, "source")]
    [InlineData(true, false, "source")]
    [InlineData(true, true, "source")]
    [InlineData(false, false, "actual-answer")]
    [InlineData(false, true, "actual-answer")]
    [InlineData(true, false, "actual-answer")]
    [InlineData(true, true, "actual-answer")]
    public async Task H4b2_joint_answer_final_owned_fences(bool cached, bool publication, string change)
    {
        using var f = await SourceFixture.CreateH4b2Async();
        string? expectedRows = null;
        await f.ReadOnlyAsync(async () =>
        {
            using var usage = AgentCostSession.Start();
            async Task<(TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution, AgentExecutionBudget Budget)> Execute()
            {
                var owner = f.Conversation();
                using var provider = H4b2Provider(f, "Both", "whole");
                using var http = new HttpClient(provider);
                var execution = await ExecuteMixed(owner, http, f);
                // Later caller/freshness checks run outside this ambient execution budget.
                var budget = f.ObservedBudget!;
                Assert.NotNull(budget);
                Assert.Equal(4, provider.Requests.Count);
                Assert.Equal(4, budget.ProviderCallCount);
                Assert.Equal(3, execution.RetainedEvidence.Count);
                var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
                Assert.NotEmpty(Assert.Single(parsed.InvalidationAssessments, x => x.Target.Namespace == "Historical").TargetOrigins);
                Assert.All(parsed.InvalidationAssessments.Where(x => x.Target.Namespace == "Virtual"), assessment =>
                {
                    Assert.Contains(assessment.TargetOrigins, x => x.Namespace == "Imported");
                    Assert.Contains(assessment.TargetOrigins, x => x.Namespace == "GUIDED");
                });
                return (owner, execution, budget);
            }
            Task<TimelineFactGuidedReviewAdmission> Admit((TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution, AgentExecutionBudget Budget) run)
                => TimelineFactGuidedReviewAdmission.AdmitMixedAsync(run.Owner, run.Execution, f.Input, f.Handle,
                    f.Operation, f.State, f.Caller, f.Store, f.Catalogue, f.Open);
            Task<TimelineFactGuidedResponse> Issue((TimelineFactGuidedToolConversation Owner, TimelineFactGuidedExecution Execution, AgentExecutionBudget Budget) run)
                => IssueMixed(run.Owner, run.Execution, f);
            var control = await Execute();
            var opened = f.Opened.Count;
            await Admit(control);
            var admissionOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            var stable = await Issue(control);
            var coldOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            Assert.Same(stable, await Issue(control));
            var cachedOpens = f.Opened.Count - opened;
            opened = f.Opened.Count;
            await Admit(control);
            var cachedAdmissionOpens = f.Opened.Count - opened;
            Assert.True(admissionOpens > 0 && cachedOpens > 0);
            Assert.Equal(admissionOpens, cachedAdmissionOpens);
            Assert.Equal(admissionOpens + cachedOpens, coldOpens);
            Assert.Equal(4, control.Budget.ProviderCallCount);
            var run = await Execute();
            var prior = cached ? await Issue(run) : null;
            var priorJson = prior?.ParsedResponse.GetRawText();
            var ids = prior?.Outputs.Select(x => x.Id).ToArray();
            var producer = f.State.Responses.Single().ResolveNativeSource(f.State, f.State.Anchor, f.State.Catalogue.Single());
            var producerJson = producer.RetainedEvidence.GetRawText();
            var raw = run.Execution.UnadmittedResult.GetRawText();
            var accounting = JsonSerializer.Serialize(usage.GetSnapshot());
            var progress = JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline));
            var questions = JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline));
            opened = f.Opened.Count;
            // Explicit cached-owner readmission is NOT a native Mixed cache-hit admission.
            var boundary = publication ? (cached ? cachedOpens : coldOpens) : (cached ? cachedAdmissionOpens : admissionOpens);
            var fired = 0;
            Exception? hookFailure = null;
            f.OnOpen = count =>
            {
                if (count != opened + boundary) return;
                fired = count;
                f.OnOpen = null;
                // Do not leak a context under construction if fixture mutation itself fails.
                try { H4b2FreshnessChangeAsync(f, change).GetAwaiter().GetResult(); }
                catch (Exception failure) { hookFailure = failure; }
                expectedRows = f.Image();
            };
            var error = await Record.ExceptionAsync(async () => { if (publication) await Issue(run); else await Admit(run); });
            f.OnOpen = null;
            Assert.Null(hookFailure);
            Assert.Equal(opened + boundary, fired);
            Assert.NotNull(expectedRows);
            Assert.Equal(fired + 2, f.Opened.Count);
            log.WriteLine($"H4b2 joint cached={cached} publication={publication} change={change} controlAdmission={admissionOpens} "
                + $"controlCachedAdmission={cachedAdmissionOpens} controlCold={coldOpens} controlCached={cachedOpens} FIRED={fired - opened} total={f.Opened.Count - opened}");
            Assert.IsType<TimelineFactConflictException>(error);
            Assert.Same(error, run.Owner.Failure);
            Assert.Same(error, await Record.ExceptionAsync(() => Issue(run)));
            Assert.Equal(raw, run.Execution.UnadmittedResult.GetRawText());
            Assert.Equal(producerJson, producer.RetainedEvidence.GetRawText());
            if (prior is not null)
            {
                Assert.Equal(priorJson, prior.ParsedResponse.GetRawText());
                Assert.Equal(ids, prior.Outputs.Select(x => x.Id));
            }
            Assert.Equal(4, run.Budget.ProviderCallCount);
            Assert.Equal(accounting, JsonSerializer.Serialize(usage.GetSnapshot()));
            Assert.Equal(progress, JsonSerializer.Serialize(f.Store.GetProgress(f.Handle, f.Input.Baseline)));
            Assert.Equal(questions, JsonSerializer.Serialize(f.Store.GetQuestions(f.Handle, f.Input.Baseline)));
            Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        }, () => expectedRows);
    }
    // End H4b2 joint answer freshness.

    /// <summary>Checks that measurement exits do not call the hook and that a null hook keeps legacy counting.</summary>
    [Fact]
    public void Measurement_exits_before_hook_and_null_hook_keeps_legacy_counter_behavior()
    {
        var calls = 0;
        var counter = new TimelineFactReviewRequestCounter { ActualRequest = (_, _, _, _) => calls++ };
        ChatMessage[] messages = [new(ChatRole.User, "literal")];
        var options = new ChatOptions { MaxOutputTokens = 4096 };
        counter.BeginMeasurement();
        Assert.Throws<AgentInputBudgetException>(() => counter.CountTokens(messages, options, default));
        Assert.Equal(0, calls);
        counter.EndMeasurement();
        Assert.Equal(counter.Measurement, counter.CountTokens(messages, options, default));
        Assert.Equal(1, calls);
        counter.ActualRequest = null;
        Assert.Equal(counter.Measurement, counter.CountTokens(messages, options, default));
        Assert.Equal(1, calls);
    }
}
