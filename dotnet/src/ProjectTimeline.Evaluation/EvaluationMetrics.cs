namespace ProjectTimeline.Evaluation;

public sealed record EvaluationMetrics(int PairCount, int TruePositive, int TrueNegative,
    int FalsePositive, int FalseNegative, double? Accuracy, double? Precision, double? Recall)
{
    public static EvaluationMetrics Calculate(IEnumerable<EvaluationEntry> entries)
    {
        var groups = EvaluationEntry.MaterializeUnique(entries).GroupBy(entry => entry.Number);
        var truePositive = 0;
        var trueNegative = 0;
        var falsePositive = 0;
        var falseNegative = 0;
        foreach (var group in groups)
        {
            var human = group.SingleOrDefault(entry => entry.JudgeType == JudgeType.Human);
            var llm = group.SingleOrDefault(entry => entry.JudgeType == JudgeType.LLM);
            if (human?.Rating == null || llm?.Rating == null) continue;
            if (human.Rating == EvaluationRating.Bad)
            {
                if (llm.Rating == EvaluationRating.Bad) truePositive++;
                else falseNegative++;
            }
            else
            {
                if (llm.Rating == EvaluationRating.Bad) falsePositive++;
                else trueNegative++;
            }
        }
        var pairs = truePositive + trueNegative + falsePositive + falseNegative;
        return new EvaluationMetrics(pairs, truePositive, trueNegative, falsePositive, falseNegative,
            Divide(truePositive + trueNegative, pairs), Divide(truePositive, truePositive + falsePositive),
            Divide(truePositive, truePositive + falseNegative));
    }

    private static double? Divide(int numerator, int denominator) =>
        denominator == 0 ? null : (double)numerator / denominator;
}
