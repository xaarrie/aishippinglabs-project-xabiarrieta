using System.Text.Json;

namespace ProjectTimeline.SearchFactsJudge;

/// <summary>One labeled row and its calibration outcome.</summary>
/// <param name="Identity">Source response identity.</param>
/// <param name="Question">Question from the source scenario.</param>
/// <param name="Answer">Captured answer text, if present.</param>
/// <param name="ResponseEvidence">Projected response evidence.</param>
/// <param name="ToolEvidence">Projected tool-call evidence.</param>
/// <param name="Human">Reference annotation.</param>
/// <param name="Status">Whether the judgment succeeded, failed, was canceled, or was not attempted.</param>
/// <param name="Judgment">Validated judge output, if successful.</param>
/// <param name="ErrorCode">Reason code when no judgment is available.</param>
public sealed record SearchJudgePrediction(
    SearchResponseIdentity Identity,
    string Question,
    string? Answer,
    JsonElement ResponseEvidence,
    JsonElement ToolEvidence,
    HumanSearchAnnotation Human,
    string Status,
    SearchResponseJudgment? Judgment,
    string? ErrorCode);

/// <summary>Coverage and agreement metrics for calibration, with Bad as the positive class.</summary>
/// <param name="TotalSource">Total source rows.</param>
/// <param name="TotalLabels">Number of labeled rows.</param>
/// <param name="Unlabeled">Source rows without a label.</param>
/// <param name="Attempted">Rows with a success, error, or cancellation status.</param>
/// <param name="Success">Rows with a successful judgment.</param>
/// <param name="Error">Rows that failed judging.</param>
/// <param name="Canceled">Rows canceled during judging.</param>
/// <param name="NotAttempted">Rows never sent for judging.</param>
/// <param name="TP">Successful judgments where both labels are Bad.</param>
/// <param name="FP">Successful judgments where only the judge label is Bad.</param>
/// <param name="FN">Successful judgments where only the human label is Bad.</param>
/// <param name="TN">Successful judgments where both labels are Good.</param>
/// <param name="Coverage">Successful judgments as a fraction of labeled rows.</param>
/// <param name="LabelCoverage">Labeled rows as a fraction of source rows.</param>
/// <param name="Accuracy">Agreements as a fraction of successful judgments.</param>
/// <param name="PrecisionBad">True positives as a fraction of successful Bad predictions.</param>
/// <param name="RecallBad">True positives as a fraction of human Bad labels among successful judgments.</param>
public sealed record SearchJudgeMetrics(
    int TotalSource,
    int TotalLabels,
    int Unlabeled,
    int Attempted,
    int Success,
    int Error,
    int Canceled,
    int NotAttempted,
    int TP,
    int FP,
    int FN,
    int TN,
    double? Coverage,
    double? LabelCoverage,
    double? Accuracy,
    double? PrecisionBad,
    double? RecallBad)
{
    /// <summary>Report marker distinguishing calibration from held-out evaluation.</summary>
    public string EvaluationKind => "CalibrationNotHeldOut";

    /// <summary>Calculates coverage from all rows and agreement only from successful judgments.</summary>
    public static SearchJudgeMetrics Calculate(int sourceCount, IReadOnlyList<SearchJudgePrediction> rows)
    {
        // Missing judgments lower coverage but are not disagreements.
        var success = rows.Where(r => r.Status == "Success").ToArray();
        var tp = success.Count(r => r.Human.Label == "Bad" && r.Judgment!.Label == "bad");
        var fp = success.Count(r => r.Human.Label == "Good" && r.Judgment!.Label == "bad");
        var fn = success.Count(r => r.Human.Label == "Bad" && r.Judgment!.Label == "good");
        var tn = success.Count(r => r.Human.Label == "Good" && r.Judgment!.Label == "good");

        var errors = rows.Count(r => r.Status == "Error");
        var canceled = rows.Count(r => r.Status == "Canceled");
        return new(
            sourceCount, rows.Count, sourceCount - rows.Count, success.Length + errors + canceled,
            success.Length, errors, canceled, rows.Count(r => r.Status == "NotAttempted"),
            tp, fp, fn, tn,
            Ratio(success.Length, rows.Count),
            Ratio(rows.Count, sourceCount),
            Ratio(tp + tn, success.Length),
            Ratio(tp, tp + fp),
            Ratio(tp, tp + fn));
    }

    /// <summary>Returns null when there are no observations for a metric's denominator.</summary>
    private static double? Ratio(int numerator, int denominator) =>
        denominator == 0 ? null : (double)numerator / denominator;
}
