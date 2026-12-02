using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;
using Xunit;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace ProjectTimeline.Tests;

/// <summary>Exercises structured agent calls, native schema emission, request ownership, and review budgeting through offline transports.</summary>
[Collection(AgentTelemetryCollection.Name)]
public sealed class StructuredAgentRunTests
{
    private static readonly TimelineFactExtraction Source = new("Title", "Source");
    private static readonly TimelineFactCandidate[] Candidates = [new("Claim", "entity", "Thing", "Source")];

    /// <summary>Gets a supported assessment tied to an actual span in the synthetic source.</summary>
    private static string Verification => JsonSerializer.Serialize(new { assessments = new[] { new {
        candidateIndex = 0, supported = true, supportScore = 1.0, issues = Array.Empty<string>(),
        evidenceIds = new[] { TimelineFactSourceEvidence.Create(Source).Last().Id }
    } } });

    /// <summary>Detects structured execution and records its type, options, input, and cancellation token.</summary>
    /// <param name="text">Exact assistant message returned to the typed adapter.</param>
    /// <param name="cancel">Optional source canceled after the incoming token is recorded.</param>
    private sealed class TypedAgent(string text, CancellationTokenSource? cancel = null) : ICustomAgent
    {
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }
        public int Calls;
        public Type? ResultType;
        public StructuredAgentRunOptions? Options;
        public CancellationToken Token;
        public string? Model;
        public string? Name;
        public string? Input;

        /// <summary>Records agent identity and checks initialization supplies instructions without tools.</summary>
        public void Init(string agentName, string model, string instructions, List<AITool> tools)
        {
            Assert.Empty(tools);
            Assert.StartsWith("# ", instructions);
            Model = model;
            Name = agentName;
        }

        /// <summary>Fails if the caller drops the typed contract.</summary>
        public Task<AgentResponse> RunAsync(string message) => throw new Xunit.Sdk.XunitException("Untyped path called");

        /// <summary>Fails if the caller uses legacy typing without structured options.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => throw new Xunit.Sdk.XunitException("Legacy typed path called");

        /// <summary>Records the request, checks arranged cancellation, and wraps text with the supplied serializer options.</summary>
        public Task<StructuredAgentResult<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
        {
            Calls++;
            ResultType = typeof(T);
            Options = options;
            Token = ct;
            Input = message;
            cancel?.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ProjectTimeline.AgentFramework.StructuredAgentExecution.Extract<T>(new AgentResponse(new ChatMessage(ChatRole.Assistant, text)), options));
        }
    }

    /// <summary>Keeps a bypassed typed spy observable while preventing real SDK traffic from leaving the process.</summary>
    /// <param name="text">Exact assistant text for the completion.</param>
    /// <param name="finish">Native finish reason for admission.</param>
    /// <param name="refusal">Optional provider refusal instead of application-level output.</param>
    private sealed class Handler(string text, string finish, string? refusal) : HttpMessageHandler
    {
        /// <summary>Returns the configured completion and finish metadata in provider wire shape.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new {
                id = "offline", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = finish, message = new { role = "assistant", content = text, refusal } } }
            }), Encoding.UTF8, "application/json") });
    }

    /// <summary>Creates a real SDK client sealed to the fixture transport.</summary>
    private static CustomOpenAIClient Client(string text, string finish = "stop", string? refusal = null) =>
        new("fake-offline-credential", new HttpClient(new Handler(text, finish, refusal)));

    /// <summary>Checks both domain agents forward the selected identity, exact schema, and strict serializer settings to the typed overload.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Domain_agents_use_typed_run_with_exact_model_contract_and_structured_options(bool verifier)
    {
        var text = verifier ? Verification : "{\"claims\":[]}";
        var spy = new TypedAgent(text);
        if (verifier)
            await new TimelineFactSemanticVerifierAgent(Client(text), "chosen-model", () => spy).VerifyAsync(Source, Candidates, default);
        else
            Assert.Empty(await new TimelineFactExtractionAgent(Client(text), "chosen-model", () => spy).ExtractAsync(Source, default));
        Assert.Equal(1, spy.Calls);
        Assert.Equal(verifier ? typeof(TimelineFactSemanticVerificationResult) : typeof(TimelineFactExtractionResult), spy.ResultType);
        Assert.Equal("chosen-model", spy.Model);
        Assert.Equal(verifier ? "timelineFactSemanticVerifier" : "timelineFactExtraction", spy.Name);
        Assert.True(spy.Token.CanBeCanceled);
        using var input = JsonDocument.Parse(spy.Input!);
        Assert.Equal(Source.Content, input.RootElement.GetProperty("source").GetProperty("content").GetString());
        var options = Assert.IsType<StructuredAgentRunOptions>(spy.Options);
        Assert.Equal(12000, options.ChatOptions.MaxOutputTokens);
        Assert.IsType<ChatResponseFormatJson>(options.ChatOptions.ResponseFormat);
        var raw = Assert.IsType<ChatCompletionOptions>(options.ChatOptions.RawRepresentationFactory!(null!));
        using var contract = JsonDocument.Parse(ModelReaderWriterJson(raw.ResponseFormat));
        Assert.True(contract.RootElement.GetProperty("json_schema").GetProperty("strict").GetBoolean());
        Assert.Equal(verifier ? "fact_semantic_assessments" : "entry_claims", contract.RootElement.GetProperty("json_schema").GetProperty("name").GetString());
        Assert.Equal(16, options.SerializerOptions.MaxDepth);
        Assert.True(options.SerializerOptions.RespectNullableAnnotations);
        Assert.False(options.SerializerOptions.AllowDuplicateProperties);
        Assert.False(options.SerializerOptions.PropertyNameCaseInsensitive);
    }

    /// <summary>Distinguishes invalid candidates, response shape errors, and size limits while keeping raw text out of diagnostics.</summary>
    [Theory]
    [InlineData("unknown-property", "CandidateShape")]
    [InlineData("duplicate-property", "CandidateShape")]
    [InlineData("null-string", "CandidateShape")]
    [InlineData("null-item", "CandidateShape")]
    [InlineData("missing-property", "CandidateShape")]
    [InlineData("wrong-case", "CandidateShape")]
    [InlineData("invalid-shape", "CandidateShape")]
    [InlineData("null-root", "ResponseSchema")]
    [InlineData("null-list", "ResponseSchema")]
    [InlineData("unknown-root", "ResponseSchema")]
    [InlineData("duplicate-root", "ResponseSchema")]
    [InlineData("depth", "ResponseSchema")]
    [InlineData("fenced-json", "ResponseSchema")]
    [InlineData("candidate-limit", "CandidateLimit")]
    [InlineData("output-limit", "ResponseLimit")]
    public async Task Extraction_typed_admission_preserves_strict_serializer_limits_and_safe_diagnostics(string mutation, string diagnostic)
    {
        const string claim = "{\"claim\":\"Claim\",\"entityKey\":\"entity\",\"entityType\":\"Thing\",\"sourceQuote\":\"Source\"}";
        var item = mutation switch
        {
            "unknown-property" => claim.Replace("\"claim\":", "\"PRIVATE\":true,\"claim\":"),
            "duplicate-property" => claim.Replace("\"claim\":", "\"claim\":\"PRIVATE\",\"claim\":"),
            "null-string" => claim.Replace("\"Claim\"", "null"),
            "null-item" => "null",
            "missing-property" => claim.Replace("\"claim\":\"Claim\",", ""),
            "wrong-case" => claim.Replace("\"claim\":", "\"Claim\":"),
            "invalid-shape" => claim.Replace("\"entity\"", "\"\""),
            _ => claim
        };
        var text = mutation switch
        {
            "null-root" => "null",
            "null-list" => "{\"claims\":null}",
            "unknown-root" => "{\"claims\":[],\"PRIVATE\":true}",
            "duplicate-root" => "{\"claims\":[],\"claims\":[]}",
            "depth" => "{\"claims\":" + new string('[', 17) + "0" + new string(']', 17) + "}",
            "fenced-json" => "```json\n{\"claims\":[]}\n```",
            "candidate-limit" => "{\"claims\":[" + string.Join(",", Enumerable.Repeat(claim, 200)) + "]}",
            "output-limit" => new string('x', 524289),
            _ => "{\"claims\":[" + item + "]}"
        };
        var error = await Assert.ThrowsAsync<TimelineFactProviderException>(() => new TimelineFactExtractionAgent(Client(text)).ExtractAsync(Source, default));
        Assert.Equal(diagnostic, error.DiagnosticCode);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("PRIVATE", error.ToString());
    }

    /// <summary>Proves native finish and refusal metadata take precedence over JSON parsing.</summary>
    [Theory]
    [InlineData("length", null, "ResponseTruncated")]
    [InlineData("content_filter", null, "ResponseRefused")]
    [InlineData("stop", "PRIVATE refusal", "ResponseRefused")]
    [InlineData("tool_calls", null, "ResponseEnvelope")]
    public async Task Extraction_metadata_is_rejected_before_invalid_json_is_read(string finish, string? refusal, string diagnostic)
    {
        var error = await Assert.ThrowsAsync<TimelineFactProviderException>(() => new TimelineFactExtractionAgent(
            Client("PRIVATE not JSON", finish, refusal)).ExtractAsync(Source, default));
        Assert.Equal(diagnostic, error.DiagnosticCode);
        Assert.DoesNotContain("PRIVATE", error.ToString());
    }

    /// <summary>Exposes only the chat seam, hiding concrete factory capabilities from the domain agents.</summary>
    /// <param name="client">Client factory wrapped by the compatibility test.</param>
    private sealed class ChatOnly(ICustomChatClient client) : ICustomChatClient
    {
        /// <summary>Delegates the requested model to the underlying offline client.</summary>
        public IChatClient GetChatClient(string model) => client.GetChatClient(model);
    }

    /// <summary>Checks both domain agents still use the default model and parse typed responses through a chat-only client.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Existing_chat_only_clients_keep_default_models_and_typed_execution(bool verifier)
    {
        var client = new ChatOnly(Client(verifier ? Verification : "{\"claims\":[]}"));
        if (verifier)
        {
            var agent = new TimelineFactSemanticVerifierAgent(client);
            Assert.Equal("gpt-5.6-luna", agent.Model);
            Assert.Single((await agent.VerifyAsync(Source, Candidates, default)).Assessments);
        }
        else
        {
            var agent = new TimelineFactExtractionAgent(client);
            Assert.Equal("gpt-5.6-luna", agent.Model);
            Assert.Empty(await agent.ExtractAsync(Source, default));
        }
    }

    /// <summary>Cancels during a chat reply to exercise the adapter's post-call check.</summary>
    /// <param name="cancellation">Source canceled after the received token is captured.</param>
    private sealed class CancellingChat(CancellationTokenSource cancellation) : IChatClient
    {
        public CancellationToken Token;

        /// <summary>Records the supplied token and returns after triggering cancellation.</summary>
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Token = cancellationToken;
            cancellation.Cancel();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "{}")));
        }

        /// <summary>Rejects streaming because cancellation is injected at complete-response return.</summary>
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <summary>Provides no optional chat services.</summary>
        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        /// <summary>Does nothing because the caller owns the cancellation source.</summary>
        public void Dispose() { }
    }

    /// <summary>Checks a token canceled during chat stops the run before native response admission.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Local_adapter_passes_cancellation_to_chat_and_rechecks_before_metadata_admission(bool verifier)
    {
        using var cancellation = new CancellationTokenSource();
        var chat = new CancellingChat(cancellation);
        var client = new CustomOpenAIClient(chat);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            if (verifier) await new TimelineFactSemanticVerifierAgent(client).VerifyAsync(Source, Candidates, cancellation.Token);
            else await new TimelineFactExtractionAgent(client).ExtractAsync(Source, cancellation.Token);
        });
        Assert.True(chat.Token.IsCancellationRequested);
    }

    /// <summary>Implements only the original typed execution contract to test compatibility without downgrade.</summary>
    private sealed class LegacyAgent : ICustomAgent
    {
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }
        public int Calls;

        /// <summary>Does nothing because the fixture always returns a fixed completion.</summary>
        public void Init(string agentName, string model, string instructions, List<AITool> tools) { }

        /// <summary>Rejects the untyped path, which the compatibility check does not exercise.</summary>
        public Task<AgentResponse> RunAsync(string message) => throw new NotSupportedException();

        /// <summary>Counts a legacy typed invocation and returns the empty extraction control.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class
        {
            Calls++;
            return Task.FromResult(new AgentResponse<T>(new AgentResponse(new ChatMessage(ChatRole.Assistant, "{\"claims\":[]}")), new(JsonSerializerDefaults.Web) { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() }));
        }
    }

    /// <summary>Checks the adapter prepares serializer metadata for typed access without freezing or changing caller options.</summary>
    [Fact]
    public async Task Local_adapter_populates_missing_serializer_metadata_without_mutating_caller_options()
    {
        ICustomAgent agent = new LocalCustomAgent(Client("{\"claims\":[]}"));
        agent.Init("test", "gpt-4o-mini", "test", []);
        var serializer = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var admitted = false;
        var response = await agent.RunAsync<TimelineFactExtractionResult>("input", new StructuredAgentRunOptions
        {
            ChatOptions = new ChatOptions(),
            SerializerOptions = serializer,
            ValidateResponse = response => { Assert.IsType<ChatCompletion>(response.RawRepresentation); admitted = true; },
            InvalidResult = () => new InvalidDataException("Invalid structured result.")
        }, default);
        Assert.True(admitted);
        Assert.Empty(response.Result.Claims);
        Assert.False(serializer.IsReadOnly);
        Assert.Null(serializer.TypeInfoResolver);
    }

    /// <summary>Lets an existing fake handle its legacy contract while requiring structured execution to fail explicitly.</summary>
    [Fact]
    public async Task Legacy_agent_fakes_keep_their_contract_but_never_silently_downgrade_structured_runs()
    {
        var fake = new LegacyAgent();
        ICustomAgent agent = fake;
        Assert.Empty((await agent.RunAsync<TimelineFactExtractionResult>("input")).Result.Claims);
        await Assert.ThrowsAsync<NotSupportedException>(() => agent.RunAsync<TimelineFactExtractionResult>("input", null!, default));
        Assert.Equal(1, fake.Calls);
    }

    private sealed class RecordingPolicy : ProjectTimeline.AgentFramework.IAgentRunPolicy
    {
        public bool? Budget;
        public string? Kind;
        public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> run, CancellationToken token, string? name, string? model, string kind, bool applyExecutionBudget)
        {
            Budget = applyExecutionBudget;
            Kind = kind;
            return run(token);
        }
    }

    [Fact]
    public async Task Raw_structured_local_adapter_keeps_host_policy_budget_choice()
    {
        var policy = new RecordingPolicy();
        ICustomAgent agent = new ProjectTimeline.AgentFramework.LocalCustomAgent(Client("{}"), policy);
        agent.Init("offline", "gpt-4o-mini", "test", []);
        await agent.RunAsync<Dictionary<string, object>>("input", new StructuredAgentRunOptions
        {
            ChatOptions = new ChatOptions(), SerializerOptions = new(), ValidateResponse = _ => { },
            InvalidResult = () => new InvalidDataException("invalid")
        }, default);
        Assert.False(policy.Budget);
        Assert.Equal("structured", policy.Kind);
    }

    private sealed class Counted { public string Value { get; set; } = ""; }
    private sealed class CountedConverter : System.Text.Json.Serialization.JsonConverter<Counted>
    {
        public int Reads;
        public override Counted Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            Reads++;
            using var document = JsonDocument.ParseValue(ref reader);
            return new Counted { Value = document.RootElement.GetProperty("value").GetString()! };
        }
        public override void Write(Utf8JsonWriter writer, Counted value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    /// <summary>The explicit typed contract must not repeat typed extraction after admission.</summary>
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task Structured_typed_adapter_deserializes_final_value_once(bool harness)
    {
        var converter = new CountedConverter();
        var serializer = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        serializer.Converters.Add(converter);
        ICustomAgent agent = harness ? new LocalCustomHarnessAgent(Client("{\"value\":\"ok\"}")) : new LocalCustomAgent(Client("{\"value\":\"ok\"}"));
        agent.Init("offline", "gpt-4o-mini", "test", []);
        using var operation = AgentExecutionBudget.Start(new(4, 4096, TimeSpan.FromSeconds(60)) { InputBudget = new(128000, 2048) });
        var response = await agent.RunAsync<Counted>("input", new StructuredAgentRunOptions
        {
            ChatOptions = new ChatOptions(), SerializerOptions = serializer,
            ValidateResponse = response => Assert.Equal("{\"value\":\"ok\"}", response.Text),
            InvalidResult = () => new InvalidDataException("invalid")
        }, default);
        Assert.Equal("ok", response.Result.Value);
        Assert.Equal(1, converter.Reads);
    }

    /// <summary>A precomputed failure is rethrown without repeating the failed extraction.</summary>
    [Fact]
    public void Structured_result_rethrows_same_precomputed_failure_without_reparsing()
    {
        var converter = new CountedConverter();
        var serializer = new JsonSerializerOptions();
        serializer.Converters.Add(converter);
        var response = new AgentResponse(new ChatMessage(ChatRole.Assistant, "{}"));
        var error = Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<Counted>(response.Text, serializer));
        var result = StructuredAgentResult<Counted>.FromException(response, error);
        Assert.Same(response, result.Response);
        Assert.Same(error, Assert.Throws(error.GetType(), () => _ = result.Result));
        Assert.Same(error, Assert.Throws(error.GetType(), () => _ = result.Result));
        Assert.Equal(1, converter.Reads);
    }

    /// <summary>Runs a counting converter in admission through each actual SDK adapter, not a mock.</summary>
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task Raw_structured_adapter_does_not_deserialize_again(bool harness)
    {
        var converter = new CountedConverter();
        var serializer = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        serializer.Converters.Add(converter);
        ICustomAgent agent = harness ? new LocalCustomHarnessAgent(Client("{\"value\":\"ok\"}")) : new LocalCustomAgent(Client("{\"value\":\"ok\"}"));
        agent.Init("offline", "gpt-4o-mini", "test", []);
        using var operation = AgentExecutionBudget.Start(new(4, 4096, TimeSpan.FromSeconds(60)) { InputBudget = new(128000, 2048) });
        Counted? admitted = null;
        var response = await agent.RunAsync<Counted>("input", new StructuredAgentRunOptions
        {
            ChatOptions = new ChatOptions(), SerializerOptions = serializer,
            ValidateResponse = response => { admitted = JsonSerializer.Deserialize<Counted>(response.Text, serializer); Assert.Equal("ok", admitted!.Value); },
            ExtractAdmittedResult = _ => admitted!,
            InvalidResult = () => new InvalidDataException("invalid")
        }, default);
        Assert.Equal("{\"value\":\"ok\"}", response.Text);
        Assert.Equal(1, converter.Reads);
    }

    /// <summary>Raw structured cancellation after the transport reply must precede callback admission.</summary>
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task Raw_structured_adapter_checks_cancellation_before_admission(bool harness)
    {
        using var cancellation = new CancellationTokenSource();
        var chat = new CancellingChat(cancellation);
        var client = new CustomOpenAIClient(chat);
        ICustomAgent agent = harness ? new LocalCustomHarnessAgent(client) : new LocalCustomAgent(client);
        agent.Init("offline", "gpt-4o-mini", "test", []);
        using var operation = AgentExecutionBudget.Start(new(4, 4096, TimeSpan.FromSeconds(60)) { InputBudget = new(128000, 2048) });
        var admitted = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => agent.RunAsync<Dictionary<string, object>>("input", new StructuredAgentRunOptions
        {
            ChatOptions = new ChatOptions(), SerializerOptions = new(), ValidateResponse = _ => admitted = true,
            InvalidResult = () => new InvalidDataException("invalid")
        }, cancellation.Token));
        Assert.False(admitted);
        Assert.True(chat.Token.IsCancellationRequested);
    }

    /// <summary>Checks raw structured requests retain the exact native schema on both adapters.</summary>
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task Raw_structured_adapter_preserves_native_schema_and_rejects_before_events(bool harness)
    {
        var schema = JsonSerializer.Deserialize<JsonElement>("{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{},\"required\":[]}");
        using var handler = new CaptureHandler(_ => Completion("{}"));
        using var http = new HttpClient(handler);
        var client = CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http);
        ICustomAgent agent = harness ? new LocalCustomHarnessAgent(client) : new LocalCustomAgent(client);
        agent.Init("offline", "gpt-4o-mini", "test", []);
        using var operation = AgentExecutionBudget.Start(new(4, 4096, TimeSpan.FromSeconds(60)) { InputBudget = new(128000, 2048) });
        var events = 0;
        agent.FunctionCalled += (_, _) => events++;
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => agent.RunAsync<Dictionary<string, object>>("input", new StructuredAgentRunOptions
        {
            ChatOptions = CustomOpenAIClient.StrictJsonSchemaOptions(schema, "test_schema"), SerializerOptions = new(),
            ValidateResponse = _ => throw new InvalidDataException("rejected"), InvalidResult = () => new InvalidDataException("invalid")
        }, default));
        Assert.Equal("rejected", error.Message);
        Assert.Equal(0, events);
        if (harness) Assert.Equal(1, operation.ProviderCallCount);
        var format = Assert.Single(handler.Requests).GetProperty("response_format").GetProperty("json_schema");
        Assert.Equal("test_schema", format.GetProperty("name").GetString());
        Assert.True(format.GetProperty("strict").GetBoolean());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(schema.GetRawText()), JsonNode.Parse(format.GetProperty("schema").GetRawText())));
    }

    private sealed class EventChat : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [new TextContent("{}"), new FunctionResultContent("call1", "result")])));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task Raw_structured_adapter_publishes_events_only_after_admission(bool harness)
    {
        var client = new CustomOpenAIClient(new EventChat());
        ICustomAgent agent = harness ? new LocalCustomHarnessAgent(client) : new LocalCustomAgent(client);
        agent.Init("offline", "gpt-4o-mini", "test", []);
        using var operation = AgentExecutionBudget.Start(new(4, 4096, TimeSpan.FromSeconds(60)) { InputBudget = new(128000, 2048) });
        var events = 0;
        agent.FunctionCalled += (_, _) => events++;
        StructuredAgentRunOptions Options(bool reject) => new()
        {
            ChatOptions = new ChatOptions(), SerializerOptions = new(),
            ValidateResponse = _ => { if (reject) throw new InvalidDataException("rejected"); },
            InvalidResult = () => new InvalidDataException("invalid")
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => agent.RunAsync<Dictionary<string, object>>("input", Options(true), default));
        Assert.Equal(0, events);
        await agent.RunAsync<Dictionary<string, object>>("input", Options(false), default);
        Assert.Equal(1, events);
    }

    private sealed class CancelingLegacyReviewAgent(CancellationTokenSource cancellation, bool cancel) : ICustomAgent
    {
        public int Calls;
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }
        public void Init(string name, string model, string instructions, List<AITool> tools) { }
        public Task<AgentResponse> RunAsync(string message) => throw new NotSupportedException();
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class
        {
            Calls++;
            if (cancel) cancellation.Cancel();
            var response = new AgentResponse(new ChatMessage(ChatRole.Assistant, cancel ? "not json" : EmptyReview));
            var serializer = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            serializer.MakeReadOnly(populateMissingResolver: true);
            return Task.FromResult(new AgentResponse<T>(response, serializer));
        }
    }

    /// <summary>Cancellation after a legacy response wins over lazy result parsing; the uncanceled seam still returns its result.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Legacy_review_checks_cancellation_before_accessing_result(bool cancel)
    {
        await using var fixture = await TimelineFactReviewFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        var fake = new CancelingLegacyReviewAgent(cancellation, cancel);
        var agent = new TimelineFactOptimizationAgent(fake);
        var run = RunReview(agent, new { }, new TimelineFactReviewTools(fixture.Search), cancellation.Token);
        if (cancel)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.Equal(cancellation.Token, error.CancellationToken);
        }
        else Assert.Empty((await run).Additions);
        Assert.Equal(1, fake.Calls);
    }

    /// <summary>Provides an admitted review result with every required collection present and empty.</summary>
    private const string EmptyReview = """
        {"additions":[],"invalidations":[],"questions":[],"invalidationAssessments":[]}
        """;

    /// <summary>Invokes the internal review overload without widening the production API for tests.</summary>
    private static Task<TimelineFactReviewResult> RunReview(TimelineFactOptimizationAgent agent, object envelope,
        TimelineFactReviewTools tools, CancellationToken ct) => (Task<TimelineFactReviewResult>)typeof(TimelineFactOptimizationAgent)
        .GetMethod("RunAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(agent, [envelope, tools, ct])!;

    /// <summary>Gets the production review schema for exact comparisons with the provider request.</summary>
    private static JsonElement ReviewSchema => (JsonElement)typeof(TimelineFactOptimizationAgent)
        .GetField("ReviewSchema", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;

    /// <summary>Builds a provider completion fixture with exact text and native metadata for offline admission tests.</summary>
    private static string Completion(string text = EmptyReview, string finish = "stop", string? refusal = null) =>
        JsonSerializer.Serialize(new
        {
            id = "offline", model = "gpt-4o-mini", created = 0,
            choices = new[] { new { index = 0, finish_reason = finish, message = new { role = "assistant", content = text, refusal } } },
            usage = new { prompt_tokens = 7, completion_tokens = 3, total_tokens = 10 }
        });

    /// <summary>Gets a tool-call completion that forces the SDK to prepare a continuation.</summary>
    private static string ToolTurn => """
        {"id":"offline","model":"gpt-4o-mini","created":0,"choices":[{"index":0,"finish_reason":"tool_calls",
          "message":{"role":"assistant","content":null,"tool_calls":[{"id":"call1","type":"function",
          "function":{"name":"fetch_facts","arguments":"{\"ids\":[]}"}}]}}],
          "usage":{"prompt_tokens":7,"completion_tokens":3,"total_tokens":10}}
        """;

    /// <summary>Intercepts every HTTP request in memory and checks that it targets the chat completion endpoint.</summary>
    /// <param name="reply">Optional response script receiving the one-based request number.</param>
    private sealed class CaptureHandler(Func<int, string>? reply = null) : HttpMessageHandler
    {
        /// <summary>Gets the actual SDK request bodies detached from their parsers.</summary>
        public List<JsonElement> Requests { get; } = [];

        /// <summary>Records a completion request and returns the scripted or default provider response.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/chat/completions", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Requests.Add(body.RootElement.Clone());
            return new(HttpStatusCode.OK) { Content = new StringContent(reply?.Invoke(Requests.Count) ?? Completion(), Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Checks the SDK emits all supplied schema constraints even after the caller disposes the source document.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Installed_adapter_native_hook_preserves_strict_full_schema_on_actual_Harness_HTTP(bool constrained)
    {
        var schema = constrained ? JsonSerializer.Deserialize<JsonElement>("""
            {"type":"object","additionalProperties":false,"required":["values"],"properties":{
              "values":{"type":"array","minItems":1,"maxItems":5,"items":{
                "type":"string","minLength":2,"maxLength":40,"pattern":"^[a-z]+$"}}}}
            """) : ReviewSchema;
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        ICustomAgent agent = new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http));
        agent.Init("offline", "gpt-4o-mini", "Return structured JSON.", []);
        using var operation = AgentExecutionBudget.Start(new(4, 4096, TimeSpan.FromSeconds(60))
        { InputBudget = new(128000, 2048) });
        var callerDocument = JsonDocument.Parse(schema.GetRawText());
        var exactOptions = CustomOpenAIClient.StrictJsonSchemaOptions(callerDocument.RootElement, "timeline_fact_review", "Offline strict mapping proof.");
        callerDocument.Dispose();
        await agent.RunAsync<TimelineFactReviewResult>("offline", new StructuredAgentRunOptions
        {
            ChatOptions = exactOptions,
            SerializerOptions = new(JsonSerializerDefaults.Web), ValidateResponse = _ => { },
            InvalidResult = () => new InvalidDataException("Invalid offline result.")
        }, default);
        var format = Assert.Single(handler.Requests).GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        var contract = format.GetProperty("json_schema");
        Assert.True(contract.GetProperty("strict").GetBoolean());
        Assert.Equal("timeline_fact_review", contract.GetProperty("name").GetString());
        Assert.Equal("Offline strict mapping proof.", contract.GetProperty("description").GetString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(schema.GetRawText()), JsonNode.Parse(contract.GetProperty("schema").GetRawText())),
            $"The installed adapter must retain every original schema constraint. Expected: {schema.GetRawText()} Actual: {contract.GetProperty("schema").GetRawText()}");
    }

    /// <summary>Compares each admitted request's conservative count against actual UTF-8 bytes, including an optional tool continuation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_review_accepts_real_conservative_input_admission_before_actual_HTTP(bool continuation)
    {
        await using var fixture = await TimelineFactReviewFixture.CreateAsync();
        using var handler = new CaptureHandler(call => continuation && call == 1 ? ToolTurn : Completion());
        using var http = new HttpClient(handler);
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(
            CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        var counter = new RealCounter();
        var tools = new TimelineFactReviewTools(fixture.Search);
        using var cost = AgentCostSession.Start();
        using var operation = ReviewBudget(counter);
        var result = await RunReview(agent, new { }, tools, operation.Token);
        Assert.Empty(result.Additions);
        var calls = continuation ? 2 : 1;
        Assert.Equal(calls, handler.Requests.Count);
        Assert.All(handler.Requests, request => AssertExactFormat(request, ReviewSchema));
        Assert.Equal(calls, counter.Costs.Count);
        for (var i = 0; i < calls; i++)
            Assert.True(counter.Costs[i] >= Encoding.UTF8.GetByteCount(handler.Requests[i].GetRawText()));
        Assert.Equal(calls, operation.ProviderCallCount);
        Assert.Equal(calls, cost.GetSnapshot().Totals.CallCount);
        Assert.Equal(10 * calls, cost.GetSnapshot().Totals.TotalTokenCount);
        if (continuation)
        {
            Assert.True(counter.Costs[1] > counter.Costs[0]);
            Assert.Equal(59, tools.RemainingReads);
            Assert.Contains(handler.Requests[1].GetProperty("messages").EnumerateArray(), message => message.GetProperty("role").GetString() == "tool");
        }
    }

    /// <summary>Observes the owned request at the production budget counter.</summary>
    /// <param name="afterCount">Optional mutation or cancellation hook invoked after measuring.</param>
    private sealed class RealCounter(Action? afterCount = null) : IAgentRequestTokenCounter
    {
        /// <summary>Gets the conservative estimates in request order.</summary>
        public List<long> Costs { get; } = [];
        public IReadOnlyList<ChatMessage>? Messages;
        public ChatOptions? Options;

        /// <summary>Captures the counted graph and verifies native factory emission has not yet occurred.</summary>
        public long CountTokens(IReadOnlyList<ChatMessage> messages, ChatOptions options, CancellationToken ct)
        {
            Assert.Null(options.RawRepresentationFactory);
            Messages = messages;
            Options = options;
            var count = new AgentRequestTokenCounter().CountTokens(messages, options, ct);
            Costs.Add(count);
            afterCount?.Invoke();
            return count;
        }
    }

    /// <summary>Accesses the SDK leaf without publishing a production API solely for structural tests.</summary>
    private static IChatClient Tracked(CustomOpenAIClient client) => (IChatClient)typeof(CustomOpenAIClient)
        .GetMethod("GetTrackedChatClient", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(client, ["gpt-4o-mini"])!;

    /// <summary>Mutates caller-owned inputs during counting and checks the wire payload still uses its independent snapshot.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Strict_request_owns_messages_nested_values_options_and_tool_schema_before_counting(bool alreadyTracked)
    {
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var client = CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http);
        var leaf = Tracked(alreadyTracked ? new CustomOpenAIClient(new UsageTrackingChatClient(client.GetChatClient("gpt-4o-mini")), true) : client);
        var document = JsonDocument.Parse("""{"type":"object","properties":{"query":{"type":"string","maxLength":40}}}""");
        var options = CustomOpenAIClient.StrictJsonSchemaOptions(document.RootElement, "owned", "Owned description.");
        options.Instructions = "kept instructions";
        options.StopSequences = ["kept stop"];
        options.Tools = [AIFunctionFactory.CreateDeclaration("lookup", "kept tool", document.RootElement)];
        var values = new List<object?> { "kept value" };
        var arguments = new Dictionary<string, object?> { ["nested"] = new Dictionary<string, object?> { ["values"] = values } };
        var result = new Dictionary<string, object?> { ["value"] = document.RootElement };
        var text = new TextContent("kept message");
        ChatMessage[] messages = [new(ChatRole.User, [text]),
            new(ChatRole.Assistant, [new FunctionCallContent("call1", "lookup", arguments)]),
            new(ChatRole.Tool, [new FunctionResultContent("call1", result)])];

        // Mutate and dispose the originals at the last point before the SDK emits the request.
        var counter = new RealCounter(() =>
        {
            document.Dispose();
            text.Text = "mutated message";
            values[0] = "mutated argument";
            result["value"] = "mutated result";
            options.Tools.Clear();
            options.StopSequences[0] = "mutated stop";
            options.AdditionalProperties!.Clear();
            options.ResponseFormat = Microsoft.Extensions.AI.ChatResponseFormat.Json;
            options.RawRepresentationFactory = _ => throw new Xunit.Sdk.XunitException("Late caller factory invoked");
            messages[0].Role = ChatRole.System;
        });
        using var cost = AgentCostSession.Start();
        using var operation = AgentExecutionBudget.Start(new(4, 4096, TimeSpan.FromSeconds(60))
        { InputBudget = new(128000, 2048) { Counter = counter } });
        await leaf.GetResponseAsync(messages, options, operation.Token);
        var request = Assert.Single(handler.Requests);
        Assert.DoesNotContain("mutated", request.GetRawText());
        var function = Assert.Single(request.GetProperty("tools").EnumerateArray()).GetProperty("function");
        Assert.Equal("lookup", function.GetProperty("name").GetString());
        Assert.Equal(40, function.GetProperty("parameters").GetProperty("properties").GetProperty("query").GetProperty("maxLength").GetInt32());
        Assert.Equal("owned", request.GetProperty("response_format").GetProperty("json_schema").GetProperty("name").GetString());
        Assert.Single(counter.Costs);
        Assert.Equal(1, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Compares the registered tool, copied counting declaration, and native wire schema without requiring object identity.</summary>
    [Fact]
    public async Task Strict_owned_search_declaration_matches_counted_graph_and_offline_native_wire()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false);
        var registered = Assert.Single(tools.SearchFunctions);
        var expectedSchema = JsonNode.Parse("""
            {"type":"object","properties":{"query":{"type":"string"},"limit":{"type":"integer","default":10}},
             "required":["query"],"additionalProperties":false}
            """);
        Assert.True(JsonNode.DeepEquals(expectedSchema, JsonNode.Parse(registered.JsonSchema.GetRawText())));
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var leaf = Tracked(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http));
        var options = CustomOpenAIClient.StrictJsonSchemaOptions(ReviewSchema, "timeline_fact_review");
        options.Tools = [registered];
        var counter = new RealCounter();
        using var cost = AgentCostSession.Start();
        using var operation = ReviewBudget(counter);
        await leaf.GetResponseAsync([new(ChatRole.User, "offline")], options, operation.Token);
        var counted = Assert.IsAssignableFrom<AIFunctionDeclaration>(Assert.Single(counter.Options!.Tools!));
        Assert.NotSame(registered, counted);
        Assert.Equal(registered.Name, counted.Name); Assert.Equal(registered.Description, counted.Description);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(registered.JsonSchema.GetRawText()), JsonNode.Parse(counted.JsonSchema.GetRawText())));
        Assert.Equal(registered.ReturnJsonSchema?.GetRawText(), counted.ReturnJsonSchema?.GetRawText());
        var request = Assert.Single(handler.Requests);
        var function = Assert.Single(request.GetProperty("tools").EnumerateArray()).GetProperty("function");
        Assert.Equal(counted.Name, function.GetProperty("name").GetString());
        Assert.Equal(counted.Description, function.GetProperty("description").GetString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(counted.JsonSchema.GetRawText()), JsonNode.Parse(function.GetProperty("parameters").GetRawText())),
            $"Counted schema: {counted.JsonSchema.GetRawText()}\nWire schema: {function.GetProperty("parameters").GetRawText()}");
        AssertExactFormat(request, ReviewSchema);
        Assert.Single(counter.Costs); Assert.Equal(1, operation.ProviderCallCount);
        Assert.Equal(1, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Detects reflection or projection into an unregistered declaration.</summary>
    private sealed class HostileProjectionTool : AIFunctionDeclaration
    {
        public int GetterCalls;

        /// <summary>Records and rejects any attempt to read the untrusted declaration's name.</summary>
        public override string Name
        {
            get
            {
                GetterCalls++;
                throw new InvalidOperationException("Hostile getter.");
            }
        }
    }

    /// <summary>Shows that wrapping a registered function does not inherit its registration.</summary>
    /// <param name="inner">Registered function the wrapper attempts to stand in for.</param>
    private sealed class UnregisteredSearchWrapper(AIFunction inner) : DelegatingAIFunction(inner)
    {
        public int Invocations, GetterCalls;

        /// <summary>Records and rejects inspection of the wrapper's name.</summary>
        public override string Name
        {
            get
            {
                GetterCalls++;
                throw new InvalidOperationException("Unregistered getter.");
            }
        }

        /// <summary>Records and rejects execution before the registered function can be invoked.</summary>
        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            Invocations++;
            throw new InvalidOperationException("Unregistered invocation.");
        }
    }

    /// <summary>Requires strict tool admission to reject opaque and substituted tools without invoking user code or tracking a call.</summary>
    [Theory]
    [InlineData("unregistered")]
    [InlineData("substituted")]
    [InlineData("extra")]
    public async Task Strict_owned_search_rejects_unregistered_substituted_and_extra_tools_without_getters(string kind)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false);
        var registered = Assert.Single(tools.SearchFunctions);
        var hostile = new HostileProjectionTool();
        var wrapper = new UnregisteredSearchWrapper(registered);
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var leaf = Tracked(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http));
        var options = CustomOpenAIClient.StrictJsonSchemaOptions(ReviewSchema, "timeline_fact_review");
        options.Tools = kind switch { "unregistered" => [hostile], "substituted" => [wrapper], _ => [registered, hostile] };
        using var cost = AgentCostSession.Start();
        using var operation = ReviewBudget(new AgentRequestTokenCounter());
        var error = await Assert.ThrowsAsync<AgentInputBudgetException>(() => leaf.GetResponseAsync([new(ChatRole.User, "offline")], options, operation.Token));
        Assert.Null(error.InnerException); Assert.Equal(0, hostile.GetterCalls);
        Assert.Equal(0, wrapper.GetterCalls); Assert.Equal(0, wrapper.Invocations);
        Assert.Empty(handler.Requests); Assert.Equal(0, operation.ProviderCallCount); Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks an approved tool does not bypass the input ceiling or post-count cancellation check.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Strict_owned_search_preserves_input_limit_and_external_cancellation(bool cancel)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false);
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var leaf = Tracked(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http));
        var options = CustomOpenAIClient.StrictJsonSchemaOptions(ReviewSchema, "timeline_fact_review");
        options.Tools = [Assert.Single(tools.SearchFunctions)];
        using var cost = AgentCostSession.Start();
        using var operation = ReviewBudget(new RealCounter(cancel ? cancellation.Cancel : null), 32768, cancellation.Token);
        var error = await Record.ExceptionAsync(() => leaf.GetResponseAsync(
            [new(ChatRole.User, cancel ? "offline" : new string('x', 30000))], options, operation.Token));
        if (cancel) Assert.IsType<AgentExecutionBudgetException>(error);
        else Assert.IsType<AgentInputBudgetException>(error);
        Assert.Empty(handler.Requests); Assert.Equal(0, operation.ProviderCallCount); Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Creates the review budget with a selectable context size, counter, and external token.</summary>
    private static AgentExecutionBudget ReviewBudget(IAgentRequestTokenCounter counter, int window = 128000, CancellationToken ct = default) =>
        AgentExecutionBudget.Start(new(4, 4096, TimeSpan.FromSeconds(60))
        { InputBudget = new(window, 2048) { Counter = counter } }, ct);

    /// <summary>Requires a strict native review format and compares every schema field structurally.</summary>
    private static void AssertExactFormat(JsonElement request, JsonElement schema)
    {
        var format = request.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        var contract = format.GetProperty("json_schema");
        Assert.True(contract.GetProperty("strict").GetBoolean());
        Assert.Equal("timeline_fact_review", contract.GetProperty("name").GetString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(schema.GetRawText()), JsonNode.Parse(contract.GetProperty("schema").GetRawText())));
    }

    /// <summary>Checks the baseline request exceeds the smaller default window even with no envelope content.</summary>
    [Fact]
    public async Task Native_review_default_window_rejects_the_static_request_before_HTTP_or_usage()
    {
        await using var fixture = await TimelineFactReviewFixture.CreateAsync();
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        var counter = new RealCounter();
        using var cost = AgentCostSession.Start();
        using var operation = ReviewBudget(counter, 32768);
        var error = await Assert.ThrowsAsync<AgentInputBudgetException>(() => RunReview(agent, new { }, new TimelineFactReviewTools(fixture.Search), operation.Token));
        Assert.Equal(AgentInputBudgetReason.InputLimit, error.Reason);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, operation.ProviderCallCount);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
        // Empty-envelope calibration for this SDK, not exact provider tokens. F1 changed
        // the CRLF limits prompt and four tool descriptions by -289 serialized UTF-8 bytes;
        // the request counter charges six units per byte (including JSON escaping).
        const long preF1Cost = 81696;
        const long f1SerializedByteDelta = -289;
        // LF removes escaped CRs at 37 instruction and 4 limits-prompt boundaries.
        Assert.Equal(preF1Cost + f1SerializedByteDelta * 6 - (37 + 4) * 2 * 6,
            Assert.Single(counter.Costs));
        Assert.True(counter.Costs[0] + 4096 + 2048 > 32768);
    }

    /// <summary>Distinguishes over-limit requests from cancellation while requiring neither to reserve or bill a provider call.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_review_overflow_or_post_count_external_cancel_adds_no_HTTP_or_usage(bool cancel)
    {
        await using var fixture = await TimelineFactReviewFixture.CreateAsync();
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        var counter = new RealCounter(cancel ? cancellation.Cancel : null);
        using var cost = AgentCostSession.Start();
        using var operation = ReviewBudget(counter, ct: cancellation.Token);
        var run = RunReview(agent, new { data = cancel ? "" : new string('x', 30000) }, new TimelineFactReviewTools(fixture.Search), operation.Token);
        if (cancel)
            Assert.Equal(AgentExecutionBudgetReason.RequestCanceled, (await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => run)).Reason);
        else
            Assert.Equal(AgentInputBudgetReason.InputLimit, (await Assert.ThrowsAsync<AgentInputBudgetException>(() => run)).Reason);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, operation.ProviderCallCount);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Calibrates a window to fit the first turn exactly so only the larger tool continuation is rejected.</summary>
    [Fact]
    public async Task Native_review_tool_continuation_is_recounted_and_rejected_without_a_second_send_or_charge()
    {
        await using var fixture = await TimelineFactReviewFixture.CreateAsync();
        var counter = new RealCounter();
        using (var controlHandler = new CaptureHandler())
        using (var controlHttp = new HttpClient(controlHandler))
        using (var controlBudget = ReviewBudget(counter))
        {
            var control = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", controlHttp)));
            await RunReview(control, new { }, new TimelineFactReviewTools(fixture.Search), controlBudget.Token);
        }
        var exactWindow = checked((int)Assert.Single(counter.Costs) + 4096 + 2048);
        counter = new RealCounter();
        using var handler = new CaptureHandler(_ => ToolTurn);
        using var http = new HttpClient(handler);
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        using var cost = AgentCostSession.Start();
        using var operation = ReviewBudget(counter, exactWindow);
        var error = await Assert.ThrowsAsync<AgentInputBudgetException>(() => RunReview(agent, new { }, new TimelineFactReviewTools(fixture.Search), operation.Token));
        Assert.Equal(AgentInputBudgetReason.InputLimit, error.Reason);
        Assert.Equal(2, counter.Costs.Count);
        Assert.True(counter.Costs[1] > counter.Costs[0]);
        Assert.Single(handler.Requests);
        Assert.Equal(1, operation.ProviderCallCount);
        Assert.Equal(1, cost.GetSnapshot().Totals.CallCount);
        Assert.Equal(10, cost.GetSnapshot().Totals.TotalTokenCount);
    }

    /// <summary>Checks malformed, oversized, or provider-rejected review output fails after one request.</summary>
    [Theory]
    [InlineData("malformed")]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("root")]
    [InlineData("depth")]
    [InlineData("refusal")]
    [InlineData("truncated")]
    [InlineData("filtered")]
    [InlineData("oversized")]
    public async Task Native_review_retains_structured_response_admission(string kind)
    {
        var text = kind switch
        {
            "malformed" => "not JSON",
            "duplicate" => EmptyReview.Replace("\"questions\":[]", "\"questions\":[{\"question\":\"Q\",\"question\":\"Q\",\"answer\":null}]"),
            "unknown" => EmptyReview.Replace("\"questions\":[]", "\"questions\":[{\"question\":\"Q\",\"answer\":null,\"unknown\":true}]"),
            "root" => EmptyReview.Replace("\"additions\":[]", "\"unknown\":[]"),
            "depth" => EmptyReview.Replace("\"additions\":[]", "\"additions\":" + new string('[', 17) + "0" + new string(']', 17)),
            "oversized" => new string('x', 524289),
            _ => EmptyReview
        };
        await using var fixture = await TimelineFactReviewFixture.CreateAsync();
        using var handler = new CaptureHandler(_ => Completion(text, kind == "truncated" ? "length" : kind == "filtered" ? "content_filter" : "stop",
            kind == "refusal" ? "offline refusal" : null));
        using var http = new HttpClient(handler);
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        using var operation = ReviewBudget(new AgentRequestTokenCounter());
        var error = await Record.ExceptionAsync(() => RunReview(agent, new { }, new TimelineFactReviewTools(fixture.Search), operation.Token));
        Assert.NotNull(error);
        Assert.True(error is ProjectTimeline.DataAccessLogic.TimelineFactConflictException or TimelineFactProviderException or JsonException);
        Assert.Single(handler.Requests);
    }

    /// <summary>Gets malformed request cases for both ordinary and already-accounted chat paths.</summary>
    public static IEnumerable<object[]> StrictRejections =>
        from tracked in new[] { false, true }
        from kind in new[] { "raw", "raw-without-descriptor", "conflict", "unknown", "forged", "object", "hidden", "deep", "copy-limit", "disposed-tool", "unknown-tool", "schema-limit", "schema-depth", "schema-name", "schema-description", "schema-disposed", "invalid-role", "invalid-number", "null-stop" }
        select new object[] { tracked, kind };

    /// <summary>Detects accidental evaluation of an arbitrary caller-owned result object.</summary>
    private sealed class OpaqueResult
    {
        /// <summary>Fails the test if validation attempts to serialize the object through its getter.</summary>
        public string Value => throw new Xunit.Sdk.XunitException("Opaque getter invoked");
    }

    /// <summary>Detects accidental inspection of an opaque tool declaration.</summary>
    private sealed class OpaqueTool : AIFunctionDeclaration
    {
        /// <summary>Fails the test if the adapter tries to obtain the unapproved tool's name.</summary>
        public override string Name => throw new Xunit.Sdk.XunitException("Opaque tool getter invoked");
    }

    /// <summary>Requires invalid caller-owned graphs, options, and schemas to fail before transport or user code executes.</summary>
    [Theory]
    [MemberData(nameof(StrictRejections))]
    public async Task Strict_invalid_shapes_never_reach_HTTP_accounting_or_caller_factories(bool alreadyTracked, string kind)
    {
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var client = CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http);
        var leaf = Tracked(alreadyTracked ? new CustomOpenAIClient(new UsageTrackingChatClient(client.GetChatClient("gpt-4o-mini")), true) : client);
        using var cost = AgentCostSession.Start();
        using var operation = ReviewBudget(new AgentRequestTokenCounter());
        var factories = 0;
        var error = await Assert.ThrowsAsync<AgentInputBudgetException>(async () =>
        {
            var schema = ReviewSchema;
            var name = "timeline_fact_review";
            string? description = null;
            if (kind == "schema-limit") schema = JsonSerializer.SerializeToElement(new { type = "object", description = new string('x', 140000) });
            if (kind == "schema-depth") schema = JsonSerializer.Deserialize<JsonElement>("{\"x\":" + new string('[', 33) + "0" + new string(']', 33) + "}");
            if (kind == "schema-name") name = "invalid private name";
            if (kind == "schema-description") description = new string('x', 4097);
            if (kind == "schema-disposed") { var doc = JsonDocument.Parse("{}"); schema = doc.RootElement; doc.Dispose(); }
            var options = CustomOpenAIClient.StrictJsonSchemaOptions(schema, name, description);
            ChatMessage message = new(ChatRole.User, "private prompt");
            switch (kind)
            {
                case "raw-without-descriptor": options = new(); goto case "raw";
                case "raw": options.RawRepresentationFactory = _ => { factories++; throw new Exception("private factory"); }; break;
                case "conflict": options.ResponseFormat = Microsoft.Extensions.AI.ChatResponseFormat.Json; break;
                case "unknown": options.AdditionalProperties!["unknown"] = "private option"; break;
                case "forged": options.AdditionalProperties!["ProjectTimeline.Response.StrictJsonSchema"] = true; break;
                case "object": message = new(ChatRole.Tool, [new FunctionResultContent("call1", new OpaqueResult())]); break;
                case "hidden": message.RawRepresentation = new object(); break;
                case "deep":
                    object? value = "private";
                    for (var i = 0; i < 34; i++) value = new object?[] { value };
                    message = new(ChatRole.Tool, [new FunctionResultContent("call1", value)]); break;
                case "copy-limit": message = new(ChatRole.User, new string('x', 1024 * 1024)); break;
                case "disposed-tool":
                    var doc = JsonDocument.Parse("{}");
                    options.Tools = [AIFunctionFactory.CreateDeclaration("lookup", "", doc.RootElement)];
                    doc.Dispose(); break;
                case "unknown-tool": options.Tools = [new OpaqueTool()]; break;
                case "invalid-role": message.Role = new ChatRole("private role"); break;
                case "invalid-number": options.Temperature = float.NaN; break;
                case "null-stop": options.StopSequences = [null!]; break;
            }
            await leaf.GetResponseAsync([message], options, operation.Token);
        });
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("private", error.ToString());
        Assert.Equal(0, factories);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, operation.ProviderCallCount);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks both SDK tracking paths reject a large schema and cancellation without reserving calls.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Strict_schema_overflow_and_external_cancel_reject_before_tracking_in_both_branches(bool alreadyTracked)
    {
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var client = CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http);
        var leaf = Tracked(alreadyTracked ? new CustomOpenAIClient(new UsageTrackingChatClient(client.GetChatClient("gpt-4o-mini")), true) : client);
        var options = CustomOpenAIClient.StrictJsonSchemaOptions(JsonSerializer.SerializeToElement(new { type = "object", description = new string('s', 20000) }), "large_schema");
        using var cost = AgentCostSession.Start();
        using (var operation = ReviewBudget(new AgentRequestTokenCounter(), 32768))
        {
            var error = await Assert.ThrowsAsync<AgentInputBudgetException>(() => leaf.GetResponseAsync([], options, operation.Token));
            Assert.Equal(AgentInputBudgetReason.InputLimit, error.Reason);
            Assert.Equal(0, operation.ProviderCallCount);
        }
        using var cancellation = new CancellationTokenSource();
        options = CustomOpenAIClient.StrictJsonSchemaOptions(ReviewSchema, "timeline_fact_review");
        using (var operation = ReviewBudget(new RealCounter(cancellation.Cancel), ct: cancellation.Token))
        {
            await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => leaf.GetResponseAsync([], options, operation.Token));
            Assert.Equal(0, operation.ProviderCallCount);
        }
        Assert.Empty(handler.Requests);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks cloned native metadata, tool arguments, and source attribution remain intact after their originals are changed.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Strict_snapshot_owns_native_roundtrip_completion_tool_call_and_attribution(bool alreadyTracked)
    {
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var client = CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http);
        var leaf = Tracked(alreadyTracked ? new CustomOpenAIClient(new UsageTrackingChatClient(client.GetChatClient("gpt-4o-mini")), true) : client);
        var raw = System.ClientModel.Primitives.ModelReaderWriter.Read<ChatCompletion>(BinaryData.FromString(ToolTurn))!;
        var argumentBytes = Encoding.UTF8.GetBytes("{\"query\":\"kept\"}");
        var nativeCall = ChatToolCall.CreateFunctionToolCall("call1", "fetch_facts", BinaryData.FromBytes(argumentBytes));
        var arguments = new Dictionary<string, object?> { ["query"] = "kept" };
        var attribution = new AgentRequestMessageSourceAttribution(default, "kept source");
        ChatMessage message = new(ChatRole.Assistant, [new FunctionCallContent("call1", "fetch_facts", arguments) { RawRepresentation = nativeCall }])
        {
            RawRepresentation = raw, AdditionalProperties = new() { [AgentRequestMessageSourceAttribution.AdditionalPropertiesKey] = attribution }
        };
        var counter = new RealCounter(() =>
        {
            raw.Content.Add(ChatMessageContentPart.CreateTextPart("mutated completion"));
            Encoding.UTF8.GetBytes("{\"query\":\"edit\"}").CopyTo(argumentBytes, 0);
            arguments["query"] = "mutated arguments";
            message.AdditionalProperties!.Clear();
        });
        using var operation = ReviewBudget(counter);
        await leaf.GetResponseAsync([message], CustomOpenAIClient.StrictJsonSchemaOptions(ReviewSchema, "timeline_fact_review"), operation.Token);
        var owned = Assert.Single(counter.Messages!);
        Assert.NotSame(message, owned);
        Assert.NotSame(raw, owned.RawRepresentation);
        Assert.Equal(attribution, owned.AdditionalProperties![AgentRequestMessageSourceAttribution.AdditionalPropertiesKey]);
        Assert.NotSame(nativeCall, Assert.IsType<FunctionCallContent>(Assert.Single(owned.Contents)).RawRepresentation);
        var request = Assert.Single(handler.Requests);
        Assert.DoesNotContain("mutated", request.GetRawText());
        Assert.DoesNotContain("edit", request.GetRawText());
        AssertExactFormat(request, ReviewSchema);
    }

    /// <summary>Cancels during the second count after real tool dispatch and checks only the first provider attempt was charged.</summary>
    [Fact]
    public async Task External_cancel_after_real_SDK_tool_turn_stops_before_second_HTTP_and_usage()
    {
        await using var fixture = await TimelineFactReviewFixture.CreateAsync();
        using var handler = new CaptureHandler(_ => ToolTurn);
        using var http = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        RealCounter? counter = null;
        counter = new RealCounter(() => { if (counter!.Costs.Count == 2) cancellation.Cancel(); });
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        var tools = new TimelineFactReviewTools(fixture.Search);
        using var cost = AgentCostSession.Start();
        using var operation = ReviewBudget(counter, ct: cancellation.Token);
        var error = await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => RunReview(agent, new { }, tools, operation.Token));
        Assert.Equal(AgentExecutionBudgetReason.RequestCanceled, error.Reason);
        Assert.Equal(2, counter.Costs.Count);
        Assert.Equal(59, tools.RemainingReads);
        Assert.Single(handler.Requests);
        Assert.Equal(1, operation.ProviderCallCount);
        Assert.Equal(1, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Inspects the prepared native factory at the final chat boundary.</summary>
    private sealed class NativeEmissionProbe : IChatClient
    {
        /// <summary>Requires independent native format instances and no leaked framework descriptors.</summary>
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var first = Assert.IsType<ChatCompletionOptions>(options!.RawRepresentationFactory!(new NativeEmissionProbe()));
            var second = Assert.IsType<ChatCompletionOptions>(options.RawRepresentationFactory!(null!));
            Assert.NotSame(first, second);
            Assert.NotSame(first.ResponseFormat, second.ResponseFormat);
            using var native = JsonDocument.Parse(System.ClientModel.Primitives.ModelReaderWriter.Write(first).ToMemory());
            Assert.Equal("response_format", Assert.Single(native.RootElement.EnumerateObject()).Name);
            Assert.Null(options.ResponseFormat);
            Assert.Null(options.AdditionalProperties);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, EmptyReview)));
        }

        /// <summary>Rejects streaming because the probe validates synchronous factory results on a complete call.</summary>
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <summary>Provides no additional transport services.</summary>
        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        /// <summary>Does nothing because the probe owns no external resources.</summary>
        public void Dispose() { }
    }

    /// <summary>Checks the strict native-only factory is emitted after the request goes through the production counter.</summary>
    [Fact]
    public async Task Framework_emitter_is_pure_fresh_native_format_only_after_real_counting()
    {
        var counter = new RealCounter();
        using var operation = ReviewBudget(counter);
        await Tracked(new CustomOpenAIClient(new NativeEmissionProbe(), true)).GetResponseAsync(
            [new(ChatRole.User, "offline")], CustomOpenAIClient.StrictJsonSchemaOptions(ReviewSchema, "timeline_fact_review"), operation.Token);
        Assert.Single(counter.Costs);
    }

    /// <summary>Checks strict shape validation remains mandatory when the optional request budget is absent.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Strict_validation_precedes_usage_even_without_input_opt_in(bool alreadyTracked)
    {
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var client = CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http);
        var leaf = Tracked(alreadyTracked ? new CustomOpenAIClient(new UsageTrackingChatClient(client.GetChatClient("gpt-4o-mini")), true) : client);
        using var cost = AgentCostSession.Start();
        using var operation = AgentExecutionBudget.Start(new(4, 4096, TimeSpan.FromSeconds(60)));
        var factories = 0;
        foreach (var raw in new[] { false, true })
        {
            var options = CustomOpenAIClient.StrictJsonSchemaOptions(ReviewSchema, "timeline_fact_review");
            if (raw) options.RawRepresentationFactory = _ => { factories++; throw new Exception("private factory"); };
            else options.AdditionalProperties!["unknown"] = new OpaqueResult();
            await Assert.ThrowsAsync<AgentInputBudgetException>(() => leaf.GetResponseAsync([new(ChatRole.User, "offline")], options, operation.Token));
        }
        Assert.Equal(0, factories);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, operation.ProviderCallCount);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks strict format emission works without turning on the planner's separate input budget.</summary>
    [Fact]
    public async Task Native_review_exact_format_works_without_activating_planner_input_admission()
    {
        await using var fixture = await TimelineFactReviewFixture.CreateAsync();
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        using var operation = AgentExecutionBudget.Start(new(4, 4096, TimeSpan.FromSeconds(60)));
        Assert.Null(operation.Options.InputBudget);
        var result = await RunReview(agent, new { }, new TimelineFactReviewTools(fixture.Search), operation.Token);
        Assert.Empty(result.Additions);
        AssertExactFormat(Assert.Single(handler.Requests), ReviewSchema);
    }

    /// <summary>Compares an unbilled prepared-request measurement with the at-send count, including a larger continuation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Prepared_review_measurement_has_zero_reservations_usage_and_sends_and_matches_actual_leaf(bool continuation)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var handler = new CaptureHandler(call => continuation && call == 1 ? ToolTurn : Completion());
        using var http = new HttpClient(handler);
        var tools = new TimelineFactReviewTools(f.Search);
        var type = typeof(TimelineFactReviewPlanner).Assembly.GetType("ProjectTimeline.BusinessLogic.TimelineFactReviewRequestCounter")!;
        var counter = (IAgentRequestTokenCounter)Activator.CreateInstance(type, nonPublic: true)!;
        using var cost = AgentCostSession.Start();
        using var budget = AgentExecutionBudget.Start(new(32, 4096, TimeSpan.FromMinutes(5))
            { InputBudget = new(128000, 2048) { Counter = counter } });
        var request = typeof(TimelineFactOptimizationAgent).GetMethod("Prepare", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, [new { literal = "Unicode evidence: café 雪 😀" }, tools]);
        var measured = await (Task<long>)typeof(TimelineFactOptimizationAgent).GetMethod("MeasureAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, [request, counter, budget.Token])!;
        Assert.Empty(handler.Requests);
        Assert.Equal(0, budget.ProviderCallCount);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
        Assert.True(measured + 4096 + 2048 + 12288 <= 128000, $"Measured initial cost {measured}");
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        await (Task<TimelineFactReviewResult>)typeof(TimelineFactOptimizationAgent).GetMethod("RunPreparedAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(agent, [request, budget.Token])!;
        var last = (long)type.GetProperty("LastInputCost", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(counter)!;
        if (continuation) Assert.True(last > measured);
        else Assert.Equal(measured, last);
        Assert.Equal(continuation ? 2 : 1, handler.Requests.Count);
        Assert.Equal(handler.Requests.Count, budget.ProviderCallCount);
        Assert.Equal(handler.Requests.Count, cost.GetSnapshot().Totals.CallCount);
        Assert.All(handler.Requests, x => AssertExactFormat(x, ReviewSchema));
    }

    /// <summary>Checks the prepared compact payload is sent verbatim and retains clarification and passage references.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Compact_batch_projection_is_the_exact_measured_native_payload_including_QA_and_context_references(bool continuation)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var previous = await new TimelineFactService(f.Db).PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision,
            new([], [], [new("Which release?", null), new("Which owner?", "Alice.")]));
        const string answer = "May. 雪 😀";
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(f.Db, f.Search, previous.Id, [new(0, answer)]);
        var assembly = typeof(TimelineFactReviewPlanner).Assembly;
        var counterType = assembly.GetType("ProjectTimeline.BusinessLogic.TimelineFactReviewRequestCounter")!;
        var counter = (IAgentRequestTokenCounter)Activator.CreateInstance(counterType, nonPublic: true)!;
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        using var usage = AgentCostSession.Start();
        using var budget = AgentExecutionBudget.Start(new(32, 4096, TimeSpan.FromMinutes(5))
            { InputBudget = new(128000, 2048) { Counter = counter } });
        var search = f.Search.Freeze(snapshot);
        var evidence = new TimelineFactReviewEvidence(search, f.Db);
        var batchType = assembly.GetType("ProjectTimeline.BusinessLogic.TimelineFactReviewBatchPlanner")!;
        var batchPlanner = Activator.CreateInstance(batchType, [snapshot, search, evidence, counter]);
        var planning = (Task)batchType.GetMethod("PlanAsync", flags)!.Invoke(batchPlanner, [budget.Token])!;
        await planning;
        var batches = (System.Collections.IEnumerable)planning.GetType().GetProperty("Result")!.GetValue(planning)!;
        var batch = Assert.Single(batches.Cast<object>());
        var batchProperties = batch.GetType();
        var request = batchProperties.GetProperty("Request")!.GetValue(batch)!;
        var payload = (string)request.GetType().GetProperty("Payload")!.GetValue(request)!;
        var measured = (long)batchProperties.GetProperty("InputCost")!.GetValue(batch)!;
        var tools = (TimelineFactReviewTools)batchProperties.GetProperty("Conversation")!.GetValue(batch)!;
        await (Task)typeof(TimelineFactReviewTools).GetMethod("ActivateSeedsAsync", flags)!.Invoke(tools, [])!;
        counterType.GetProperty("Conversation", flags)!.SetValue(counter, tools);
        using var handler = new CaptureHandler(call =>
        {
            if (call == 1) Assert.Equal(measured, (long)counterType.GetProperty("LastInputCost", flags)!.GetValue(counter)!);
            return continuation && call == 1 ? ToolTurn : Completion();
        });
        using var http = new HttpClient(handler);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, budget.ProviderCallCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.CallCount);
        Assert.True(measured + 4096 + 2048 + 12288 <= 128000);
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        await (Task<TimelineFactReviewResult>)typeof(TimelineFactOptimizationAgent).GetMethod("RunPreparedAsync", flags)!
            .Invoke(agent, [request, budget.Token])!;
        Assert.Equal(continuation ? 2 : 1, handler.Requests.Count);
        Assert.Equal(handler.Requests.Count, budget.ProviderCallCount);
        Assert.Equal(handler.Requests.Count, usage.GetSnapshot().Totals.CallCount);
        foreach (var wire in handler.Requests)
        {
            var user = Assert.Single(wire.GetProperty("messages").EnumerateArray(), x => x.GetProperty("role").GetString() == "user");
            Assert.Equal(payload, user.GetProperty("content").GetString());
            var envelope = JsonDocument.Parse(user.GetProperty("content").GetString()!).RootElement;
            Assert.Equal(snapshot.Questions, TimelineFactReviewBatchTests.ReadClarifications(envelope));
            TimelineFactReviewBatchTests.AssertPreviousQuestionReferences(envelope, 2);
            var context = Assert.Single(envelope.GetProperty("seed_contexts").EnumerateArray());
            Assert.Equal("Complete", context.GetProperty("Scope").GetString());
            Assert.Equal(0, context.GetProperty("FactIndex").GetInt32());
            var passages = TimelineFactReviewBatchTests.SeedPassages(envelope);
            Assert.Equal(Enumerable.Range(0, passages.Length), context.GetProperty("PassageIndices").EnumerateArray().Select(x => x.GetInt32()));
            AssertExactFormat(wire, ReviewSchema);
        }
    }

    /// <summary>Consumes one operation budget across multiple reviews, charging both turns and stopping before a thirty-third request.</summary>
    [Fact]
    public async Task Prepared_review_shares_exactly_thirty_two_underlying_requests_including_tool_continuations()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        using var handler = new CaptureHandler(call => call % 2 == 1 ? ToolTurn : Completion());
        using var http = new HttpClient(handler);
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        var tools = new TimelineFactReviewTools(f.Search);
        var type = typeof(TimelineFactReviewPlanner).Assembly.GetType("ProjectTimeline.BusinessLogic.TimelineFactReviewRequestCounter")!;
        var counter = (IAgentRequestTokenCounter)Activator.CreateInstance(type, nonPublic: true)!;
        using var cost = AgentCostSession.Start();
        using var budget = AgentExecutionBudget.Start(new(32, 4096, TimeSpan.FromMinutes(5))
            { InputBudget = new(128000, 2048) { Counter = counter } });
        for (var i = 0; i < 16; i++)
        {
            await RunReview(agent, new { batch_id = i }, tools, budget.Token);
            Assert.Equal((i + 1) * 2, budget.ProviderCallCount);
        }
        var error = await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => RunReview(agent, new { batch_id = 16 }, tools, budget.Token));
        Assert.Equal(AgentExecutionBudgetReason.ProviderCallLimit, error.Reason);
        Assert.Equal(32, handler.Requests.Count);
        Assert.Equal(32, budget.ProviderCallCount);
        Assert.Equal(32, cost.GetSnapshot().Totals.CallCount);
        Assert.Equal(TimeSpan.FromMinutes(5), budget.Options.Timeout);
        Assert.All(handler.Requests, request => Assert.Equal(4096, request.GetProperty("max_completion_tokens").GetInt32()));
    }

    /// <summary>Checks preflight is free and each initial batch request sees fresh history and distinct candidate assignments.</summary>
    [Fact]
    public async Task Native_planner_preflights_all_batches_without_usage_and_executes_fresh_Harness_histories()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var candidates = Enumerable.Range(0, 60).Select(i => new TimelineFactCandidate("claim" + i,
            "shared-key", "Requirement", "BEGIN" + i + new string((char)('a' + i), 300) + "END" + i)).ToArray();
        f.Entry.Content = "Alice owns delivery.\n" + string.Join("\n" + new string('z', 1500) + "\n", candidates.Select(x => x.SourceQuote));
        await f.Db.SaveChangesAsync();
        await TimelineFactReviewBatchTests.GenerateAsync(f, candidates);
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        using var cost = AgentCostSession.Start();
        var planner = new TimelineFactReviewPlanner(f.Db, f.Scope, f.Actor.Id, false,
            new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http))));
        await planner.PlanAsync();
        Assert.True(handler.Requests.Count > 1);
        Assert.Equal(handler.Requests.Count, cost.GetSnapshot().Totals.CallCount); // Preflight is never charged.
        var assigned = new List<Guid>();
        foreach (var request in handler.Requests)
        {
            Assert.DoesNotContain(request.GetProperty("messages").EnumerateArray(), x => x.GetProperty("role").GetString() == "assistant");
            var message = request.GetProperty("messages").EnumerateArray().Last(x => x.GetProperty("role").GetString() == "user");
            var envelope = JsonDocument.Parse(message.GetProperty("content").GetString()!).RootElement;
            assigned.AddRange(envelope.GetProperty("pending_extraction_candidates").EnumerateArray().Select(x => x.GetProperty("Id").GetGuid()));
            AssertExactFormat(request, ReviewSchema);
        }
        Assert.Equal(candidates.Length, assigned.Count);
        Assert.Equal(assigned.Count, assigned.Distinct().Count());
    }

    /// <summary>Checks a second-batch parse failure or cancellation stops execution rather than repacking and retrying.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_later_batch_JSON_or_cancel_failure_is_not_repacked_or_published(bool cancel)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var candidates = Enumerable.Range(0, 60).Select(i => new TimelineFactCandidate("claim" + i,
            "shared-key", "Requirement", "BEGIN" + i + new string((char)('a' + i), 300) + "END" + i)).ToArray();
        f.Entry.Content = "Alice owns delivery.\n" + string.Join("\n" + new string('z', 1500) + "\n", candidates.Select(x => x.SourceQuote));
        await f.Db.SaveChangesAsync();
        await TimelineFactReviewBatchTests.GenerateAsync(f, candidates);
        using var cancellation = new CancellationTokenSource();
        using var handler = new CaptureHandler(call =>
        {
            if (call == 2 && cancel) cancellation.Cancel();
            return Completion(call == 2 && !cancel ? "not JSON" : EmptyReview);
        });
        using var http = new HttpClient(handler);
        using var cost = AgentCostSession.Start();
        var planner = new TimelineFactReviewPlanner(f.Db, f.Scope, f.Actor.Id, false,
            new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http))));
        var error = await Record.ExceptionAsync(() => planner.PlanAsync(ct: cancellation.Token));
        Assert.NotNull(error);
        if (cancel) Assert.IsAssignableFrom<OperationCanceledException>(error);
        else Assert.IsAssignableFrom<JsonException>(error);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(2, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Requires the bound rejecting counter before measurement can succeed or record any usage.</summary>
    [Fact]
    public async Task Measurement_without_its_rejecting_operation_counter_fails_before_reservation_and_usage()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var type = typeof(TimelineFactReviewPlanner).Assembly.GetType("ProjectTimeline.BusinessLogic.TimelineFactReviewRequestCounter")!;
        var counter = Activator.CreateInstance(type, nonPublic: true)!;
        var request = typeof(TimelineFactOptimizationAgent).GetMethod("Prepare", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, [new { }, new TimelineFactReviewTools(f.Search)]);
        using var cost = AgentCostSession.Start();
        using var budget = AgentExecutionBudget.Start(new(32, 4096, TimeSpan.FromMinutes(5)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await (Task<long>)typeof(TimelineFactOptimizationAgent)
            .GetMethod("MeasureAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, [request, counter, budget.Token])!);
        Assert.Equal(0, budget.ProviderCallCount);
        Assert.Equal(0, cost.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Uses the internal preparation path with the fixture's closed selection contract.</summary>
    private static object PrepareAdjudication(object envelope)
    {
        var method = typeof(TimelineFactOptimizationAgent).GetMethod("PrepareAdjudication", TimelineFactReviewAdjudicationTests.Static);
        Assert.NotNull(method);
        return method.Invoke(null, [envelope, TimelineFactReviewAdjudicationTests.Contract()])!;
    }

    /// <summary>Invokes the internal preflight counter without dispatching selection.</summary>
    private static Task<long> MeasureAdjudication(object request, object counter, CancellationToken ct)
    {
        var method = typeof(TimelineFactOptimizationAgent).GetMethod("MeasureAdjudicationAsync", TimelineFactReviewAdjudicationTests.Static);
        Assert.NotNull(method);
        return (Task<long>)method.Invoke(null, [request, counter, ct])!;
    }

    /// <summary>Executes the exact prepared selection request through the internal agent boundary.</summary>
    private static Task RunAdjudication(TimelineFactOptimizationAgent agent, object request, CancellationToken ct)
    {
        var method = typeof(TimelineFactOptimizationAgent).GetMethod("RunPreparedAdjudicationAsync", TimelineFactReviewAdjudicationTests.Instance);
        Assert.NotNull(method);
        return (Task)method.Invoke(agent, [request, ct])!;
    }

    /// <summary>Creates the same specialized counter the planner binds to its review operation.</summary>
    private static IAgentRequestTokenCounter SelectionCounter() => (IAgentRequestTokenCounter)Activator.CreateInstance(
        TimelineFactReviewAdjudicationTests.Internal("TimelineFactReviewRequestCounter"), nonPublic: true)!;

    /// <summary>Checks adjudication's measured and emitted payloads agree under a typed strict schema with no tools.</summary>
    [Fact]
    public async Task Prepared_adjudication_is_typed_no_tools_strict_and_uses_native_zero_send_measurement_recipe()
    {
        var request = PrepareAdjudication(new { literal = "original evidence: café 雪 😀" });
        var payload = JsonDocument.Parse((string)request.GetType().GetProperty("Payload")!.GetValue(request)!).RootElement;
        var expected = Assert.Single(payload.GetProperty("expected_selection").EnumerateArray());
        Assert.Equal("c1", expected.GetProperty("Id").GetString());
        Assert.Equal(new[] { "a1", "a2" }, expected.GetProperty("AlternativeIds").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(new[] { "i1" }, expected.GetProperty("IntentIds").EnumerateArray().Select(x => x.GetString()));
        var counter = SelectionCounter();
        using var usage = AgentCostSession.Start();
        using var budget = AgentExecutionBudget.Start(new(32, 4096, TimeSpan.FromMinutes(5))
            { InputBudget = new(128000, 2048) { Counter = counter } });
        using var handler = new CaptureHandler(_ => Completion(TimelineFactReviewAdjudicationTests.Valid));
        using var http = new HttpClient(handler);
        var measured = await MeasureAdjudication(request, counter, budget.Token);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, budget.ProviderCallCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.CallCount);
        Assert.True(measured + 4096 + 2048 + 12288 <= 128000);
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        await RunAdjudication(agent, request, budget.Token);
        var wire = Assert.Single(handler.Requests);
        var last = (long)counter.GetType().GetProperty("LastInputCost", TimelineFactReviewAdjudicationTests.Instance)!.GetValue(counter)!;
        Assert.Equal(measured, last);
        Assert.Equal(1, budget.ProviderCallCount);
        Assert.Equal(1, usage.GetSnapshot().Totals.CallCount);
        Assert.Equal("gpt-5.6-luna", wire.GetProperty("model").GetString());
        Assert.Equal(4096, wire.GetProperty("max_completion_tokens").GetInt32());
        Assert.False(wire.TryGetProperty("tools", out var tools) && tools.GetArrayLength() != 0);
        var properties = request.GetType();
        Assert.Equal(properties.GetProperty("Payload")!.GetValue(request), Assert.Single(wire.GetProperty("messages").EnumerateArray(),
            x => x.GetProperty("role").GetString() == "user").GetProperty("content").GetString());
        var format = wire.GetProperty("response_format").GetProperty("json_schema");
        Assert.True(format.GetProperty("strict").GetBoolean());
        Assert.Equal("timeline_fact_selection", format.GetProperty("name").GetString());
        var schema = (JsonElement)TimelineFactReviewAdjudicationTests.Internal("TimelineFactReviewSelectionContract")
            .GetProperty("Schema", TimelineFactReviewAdjudicationTests.Static)!.GetValue(null)!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(schema.GetRawText()), JsonNode.Parse(format.GetProperty("schema").GetRawText())));
        var component = schema.GetProperty("properties").GetProperty("components");
        Assert.Equal(50, component.GetProperty("maxItems").GetInt32());
        Assert.Equal(200, component.GetProperty("items").GetProperty("properties").GetProperty("alternatives").GetProperty("maxItems").GetInt32());
        Assert.False(component.GetProperty("items").GetProperty("additionalProperties").GetBoolean());
        var spy = new TypedAgent(TimelineFactReviewAdjudicationTests.Valid);
        await RunAdjudication(new TimelineFactOptimizationAgent(spy), request, budget.Token);
        Assert.Equal("TimelineFactReviewSelectionResponse", spy.ResultType!.Name);
        Assert.NotNull(spy.Options);
        Assert.True(spy.Token.CanBeCanceled);
    }

    /// <summary>Checks malformed or inadmissible selection output fails safely after one recorded attempt.</summary>
    [Theory]
    [InlineData("json")]
    [InlineData("omitted")]
    [InlineData("duplicate")]
    [InlineData("length")]
    [InlineData("refusal")]
    [InlineData("tool")]
    public async Task Adjudication_native_guard_rejects_technical_output_without_tools_or_second_attempt(string mutation)
    {
        var text = mutation switch {
            "json" => "PRIVATE not JSON", "omitted" => "{\"components\":[]}",
            "duplicate" => TimelineFactReviewAdjudicationTests.Valid.Replace("\"a2\"", "\"a1\""),
            _ => TimelineFactReviewAdjudicationTests.Valid };
        using var handler = new CaptureHandler(_ => mutation == "tool" ? ToolTurn : Completion(text,
            mutation == "length" ? "length" : "stop", mutation == "refusal" ? "PRIVATE refusal" : null));
        using var http = new HttpClient(handler);
        var counter = SelectionCounter();
        using var usage = AgentCostSession.Start();
        using var budget = AgentExecutionBudget.Start(new(32, 4096, TimeSpan.FromMinutes(5))
            { InputBudget = new(128000, 2048) { Counter = counter } });
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => RunAdjudication(agent, PrepareAdjudication(new { }), budget.Token));
        Assert.DoesNotContain("PRIVATE", error.ToString());
        Assert.Single(handler.Requests);
        Assert.Equal(1, budget.ProviderCallCount);
        Assert.Equal(1, usage.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Requires counter mismatch, cancellation, or overflow to stop adjudication before any provider work.</summary>
    [Theory]
    [InlineData("mismatch")]
    [InlineData("cancel")]
    [InlineData("overflow")]
    public async Task Adjudication_rejected_preflight_or_execution_has_no_reservations_HTTP_or_usage(string kind)
    {
        var request = PrepareAdjudication(new { text = kind == "overflow" ? new string('x', 30000) : "" });
        var counter = SelectionCounter();
        using var cancellation = new CancellationTokenSource();
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        using var usage = AgentCostSession.Start();
        using var budget = AgentExecutionBudget.Start(new(32, 4096, TimeSpan.FromMinutes(5))
            { InputBudget = new(128000, 2048) { Counter = counter } }, cancellation.Token);
        if (kind == "cancel") cancellation.Cancel();
        if (kind == "mismatch")
            await Assert.ThrowsAsync<InvalidOperationException>(() => MeasureAdjudication(request, SelectionCounter(), budget.Token));
        else
        {
            var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
            var error = await Record.ExceptionAsync(() => RunAdjudication(agent, request, budget.Token));
            Assert.True(error is OperationCanceledException or AgentExecutionBudgetException or AgentInputBudgetException);
        }
        Assert.Empty(handler.Requests);
        Assert.Equal(0, budget.ProviderCallCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Uses the final review budget slot for selection and verifies measurement neither consumes a slot nor resets the operation.</summary>
    [Fact]
    public async Task Adjudication_shares_remaining_operation_calls_with_common_review_without_reset_or_extra_charge()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var counter = SelectionCounter();
        using var usage = AgentCostSession.Start();
        using var budget = AgentExecutionBudget.Start(new(32, 4096, TimeSpan.FromMinutes(5))
            { InputBudget = new(128000, 2048) { Counter = counter } });
        using var handler = new CaptureHandler(call => Completion(call == 32 ? TimelineFactReviewAdjudicationTests.Valid : EmptyReview));
        using var http = new HttpClient(handler);
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        var tools = new TimelineFactReviewTools(f.Search);
        for (var i = 0; i < 31; i++) await RunReview(agent, new { }, tools, budget.Token);
        var request = PrepareAdjudication(new { });
        await MeasureAdjudication(request, counter, budget.Token);
        Assert.Equal(31, budget.ProviderCallCount);
        await RunAdjudication(agent, request, budget.Token);
        var error = await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => RunAdjudication(agent, request, budget.Token));
        Assert.Equal(AgentExecutionBudgetReason.ProviderCallLimit, error.Reason);
        Assert.Equal(32, handler.Requests.Count);
        Assert.Equal(32, usage.GetSnapshot().Totals.CallCount);
        Assert.All(handler.Requests.Take(31), x => Assert.Equal(handler.Requests[0].GetRawText(), x.GetRawText()));
    }

    /// <summary>Checks cancellation between counting and dispatch leaves the request budget, transport, and accounting untouched.</summary>
    [Fact]
    public async Task Adjudication_post_count_cancellation_never_reserves_sends_or_charges()
    {
        using var cancellation = new CancellationTokenSource();
        var counter = new RealCounter(cancellation.Cancel);
        using var usage = AgentCostSession.Start();
        using var budget = AgentExecutionBudget.Start(new(32, 4096, TimeSpan.FromMinutes(5))
            { InputBudget = new(128000, 2048) { Counter = counter } }, cancellation.Token);
        using var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var agent = new TimelineFactOptimizationAgent(new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http)));
        var error = await Assert.ThrowsAsync<AgentExecutionBudgetException>(() => RunAdjudication(agent, PrepareAdjudication(new { }), budget.Token));
        Assert.Equal(AgentExecutionBudgetReason.RequestCanceled, error.Reason);
        Assert.Single(counter.Costs);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, budget.ProviderCallCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Serializes the actual SDK format object for wire-shape assertions.</summary>
    private static string ModelReaderWriterJson(OpenAI.Chat.ChatResponseFormat format) =>
        System.ClientModel.Primitives.ModelReaderWriter.Write(format).ToString();

    /// <summary>Checks both domain agents observe caller cancellation on their typed overload instead of falling back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Caller_cancellation_reaches_the_typed_run(bool verifier)
    {
        using var cancellation = new CancellationTokenSource();
        var text = verifier ? Verification : "{\"claims\":[]}";
        var spy = new TypedAgent(text, cancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            if (verifier)
                await new TimelineFactSemanticVerifierAgent(Client(text), "gpt-4o-mini", () => spy).VerifyAsync(Source, Candidates, cancellation.Token);
            else
                await new TimelineFactExtractionAgent(Client(text), "gpt-4o-mini", () => spy).ExtractAsync(Source, cancellation.Token);
        });
        Assert.Equal(1, spy.Calls);
        Assert.True(spy.Token.IsCancellationRequested);
    }
}
