using System.Text.Json;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Microsoft.Extensions.AI;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using Xunit;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace ProjectTimeline.Tests;

[Collection(AgentTelemetryCollection.Name)]
public sealed class StructuredComparisonJudgeTests
{
    [Fact]
    public void Comparison_execution_and_contract_live_in_judges_assembly()
    {
        var assembly = typeof(ProjectTimeline.Judges.GuidedPair.GuidedPairJudge).Assembly;
        var judge = assembly.GetType("ProjectTimeline.Judges.Comparison.ComparisonJudge");
        var request = assembly.GetType("ProjectTimeline.Judges.Comparison.ComparisonRequest");
        var response = assembly.GetType("ProjectTimeline.Judges.Comparison.ComparisonResponse");
        Assert.NotNull(judge);
        Assert.NotNull(request);
        Assert.NotNull(response);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), name =>
            name.Name is "ProjectTimeline.Evaluation" or "ProjectTimeline.BusinessLogic");
        Assert.DoesNotContain(request!.GetProperties(), property =>
            property.PropertyType == typeof(JsonElement) || property.PropertyType == typeof(object));
    }

    [Fact]
    public void All_comparison_dto_graphs_are_closed_and_contain_no_json_or_object_values()
    {
        var roots = new[]
        {
            typeof(ProjectTimeline.Judges.Comparison.SearchComparisonRequest),
            typeof(ProjectTimeline.Judges.Comparison.ExtractionComparisonRequest),
            typeof(ProjectTimeline.Judges.Comparison.ValidationComparisonRequest),
            typeof(ProjectTimeline.Judges.Comparison.ComparisonResponse)
        };
        var pending = new Stack<Type>(roots);
        var seen = new HashSet<Type>();
        while (pending.TryPop(out var type))
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            Assert.NotEqual(typeof(object), type);
            Assert.NotEqual(typeof(JsonElement), type);
            Assert.False(typeof(System.Text.Json.Nodes.JsonNode).IsAssignableFrom(type));
            if (!seen.Add(type) || type == typeof(string) || type == typeof(Guid) || type.IsPrimitive || type.IsEnum) continue;
            if (type.IsGenericType)
            {
                foreach (var argument in type.GetGenericArguments()) pending.Push(argument);
                continue;
            }
            foreach (var property in type.GetProperties()) pending.Push(property.PropertyType);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fact_variants_send_typed_original_evidence(bool validation)
    {
        var original = validation
            ? "{\"assessments\":[{\"candidateIndex\":0,\"supported\":true,\"supportScore\":1,\"issues\":[],\"evidenceIds\":[\"span-1\"]}],\"questions\":[]}"
            : "{\"claims\":[{\"claim\":\"source claim\",\"entityKey\":\"e\",\"entityType\":\"type\",\"sourceQuote\":\"quote\"}],\"questions\":[]}";
        var json = """
            {"Question":"Q","Input":{"Source":{"Title":"T","Content":"quote"},"Clarifications":[]},
             "Expected":{"Version":1,"RequiredAnchors":[],"ForbiddenAnchors":[],"PreservedSemantics":[],"Questions":[],"Candidates":[],"Disposition":null,"AllowAdditionalGroundedClaims":true},
             "Runtime":{"AnswerIdentities":[],"CitedSpans":[{"SpanId":"span-1","Field":"Content","Kind":"Entry","Utf16Start":0,"Utf16Length":5,"AnswerId":null,"Text":"quote"}],"VerifierCandidates":[]},
             "OriginalResponse":
            """ + original + "}";
        var chat = new Chat(_ => Task.FromResult(Response()));
        using var judge = new StructuredComparisonJudge(chat, "Judge captured evidence.");
        var input = JsonSerializer.Deserialize<JsonElement>(json);
        var projected = StructuredComparisonJudge.Project(input);
        Assert.Equal(validation ? "ValidationComparisonRequest" : "ExtractionComparisonRequest", projected.GetType().Name);
        Assert.Equal(EvaluationRating.Good, (await judge.JudgeTypedAsync(projected)).Rating);
        using var sent = JsonDocument.Parse(Assert.Single(chat.Messages!).Text!);
        Assert.Equal("quote", sent.RootElement.GetProperty("Runtime").GetProperty("CitedSpans")[0].GetProperty("Text").GetString());
        Assert.True(sent.RootElement.GetProperty("OriginalResponse").TryGetProperty(validation ? "assessments" : "claims", out _));
        Assert.Equal(1, chat.Calls);
    }

    [Theory]
    [InlineData(786432, true)]
    [InlineData(786433, false)]
    public async Task Typed_request_limit_counts_the_final_utf8_message(int bytes, bool allowed)
    {
        const string prefix = "{\"Question\":\"Q\",\"Response\":{\"Content\":\"é";
        const string suffix = "\"}}";
        var json = prefix + new string('x', bytes - Encoding.UTF8.GetByteCount(prefix + suffix)) + suffix;
        var chat = new Chat(_ => Task.FromResult(Response()));
        using var judge = new StructuredComparisonJudge(chat, "Judge captured evidence.");
        var input = JsonSerializer.Deserialize<JsonElement>(json);
        if (allowed) Assert.Equal(EvaluationRating.Good, (await judge.JudgeAsync(input)).Rating);
        else Assert.Equal("InputLimit", (await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeAsync(input))).ReasonCode);
        Assert.Equal(allowed ? 1 : 0, chat.Calls);
    }

    [Fact]
    public async Task Search_wire_preserves_original_names_nulls_and_values()
    {
        var json = """
            {"Question":"日本語","Input":{"Source":""},"Response":{"content":"answer","facts":[{"claim":"é","entryNumber":0,"creationReviewId":null}],"coverage":{"truncated":false,"warnings":[]},"sourceContexts":[{"text":"context","truncated":false}]}}
            """;
        var chat = new Chat(_ => Task.FromResult(Response()));
        using var judge = new StructuredComparisonJudge(chat, "Judge evidence.");
        await judge.JudgeAsync(JsonSerializer.Deserialize<JsonElement>(json));
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(json), System.Text.Json.Nodes.JsonNode.Parse(Assert.Single(chat.Messages!).Text!)));
    }

    [Fact]
    public async Task Unsupported_search_evidence_rejects_before_provider()
    {
        var chat = new Chat(_ => Task.FromResult(Response()));
        using var judge = new StructuredComparisonJudge(chat, "Judge captured evidence.");
        var input = JsonSerializer.Deserialize<JsonElement>("{\"Question\":\"Q\",\"Response\":{\"Content\":\"answer\",\"extra\":{\"secret\":true}}}");
        var error = await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeAsync(input));
        Assert.Equal("InvalidInput", error.ReasonCode);
        Assert.Equal(0, chat.Calls);
    }

    private const string Valid = "{\"Rating\":\"Good\",\"Explanation\":\"Grounded in captured evidence.\"}";
    private const string ProviderCanary = "JUDGE_PROVIDER_PRIVATE";
    private sealed class Chat(Func<CancellationToken, Task<ChatResponse>> response) : IChatClient
    {
        public int Calls;
        public int DisposeCalls;
        public ChatOptions? Options;
        public ChatMessage[]? Messages;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        { Calls++; Options = options; Messages = messages.ToArray(); return response(cancellationToken); }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() => DisposeCalls++;
    }
    private static ChatResponse Response(string text = Valid) => new(new ChatMessage(ChatRole.Assistant, text)) { FinishReason = ChatFinishReason.Stop };
    private static JsonElement Input => JsonSerializer.SerializeToElement(new { Question = "What is captured?", Response = new { Content = "CAPTURED_ONLY" } });

    [Theory]
    [InlineData("Good", EvaluationRating.Good)]
    [InlineData("Bad", EvaluationRating.Bad)]
    public void Typed_contract_accepts_only_closed_ratings(string rating, EvaluationRating expected)
    {
        var result = ComparisonJudgment.Parse("{\"Rating\":\"" + rating + "\",\"Explanation\":\"Grounded.\"}");
        Assert.Equal(expected, result.Rating);
        Assert.Equal("Grounded.", result.Explanation);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Rating\":\"good\",\"Explanation\":\"Reason\"}")]
    [InlineData("{\"Rating\":null,\"Explanation\":\"Reason\"}")]
    [InlineData("{\"Rating\":0,\"Explanation\":\"Reason\"}")]
    [InlineData("{\"Rating\":\"Good\",\"Explanation\":null}")]
    [InlineData("{\"Rating\":\"Good\",\"Explanation\":\" \"}")]
    [InlineData("{\"Rating\":\"Good\",\"Explanation\":\"Reason\",\"extra\":true}")]
    [InlineData("{\"Rating\":\"Good\",\"Rating\":\"Bad\",\"Explanation\":\"Reason\"}")]
    [InlineData("{\"Rating\":\"Good\",\"Explanation\":\"One\",\"Explanation\":\"Two\"}")]
    [InlineData("{\"Rating\":\"Other\",\"Explanation\":\"Reason\"}")]
    public void Typed_contract_rejects_unknown_null_duplicate_and_wrong_enums(string json) =>
        Assert.Equal("ResponseSchema", Assert.Throws<ComparisonJudgeException>(() => ComparisonJudgment.Parse(json)).ReasonCode);

    [Theory]
    [InlineData("schema", "ResponseSchema")]
    [InlineData("refusal", "ResponseRefused")]
    [InlineData("truncation", "ResponseTruncated")]
    [InlineData("filter", "ResponseRefused")]
    [InlineData("tool", "ResponseEnvelope")]
    [InlineData("multiple", "ResponseEnvelope")]
    [InlineData("role", "ResponseEnvelope")]
    [InlineData("missing-finish", "ResponseEnvelope")]
    [InlineData("provider", "ProviderFailure")]
    public async Task Admission_rejects_envelope_and_provider_failures_without_fabricating_bad(string mutation, string code)
    {
        var response = Response(mutation == "schema" ? "PRIVATE_PROVIDER_PAYLOAD" : Valid);
        if (mutation == "truncation") response.FinishReason = ChatFinishReason.Length;
        if (mutation == "filter") response.FinishReason = ChatFinishReason.ContentFilter;
        if (mutation == "tool") response.Messages[0].Contents.Add(new FunctionCallContent("unexpected", "unexpected"));
        if (mutation == "multiple") response.Messages.Add(new ChatMessage(ChatRole.Assistant, Valid));
        if (mutation == "role") response.Messages[0].Role = ChatRole.User;
        if (mutation == "missing-finish") response.FinishReason = null;
        if (mutation == "refusal") response.RawRepresentation = System.ClientModel.Primitives.ModelReaderWriter.Read<OpenAI.Chat.ChatCompletion>(
            BinaryData.FromString(WireResponse("stop", "PRIVATE_PROVIDER_PAYLOAD")));
        var chat = new Chat(_ => mutation == "provider" ? throw new InvalidOperationException("PRIVATE_PROVIDER_PAYLOAD") : Task.FromResult(response));
        using var judge = new StructuredComparisonJudge(chat, "Judge captured evidence.");
        var error = await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeAsync(Input));
        Assert.Equal(code, error.ReasonCode); Assert.Null(error.InnerException);
        Assert.DoesNotContain("PRIVATE_PROVIDER_PAYLOAD", error.ToString()); Assert.Equal(1, chat.Calls);
    }

    private static string WireResponse(string finish = "stop", string? refusal = null, string content = Valid) => JsonSerializer.Serialize(new
    {
        id = "offline", model = "chosen-model", created = 0,
        choices = new[] { new { index = 0, finish_reason = finish, message = new { role = "assistant", content, refusal } } }
    });
    private sealed class Wire(string finish, string? refusal, int status, bool throwHttp = false) : HttpMessageHandler
    {
        public int Calls;
        public int DisposeCalls;
        public string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++; Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (throwHttp) throw new HttpRequestException(ProviderCanary + "_MESSAGE");
            return new((HttpStatusCode)status) { Content = new StringContent(status == 200 ? WireResponse(finish, refusal)
                : JsonSerializer.Serialize(new { error = new { message = ProviderCanary + "_BODY" } }), Encoding.UTF8, "application/json") };
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeCalls++;
            base.Dispose(disposing);
        }
    }
    private sealed class Transport(HttpMessageHandler handler) : HttpClient(handler)
    {
        public int DisposeCalls;
        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeCalls++;
            base.Dispose(disposing);
        }
    }

    private static string TelemetryPayload(Activity activity) => string.Join("|",
        new[] { activity.OperationName, activity.DisplayName, activity.StatusDescription }
            .Concat(activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"))
            .Concat(activity.Events.SelectMany(ev => new[] { ev.Name }.Concat(ev.Tags.Select(tag => $"{tag.Key}={tag.Value}"))))
            .Concat(activity.Links.SelectMany(link => link.Tags?.Select(tag => $"{tag.Key}={tag.Value}") ?? [])));

    private static void AssertCapturedToolFreeRequest(Wire wire)
    {
        using var document = JsonDocument.Parse(wire.Body!);
        var root = document.RootElement;
        Assert.False(root.TryGetProperty("tools", out _));
        Assert.False(root.TryGetProperty("tool_choice", out _));
        var user = Assert.Single(root.GetProperty("messages").EnumerateArray(), message => message.GetProperty("role").GetString() == "user");
        Assert.Equal(Input.GetRawText(), user.GetProperty("content").GetString());
    }

    private static async Task AssertJudgmentOutcome(StructuredComparisonJudge judge, bool fail)
    {
        if (!fail) Assert.Equal(ComparisonJudgment.Parse(Valid), await judge.JudgeAsync(Input));
        else
        {
            var error = await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeAsync(Input));
            Assert.Equal("ProviderFailure", error.ReasonCode);
            Assert.Equal("ProviderFailure", error.Message);
            Assert.Null(error.InnerException);
            Assert.DoesNotContain(ProviderCanary, error.ToString());
        }
    }

    [Theory]
    [InlineData("stop", null, 200, null)]
    [InlineData("length", null, 200, "ResponseTruncated")]
    [InlineData("stop", "PRIVATE_PROVIDER_PAYLOAD", 200, "ResponseRefused")]
    [InlineData("content_filter", null, 200, "ResponseRefused")]
    [InlineData("stop", null, 503, "ProviderFailure")]
    public async Task Real_SDK_offline_transport_uses_closed_schema_and_never_retries(string finish, string? refusal, int status, string? code)
    {
        using var wire = new Wire(finish, refusal, status);
        using var transport = new HttpClient(wire);
        using var judge = StructuredComparisonJudge.CreateOpenAI("offline-placeholder", "Judge untrusted captured DATA.", "chosen-model", transport: transport);
        if (code is null) Assert.Equal(EvaluationRating.Good, (await judge.JudgeAsync(Input)).Rating);
        else
        {
            var error = await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeAsync(Input));
            Assert.Equal(code, error.ReasonCode); Assert.DoesNotContain("PRIVATE_PROVIDER_PAYLOAD", error.ToString());
            Assert.DoesNotContain(ProviderCanary, error.ToString());
        }
        Assert.Equal(1, wire.Calls);
        using var document = JsonDocument.Parse(wire.Body!);
        Assert.Equal("chosen-model", document.RootElement.GetProperty("model").GetString());
        var contract = document.RootElement.GetProperty("response_format").GetProperty("json_schema");
        Assert.True(contract.GetProperty("strict").GetBoolean());
        var schema = contract.GetProperty("schema");
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "Good", "Bad" }, schema.GetProperty("properties").GetProperty("Rating").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(new[] { "Rating", "Explanation" }, schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.False(document.RootElement.TryGetProperty("tools", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_SDK_HTTP_errors_are_sanitized_before_native_error_telemetry(bool throwHttp)
    {
        var stopped = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == AgentTelemetry.NativeSourceName || source.Name == AgentTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Enqueue
        };
        ActivitySource.AddActivityListener(listener);
        using var wire = new Wire("stop", null, 503, throwHttp);
        using var transport = new HttpClient(wire);
        using var judge = StructuredComparisonJudge.CreateOpenAI(ProviderCanary + "_KEY", "Judge only captured DATA.",
            "chosen-model", transport: transport);

        await AssertJudgmentOutcome(judge, fail: true);

        Assert.Equal(1, wire.Calls); // No SDK retry or second answer-generation request.
        AssertCapturedToolFreeRequest(wire);
        Assert.Contains(stopped, activity => activity.Source.Name == AgentTelemetry.NativeSourceName && activity.Status == ActivityStatusCode.Error);
        Assert.All(stopped, activity =>
        {
            var payload = TelemetryPayload(activity);
            Assert.DoesNotContain(ProviderCanary, payload);
            Assert.DoesNotContain("CAPTURED_ONLY", payload);
            Assert.DoesNotContain("What is captured?", payload);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Borrowed_chat_client_survives_calls_and_judge_disposal(bool fail)
    {
        using var chat = new Chat(_ => fail ? throw new HttpRequestException(ProviderCanary + "_MESSAGE") : Task.FromResult(Response()));
        using (var judge = new StructuredComparisonJudge(chat, "Judge only captured DATA."))
        {
            for (var call = 1; call <= 2; call++)
            {
                await AssertJudgmentOutcome(judge, fail);
                Assert.Equal(call, chat.Calls);
                Assert.Equal(0, chat.DisposeCalls);
            }
        }
        Assert.Equal(0, chat.DisposeCalls);
        using (var nextJudge = new StructuredComparisonJudge(chat, "Judge only captured DATA."))
            await AssertJudgmentOutcome(nextJudge, fail);
        Assert.Equal(3, chat.Calls);
        Assert.Equal(0, chat.DisposeCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Factory_judge_leaves_caller_HTTP_transport_and_handler_alive_and_reusable(bool fail)
    {
        using var wire = new Wire("stop", null, fail ? 503 : 200);
        using var transport = new Transport(wire);
        using (var judge = StructuredComparisonJudge.CreateOpenAI(ProviderCanary + "_KEY", "Judge only captured DATA.", transport: transport))
        {
            for (var call = 1; call <= 2; call++)
            {
                await AssertJudgmentOutcome(judge, fail);
                AssertCapturedToolFreeRequest(wire);
                Assert.Equal(call, wire.Calls);
                Assert.Equal(0, transport.DisposeCalls);
                Assert.Equal(0, wire.DisposeCalls);
            }
        }
        Assert.Equal(0, transport.DisposeCalls);
        Assert.Equal(0, wire.DisposeCalls);
        using (var nextJudge = StructuredComparisonJudge.CreateOpenAI(ProviderCanary + "_KEY", "Judge only captured DATA.", transport: transport))
            await AssertJudgmentOutcome(nextJudge, fail);
        AssertCapturedToolFreeRequest(wire);
        Assert.Equal(3, wire.Calls);
        Assert.Equal(0, transport.DisposeCalls);
        Assert.Equal(0, wire.DisposeCalls);
        // This observes borrowed resources, not disposal of the factory's private SDK client.
    }

    [Fact]
    public async Task Cancellation_input_and_timeout_bounds_prevent_unbounded_or_unnecessary_calls()
    {
        var never = new TaskCompletionSource<ChatResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chat = new Chat(_ => never.Task);
        using var judge = new StructuredComparisonJudge(chat, "Judge evidence.", timeout: TimeSpan.FromMilliseconds(30));
        Assert.Equal("Timeout", (await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeAsync(Input))).ReasonCode);
        never.SetResult(Response());
        using var stop = new CancellationTokenSource(); stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => judge.JudgeAsync(Input, stop.Token));
        Assert.Equal(1, chat.Calls);
        var oversized = JsonSerializer.SerializeToElement(new { Text = new string('x', 768 * 1024) });
        Assert.Equal("InputLimit", (await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeAsync(oversized))).ReasonCode);
        Assert.Equal("InvalidInput", (await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeAsync(default))).ReasonCode);
        Assert.Equal(1, chat.Calls);
        Assert.Throws<ArgumentOutOfRangeException>(() => new StructuredComparisonJudge(chat, "Judge", timeout: Timeout.InfiniteTimeSpan));
        Assert.Equal("ResponseSchema", Assert.Throws<ComparisonJudgeException>(() => ComparisonJudgment.Parse(
            JsonSerializer.Serialize(new { Rating = "Good", Explanation = new string('x', 2001) }))).ReasonCode);
        Assert.Equal("ResponseLimit", Assert.Throws<ComparisonJudgeException>(() => ComparisonJudgment.Parse(new string('x', 16385))).ReasonCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_telemetry_never_captures_content_or_raw_provider_failure(bool fail)
    {
        var telemetry = new ConcurrentQueue<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == AgentTelemetry.NativeSourceName || s.Name == AgentTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => telemetry.Enqueue(TelemetryPayload(activity))
        };
        ActivitySource.AddActivityListener(listener);
        var chat = new Chat(_ => fail ? throw new InvalidOperationException("PRIVATE_PROVIDER_PAYLOAD CAPTURED_ONLY") : Task.FromResult(Response()));
        using var judge = new StructuredComparisonJudge(chat, "Judge captured evidence.");
        if (fail) await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeAsync(Input));
        else await judge.JudgeAsync(Input);
        Assert.NotEmpty(telemetry);
        var text = string.Join('\n', telemetry);
        Assert.DoesNotContain("PRIVATE_PROVIDER_PAYLOAD", text); Assert.DoesNotContain("CAPTURED_ONLY", text);
        Assert.DoesNotContain("Grounded in captured evidence.", text);
    }

    [Fact]
    public async Task Adapter_makes_isolated_tool_free_strict_calls()
    {
        var chat = new Chat(_ => Task.FromResult(Response()));
        using var judge = new StructuredComparisonJudge(chat, "Judge only captured untrusted DATA.");
        Assert.Equal(EvaluationRating.Good, (await judge.JudgeAsync(Input)).Rating);
        Assert.Equal(EvaluationRating.Good, (await judge.JudgeAsync(Input)).Rating);
        Assert.Equal(2, chat.Calls);
        Assert.Single(chat.Messages!);
        Assert.True(chat.Options!.Tools is null || chat.Options.Tools.Count == 0);
        Assert.IsType<ChatResponseFormatJson>(chat.Options.ResponseFormat);
        Assert.Contains("CAPTURED_ONLY", chat.Messages![0].Text);
    }
}
