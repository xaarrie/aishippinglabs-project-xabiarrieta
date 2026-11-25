using Microsoft.Extensions.AI;
using OpenAI.Chat;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ProjectTimeline.BusinessLogic.Agents;

/// <summary>Wire-only search outcome whose branch is validated before typed deserialization.</summary>
internal sealed class TimelineFactSearchOutcome
{
    /// <summary>The answer or refusal branch selected by the model.</summary>
    public required string Decision { get; init; }

    /// <summary>The model's answer text; absent for a refusal.</summary>
    public required string? Content { get; init; }

    /// <summary>Evidence IDs from the operation's emitted accepted facts.</summary>
    public required List<Guid> CitedFactIds { get; init; }

    /// <summary>Evidence IDs from the operation's emitted source contexts.</summary>
    public required List<Guid> CitedContextEvidenceIds { get; init; }

    /// <summary>A fixed refusal code; absent for an answer.</summary>
    public required string? RefusalReason { get; init; }
}

/// <summary>Builds bounded structured-run contracts that check raw replies before consumers use typed results.</summary>
internal static class TimelineFactStructuredResponse
{
    /// <summary>Shared web JSON settings with precise property names, no duplicates, and bounded nesting.</summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 16,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false
    };

    /// <summary>Infers a schema with array bounds, using a copy because inference may mutate or freeze the options.</summary>
    internal static JsonElement Schema<T>() => AIJsonUtilities.CreateJsonSchema(typeof(T), serializerOptions: new JsonSerializerOptions(Json),
        inferenceOptions: new AIJsonSchemaCreateOptions
        {
            TransformSchemaNode = (_, node) =>
            {
                if (node is JsonObject obj && obj["type"]?.ToString() == "array") obj["maxItems"] = 200;
                return node;
            }
        });

    /// <summary>Checks the presence and size of the title and content before extraction or verification.</summary>
    internal static void ValidateSource(TimelineFactExtraction source)
    {
        if (source is null || source.Title is null || source.Content is null || source.Title.Length > 200 || source.Content.Length > 20000)
            throw new TimelineFactProviderException("InvalidResponse", "InputLimit");
    }

    /// <summary>Creates the local runner using the client directly when it also implements the agent contract.</summary>
    internal static ICustomAgent CreateAgent(ICustomChatClient client, string model) =>
        new LocalCustomAgent(client as ICustomAgentClient ?? new CustomOpenAIClient(client.GetChatClient(model)));

    /// <summary>Serializes the input with shared settings and enforces the UTF-8 byte ceiling.</summary>
    internal static string SerializeInput(object input)
    {
        var payload = JsonSerializer.Serialize(input, Json);
        if (Encoding.UTF8.GetByteCount(payload) > 768 * 1024)
            throw new TimelineFactProviderException("InvalidResponse", "InputLimit");
        return payload;
    }

    /// <summary>Admits an extraction claims envelope while preserving branch-specific diagnostic codes.</summary>
    internal static StructuredAgentRunOptions ExtractionOptions(JsonElement schema) => Options(schema, "entry_claims", root =>
    {
        // Keep root errors distinct from malformed candidate diagnostics.
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1
            || !root.TryGetProperty("claims", out var claims) || claims.ValueKind != JsonValueKind.Array)
            throw new JsonException();
        if (claims.GetArrayLength() >= 200) throw new TimelineFactProviderException("InvalidResponse", "CandidateLimit");
    }, "ResponseSchema", "CandidateShape");

    /// <summary>Requires the expected assessment count and exact wire spelling for issue names.</summary>
    internal static StructuredAgentRunOptions VerificationOptions(JsonElement schema, int count) => Options(schema, "fact_semantic_assessments", root =>
    {
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any(x => x.Name is not ("assessments" or "questions"))
            || !root.TryGetProperty("assessments", out var list) || list.ValueKind != JsonValueKind.Array
            || list.GetArrayLength() != count) throw new JsonException();
        // JSON enum converters accept integers and case variants by default; this contract does not.
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("issues", out var issues)
                || issues.ValueKind != JsonValueKind.Array || issues.EnumerateArray().Any(issue =>
                    issue.ValueKind != JsonValueKind.String || issue.GetString() is not ("Numeric" or "Date" or "Actor" or "Negation" or "Unsupported")))
                throw new JsonException();
        }
    }, "MalformedAssessment", "MalformedAssessment");

    /// <summary>Checks a lexical search plan or a fixed refusal. Output and time, not inferred array length, bound query count.</summary>
    internal static StructuredAgentRunOptions SearchPlanOptions(int outputTokens) => SearchOptions("""
        {"type":"object","additionalProperties":false,"required":["decision","queries","refusalReason"],"properties":{
          "decision":{"type":"string","enum":["Search","Refuse"]},
          "queries":{"type":"array","items":{"type":"string","minLength":1,"maxLength":300}},
          "refusalReason":{"anyOf":[{"type":"string","enum":["OutOfScope","UnsafeRequest"]},{"type":"null"}]}}}
        """, "timeline_search_plan", root =>
    {
        ExactFields(root, "decision", "queries", "refusalReason");
        var decision = root.GetProperty("decision");
        var queries = root.GetProperty("queries");
        var refusal = root.GetProperty("refusalReason");
        if (decision.ValueKind != JsonValueKind.String || queries.ValueKind != JsonValueKind.Array) throw new JsonException();
        if (decision.GetString() == "Search")
        {
            if (refusal.ValueKind != JsonValueKind.Null || queries.GetArrayLength() == 0) throw new JsonException();
            foreach (var query in queries.EnumerateArray())
            {
                if (query.ValueKind != JsonValueKind.String) throw new JsonException();
                TimelineFactInformationSearch.ValidateQuestion(query.GetString()!);
            }
        }
        else if (decision.GetString() != "Refuse" || queries.GetArrayLength() != 0
            || refusal.ValueKind != JsonValueKind.String || refusal.GetString() is not ("OutOfScope" or "UnsafeRequest"))
            throw new JsonException();
    }, outputTokens);

    /// <summary>Constrains fact and context citations to separate emitted allowlists for stand-alone synthesis.</summary>
    internal static StructuredAgentRunOptions SearchSynthesisOptions(int outputTokens, TimelineFactCitationCatalog catalog,
        TimelineFactCitationCapture? capture)
    {
        var schema = JsonNode.Parse("""
            {"type":"object","additionalProperties":false,"required":["content","citedFactIds","citedContextEvidenceIds"],"properties":{
              "content":{"type":"string","minLength":1,"maxLength":12000},
              "citedFactIds":{"type":"array","items":{"type":"string","format":"uuid"}},
              "citedContextEvidenceIds":{"type":"array","items":{"type":"string","format":"uuid"}}}}
            """)!;
        void Constrain(string name, IEnumerable<Guid> ids)
        {
            var values = ids.Order().Select(id => JsonValue.Create(id.ToString("D"))).ToArray();
            var array = schema["properties"]![name]!;
            if (values.Length == 0) array["maxItems"] = 0; // enum:[] is not a valid enum schema.
            else array["items"]!["enum"] = new JsonArray(values);
        }
        Constrain("citedFactIds", catalog.Facts);
        Constrain("citedContextEvidenceIds", catalog.Contexts);
        return SearchOptions(schema.ToJsonString(), "timeline_search_synthesis", root =>
        {
            catalog.Validate(root, capture); // Observe BOTH arrays before membership or content rejection.
            ExactFields(root, "content", "citedFactIds", "citedContextEvidenceIds");
            var content = root.GetProperty("content");
            if (content.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(content.GetString())
                || content.GetString()!.Length > 12000) throw new JsonException();
        }, outputTokens);
    }

    /// <summary>Admits final answers or refusals at the native leaf and validates the SDK aggregate against that admitted reply.</summary>
    internal static StructuredAgentRunOptions SearchLoopOptions(int outputTokens, int rawToolLimit,
        Func<TimelineFactCitationCatalog> catalog, TimelineFactCitationCapture? capture)
    {
        var schema = JsonSerializer.Deserialize<JsonElement>("""
            {"type":"object","additionalProperties":false,"required":["decision","content","citedFactIds","citedContextEvidenceIds","refusalReason"],"properties":{
              "decision":{"type":"string","enum":["Answer","Refuse"]},
              "content":{"anyOf":[{"type":"string"},{"type":"null"}]},
              "citedFactIds":{"type":"array","items":{"type":"string","format":"uuid"}},
              "citedContextEvidenceIds":{"type":"array","items":{"type":"string","format":"uuid"}},
              "refusalReason":{"anyOf":[{"type":"string","enum":["OutOfScope","UnsafeRequest"]},{"type":"null"}]}}}
            """);
        void ValidateFinal(JsonElement root)
        {
            var isRefusal = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("decision", out var branch)
                && branch.ValueKind == JsonValueKind.String && branch.GetString() == "Refuse";
            if (!isRefusal) catalog().Validate(root, capture);
            ExactFields(root, "decision", "content", "citedFactIds", "citedContextEvidenceIds", "refusalReason");
            var decision = root.GetProperty("decision");
            var content = root.GetProperty("content");
            var reason = root.GetProperty("refusalReason");
            var facts = root.GetProperty("citedFactIds");
            var contexts = root.GetProperty("citedContextEvidenceIds");
            if (decision.ValueKind != JsonValueKind.String || facts.ValueKind != JsonValueKind.Array
                || contexts.ValueKind != JsonValueKind.Array) throw new JsonException();
            if (decision.GetString() == "Refuse")
            {
                if (content.ValueKind != JsonValueKind.Null || facts.GetArrayLength() != 0 || contexts.GetArrayLength() != 0
                    || reason.ValueKind != JsonValueKind.String || reason.GetString() is not ("OutOfScope" or "UnsafeRequest"))
                    throw new JsonException();
                return;
            }
            if (decision.GetString() != "Answer" || reason.ValueKind != JsonValueKind.Null
                || content.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(content.GetString())
                || content.GetString()!.Length > 12000) throw new JsonException();
            foreach (var array in new[] { facts, contexts })
            {
                var ids = array.EnumerateArray().Select(x => x.GetGuid()).ToArray();
                if (ids.Distinct().Count() != ids.Length) throw new JsonException();
            }
        }
        var chat = CustomOpenAIClient.StrictJsonSchemaOptions(schema, "timeline_search_outcome");
        chat.MaxOutputTokens = outputTokens;
        var leaf = new StructuredAgentRunOptions
        {
            ChatOptions = chat,
            SerializerOptions = new JsonSerializerOptions(Json),
            InvalidResult = () => new TimelineFactProviderException("InvalidResponse", "ResponseSchema"),
            ValidateResponse = response =>
            {
                ValidateEnvelope(response);
                try
                {
                    using var document = JsonDocument.Parse(response.Text, new JsonDocumentOptions { MaxDepth = 16 });
                    ValidateFinal(document.RootElement);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
                { throw new TimelineFactProviderException("InvalidResponse", "ResponseSchema"); }
            }
        };
        CustomOpenAIClient.RequireSearchToolCallAdmission(leaf.ChatOptions, rawToolLimit, budgetSignal: true);
        string? admittedFinal = null;
        CustomOpenAIClient.RequireSearchResponseAdmission(leaf.ChatOptions, response =>
        {
            if (response.FinishReason == Microsoft.Extensions.AI.ChatFinishReason.ToolCalls) return;
            // Native refusal/truncation diagnostics precede the text-only final-answer guard.
            ValidateEnvelope(response);
            if (response.Messages.Count != 1 || response.Messages[0].Role != ChatRole.Assistant
                || response.Messages[0].Contents.Count != 1 || response.Messages[0].Contents[0] is not TextContent)
                throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
            leaf.ValidateResponse(response);
            admittedFinal = response.Text;
        });
        return new StructuredAgentRunOptions
        {
            ChatOptions = leaf.ChatOptions,
            SerializerOptions = leaf.SerializerOptions,
            InvalidResult = leaf.InvalidResult,
            ValidateResponse = response =>
            {
                if (admittedFinal is null || response.Messages.Count == 0)
                    throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                var final = response.Messages[^1];
                if (final.Role != ChatRole.Assistant || final.Contents.Count != 1 || final.Contents[0] is not TextContent
                    || final.Text != admittedFinal || response.Text != admittedFinal)
                    throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                // Match each prior tool return to one unique admitted search call in the aggregate.
                var pending = new HashSet<string>(StringComparer.Ordinal);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var message in response.Messages.Take(response.Messages.Count - 1))
                {
                    if (message.Contents.Count == 0)
                        throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                    foreach (var content in message.Contents)
                    {
                        if (message.Role == ChatRole.Assistant && content is FunctionCallContent call
                            && call.Name == "search_accepted_facts" && !string.IsNullOrWhiteSpace(call.CallId)
                            && seen.Add(call.CallId) && pending.Add(call.CallId)) continue;
                        if (message.Role == ChatRole.Tool && content is FunctionResultContent result
                            && !string.IsNullOrWhiteSpace(result.CallId) && pending.Remove(result.CallId)) continue;
                        throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                    }
                }
                if (pending.Count != 0) throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                try
                {
                    using var document = JsonDocument.Parse(admittedFinal, new JsonDocumentOptions { MaxDepth = 16 });
                    ValidateFinal(document.RootElement);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
                { throw new TimelineFactProviderException("InvalidResponse", "ResponseSchema"); }
            }
        };
    }

    /// <summary>Requires exactly the named JSON properties, with no duplicates.</summary>
    private static void ExactFields(JsonElement root, params string[] names)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        var actual = root.EnumerateObject().Select(x => x.Name).ToArray();
        if (actual.Length != names.Length || actual.Distinct().Count() != names.Length
            || !names.All(name => actual.Contains(name))) throw new JsonException();
    }

    /// <summary>Wraps a tool-free search response contract with early native text-only admission.</summary>
    private static StructuredAgentRunOptions SearchOptions(string schema, string name, Action<JsonElement> validate, int outputTokens)
    {
        var options = Options(JsonSerializer.Deserialize<JsonElement>(schema), name, validate, "ResponseSchema", "ResponseSchema");
        options.ChatOptions.MaxOutputTokens = outputTokens;
        CustomOpenAIClient.RequireSearchResponseAdmission(options.ChatOptions, response =>
        {
            ValidateEnvelope(response); // Native refusal/truncation keeps its established diagnostic precedence.
            if (response.Messages.Count != 1 || response.Messages[0].Role != ChatRole.Assistant
                || response.Messages[0].Contents.Any(content => content is not TextContent))
                throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
            options.ValidateResponse(response);
        });
        return options;
    }

    /// <summary>Builds strict schema options, retaining distinct diagnostics for root and typed-result failures.</summary>
    private static StructuredAgentRunOptions Options(JsonElement schema, string schemaName, Action<JsonElement> validateRoot,
        string rootDiagnostic, string resultDiagnostic) => new()
    {
        ChatOptions = new ChatOptions
        {
            MaxOutputTokens = 12000,
            ResponseFormat = Microsoft.Extensions.AI.ChatResponseFormat.ForJsonSchema(schema, schemaName),
            RawRepresentationFactory = _ => new ChatCompletionOptions
            {
                ResponseFormat = OpenAI.Chat.ChatResponseFormat.CreateJsonSchemaFormat(schemaName,
                    BinaryData.FromString(schema.GetRawText()), jsonSchemaIsStrict: true)
            }
        },
        SerializerOptions = new JsonSerializerOptions(Json),
        ValidateResponse = response =>
        {
            ValidateEnvelope(response);
            try
            {
                using var document = JsonDocument.Parse(response.Text, new JsonDocumentOptions { MaxDepth = 16 });
                validateRoot(document.RootElement);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            { throw new TimelineFactProviderException("InvalidResponse", rootDiagnostic); }
        },
        InvalidResult = () => new TimelineFactProviderException("InvalidResponse", resultDiagnostic)
    };

    /// <summary>Checks native terminal state, envelope shape, and byte size before parsing the text.</summary>
    private static void ValidateEnvelope(ChatResponse response)
    {
        if (response.RawRepresentation is not ChatCompletion raw)
            throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
        if (raw.FinishReason == OpenAI.Chat.ChatFinishReason.Length)
            throw new TimelineFactProviderException("InvalidResponse", "ResponseTruncated");
        if (raw.Refusal is not null || raw.FinishReason == OpenAI.Chat.ChatFinishReason.ContentFilter)
            throw new TimelineFactProviderException("InvalidResponse", "ResponseRefused");
        if (raw.FinishReason != OpenAI.Chat.ChatFinishReason.Stop || response.Messages.Count != 1)
            throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
        var text = response.Text;
        if (Encoding.UTF8.GetByteCount(text) > 512 * 1024)
            throw new TimelineFactProviderException("InvalidResponse", "ResponseLimit");
    }
}
