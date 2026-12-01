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

    private static bool IsFatalProviderFailure(Exception ex) =>
        ex is UnauthorizedAccessException or KeyNotFoundException or ProjectTimeline.SearchFactsEvaluator.ScopeSafetyException or
            System.Data.Common.DbException or InvalidDataException or EvaluationConcurrencyException || EvaluationTestRun.IsPathGuardFailure(ex);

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
        Action? beforeTargetPublication = null, AgentTelemetryOptions? telemetryOptions = null,
        Func<JsonElement, CancellationToken, Task<ComparisonJudgment>>? judgeCall = null)
    {
        var aggregate = await EvaluationTestRun.OpenAsync(command.EvaluationsRoot, testId,
            command.IsValidation ? "verification" : "extraction", ct);
        var lockPath = Path.Combine(aggregate.DirectoryPath, "worker.lock");
        if (new FileInfo(lockPath).LinkTarget is not null ||
            (Path.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0))
            throw new IOException("Invalid worker lock.");
        // Hold the exclusive worker lease across snapshot checks, model calls, and publication.
        await using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var bytes = await File.ReadAllBytesAsync(aggregate.CsvPath, ct);
        var hash = FactRunReportJson.HashBytes(bytes);
        using var reader = new StreamReader(new MemoryStream(bytes, false), new UTF8Encoding(false, true), false);
        var rows = EvaluationScenarioCsv.Read(reader).Select(metadata => new FactPreparedRow(metadata,
            FactScenarioJson.Parse(metadata, command.IsValidation), null, null)).ToArray();
        if (rows.Length == 0) throw new FormatException("Empty fact corpus.");
        var snapshot = await aggregate.ReadAsync(ct);
        var numbers = rows.Select(r => r.Metadata.Number).ToHashSet();
        if (snapshot.Entries.Any(e => !numbers.Contains(e.Number))) throw new FormatException("Unknown saved case.");
        var judgeMode = command.IsValidation ? FactRunMode.JudgeValidate : FactRunMode.JudgeExtract;
        var targetMode = command.IsValidation ? FactRunMode.Validate : FactRunMode.Extract;
        var validated = new Dictionary<int, FactRunReport>();
        var durableCases = new HashSet<int>();
        foreach (var row in rows)
        {
            var inspected = await aggregate.InspectScenarioAsync(row.Metadata.Number, ct);
            var keys = new[] { $"fact-target-{row.Metadata.Number}", $"fact-judge-{row.Metadata.Number}" };
            if (inspected.PhaseKeys is not null && !inspected.PhaseKeys.Order(StringComparer.Ordinal).SequenceEqual(keys.Order(StringComparer.Ordinal)))
                throw new InvalidDataException("Scenario phase ownership changed.");
        }
        // Validate all existing source evidence before making any new model calls.
        foreach (var human in snapshot.Entries.Where(e => e.JudgeType == JudgeType.Human))
            validated.Add(human.Number, await ValidateEvidence(aggregate, human, rows.Single(r => r.Metadata.Number == human.Number)));
        foreach (var llm in snapshot.Entries.Where(e => e.JudgeType == JudgeType.LLM))
        {
            var human = snapshot.Entries.SingleOrDefault(e => e.Number == llm.Number && e.JudgeType == JudgeType.Human)
                ?? throw new FormatException("Judge response without source.");
            if (llm.Rating is null || llm.Question != human.Question || llm.Category != human.Category ||
                llm.ScenarioType != human.ScenarioType || !System.Text.Json.JsonElement.DeepEquals(llm.Response, human.Response) ||
                (llm.Input?.GetRawText() ?? "null") != (human.Input?.GetRawText() ?? "null")) throw new FormatException("Unbound judge response.");
        }

        // Validate effective child entries and all recoverable checkpoints before any call.
        foreach (var row in rows)
        {
            var inspected = await aggregate.InspectScenarioAsync(row.Metadata.Number, ct);
            if (inspected.PhaseKeys is not null)
            {
                foreach (var role in new[] { JudgeType.Human, JudgeType.LLM })
                {
                    var prior = snapshot.Entries.SingleOrDefault(e => e.Number == row.Metadata.Number && e.JudgeType == role);
                    var local = inspected.Snapshot.Entries.SingleOrDefault(e => e.JudgeType == role);
                    if (prior is not null && (local is null || prior.Question != local.Question || prior.Category != local.Category ||
                        prior.ScenarioType != local.ScenarioType || prior.Response.GetRawText() != local.Response.GetRawText() ||
                        (prior.Input?.GetRawText() ?? "null") != (local.Input?.GetRawText() ?? "null") ||
                        (role == JudgeType.LLM && prior.Rating != local.Rating)))
                        throw new InvalidDataException("Conflicting scenario results.");
                    var key = EvaluationTestRun.CaseEvidenceKey(role, row.Metadata.Number);
                    var aggregateEvidence = await aggregate.ReadLogSectionAsync<JsonElement?>(key, ct);
                    if (aggregateEvidence is { ValueKind: not JsonValueKind.Null } &&
                        !System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(aggregateEvidence.Value.GetRawText()), inspected.Log[key]))
                        throw new InvalidDataException("Conflicting scenario provenance.");
                }
                if (inspected.Snapshot.Entries.Count != 0 || inspected.ReadLogSection<Phase>($"fact-target-{row.Metadata.Number}") is not null ||
                    inspected.ReadLogSection<Phase>($"fact-judge-{row.Metadata.Number}") is not null)
                    durableCases.Add(row.Metadata.Number);
            }
            var human = inspected.Snapshot.Entries.SingleOrDefault(e => e.JudgeType == JudgeType.Human);
            if (human is not null)
            {
                var evidence = inspected.ReadLogSection<JsonElement?>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, human.Number))
                    ?? throw new FormatException("Missing case provenance.");
                var report = FactRunReportJson.Parse(evidence.GetRawText());
                FactRunReportJson.ValidateForJudge(report, judgeMode, hash, [row], [human]);
                validated[human.Number] = report;
            }
            var target = inspected.ReadLogSection<Phase>($"fact-target-{row.Metadata.Number}");
            if (target?.State == "Ready")
            {
                if (target.Entry is null || target.Report is null) throw new FormatException("Incomplete target phase.");
                var ready = EvaluationJsonl.Deserialize(target.Entry);
                FactRunReportJson.ValidateForJudge(FactRunReportJson.Parse(target.Report.Value.GetRawText()), judgeMode, hash, [row], [ready]);
                if (human is not null && (!SameResult(human, ready) ||
                    !JsonElement.DeepEquals(inspected.ReadLogSection<JsonElement>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, human.Number)), target.Report.Value)))
                    throw new FormatException("Conflicting target phase.");
                human ??= ready;
            }
            var llm = inspected.Snapshot.Entries.SingleOrDefault(e => e.JudgeType == JudgeType.LLM);
            var judgePhase = inspected.ReadLogSection<Phase>($"fact-judge-{row.Metadata.Number}");
            if (judgePhase?.State == "Ready")
            {
                if (judgePhase.Entry is null) throw new FormatException("Incomplete judge phase.");
                var ready = EvaluationJsonl.Deserialize(judgePhase.Entry);
                ValidatePair(human, ready);
                if (llm is not null && !SameResult(llm, ready)) throw new FormatException("Conflicting judge phase.");
            }
            if (llm is not null) ValidatePair(human, llm);
        }

        static bool SameResult(EvaluationEntry a, EvaluationEntry b) =>
            a.Number == b.Number && a.JudgeType == b.JudgeType && a.Question == b.Question && a.Category == b.Category &&
            a.ScenarioType == b.ScenarioType && a.Response.GetRawText() == b.Response.GetRawText() &&
            (a.Input?.GetRawText() ?? "null") == (b.Input?.GetRawText() ?? "null") &&
            (a.JudgeType == JudgeType.Human || a.Rating == b.Rating);

        static void ValidatePair(EvaluationEntry? human, EvaluationEntry llm)
        {
            if (human is null || llm.JudgeType != JudgeType.LLM || llm.Number != human.Number || llm.Rating is null ||
                llm.Question != human.Question || llm.Category != human.Category || llm.ScenarioType != human.ScenarioType ||
                !JsonElement.DeepEquals(llm.Response, human.Response) || (llm.Input?.GetRawText() ?? "null") != (human.Input?.GetRawText() ?? "null"))
                throw new FormatException("Unbound judge response.");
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
                EvaluationTestRun run;
                try
                {
                    run = await aggregate.OpenScenarioAsync(original.Metadata.Number,
                        [$"fact-target-{original.Metadata.Number}", $"fact-judge-{original.Metadata.Number}"], ct);
                }
                catch (Exception ex) when (durableCases.Contains(original.Metadata.Number) && !ct.IsCancellationRequested &&
                    (ex is IOException or UnauthorizedAccessException) && ex is not EvaluationConcurrencyException && !EvaluationTestRun.IsPathGuardFailure(ex))
                {
                    // Do not classify a shared aggregate failure as an isolated child failure.
                    await aggregate.ReadAsync(ct);
                    failures++;
                    await error.WriteLineAsync($"Technical gap: Number={original.Metadata.Number}, Code=CaseStorageFailure.");
                    continue;
                }
                var durable = false;
                var providerFatal = false;
                try
                {
                snapshot = await run.ReadAsync(ct);
                var human = snapshot.Entries.SingleOrDefault(e => e.Number == original.Metadata.Number && e.JudgeType == JudgeType.Human);
                durable = human is not null;
                var targetKey = $"fact-target-{original.Metadata.Number}";
                if (human is null)
                {
                    var previous = await run.ReadLogSectionAsync<Phase>(targetKey, ct);
                    durable = previous is not null;
                    if (previous is { State: "Ready", Entry: not null, Report: not null })
                    {
                        // Recover an already captured response only after rechecking its provenance.
                        human = EvaluationJsonl.Deserialize(previous.Entry);
                        var report = FactRunReportJson.Parse(previous.Report.Value.GetRawText());
                        FactRunReportJson.ValidateForJudge(report, judgeMode, hash, [original], [human]);
                        await run.PublishCaseWithEvidenceAsync(human, previous.Report.Value, ct);
                        validated[human.Number] = await ValidateEvidence(run, human, original);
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
                        durable = true;
                        var capture = new FactAttemptCapture();
                        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        lifetime.CancelAfter(TimeSpan.FromSeconds(command.TimeoutSeconds));
                        using var captureActivity = RunnerTelemetry.Phase("capture");
                        Func<Task<EvaluationEntry?>> complete;
                        try
                        {
                            if (command.IsValidation)
                            {
                                var attempt = await agents.VerifyAsync(fixture, capture, lifetime.Token);
                                complete = () => Record(run, row, attempt, attempt.Outcome is { } v ? FactOutcomeSnapshot.FromVerification(v) : null,
                                    fixture.Candidates.Count == 0, targetKey);
                            }
                            else
                            {
                                var attempt = await agents.ExtractAsync(fixture, capture, lifetime.Token);
                                complete = () => Record(run, row, attempt, attempt.Outcome is { } v ? FactOutcomeSnapshot.FromExtraction(v) : null, false, targetKey);
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            captureActivity?.SetTag("judge.outcome", ct.IsCancellationRequested ? "cancelled" : "failure");
                            // Cancellation must not erase a checkpoint that can still be published later.
                            var checkpoint = await run.ReadLogSectionAsync<Phase>(targetKey, CancellationToken.None);
                            if (checkpoint?.State == "Ready")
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
                        catch (Exception ex) when (IsFatalProviderFailure(ex))
                        {
                            providerFatal = true;
                            throw;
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
                        human = await complete();
                        captureActivity?.SetTag("judge.outcome", human is null ? "failure" : "success");
                        if (human is null) continue;
                        validated[human.Number] = await ValidateEvidence(run, human, original);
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
                if (judgeCall is null)
                    judge ??= judgeFactory is null ? StructuredComparisonJudge.CreateOpenAI(Key(), FactComparisonInput.Instructions, command.Model, TimeSpan.FromSeconds(command.TimeoutSeconds), telemetryOptions: telemetryOptions)
                        : judgeFactory(Key(), command.Model, command.TimeoutSeconds);
                await run.WriteLogSectionAsync(judgeKey, new Phase("Started"), ct);
                using var judgeActivity = RunnerTelemetry.Phase("judge");
                ProjectTimeline.EvaluationAgents.ComparisonJudgment? result;
                try
                {
                    result = await (judgeCall is null ? judge!.JudgeAsync(input.Payload, ct) : judgeCall(input.Payload, ct));
                    if (result is null || !Enum.IsDefined(result.Rating) || string.IsNullOrWhiteSpace(result.Explanation) || result.Explanation.Length > 2000)
                        throw new ComparisonJudgeException("ResponseSchema");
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
                    continue;
                }
                catch (Exception ex) when (IsFatalProviderFailure(ex))
                {
                    providerFatal = true;
                    throw;
                }
                catch (Exception)
                {
                    judgeActivity?.SetTag("judge.outcome", "failure");
                    await run.WriteLogSectionAsync(judgeKey, new Phase("Unavailable"), CancellationToken.None);
                    failures++;
                    await error.WriteLineAsync($"Technical gap: Number={human.Number}, Code=Unavailable.");
                    continue;
                }
                var judgment = new EvaluationEntry(DateTimeOffset.UtcNow, human.Number, human.Question, human.Category, human.ScenarioType,
                    result.Rating, null, result.Explanation, JudgeType.LLM, human.Response, human.Input);
                await run.WriteLogSectionAsync(judgeKey, new Phase("Ready", EvaluationJsonl.Serialize(judgment)), CancellationToken.None);
                await run.PublishCaseAsync(judgment, ct);
                added++;
                judgeActivity?.SetTag("judge.outcome", "success");
                }
                catch (Exception ex) when (!providerFatal && durable && !ct.IsCancellationRequested &&
                    (ex is IOException or UnauthorizedAccessException) && ex is not EvaluationConcurrencyException && !EvaluationTestRun.IsPathGuardFailure(ex))
                {
                    failures++;
                    await error.WriteLineAsync($"Technical gap: Number={original.Metadata.Number}, Code=CaseStorageFailure.");
                }
            }
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                try { await aggregate.ConsolidateScenarioAsync(row.Metadata.Number, ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested && (ex is UnauthorizedAccessException or IOException) && ex is not EvaluationConcurrencyException && !EvaluationTestRun.IsPathGuardFailure(ex))
                {
                    failures++;
                    await error.WriteLineAsync($"Technical gap: Number={row.Metadata.Number}, Code=ConsolidationFailure.");
                }
            }
            ct.ThrowIfCancellationRequested();
            RunnerTelemetry.Summary(added, failures);
            await output.WriteLineAsync($"Published={added}; TechnicalGaps={failures}; Log={aggregate.LogPath}.");
            return failures == 0 ? 0 : 2;
        }
        finally
        {
            judge?.Dispose();
        }

        // Bind persisted case evidence to this exact scenario and canonical target response.
        async Task<FactRunReport> ValidateEvidence(EvaluationTestRun run, EvaluationEntry human, FactPreparedRow row)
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
            EvaluationTestRun run, FactPreparedRow row,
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
