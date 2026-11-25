using System.Text.Json;
using ProjectTimeline.Evaluation;
using ProjectTimeline.Judges.Comparison;

namespace ProjectTimeline.EvaluationAgents;

/// <summary>Reports only an allowlisted comparison failure code, not provider diagnostics or payloads.</summary>
/// <param name="reasonCode">The code to expose if allowed; otherwise a generic provider failure is used.</param>
public sealed class ComparisonJudgeException(string reasonCode) : Exception(Sanitize(reasonCode))
{
    /// <summary>Gets the sanitized code also used as the exception message.</summary>
    public string ReasonCode { get; } = Sanitize(reasonCode);

    /// <summary>Maps unrecognized codes to the generic provider failure code.</summary>
    private static string Sanitize(string code) => code is
        "ResponseLimit" or "ResponseSchema" or "ResponseRefused" or "ResponseTruncated" or "ResponseEnvelope" or
        "InputLimit" or "InvalidInput" or "Timeout"
            ? code
            : "ProviderFailure";
}

/// <summary>A comparison result expressed in the evaluation API's own rating type.</summary>
/// <param name="Rating">The comparison outcome mapped to the evaluation rating.</param>
/// <param name="Explanation">The explanation that accompanies the rating.</param>
public sealed record ComparisonJudgment(EvaluationRating Rating, string Explanation)
{
    /// <summary>Gets the response schema defined by the shared comparison contract.</summary>
    public static JsonElement Schema => ComparisonResponseContract.Schema;

    /// <summary>Parses a response using the shared comparison contract and maps its rating to the evaluation type.</summary>
    public static ComparisonJudgment Parse(string json)
    {
        // Keep schema validation in the judge contract while translating errors at the evaluation boundary.
        var response = ComparisonResponseContract.Parse(json, code => new ComparisonJudgeException(code));
        return new(
            response.Rating == ComparisonRating.Good ? EvaluationRating.Good : EvaluationRating.Bad,
            response.Explanation);
    }
}
