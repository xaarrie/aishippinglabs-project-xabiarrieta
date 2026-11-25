using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProjectTimeline.AgentFramework;

namespace ProjectTimeline.Judges.Comparison;

public enum ComparisonRating { Good, Bad }

/// <summary>A judgment only; evaluation persistence and rating mapping belong to the caller.</summary>
public sealed record ComparisonResponse([property: JsonPropertyName("Rating")] ComparisonRating Rating,
    [property: JsonPropertyName("Explanation"), System.ComponentModel.DataAnnotations.MinLength(1),
        System.ComponentModel.DataAnnotations.MaxLength(2000),
        System.ComponentModel.Description("Brief evidence-grounded rationale, not private deliberation.")] string Explanation);

/// <summary>The provider's strict output contract and bounded admission check.</summary>
public static class ComparisonResponseContract
{
    public static JsonElement Schema { get; } = StrictResponseSchema.For<ComparisonResponse>();

    public static ComparisonResponse Parse(string json, Func<string, Exception> invalid)
    {
        if (json is null || Encoding.UTF8.GetByteCount(json) > 16 * 1024)
            throw invalid("ResponseLimit");
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2
                || !root.TryGetProperty("Rating", out var rating) || rating.ValueKind != JsonValueKind.String
                || rating.GetString() is not ("Good" or "Bad")
                || !root.TryGetProperty("Explanation", out var explanation) || explanation.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(explanation.GetString()) || explanation.GetString()!.Length > 2000)
                throw invalid("ResponseSchema");
            return new(rating.GetString() == "Good" ? ComparisonRating.Good : ComparisonRating.Bad, explanation.GetString()!);
        }
        catch (JsonException) { throw invalid("ResponseSchema"); }
    }
}
