namespace ProjectTimeline.Evaluation;

/// <summary>Measures agreement between paired human and model ratings, treating Bad as the positive class.</summary>
/// <param name="PairCount">The number of cases rated by both judges.</param>
/// <param name="TruePositive">The number of pairs both judges rated Bad.</param>
/// <param name="TrueNegative">The number of pairs both judges rated Good.</param>
/// <param name="FalsePositive">The number of pairs the model rated Bad and the human rated Good.</param>
/// <param name="FalseNegative">The number of pairs the model rated Good and the human rated Bad.</param>
/// <param name="Accuracy">The fraction of rated pairs that agree, or null if there are no rated pairs.</param>
/// <param name="Precision">The fraction of model Bad ratings confirmed by a human, or null if there are none in the pairs.</param>
/// <param name="Recall">The fraction of human Bad ratings found by the model, or null if there are none in the pairs.</param>
public sealed record EvaluationMetrics(
    int PairCount,
    int TruePositive,
    int TrueNegative,
    int FalsePositive,
    int FalseNegative,
    double? Accuracy,
    double? Precision,
    double? Recall)
{
    /// <summary>Calculates metrics from original ratings, excluding incomplete pairs and ignoring corrections.</summary>
    public static EvaluationMetrics Calculate(IEnumerable<EvaluationEntry> entries)
    {
        // Reject duplicate judge/case identities before looking for one rating from each judge.
        var groups = EvaluationEntry.MaterializeUnique(entries).GroupBy(entry => entry.Number);
        var truePositive = 0;
        var trueNegative = 0;
        var falsePositive = 0;
        var falseNegative = 0;

        foreach (var group in groups)
        {
            var human = group.SingleOrDefault(entry => entry.JudgeType == JudgeType.Human);
            var llm = group.SingleOrDefault(entry => entry.JudgeType == JudgeType.LLM);
            if (human?.Rating == null || llm?.Rating == null)
                continue;

            if (human.Rating == EvaluationRating.Bad)
            {
                if (llm.Rating == EvaluationRating.Bad)
                    truePositive++;
                else
                    falseNegative++;
            }
            else
            {
                if (llm.Rating == EvaluationRating.Bad)
                    falsePositive++;
                else
                    trueNegative++;
            }
        }

        var pairs = truePositive + trueNegative + falsePositive + falseNegative;
        return new EvaluationMetrics(
            pairs,
            truePositive,
            trueNegative,
            falsePositive,
            falseNegative,
            Divide(truePositive + trueNegative, pairs),
            Divide(truePositive, truePositive + falsePositive),
            Divide(truePositive, truePositive + falseNegative));
    }

    /// <summary>Returns a fractional ratio, or null when the denominator leaves the metric undefined.</summary>
    private static double? Divide(int numerator, int denominator) =>
        denominator == 0 ? null : (double)numerator / denominator;
}
