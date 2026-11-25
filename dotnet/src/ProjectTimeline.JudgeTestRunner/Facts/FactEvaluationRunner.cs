using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Canonical publication committed, but the final report could not be written.</summary>
internal sealed class FactReportFinalizationException : Exception;

/// <summary>Runs fact-model batches, records per-row diagnostics, and publishes eligible responses.</summary>
public static class FactEvaluationRunner
{
    /// <summary>Captures target responses for a prepared legacy extraction or verification suite.</summary>
    public static async Task<FactRunResult> RunAsync(FactPreparedSuite suite, Func<FactEvaluationAgents> factory,
        CancellationToken ct = default)
    {
        if (suite.Command.IsJudge) throw new ArgumentException("Target mode required.");
        var diagnostics = new List<FactRowDiagnostic>();
        var humans = new List<EvaluationEntry>();
        FactEvaluationAgents? agents = null;
        var report = NewReport(suite);

        try
        {
            foreach (var row in suite.Rows)
            {
                ct.ThrowIfCancellationRequested();
                var capture = new FactAttemptCapture();
                // Each row has its own deadline while still observing cancellation of the suite.
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
                lifetime.CancelAfter(TimeSpan.FromSeconds(suite.Command.TimeoutSeconds));

                try
                {
                    // Don't construct the provider until there is a row to run.
                    agents ??= factory();
                    if (suite.Command.IsValidation)
                    {
                        var attempt = await agents.VerifyAsync(row.Fixture!, capture, lifetime.Token);
                        var outcome = attempt.Outcome is { } value ? FactOutcomeSnapshot.FromVerification(value) : null;
                        Record(row, attempt, outcome, row.Fixture!.Candidates.Count == 0);
                    }
                    else
                    {
                        var attempt = await agents.ExtractAsync(row.Fixture!, capture, lifetime.Token);
                        var outcome = attempt.Outcome is { } value ? FactOutcomeSnapshot.FromExtraction(value) : null;
                        Record(row, attempt, outcome, noModel: false);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    diagnostics.Add(Diagnostic(row, FactRowStatus.Cancelled, null, Capture(capture), null));
                    throw;
                }
                catch (OperationCanceledException)
                {
                    diagnostics.Add(Diagnostic(row, FactRowStatus.TechnicalFailure, new("Timeout", null), Capture(capture), null));
                }
            }
            ct.ThrowIfCancellationRequested();
            report = report with { Rows = diagnostics.ToArray(), HumanContentDigest = FactRunReportJson.HumanDigest(humans, report.SchemaVersion) };
            return await PublishAsync(suite, report, humans, JudgeType.Human, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            report = report with { Status = FactRunStatus.Cancelled, Rows = diagnostics.ToArray(),
                HumanContentDigest = FactRunReportJson.HumanDigest(humans, report.SchemaVersion) };
            await suite.WriteReportAsync(report);
            return new(130, false, suite.ReportPath, report);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is not FactReportFinalizationException)
        {
            report = report with { Status = FactRunStatus.Failed, Rows = diagnostics.ToArray(),
                HumanContentDigest = FactRunReportJson.HumanDigest(humans, report.SchemaVersion) };
            await suite.WriteReportAsync(report);
            return new(2, false, suite.ReportPath, report);
        }

        // Only an admitted response from a completed production call becomes a human-role entry.
        void Record<T>(
            FactPreparedRow row, FactAgentAttempt<T> attempt, FactOutcomeSnapshot? outcome, bool noModel) where T : class
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = new FactCaptureSnapshot(attempt.CaptureStage, attempt.CallbackCount, attempt.RawTextTruncated,
                attempt.CallbackAdmittedJson, attempt.UnadmittedRawText);
            if (attempt.Response is { } response)
            {
                var metadata = row.Metadata;
                humans.Add(new(DateTimeOffset.UtcNow, metadata.Number, metadata.Question, metadata.Category, metadata.ScenarioType,
                    null, null, "", JudgeType.Human, response, input: row.Metadata.Input));
                diagnostics.Add(Diagnostic(row, FactRowStatus.Answer, null, snapshot, outcome));
            }
            else if (attempt.Failure is { } failure)
                diagnostics.Add(Diagnostic(row, FactRowStatus.TechnicalFailure, new(failure.Code, failure.DiagnosticCode), snapshot, outcome));
            else if (noModel && attempt.Outcome is not null && attempt.CaptureStage == FactCaptureStage.NoResponse)
                diagnostics.Add(Diagnostic(row, FactRowStatus.NoModel, null, snapshot, outcome));
            else diagnostics.Add(Diagnostic(row, FactRowStatus.TechnicalFailure, new("InvalidResponse", "ResponseSchema"), snapshot, outcome));
        }
    }

    /// <summary>Builds a diagnostic snapshot even if the agent invocation did not return.</summary>
    internal static FactCaptureSnapshot Capture(FactAttemptCapture capture)
    {
        var snapshot = capture.Snapshot;
        JsonElement? diagnostic = null;
        if (snapshot.Stage == FactCaptureStage.CallbackAdmitted && !snapshot.TextTruncated && snapshot.Text is not null)
        {
            try
            {
                using var document = JsonDocument.Parse(snapshot.Text, new JsonDocumentOptions { MaxDepth = 16 });
                if (document.RootElement.ValueKind == JsonValueKind.Object) diagnostic = document.RootElement.Clone();
            }
            catch (JsonException) { /* Admission is observed independently of full typed/domain completion. */ }
        }
        return new(snapshot.Stage, snapshot.CallbackCount, snapshot.TextTruncated, diagnostic,
            snapshot.Stage is FactCaptureStage.Captured or FactCaptureStage.CallbackRejected ? snapshot.Text : null);
    }

    /// <summary>Binds row metadata and its runtime digest to the attempt diagnostics.</summary>
    internal static FactRowDiagnostic Diagnostic(FactPreparedRow row, FactRowStatus status, FactFailureDto? failure,
        FactCaptureSnapshot capture, FactOutcomeSnapshot? outcome) => new(row.Metadata.Number, row.Metadata.Question,
            row.Metadata.Category, row.Metadata.ScenarioType, row.Runtime!, FactRunReportJson.RuntimeDigest(row.Runtime!),
            status, failure, capture, outcome);

    /// <summary>Creates an unpublished report with provenance for the prepared batch.</summary>
    internal static FactRunReport NewReport(FactPreparedSuite suite) => new(FactRunReport.CurrentSchemaVersion, Guid.NewGuid(), suite.Command.Mode,
        FactRunStatus.Completed, false, suite.CsvSha256,
        FactRunReportJson.HumanDigest(suite.Command.IsJudge ? suite.Snapshot.Entries : [], FactRunReport.CurrentSchemaVersion), suite.Rows.Count, []);

    /// <summary>Writes the report, replaces canonical entries for one role, then marks publication.</summary>
    internal static async Task<FactRunResult> PublishAsync(FactPreparedSuite suite, FactRunReport report,
        IReadOnlyList<EvaluationEntry> entries, JudgeType role, CancellationToken ct)
    {
        // A durable unpublished report precedes canonical publication. A crash/finalization failure
        // can leave it unpublished after the canonical commit: this is not a cross-file transaction.
        await suite.WriteReportAsync(report);
        ct.ThrowIfCancellationRequested();
        try
        {
            // Recheck file identity and use the prepared version to avoid a stale overwrite.
            FactSuitePreparation.CheckUnlinked(suite.Command.Comparison);
            await new EvaluationFileStore(suite.Command.Comparison).ReplaceJudgeEntriesAsync(role, entries, suite.Snapshot.Version, ct);
        }
        catch (EvaluationConcurrencyException)
        {
            report = report with { Status = FactRunStatus.Failed };
            await suite.WriteReportAsync(report);
            return new(2, false, suite.ReportPath, report);
        }

        report = report with { Published = true };
        try
        {
            await suite.WriteReportAsync(report);
        }
        catch (Exception)
        {
            // Publication already committed; do not treat this as an ordinary failed attempt.
            throw new FactReportFinalizationException();
        }

        return new(report.Rows.Any(r => r.Status == FactRowStatus.TechnicalFailure) ? 2 : 0, true, suite.ReportPath, report);
    }
}
