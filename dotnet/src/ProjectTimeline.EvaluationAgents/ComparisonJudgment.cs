using System.Text.Json;
using ProjectTimeline.Evaluation;
using ProjectTimeline.Judges.Comparison;

namespace ProjectTimeline.EvaluationAgents;

/// <summary>Closed, safe diagnostic codes; never provider messages, payloads or inner exceptions.</summary>
public sealed class ComparisonJudgeException(string reasonCode) : Exception(Sanitize(reasonCode))
{
    public string ReasonCode { get; } = Sanitize(reasonCode);
    private static string Sanitize(string code) => code is "ResponseLimit" or "ResponseSchema" or
        "ResponseRefused" or "ResponseTruncated" or "ResponseEnvelope" or "InputLimit" or "InvalidInput" or
        "Timeout" ? code : "ProviderFailure";
}

// Evaluation owns its rating; the judge contract has no dependency on evaluation records.
public sealed record ComparisonJudgment(EvaluationRating Rating, string Explanation)
{
    public static JsonElement Schema => ComparisonResponseContract.Schema;

    public static ComparisonJudgment Parse(string json)
    {
        var response = ComparisonResponseContract.Parse(json, code => new ComparisonJudgeException(code));
        return new(response.Rating == ComparisonRating.Good ? EvaluationRating.Good : EvaluationRating.Bad,
            response.Explanation);
    }
}
