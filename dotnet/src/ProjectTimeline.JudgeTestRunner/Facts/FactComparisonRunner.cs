using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Judges prevalidated fact responses and tracks technical gaps by case.</summary>
public static class FactComparisonRunner
{
    /// <summary>Runs a comparison batch and publishes judgments against the prepared snapshot.</summary>
    public static async Task<FactRunResult> RunAsync(
        FactPreparedSuite suite,
        Func<FactComparisonInput, CancellationToken, Task<ComparisonJudgment>> judge,
        CancellationToken ct = default)
    {
        if (!suite.Command.IsJudge) throw new ArgumentException("Judge mode required.");
        var diagnostics = new List<FactRowDiagnostic>();
        var entries = new List<EvaluationEntry>();
        var report = FactEvaluationRunner.NewReport(suite) with { ScenarioCount = suite.Cases.Count };

        try
        {
            foreach (var item in suite.Cases)
            {
                ct.ThrowIfCancellationRequested();
                var capture = new FactCaptureSnapshot(FactCaptureStage.NoResponse, 0, false, null, null);
                try
                {
                    // Reject oversized input before calling the judge.
                    if (item.Input.Utf8Bytes > FactComparisonInput.MaximumUtf8Bytes)
                        throw new ComparisonJudgeException("InputLimit");
                    var judgment = await judge(item.Input, ct);
                    ct.ThrowIfCancellationRequested();
                    if (judgment is null || !Enum.IsDefined(judgment.Rating) || string.IsNullOrWhiteSpace(judgment.Explanation)
                        || judgment.Explanation.Length > 2000)
                        throw new ComparisonJudgeException("ResponseSchema");

                    // Keep the canonical source response; only the rating and explanation come from the judge.
                    var human = item.Human;
                    entries.Add(new(DateTimeOffset.UtcNow, human.Number, human.Question, human.Category, human.ScenarioType,
                        judgment.Rating, null, judgment.Explanation, JudgeType.LLM, human.Response, input: human.Input));
                    diagnostics.Add(FactEvaluationRunner.Diagnostic(item.Row, FactRowStatus.Answer, null, capture, null));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    diagnostics.Add(FactEvaluationRunner.Diagnostic(item.Row, FactRowStatus.Cancelled, null, capture, null));
                    throw;
                }
                catch (ComparisonJudgeException error)
                {
                    diagnostics.Add(FactEvaluationRunner.Diagnostic(item.Row, FactRowStatus.TechnicalFailure, new(error.ReasonCode, null), capture, null));
                }
                catch (OperationCanceledException)
                {
                    diagnostics.Add(FactEvaluationRunner.Diagnostic(item.Row, FactRowStatus.TechnicalFailure, new("Timeout", null), capture, null));
                }
                catch (Exception)
                {
                    diagnostics.Add(FactEvaluationRunner.Diagnostic(item.Row, FactRowStatus.TechnicalFailure, new("ProviderFailure", null), capture, null));
                }
            }

            // Check for caller cancellation after the last case and before starting publication.
            ct.ThrowIfCancellationRequested();
            report = report with { Rows = diagnostics.ToArray() };
            return await FactEvaluationRunner.PublishAsync(suite, report, entries, JudgeType.LLM, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            report = report with { Status = FactRunStatus.Cancelled, Rows = diagnostics.ToArray() };
            await suite.WriteReportAsync(report);
            return new(130, false, suite.ReportPath, report);
        }
        catch (Exception error) when (error is not FactReportFinalizationException)
        {
            report = report with { Status = FactRunStatus.Failed, Rows = diagnostics.ToArray() };
            await suite.WriteReportAsync(report);
            return new(2, false, suite.ReportPath, report);
        }
    }
}
