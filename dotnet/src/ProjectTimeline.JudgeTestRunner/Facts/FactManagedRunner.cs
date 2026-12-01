using ProjectTimeline.BusinessLogic.Agents.Framework;
using System.Text;
using System.Text.Json;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.JudgeTestRunner;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Serializes the paid phases and commits each response with its original fact provenance.</summary>
public static class FactManagedRunner
{
    /// <summary>A durable checkpoint for one case's target or judge attempt.</summary>
    /// <param name="State">Recorded attempt phase or terminal status.</param>
    /// <param name="Entry">Serialized entry available for publication in the ready phase.</param>
    /// <param name="Report">Fact provenance or diagnostics, when recorded.</param>
    private sealed record Phase(string State, string? Entry = null, JsonElement? Report = null);

    /// <summary>Encodes validated report JSON for storage in the run log.</summary>
    private static JsonElement EncodeReport(FactRunReport report) => JsonSerializer.Deserialize<JsonElement>(FactRunReportJson.Serialize(report));

    /// <summary>Resumes a managed suite without replaying unfinished or failed model attempts.</summary>
    public static async Task<int> RunAsync(
        FactCommandOptions command,
        string testId,
        TextWriter output,
        TextWriter error,
        Func<string, string?>? environment,
        Func<string, string, FactEvaluationAgents>? factFactory,
        Func<string, string, int, StructuredComparisonJudge>? judgeFactory,
        CancellationToken ct,
        Action? beforeTargetPublication = null, AgentTelemetryOptions? telemetryOptions = null)
    {
        var run = await EvaluationTestRun.OpenAsync(command.EvaluationsRoot, testId,
            command.IsValidation ? "verification" : "extraction", ct);
        var lockPath = Path.Combine(run.DirectoryPath, "worker.lock");
        if (new FileInfo(lockPath).LinkTarget is not null ||
            (Path.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0))
            throw new IOException("Invalid worker lock.");
        // Hold the exclusive worker lease across snapshot checks, model calls, and publication.
        await using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var bytes = await File.ReadAllBytesAsync(run.CsvPath, ct);
        var hash = FactRunReportJson.HashBytes(bytes);
        using var reader = new StreamReader(new MemoryStream(bytes, false), new UTF8Encoding(false, true), false);
        var rows = EvaluationScenarioCsv.Read(reader).Select(metadata => new FactPreparedRow(metadata,
            FactScenarioJson.Parse(metadata, command.IsValidation), null, null)).ToArray();
        if (rows.Length == 0) throw new FormatException("Empty fact corpus.");
        var snapshot = await run.ReadAsync(ct);
        var numbers = rows.Select(r => r.Metadata.Number).ToHashSet();
        if (snapshot.Entries.Any(e => !numbers.Contains(e.Number))) throw new FormatException("Unknown saved case.");
        var judgeMode = command.IsValidation ? FactRunMode.JudgeValidate : FactRunMode.JudgeExtract;
        var targetMode = command.IsValidation ? FactRunMode.Validate : FactRunMode.Extract;
        var validated = new Dictionary<int, FactRunReport>();
        // Validate all existing source evidence before making any new model calls.
        foreach (var human in snapshot.Entries.Where(e => e.JudgeType == JudgeType.Human))
            validated.Add(human.Number, await ValidateEvidence(human, rows.Single(r => r.Metadata.Number == human.Number)));
        foreach (var llm in snapshot.Entries.Where(e => e.JudgeType == JudgeType.LLM))
        {
            var human = snapshot.Entries.SingleOrDefault(e => e.Number == llm.Number && e.JudgeType == JudgeType.Human)
                ?? throw new FormatException("Judge response without source.");
            if (llm.Rating is null || llm.Question != human.Question || llm.Category != human.Category ||
                llm.ScenarioType != human.ScenarioType || !System.Text.Json.JsonElement.DeepEquals(llm.Response, human.Response) ||
                (llm.Input?.GetRawText() ?? "null") != (human.Input?.GetRawText() ?? "null")) throw new FormatException("Unbound judge response.");
        }

        FactEvaluationAgents? agents = null;
        StructuredComparisonJudge? judge = null;
        var failures = 0;
        var added = 0;

        // Only a case requiring a new provider call needs a launch-process key.
        string Key()
        {
            var key = (environment ?? Environment.GetEnvironmentVariable)("OPENAI_API_KEY");
            return string.IsNullOrWhiteSpace(key) ? throw new InvalidOperationException("Missing launch-process key.") : key;
        }

        try
        {
            foreach (var original in rows)
            {
                using var caseActivity = RunnerTelemetry.Case(original.Metadata.Number);
                ct.ThrowIfCancellationRequested();
                snapshot = await run.ReadAsync(ct);
                var human = snapshot.Entries.SingleOrDefault(e => e.Number == original.Metadata.Number && e.JudgeType == JudgeType.Human);
                var targetKey = $"fact-target-{original.Metadata.Number}";
                if (human is null)
                {
                    var previous = await run.ReadLogSectionAsync<Phase>(targetKey, ct);
                    if (previous is { State: "Ready", Entry: not null, Report: not null })
                    {
                        // Recover an already captured response only after rechecking its provenance.
                        human = EvaluationJsonl.Deserialize(previous.Entry);
                        var report = FactRunReportJson.Parse(previous.Report.Value.GetRawText());
                        FactRunReportJson.ValidateForJudge(report, judgeMode, hash, [original], [human]);
                        await run.PublishCaseWithEvidenceAsync(human, previous.Report.Value, ct);
                        validated[human.Number] = await ValidateEvidence(human, original);
                        added++;
                    }
                    else if (previous is not null)
                    {
                        // An earlier attempt is not permission to spend again on this test ID.
                        if (previous.State != "NoModel")
                        {
                            failures++;
                            await error.WriteLineAsync($"Technical gap: Number={original.Metadata.Number}, Code=PreviousAttemptRequiresNewTestId.");
                        }
                        continue;
                    }
                    else
                    {
                        var fixture = new FactScenarioMaterializer().Materialize(original.Scenario);
                        var runtime = FactRuntimeSnapshot.Capture(fixture);
                        FactRunReportJson.ValidateRuntime(runtime, original.Scenario);
                        var row = original with { Fixture = fixture, Runtime = runtime };
                        if (command.IsValidation && fixture.Candidates.Count == 0)
                        {
                            // Empty verification has an outcome but no model response to publish.
                            var outcome = FactOutcomeSnapshot.FromVerification(new(
                                ProjectTimeline.BusinessLogic.Agents.AgentModels.TimelineFactVerificationDisposition.Approved,
                                new() { Assessments = [] }));
                            var diagnostic = FactEvaluationRunner.Diagnostic(row, FactRowStatus.NoModel, null,
                                new FactCaptureSnapshot(FactCaptureStage.NoResponse, 0, false, null, null), outcome);
                            await run.WriteLogSectionAsync(targetKey, new Phase("NoModel",
                                Report: EncodeReport(Report(row, diagnostic, null, false, FactRunStatus.Completed))), ct);
                            continue;
                        }
                        // Local prerequisites must succeed before reserving a potentially paid attempt.
                        agents ??= factFactory is null ? FactEvaluationAgents.CreateOpenAI(Key(), command.Model, telemetryOptions: telemetryOptions) : factFactory(Key(), command.Model);
                        await run.WriteLogSectionAsync(targetKey, new Phase("Started"), ct);
                        var capture = new FactAttemptCapture();
                        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        lifetime.CancelAfter(TimeSpan.FromSeconds(command.TimeoutSeconds));
                        using var captureActivity = RunnerTelemetry.Phase("capture");
                        try
                        {
                            if (command.IsValidation)
                            {
                                var attempt = await agents.VerifyAsync(fixture, capture, lifetime.Token);
                                human = await Record(row, attempt, attempt.Outcome is { } v ? FactOutcomeSnapshot.FromVerification(v) : null,
                                    fixture.Candidates.Count == 0, targetKey);
                            }
                            else
                            {
                                var attempt = await agents.ExtractAsync(fixture, capture, lifetime.Token);
                                human = await Record(row, attempt, attempt.Outcome is { } v ? FactOutcomeSnapshot.FromExtraction(v) : null, false, targetKey);
                            }
                            captureActivity?.SetTag("judge.outcome", human is null ? "failure" : "success");
                        }
                        catch (OperationCanceledException)
                        {
                            captureActivity?.SetTag("judge.outcome", ct.IsCancellationRequested ? "cancelled" : "failure");
                            // Cancellation must not erase a checkpoint that can still be published later.
                            var durable = await run.ReadLogSectionAsync<Phase>(targetKey, CancellationToken.None);
                            if (durable?.State == "Ready")
                            {
                                if (ct.IsCancellationRequested) throw;
                                failures++;
                                continue;
                            }
                            var status = ct.IsCancellationRequested ? FactRowStatus.Cancelled : FactRowStatus.TechnicalFailure;
                            var diagnostic = FactEvaluationRunner.Diagnostic(row, status,
                                status == FactRowStatus.TechnicalFailure ? new("Timeout", null) : null,
                                FactEvaluationRunner.Capture(capture), null);
                            var report = Report(row, diagnostic, null, false, status == FactRowStatus.Cancelled ? FactRunStatus.Cancelled : FactRunStatus.Completed);
                            await run.WriteLogSectionAsync(targetKey, new Phase(status.ToString(), Report: EncodeReport(report)), CancellationToken.None);
                            if (ct.IsCancellationRequested) throw;
                            failures++;
                            continue;
                        }
                        catch (Exception)
                        {
                            captureActivity?.SetTag("judge.outcome", "failure");
                            var current = await run.ReadLogSectionAsync<Phase>(targetKey, CancellationToken.None);
                            if (current?.State != "Ready")
                            {
                                var diagnostic = FactEvaluationRunner.Diagnostic(row, FactRowStatus.TechnicalFailure,
                                    new("Unavailable", null), FactEvaluationRunner.Capture(capture), null);
                                var report = Report(row, diagnostic, null, false, FactRunStatus.Completed);
                                await run.WriteLogSectionAsync(targetKey, new Phase("Failed", Report: EncodeReport(report)), CancellationToken.None);
                            }
                            failures++;
                            continue;
                        }
                        if (human is null) continue;
                        validated[human.Number] = await ValidateEvidence(human, original);
                        added++;
                    }
                }

                // The judge phase uses the canonical target row and its saved evidence.
                if (!command.IsJudge) continue;
                snapshot = await run.ReadAsync(ct);
                if (snapshot.Entries.Any(e => e.Number == human.Number && e.JudgeType == JudgeType.LLM)) continue;
                var source = validated[human.Number];
                var bound = original with { Runtime = source.Rows[0].Runtime };
                var judgeKey = $"fact-judge-{human.Number}";
                var phase = await run.ReadLogSectionAsync<Phase>(judgeKey, ct);
                if (phase is { State: "Ready", Entry: not null })
                {
                    var entry = EvaluationJsonl.Deserialize(phase.Entry);
                    if (entry.JudgeType != JudgeType.LLM || entry.Number != human.Number || entry.Rating is null ||
                        !System.Text.Json.JsonElement.DeepEquals(entry.Response, human.Response)) throw new FormatException("Unbound judge phase.");
                    await run.PublishCaseAsync(entry, ct);
                    added++;
                    continue;
                }
                if (phase is not null)
                {
                    failures++;
                    await error.WriteLineAsync($"Technical gap: Number={human.Number}, Code=PreviousAttemptRequiresNewTestId.");
                    continue;
                }
                var input = FactComparisonInput.Create(bound, bound.Runtime!, human, command.IsValidation);
                if (input.Utf8Bytes > FactComparisonInput.MaximumUtf8Bytes)
                {
                    await run.WriteLogSectionAsync(judgeKey, new Phase("InputLimit"), ct);
                    failures++;
                    await error.WriteLineAsync($"Technical gap: Number={human.Number}, Code=InputLimit.");
                    continue;
                }
                judge ??= judgeFactory is null ? StructuredComparisonJudge.CreateOpenAI(Key(), FactComparisonInput.Instructions, command.Model, TimeSpan.FromSeconds(command.TimeoutSeconds), telemetryOptions: telemetryOptions)
                    : judgeFactory(Key(), command.Model, command.TimeoutSeconds);
                await run.WriteLogSectionAsync(judgeKey, new Phase("Started"), ct);
                using var judgeActivity = RunnerTelemetry.Phase("judge");
                try
                {
                    var result = await judge.JudgeAsync(input.Payload, ct);
                    if (result is null || !Enum.IsDefined(result.Rating) || string.IsNullOrWhiteSpace(result.Explanation) || result.Explanation.Length > 2000)
                        throw new ComparisonJudgeException("ResponseSchema");
                    var entry = new EvaluationEntry(DateTimeOffset.UtcNow, human.Number, human.Question, human.Category, human.ScenarioType,
                        result.Rating, null, result.Explanation, JudgeType.LLM, human.Response, human.Input);
                    // Make the judgment recoverable before attempting canonical publication.
                    await run.WriteLogSectionAsync(judgeKey, new Phase("Ready", EvaluationJsonl.Serialize(entry)), CancellationToken.None);
                    await run.PublishCaseAsync(entry, ct);
                    added++;
                    judgeActivity?.SetTag("judge.outcome", "success");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    judgeActivity?.SetTag("judge.outcome", "cancelled");
                    throw;
                }
                catch (ComparisonJudgeException ex)
                {
                    judgeActivity?.SetTag("judge.outcome", "failure");
                    await run.WriteLogSectionAsync(judgeKey, new Phase(ex.ReasonCode), CancellationToken.None);
                    failures++;
                    await error.WriteLineAsync($"Technical gap: Number={human.Number}, Code={ex.ReasonCode}.");
                }
            }
            RunnerTelemetry.Summary(added, failures);
            await output.WriteLineAsync($"Published={added}; TechnicalGaps={failures}; Log={run.LogPath}.");
            return failures == 0 ? 0 : 2;
        }
        finally
        {
            judge?.Dispose();
        }

        // Bind persisted case evidence to this exact scenario and canonical target response.
        async Task<FactRunReport> ValidateEvidence(EvaluationEntry human, FactPreparedRow row)
        {
            var serialized = await run.ReadLogSectionAsync<JsonElement?>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, human.Number), ct)
                ?? throw new FormatException("Missing case provenance.");
            if (serialized.ValueKind != JsonValueKind.Object) throw new FormatException("Invalid case provenance.");
            var report = FactRunReportJson.Parse(serialized.GetRawText());
            FactRunReportJson.ValidateForJudge(report, judgeMode, hash, [row], [human]);
            return report;
        }

        // Unlike a legacy batch report, a managed report binds one case to the frozen CSV.
        FactRunReport Report(FactPreparedRow row, FactRowDiagnostic diagnostic, EvaluationEntry? human, bool published, FactRunStatus status) =>
            new(FactRunReport.CurrentSchemaVersion, Guid.NewGuid(), targetMode, status, published, hash,
                FactRunReportJson.HumanDigest(human is null ? [] : [human], FactRunReport.CurrentSchemaVersion), 1, [diagnostic]);

        // Save diagnostics for every completed attempt, but publish only eligible responses.
        async Task<EvaluationEntry?> Record<T>(
            FactPreparedRow row,
            FactAgentAttempt<T> attempt,
            FactOutcomeSnapshot? outcome,
            bool noModel,
            string key) where T : class
        {
            ct.ThrowIfCancellationRequested();
            var capture = new FactCaptureSnapshot(attempt.CaptureStage, attempt.CallbackCount, attempt.RawTextTruncated,
                attempt.CallbackAdmittedJson, attempt.UnadmittedRawText);
            EvaluationEntry? entry = null;
            FactRowStatus status;
            FactFailureDto? failure = null;
            if (attempt.Response is { } response)
            {
                var m = row.Metadata;
                entry = new(DateTimeOffset.UtcNow, m.Number, m.Question, m.Category, m.ScenarioType, null, null, "", JudgeType.Human, response, m.Input);
                status = FactRowStatus.Answer;
            }
            else if (attempt.Failure is { } problem)
            {
                status = FactRowStatus.TechnicalFailure;
                failure = new(problem.Code, problem.DiagnosticCode);
            }
            else if (noModel && attempt.Outcome is not null && attempt.CaptureStage == FactCaptureStage.NoResponse)
                status = FactRowStatus.NoModel;
            else
            {
                status = FactRowStatus.TechnicalFailure;
                failure = new("InvalidResponse", "ResponseSchema");
            }

            var diagnostic = FactEvaluationRunner.Diagnostic(row, status, failure, capture, outcome);
            var report = EncodeReport(Report(row, diagnostic, entry, entry is not null, FactRunStatus.Completed));
            if (entry is null)
            {
                await run.WriteLogSectionAsync(key, new Phase(status.ToString(), Report: report), CancellationToken.None);
                if (failure is not null)
                {
                    failures++;
                    await error.WriteLineAsync($"Technical gap: Number={row.Metadata.Number}, Code={failure.Code}, DiagnosticCode={failure.DiagnosticCode ?? "None"}.");
                }
                return null;
            }

            // Validate the recoverable checkpoint before publishing the response with its evidence.
            FactRunReportJson.ValidateForJudge(FactRunReportJson.Parse(report.GetRawText()), judgeMode, hash, [row], [entry]);
            await run.WriteLogSectionAsync(key, new Phase("Ready", EvaluationJsonl.Serialize(entry), report), CancellationToken.None);
            beforeTargetPublication?.Invoke();
            await run.PublishCaseWithEvidenceAsync(entry, report, ct);
            return entry;
        }
    }
}
