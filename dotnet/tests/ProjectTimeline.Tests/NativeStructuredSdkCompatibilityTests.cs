using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.AgentFramework;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Offline characterization of the installed native generic agent path.</summary>
public sealed class NativeStructuredSdkCompatibilityTests
{
    private sealed class ValueDto { public string Value { get; set; } = ""; }
    private sealed class Counter : JsonConverter<ValueDto>
    {
        public int Reads;
        public override ValueDto? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            Reads++;
            using var json = JsonDocument.ParseValue(ref reader);
            return new ValueDto { Value = json.RootElement.GetProperty("value").GetString()! };
        }
        public override void Write(Utf8JsonWriter writer, ValueDto value, JsonSerializerOptions options) => throw new NotSupportedException();
    }
    private sealed class FakeChat(string text, Action? onSend = null) : IChatClient
    {
        public ChatOptions? Sent;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Sent = options;
            onSend?.Invoke();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }
    private sealed class Validator(IChatClient inner, Action<ChatResponse> validate) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var result = await base.GetResponseAsync(messages, options, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            validate(result);
            return result;
        }
    }
    private static JsonSerializerOptions Snapshot(JsonSerializerOptions options)
    {
        var copy = new JsonSerializerOptions(options);
        copy.MakeReadOnly(populateMissingResolver: true);
        return copy;
    }
    private static ChatClientAgentRunOptions RunOptions(ChatOptions options, Action<ChatResponse> validate) => new(options)
    {
        ChatClientFactory = inner => new Validator(inner, validate)
    };

    [Fact]
    public async Task Native_generic_preserves_exact_custom_dynamic_schema()
    {
        var schema = JsonSerializer.Deserialize<JsonElement>("""{"type":"object","additionalProperties":false,"required":["value"],"properties":{"value":{"type":"string","enum":["dynamic-a","dynamic-b"]}}}""");
        var chat = new FakeChat("{\"value\":\"dynamic-a\"}");
        var agent = chat.AsAIAgent(name: "offline");
        var options = new ChatOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "custom_dynamic", "exact contract") };
        var response = await agent.RunAsync<ValueDto>("offline", serializerOptions: Snapshot(new()), options: RunOptions(options, _ => { }), cancellationToken: default);
        var sent = Assert.IsType<ChatResponseFormatJson>(chat.Sent!.ResponseFormat);
        Assert.True(sent.SchemaName == "custom_dynamic" && sent.SchemaDescription == "exact contract" &&
            sent.Schema.HasValue && JsonNode.DeepEquals(JsonNode.Parse(schema.GetRawText()), JsonNode.Parse(sent.Schema.Value.GetRawText())),
            $"Expected name custom_dynamic, description exact contract, schema {schema.GetRawText()}; sent name {sent.SchemaName}, description {sent.SchemaDescription}, schema {sent.Schema?.GetRawText()}");
        Assert.Equal("dynamic-a", response.Result.Value);
    }

    [Fact]
    public async Task Native_generic_validates_before_lazy_result_and_uses_serializer_snapshot()
    {
        var counter = new Counter();
        var serializer = new JsonSerializerOptions(); serializer.Converters.Add(counter);
        var chat = new FakeChat("{\"value\":\"ok\"}");
        var calls = 0;
        var response = await chat.AsAIAgent(name: "offline").RunAsync<ValueDto>("offline", serializerOptions: Snapshot(serializer), options: RunOptions(new(), _ => { Assert.Equal(0, counter.Reads); calls++; }), cancellationToken: default);
        Assert.Equal(1, calls); Assert.Equal(0, counter.Reads);
        Assert.Equal("ok", response.Result.Value); Assert.Equal(1, counter.Reads);
        Assert.False(serializer.IsReadOnly); Assert.Null(serializer.TypeInfoResolver);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("null")]
    public async Task Native_result_rejection_maps_to_contract_error(string text)
    {
        var chat = new FakeChat(text);
        var options = new StructuredAgentRunOptions { ChatOptions = new(), SerializerOptions = new(), ValidateResponse = _ => { }, InvalidResult = () => new InvalidDataException("invalid") };
        var response = await chat.AsAIAgent(name: "offline").RunAsync<ValueDto>("offline", serializerOptions: Snapshot(options.SerializerOptions), options: RunOptions(options.ChatOptions, options.ValidateResponse), cancellationToken: default);
        ValueDto ExtractNative()
        {
            try { return response.Result ?? throw new JsonException(); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { throw options.InvalidResult(); }
        }
        var error = Assert.Throws<InvalidDataException>(ExtractNative);
        Assert.Equal("invalid", error.Message);
    }

    [Fact]
    public async Task Native_cancellation_precedes_validator_and_cached_admission_avoids_extraction()
    {
        using var cts = new CancellationTokenSource();
        var canceled = new FakeChat("not-json", cts.Cancel);
        var called = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled.AsAIAgent(name: "offline").RunAsync<ValueDto>("offline", serializerOptions: Snapshot(new()), options: RunOptions(new(), _ => called = true), cancellationToken: cts.Token));
        Assert.False(called);
        var counter = new Counter(); var serializer = new JsonSerializerOptions(); serializer.Converters.Add(counter);
        ValueDto? admitted = null;
        var chat = new FakeChat("{\"value\":\"ok\"}");
        var options = new StructuredAgentRunOptions { ChatOptions = new(), SerializerOptions = serializer, ValidateResponse = response => admitted = JsonSerializer.Deserialize<ValueDto>(response.Text, serializer), ExtractAdmittedResult = _ => admitted!, InvalidResult = () => new InvalidDataException("invalid") };
        var response = await chat.AsAIAgent(name: "offline").RunAsync<ValueDto>("offline", serializerOptions: Snapshot(serializer), options: RunOptions(options.ChatOptions, options.ValidateResponse), cancellationToken: default);
        var extracted = StructuredAgentExecution.Extract<ValueDto>(response, options);
        Assert.Same(admitted, extracted.Result); Assert.Equal(1, counter.Reads);
    }
}
