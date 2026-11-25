using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProjectTimeline.SearchFactsJudge;

/// <summary>Represents a judge failure using a code rather than a provider payload.</summary>
/// <param name="code">Failure code assigned by the caller.</param>
public sealed class SearchJudgeException(string code) : Exception(code)
{
    /// <summary>Code used by the runner to classify the failure for reporting.</summary>
    public string Code { get; } = code;
}

/// <summary>Judgment in the legacy calibration response format.</summary>
/// <param name="Reasoning">Brief rationale grounded in the captured response and evidence.</param>
/// <param name="Label">Lowercase Good or Bad label.</param>
public sealed record SearchResponseJudgment(
    [property: JsonPropertyName("reasoning")] string Reasoning,
    [property: JsonPropertyName("label")] string Label)
{
    /// <summary>Closed JSON schema for a legacy calibration judgment.</summary>
    public static JsonElement Schema { get; } = JsonSerializer.Deserialize<JsonElement>("""
        {"type":"object","additionalProperties":false,"required":["reasoning","label"],"properties":{
          "reasoning":{"type":"string","minLength":1,"maxLength":2000,"description":"Brief rationale grounded in the captured answer and evidence; not a chain of thought."},
          "label":{"type":"string","enum":["good","bad"]}}}
        """);

    /// <summary>Validates the size and shape of a legacy judgment and reads its two fields.</summary>
    public static SearchResponseJudgment Parse(string json)
    {
        if (json is null || Encoding.UTF8.GetByteCount(json) > 16 * 1024)
            throw new SearchJudgeException("ResponseLimit");
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            // Require exactly the two named string fields, with no additional fields.
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2
                || !root.TryGetProperty("reasoning", out var reasoning) || reasoning.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("label", out var label) || label.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(reasoning.GetString()) || reasoning.GetString()!.Length > 2000
                || label.GetString() is not ("good" or "bad"))
                throw new SearchJudgeException("ResponseSchema");

            return new(reasoning.GetString()!, label.GetString()!);
        }
        catch (JsonException)
        {
            throw new SearchJudgeException("ResponseSchema");
        }
    }
}
