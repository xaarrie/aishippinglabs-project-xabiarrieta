using System.Text;
using System.Text.Json;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.EvaluationAgents;

/// <summary>Closed, safe diagnostic codes; never provider messages, payloads or inner exceptions.</summary>
public sealed class ComparisonJudgeException(string reasonCode) : Exception(Sanitize(reasonCode))
{
    public string ReasonCode { get; } = Sanitize(reasonCode);
    private static string Sanitize(string code) => code is "ResponseLimit" or "ResponseSchema" or
        "ResponseRefused" or "ResponseTruncated" or "ResponseEnvelope" or "InputLimit" or "InvalidInput" or
        "Timeout" ? code : "ProviderFailure";
}

public sealed record ComparisonJudgment(EvaluationRating Rating, string Explanation)
{
    public static JsonElement Schema { get; } = JsonSerializer.Deserialize<JsonElement>("""
        {"type":"object","additionalProperties":false,"required":["Rating","Explanation"],"properties":{
          "Rating":{"type":"string","enum":["Good","Bad"]},
          "Explanation":{"type":"string","minLength":1,"maxLength":2000,"description":"Brief evidence-grounded rationale, not private deliberation."}}}
        """);

    public static ComparisonJudgment Parse(string json)
    {
        if (json is null || Encoding.UTF8.GetByteCount(json) > 16 * 1024)
            throw new ComparisonJudgeException("ResponseLimit");
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2
                || !root.TryGetProperty(nameof(Rating), out var rating) || rating.ValueKind != JsonValueKind.String
                || rating.GetString() is not ("Good" or "Bad")
                || !root.TryGetProperty(nameof(Explanation), out var explanation) || explanation.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(explanation.GetString()) || explanation.GetString()!.Length > 2000)
                throw new ComparisonJudgeException("ResponseSchema");
            return new(rating.GetString() == "Good" ? EvaluationRating.Good : EvaluationRating.Bad, explanation.GetString()!);
        }
        catch (JsonException) { throw new ComparisonJudgeException("ResponseSchema"); }
    }
}
