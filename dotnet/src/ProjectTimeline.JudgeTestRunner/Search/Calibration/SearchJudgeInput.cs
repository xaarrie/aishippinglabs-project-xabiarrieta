using System.Text.Json;
using System.Text.Json.Nodes;
using ProjectTimeline.EvaluationLabeler;
using ProjectTimeline.Judges.SearchResponse;

namespace ProjectTimeline.SearchFactsJudge;

/// <summary>Allowlisted model context. Human annotations and raw scenario/scope metadata have no slot here.</summary>
public sealed class SearchJudgeInput
{
    /// <summary>Question asked in the source scenario.</summary>
    public string Question { get; }

    /// <summary>Captured answer text, if present.</summary>
    public string? Answer { get; }

    /// <summary>Projected JSON used by the calibration reports.</summary>
    public JsonElement Payload { get; }

    /// <summary>Validated, typed request passed to the search-response judge.</summary>
    public SearchResponseRequest Request { get; }

    /// <summary>Stores the projection and validates it against the judge's typed input.</summary>
    private SearchJudgeInput(string question, string? answer, JsonObject payload)
    {
        Question = question;
        Answer = answer;
        Payload = JsonSerializer.SerializeToElement(payload);
        try
        {
            // The JSON is a persistence adapter only: the judge receives this closed graph.
            Request = Payload.Deserialize<SearchResponseRequest>(new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                AllowDuplicateProperties = false,
                UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
                Converters = { new ProjectTimeline.Judges.Comparison.EvidenceWireConverterFactory() }
            }) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new SearchJudgeException("InvalidInput");
        }
    }

    /// <summary>Returns the JSON text of the evidence projection.</summary>
    public string ToJson() => Payload.GetRawText();

    /// <summary>Builds judge input from the saved answer and allowlisted evidence.</summary>
    public static SearchJudgeInput FromRecord(EvaluationRecord record)
    {
        var response = record.Raw.GetProperty("response");
        var answer = record.Content;

        // Build response and tool evidence separately; neither includes the human annotation.
        return new(record.Question, answer, new JsonObject
        {
            ["question"] = record.Question,
            ["answer"] = answer,
            ["responseEvidence"] = Object(
                response,
                "",
                ("facts", v => Array(v, Fact)),
                ("citations", v => Array(v, Citation)),
                ("sourceContexts", v => Array(v, Context)),
                ("contextCitations", v => Array(v, Context)),
                ("coverage", Coverage),
                ("research", Research)),
            ["toolEvidence"] = Tools(record.Raw)
        });
    }

    /// <summary>Projects extracted fact fields, including quotation and provenance references.</summary>
    private static JsonNode? Fact(JsonElement value) => Object(value,
        "id entryId entryNumber claim entityKey entityType sourceQuote sourceKind sourceFingerprint clarificationEvidence creationReviewId extractionJobId");

    /// <summary>Projects references from an answer citation to its fact and source.</summary>
    private static JsonNode? Citation(JsonElement value) => Object(value,
        "factId entryId entryNumber creationReviewId extractionJobId");

    /// <summary>Projects captured source context and the fact identifiers that anchor it.</summary>
    private static JsonNode? Context(JsonElement value) => Object(value,
        "evidenceId entryId entryNumber sourceFingerprint text truncated evidenceKind",
        ("anchorFactIds", PrimitiveArray));

    /// <summary>Projects coverage counts, truncation status, and warnings.</summary>
    private static JsonNode? Coverage(JsonElement value) => Object(value,
        "entries entriesWithoutCompletedExtraction pendingReviews acceptedValidFacts truncated", ("warnings", PrimitiveArray));

    /// <summary>Projects research state, budget usage, and configured limits.</summary>
    private static JsonNode? Research(JsonElement value) => Object(value,
        "status stopReason modelCalls toolCalls searchQueries evidenceTruncated budgetExhausted",
        ("warnings", PrimitiveArray),
        ("limits", v => Object(v, "maxModelCalls maxToolCalls maxSearchQueries maxDistinctFacts maxHitsPerSearch maxSourceContexts maxCharsPerContext maxTotalSourceContextChars maxTotalSerializedToolEvidenceChars maxOutputTokens deadlineSeconds")));

    /// <summary>Projects tool-result fields and nested result batches.</summary>
    private static JsonNode? ToolPayload(JsonElement value) => Object(value,
        "status query truncated remainingSearchQueries title content text",
        ("facts", v => Array(v, Fact)),
        ("fact", Fact),
        ("contexts", v => Array(v, Context)),
        ("results", v => Array(v, ToolPayload)),
        ("omittedEntryIds", PrimitiveArray));

    /// <summary>Projects query and entry identifier arguments from tool calls.</summary>
    private static JsonNode? ToolArguments(JsonElement value) => Object(value, "query entryId",
        ("queries", PrimitiveArray),
        ("entryIds", PrimitiveArray));

    /// <summary>Extracts tool calls and results from saved assistant and tool messages.</summary>
    private static JsonArray Tools(JsonElement root)
    {
        var output = new JsonArray();
        if (!root.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
            return output;

        foreach (var message in messages.EnumerateArray())
        {
            if (!message.TryGetProperty("role", out var role) || role.GetString() is not ("assistant" or "tool")
                || !message.TryGetProperty("contents", out var contents) || contents.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var content in contents.EnumerateArray())
            {
                if (!content.TryGetProperty("kind", out var kind) || kind.GetString() is not ("functionCall" or "functionResult"))
                    continue;

                // Calls and results share an envelope but admit different payload fields.
                var projected = Object(content, "kind callId name failed",
                    ("payload", kind.GetString() == "functionCall" ? ToolArguments : ToolPayload));
                output.Add(new JsonObject { ["role"] = role.GetString(), ["content"] = projected });
            }
        }
        return output;
    }

    /// <summary>Copies allowlisted scalars and delegates known containers to their projectors.</summary>
    private static JsonNode? Object(JsonElement value, string scalarNames,
        params (string Name, Func<JsonElement, JsonNode?> Project)[] children)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return null;

        // Case-insensitive matching supports both saved responses and tool payloads.
        var output = new JsonObject();
        var scalars = scalarNames.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var property in value.EnumerateObject())
        {
            if (scalars.Contains(property.Name, StringComparer.OrdinalIgnoreCase) && IsPrimitive(property.Value))
                output[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            else
                foreach (var child in children)
                    if (string.Equals(child.Name, property.Name, StringComparison.OrdinalIgnoreCase))
                        output[property.Name] = child.Project(property.Value);
        }
        return output;
    }

    /// <summary>Checks whether the value is safe to copy as a scalar, not as an object or array.</summary>
    private static bool IsPrimitive(JsonElement value) => value.ValueKind is
        JsonValueKind.Null or JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False;

    /// <summary>Projects scalar array items, replacing non-scalar items with null.</summary>
    private static JsonNode? PrimitiveArray(JsonElement value) => Array(value,
        item => IsPrimitive(item) ? JsonNode.Parse(item.GetRawText()) : null);

    /// <summary>Runs a projector once per array element, or returns null for a non-array value.</summary>
    private static JsonNode? Array(JsonElement value, Func<JsonElement, JsonNode?> project)
    {
        if (value.ValueKind != JsonValueKind.Array)
            return null;
        var output = new JsonArray();
        foreach (var item in value.EnumerateArray())
            output.Add(project(item));
        return output;
    }
}
