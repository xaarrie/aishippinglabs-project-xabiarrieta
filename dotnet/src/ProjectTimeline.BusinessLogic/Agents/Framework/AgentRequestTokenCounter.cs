using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Tools;

namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>
/// A trusted, cancellable request upper-bound policy, not an average token estimate.
/// Implementations must reject any content/options they cannot bound, without exposing request data.
/// </summary>
public interface IAgentRequestTokenCounter
{
    /// <summary>Returns a conservative upper bound for the supplied messages and options.</summary>
    long CountTokens(IReadOnlyList<ChatMessage> messages, ChatOptions options, CancellationToken ct);
}

/// <summary>
/// Offline, intentionally pessimistic text/function policy: six units per serialized UTF-8 byte
/// plus protocol allowances. Not exact provider tokens or a multimodal/hidden-context estimator.
/// No arbitrary object serializers, unknown raw provider objects, or tokenizer initialization are used.
/// </summary>
public sealed class AgentRequestTokenCounter : IAgentRequestTokenCounter
{
    /// <summary>Projects supported request data into JSON and counts bytes plus protocol overhead.</summary>
    public long CountTokens(IReadOnlyList<ChatMessage> messages, ChatOptions options, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (options.GetType() != typeof(ChatOptions))
            throw Unsupported();


        var strictJsonSchema = CustomOpenAIClient.GetStrictJsonSchemaSetting(options);
        if (options.RawRepresentationFactory is not null ||
            (options.AdditionalProperties is { Count: > 0 } properties && !(properties.Count == 1 && strictJsonSchema is not null)) ||
            (strictJsonSchema is not null && options.ResponseFormat is not null) || options.ConversationId is not null ||
            options.ContinuationToken is not null || options.AllowBackgroundResponses == true || options.Reasoning is not null)
            throw Unsupported();

        var projectedMessages = new List<object>();
        long overhead = 1024; // Request envelope, assistant priming, adapter defaults.
        foreach (var message in messages)
        {
            ct.ThrowIfCancellationRequested();
            if (message is null || message.GetType() != typeof(ChatMessage))
                throw Unsupported();

            var raw = RawCompletion(message.RawRepresentation, ct);
            var attribution = MessageAttribution(message);
            var contents = new List<object>();
            overhead = checked(overhead + 256);
            foreach (var content in message.Contents)
            {
                ct.ThrowIfCancellationRequested();
                if (content is null || (content.RawRepresentation is not null && content is not FunctionCallContent) ||
                    content.AdditionalProperties is { Count: > 0 } || content.Annotations is { Count: > 0 })
                    throw Unsupported();

                overhead = checked(overhead + 128);
                object projected = content switch
                {
                    TextContent text when text.GetType() == typeof(TextContent) => new { type = "text", text.Text },
                    FunctionCallContent call when call.GetType() == typeof(FunctionCallContent) && call.Exception is null =>
                        new
                        {
                            type = "function_call",
                            call.CallId,
                            call.Name,
                            call.InformationalOnly,
                            Arguments = SafeValue(call.Arguments, ct),
                            Raw = RawToolCall(call.RawRepresentation, ct)
                        },
                    FunctionResultContent result when result.GetType() == typeof(FunctionResultContent) && result.Exception is null =>
                        new { type = "function_result", result.CallId, Result = SafeValue(result.Result, ct) },
                    _ => throw Unsupported()
                };
                contents.Add(projected);
            }
            projectedMessages.Add(new { role = message.Role.Value, message.AuthorName, message.MessageId, message.CreatedAt, attribution, raw, contents });
        }

        var tools = new List<object>();
        if (options.Tools is not null)
        {
            foreach (var tool in options.Tools)
            {
                ct.ThrowIfCancellationRequested();
                if (tool is not AIFunctionDeclaration function || tool.AdditionalProperties is { Count: > 0 })
                    throw Unsupported();

                tools.Add(new
                {
                    function.Name,
                    function.Description,
                    Schema = SafeValue(function.JsonSchema, ct),
                    ReturnSchema = SafeValue(function.ReturnJsonSchema, ct)
                });
                overhead = checked(overhead + 256);
            }
        }

        object? responseFormat = strictJsonSchema is not null ? SafeValue(strictJsonSchema.WireFormat, ct) : options.ResponseFormat switch
        {
            null => null,
            ChatResponseFormatText => new { type = "text" },
            ChatResponseFormatJson json => new { type = "json", Schema = SafeValue(json.Schema, ct), json.SchemaName, json.SchemaDescription },
            _ => throw Unsupported()
        };
        object? toolMode = options.ToolMode switch
        {
            null => null,
            AutoChatToolMode => new { type = "auto" },
            NoneChatToolMode => new { type = "none" },
            RequiredChatToolMode required => new { type = "required", required.RequiredFunctionName },
            _ => throw Unsupported()
        };
        if (responseFormat is not null)
            overhead = checked(overhead + 256);

        // Every supported ChatOptions property is counted or explicitly rejected above. Do not
        // serialize ChatOptions directly: callbacks/extensions may bypass the supported contract.
        var envelope = new
        {
            messages = projectedMessages, options.Instructions, options.ModelId, options.MaxOutputTokens,
            options.Temperature, options.TopP, options.TopK, options.FrequencyPenalty, options.PresencePenalty,
            options.Seed, options.StopSequences, options.AllowMultipleToolCalls, options.AllowBackgroundResponses,
            tools, toolMode, responseFormat
        };

        // Dispose the writer first so any buffered bytes are counted before reading the total.
        using var sink = new ByteCounter(ct);
        using (var writer = new Utf8JsonWriter(sink))
            JsonSerializer.Serialize(writer, envelope);

        ct.ThrowIfCancellationRequested();
        // Six is a worst-case JSON escaping allowance, not an average bytes/token divisor.
        // Also leaves room for adapter schema rewriting and stringified arguments/results.
        return checked(sink.Bytes * 6 + overhead);
    }

    /// <summary>
    /// Creates a privately owned graph for strict-format requests before execution admission.
    /// The SDK keeps the original invocable tools above this leaf; only declarations go on the wire.
    /// </summary>
    internal static (IReadOnlyList<ChatMessage> Messages, ChatOptions Options) SnapshotStrict(
        IEnumerable<ChatMessage> messages, ChatOptions options, CancellationToken ct)
        => new StrictSnapshot(ct).Capture(messages, options);

    /// <summary>Copies supported mutable request data while charging it against a separate copy budget.</summary>
    private sealed class StrictSnapshot(CancellationToken ct)
    {
        private int remaining = 1024 * 1024; // Charge copied data separately from provider-context admission.
        private static readonly Type FactoryFunction = AIFunctionFactory.Create((Func<string>)(() => ""), "snapshot_type").GetType();
        private static readonly Type FactoryDeclaration = AIFunctionFactory.CreateDeclaration("snapshot_type", "",
            JsonSerializer.SerializeToElement(new { type = "object" })).GetType();

        /// <summary>Debits the copy allowance and checks for cancellation.</summary>
        private void Charge(int bytes = 64)
        {
            ct.ThrowIfCancellationRequested();
            if (bytes < 0 || bytes > remaining)
                throw new AgentInputBudgetException(AgentInputBudgetReason.InputLimit);

            remaining -= bytes;
        }

        /// <summary>Charges for the UTF-8 size of text without copying the immutable string.</summary>
        private string? Text(string? value)
        {
            Charge(value is null ? 4 : System.Text.Encoding.UTF8.GetByteCount(value));
            return value; // Strings/value types are immutable; all containers below are private.
        }

        /// <summary>Validates JSON, charges for its text representation, and detaches it from the source document.</summary>
        private JsonElement Json(JsonElement value)
        {
            SafeValue(value, ct);
            Text(value.GetRawText());
            return value.Clone();
        }

        /// <summary>Recursively copies only recognized function argument and result values.</summary>
        private object? Value(object? value, int depth = 0)
        {
            Charge();
            if (depth > 32)
                throw Unsupported();

            switch (value)
            {
                case null or bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                    return value;
                case string text:
                    return Text(text);
                case JsonElement json:
                    return Json(json);
                case Dictionary<string, object?> dictionary when dictionary.GetType() == typeof(Dictionary<string, object?>):
                    var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
                    foreach (var pair in dictionary)
                        copy.Add(Text(pair.Key)!, Value(pair.Value, depth + 1));

                    return copy;
                case List<object?> list when list.GetType() == typeof(List<object?>):
                    return list.Select(item => Value(item, depth + 1)).ToList();
                case object?[] array when array.GetType() == typeof(object[]):
                    return array.Select(item => Value(item, depth + 1)).ToArray();
                default:
                    throw Unsupported();
            }
        }

        /// <summary>Reconstructs supported message content without retaining caller-owned containers.</summary>
        private AIContent Content(AIContent content)
        {
            Charge();
            if (content is null || (content.GetType() != typeof(TextContent)
                && content.GetType() != typeof(FunctionCallContent) && content.GetType() != typeof(FunctionResultContent)))
                throw Unsupported();
            if (content.AdditionalProperties is { Count: > 0 } || content.Annotations is { Count: > 0 }
                || (content.RawRepresentation is not null && content is not FunctionCallContent))
                throw Unsupported();

            if (content.GetType() == typeof(TextContent))
                return new TextContent(Text(((TextContent)content).Text));

            if (content.GetType() == typeof(FunctionCallContent))
            {
                var call = (FunctionCallContent)content;
                if (call.Exception is not null)
                    throw Unsupported();

                var raw = RawToolCall(call.RawRepresentation, ct);
                return new FunctionCallContent(Text(call.CallId)!, Text(call.Name)!,
                    (Dictionary<string, object?>?)Value(call.Arguments))
                {
                    InformationalOnly = call.InformationalOnly,
                    RawRepresentation = raw is { } json ? System.ClientModel.Primitives.ModelReaderWriter.Read<OpenAI.Chat.ChatToolCall>(
                        BinaryData.FromString(Json(json).GetRawText())) : null
                };
            }
            if (content.GetType() == typeof(FunctionResultContent))
            {
                var result = (FunctionResultContent)content;
                if (result.Exception is not null)
                    throw Unsupported();

                return new FunctionResultContent(Text(result.CallId)!, Value(result.Result));
            }
            throw Unsupported();
        }

        /// <summary>Captures and validates the messages and options that will pass through admission.</summary>
        internal (IReadOnlyList<ChatMessage>, ChatOptions) Capture(IEnumerable<ChatMessage> messages, ChatOptions options)
        {
            Charge();
            if (options.GetType() != typeof(ChatOptions))
                throw Unsupported();

            var format = CustomOpenAIClient.GetStrictJsonSchemaSetting(options);
            if (options.RawRepresentationFactory is not null || format is null
                || options.AdditionalProperties?.Count != 1 || options.ResponseFormat is not null
                || options.ConversationId is not null || options.ContinuationToken is not null
                || options.AllowBackgroundResponses == true || options.Reasoning is not null)
                throw Unsupported();

            Text(format.WireFormat.GetRawText()); // Descriptor already owns its immutable JSON.
            var owned = options.Clone(); // Exact SDK type; replace EVERY mutable child, not just the top-level options.
            owned.AdditionalProperties = new() { [CustomOpenAIClient.StrictJsonSchemaKey] = format };
            Text(owned.Instructions);
            Text(owned.ModelId);
            owned.StopSequences = options.StopSequences?.Select(stop => stop is null ? throw Unsupported() : Text(stop)!).ToList();
            owned.ToolMode = options.ToolMode switch
            {
                null => null,
                AutoChatToolMode => ChatToolMode.Auto,
                NoneChatToolMode => ChatToolMode.None,
                RequiredChatToolMode required => required.RequiredFunctionName is { } name
                    ? ChatToolMode.RequireSpecific(Text(name)!) : ChatToolMode.RequireAny,
                _ => throw Unsupported()
            };
            owned.Tools = options.Tools is null ? null : new List<AITool>();
            if (options.Tools is not null)
                foreach (var tool in options.Tools)
                {
                    Charge();
                    // Never evaluate user-defined virtual getters or invocation callbacks here.
                    if (tool.GetType() != FactoryFunction && tool.GetType() != FactoryDeclaration)
                    {
                        if (!TimelineFactInformationTools.TryGetOwnedDeclaration(tool, out var bound))
                            throw Unsupported();

                        owned.Tools!.Add(AIFunctionFactory.CreateDeclaration(Text(bound.Name)!, Text(bound.Description),
                            Json(bound.Schema), bound.ReturnSchema is { } resultSchema ? Json(resultSchema) : null));
                        continue;
                    }
                    if (tool.AdditionalProperties is { Count: > 0 } || tool is not AIFunctionDeclaration function)
                        throw Unsupported();


                    owned.Tools!.Add(AIFunctionFactory.CreateDeclaration(Text(function.Name)!, Text(function.Description),
                        Json(function.JsonSchema), function.ReturnJsonSchema is { } returns ? Json(returns) : null));
                }

            var copied = new List<ChatMessage>();
            foreach (var message in messages)
            {
                Charge();
                if (message is null || message.GetType() != typeof(ChatMessage)
                    || message.Role.Value is not ("system" or "user" or "assistant" or "tool"))
                    throw Unsupported();

                MessageAttribution(message); // Only the SDK's immutable typed attribution is supported.
                var raw = RawCompletion(message.RawRepresentation, ct);
                copied.Add(new ChatMessage(new ChatRole(Text(message.Role.Value)!), message.Contents.Select(Content).ToList())
                {
                    AuthorName = Text(message.AuthorName),
                    MessageId = Text(message.MessageId),
                    CreatedAt = message.CreatedAt,
                    AdditionalProperties = message.AdditionalProperties is { Count: > 0 }
                        ? new() { [AgentRequestMessageSourceAttribution.AdditionalPropertiesKey] =
                            message.AdditionalProperties[AgentRequestMessageSourceAttribution.AdditionalPropertiesKey] } : null,
                    RawRepresentation = raw is { } json ? System.ClientModel.Primitives.ModelReaderWriter.Read<OpenAI.Chat.ChatCompletion>(
                        BinaryData.FromString(Json(json).GetRawText())) : null
                });
            }
            // Validate the private graph even without an input budget or with a custom trusted counter.
            _ = new AgentRequestTokenCounter().CountTokens(copied, owned, ct);
            return (copied, owned);
        }
    }

    /// <summary>Validates and clones the supported native completion, if present.</summary>
    private static JsonElement? RawCompletion(object? raw, CancellationToken ct)
    {
        if (raw is null)
            return null;

        // The OpenAI adapter retains the completion on assistant messages and can reuse it on
        // the next turn. Count its FULL persisted JSON too, not merely the projected AIContent.
        if (raw.GetType() != typeof(OpenAI.Chat.ChatCompletion))
            throw Unsupported();

        var data = System.ClientModel.Primitives.ModelReaderWriter.Write((OpenAI.Chat.ChatCompletion)raw);
        using var document = JsonDocument.Parse(data.ToMemory(), new JsonDocumentOptions { MaxDepth = 32 });
        var root = document.RootElement;
        // The SDK type owns its transport contract. Bound and count the complete representation;
        // do not reinterpret SDK metadata as our business-response or tool-argument schema.
        SafeValue(root, ct);
        return root.Clone();
    }

    /// <summary>Validates and clones the supported native tool call, if present.</summary>
    private static JsonElement? RawToolCall(object? raw, CancellationToken ct)
    {
        if (raw is null)
            return null;
        if (raw.GetType() != typeof(OpenAI.Chat.ChatToolCall))
            throw Unsupported();

        var data = System.ClientModel.Primitives.ModelReaderWriter.Write((OpenAI.Chat.ChatToolCall)raw);
        using var document = JsonDocument.Parse(data.ToMemory(), new JsonDocumentOptions { MaxDepth = 32 });
        SafeValue(document.RootElement, ct);
        return document.RootElement.Clone();
    }

    /// <summary>Projects the SDK's supported source attribution and rejects other message metadata.</summary>
    private static object? MessageAttribution(ChatMessage message)
    {
        if (message.AdditionalProperties is not { Count: > 0 } properties)
            return null;

        // Harness attaches this typed SDK metadata on continuations. Count both fields; never
        // silently exempt unknown message metadata or arbitrary values under the SDK key.
        if (properties.Count != 1 ||
            !properties.TryGetValue(AgentRequestMessageSourceAttribution.AdditionalPropertiesKey, out var value) ||
            value is not AgentRequestMessageSourceAttribution attribution)
            throw Unsupported();

        return new { attribution.SourceType, attribution.SourceId };
    }

    /// <summary>Validates and projects the supported value shapes without running custom serializers.</summary>
    private static object? SafeValue(object? value, CancellationToken ct, int depth = 0)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 32)
            throw Unsupported();

        switch (value)
        {
            case null or string or bool or byte or sbyte or short or ushort or int or uint or long or ulong or
                float or double or decimal:
                return value;
            case JsonElement json:
                // Walk to check cancellation/depth and reject Undefined without executing converters.
                if (json.ValueKind == JsonValueKind.Undefined)
                    throw Unsupported();
                if (json.ValueKind == JsonValueKind.Object)
                    foreach (var property in json.EnumerateObject())
                        SafeValue(property.Value, ct, depth + 1);
                else if (json.ValueKind == JsonValueKind.Array)
                    foreach (var item in json.EnumerateArray())
                        SafeValue(item, ct, depth + 1);

                return json;
            case Dictionary<string, object?> dictionary when dictionary.GetType() == typeof(Dictionary<string, object?>):
                return dictionary.ToDictionary(x => x.Key, x => SafeValue(x.Value, ct, depth + 1));
            case List<object?> list when list.GetType() == typeof(List<object?>):
                return list.Select(x => SafeValue(x, ct, depth + 1)).ToArray();
            case object?[] array when array.GetType() == typeof(object[]):
                return array.Select(x => SafeValue(x, ct, depth + 1)).ToArray();
            default:
                throw Unsupported(); // No reflection, getters, custom converters or ToString.
        }
    }

    /// <summary>Creates a safe rejection without including request content.</summary>
    private static AgentInputBudgetException Unsupported() => new(AgentInputBudgetReason.UnsupportedRequest);

    /// <summary>Counts serialized bytes without retaining a serialized copy of private evidence.</summary>
    private sealed class ByteCounter(CancellationToken ct) : Stream
    {
        /// <summary>Number of bytes written so far.</summary>
        public long Bytes { get; private set; }

        /// <summary>Counts the requested slice without copying it.</summary>
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        /// <summary>Adds the span length without storing its contents.</summary>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ct.ThrowIfCancellationRequested();
            Bytes = checked(Bytes + buffer.Length);
        }

        /// <summary>Checks cancellation; the stream has no data to flush.</summary>
        public override void Flush() => ct.ThrowIfCancellationRequested();

        /// <inheritdoc/>
        public override bool CanRead => false;

        /// <inheritdoc/>
        public override bool CanSeek => false;

        /// <inheritdoc/>
        public override bool CanWrite => true;

        /// <summary>The count of bytes accepted so far.</summary>
        public override long Length => Bytes;

        /// <summary>The current byte count; repositioning is not supported.</summary>
        public override long Position
        {
            get => Bytes;
            set => throw new NotSupportedException();
        }

        /// <summary>Rejects reads because no bytes are stored.</summary>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>Rejects seeks because the stream only counts forward.</summary>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <summary>Rejects resizing because the length reflects actual writes.</summary>
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
