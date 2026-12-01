using System.Data.Common;
using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.JudgeTestRunner;
using ProjectTimeline.SearchFactsEvaluator;

namespace ProjectTimeline.SearchFactsJudge;

/// <summary>Records why a managed scenario could not finish.</summary>
/// <param name="Number">Scenario number.</param>
/// <param name="Phase">Capture or judging phase that stopped the scenario.</param>
/// <param name="Code">Stable reason code.</param>
public sealed record SearchManagedFailure(int Number, string Phase, string Code);

/// <summary>Binds a managed test to the original read scope.</summary>
/// <param name="ActorId">Actor whose permissions apply to search.</param>
/// <param name="TimelineId">Timeline used for search.</param>
/// <param name="ProjectId">Expected project for that timeline.</param>
public sealed record SearchManagedScope(Guid ActorId, Guid TimelineId, Guid ProjectId);

/// <summary>Summarizes publication for the requested role.</summary>
/// <param name="Published">Number of cases published for that role.</param>
/// <param name="Failures">Reported capture or judging gaps.</param>
public sealed record SearchManagedResult(int Published, IReadOnlyList<SearchManagedFailure> Failures)
{
    /// <summary>Returns zero if there are no reported failures, or two otherwise.</summary>
    public int ExitCode => Failures.Count == 0 ? 0 : 2;
}

/// <summary>Durable phase boundaries prevent implicit replay of already attempted paid calls.</summary>
public static class SearchManagedRunner
{
    /// <summary>Durable phase record for a search answer shared between judge roles.</summary>
    /// <param name="Status">Stored state of the capture attempt.</param>
    /// <param name="Response">Captured response, available for a completed attempt.</param>
    /// <param name="FailureCode">Optional normalized provider code; absent in historical phase records.</param>
    private sealed record CapturePhase(string Status, JsonElement? Response = null, string? FailureCode = null)
    {
        /// <summary>Safe failure projection; omitted for successful and historical attempts.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public AgentFailureDiagnostic? FailureDiagnostic { get; init; }
    }

    /// <summary>Rejects mismatched scopes or prior work that cannot be attributed to a new scope.</summary>
    public static async Task ValidateScopeAsync(EvaluationTestRun run, SearchManagedScope? scope, CancellationToken ct)
    {
        var saved = await run.ReadLogSectionAsync<SearchManagedScope>("search-scope", ct);
        if (saved != null && saved != scope)
            throw new InvalidDataException("Test scope differs from the original actor, timeline or project. Use a new test ID.");

        // An unbound run can take a scope only before results or provider attempts exist.
        if (saved == null && scope != null)
        {
            if ((await run.ReadAsync(ct)).Entries.Count != 0)
                throw new InvalidDataException("Existing responses have no bound scope. Use a new test ID.");
            foreach (var row in EvaluationScenarioCsv.ReadFile(run.CsvPath))
                if (await ReadCaptureAsync(run, row.Number, ct) != null ||
                    await run.ReadLogSectionAsync<JudgePhase>($"search-LLM-{row.Number}-judge", ct) != null)
                    throw new InvalidDataException("Existing attempts have no verifiable scope. Use a new test ID.");
        }
    }

    /// <summary>Checks whether the requested role still needs search or judge calls.</summary>
    public static async Task<(bool Capture, bool Judge)> PendingCallsAsync(EvaluationTestRun run, JudgeType role, CancellationToken ct)
    {
        var entries = (await run.ReadAsync(ct)).Entries;
        var captureNeeded = false;
        var judgeNeeded = false;
        foreach (var row in EvaluationScenarioCsv.ReadFile(run.CsvPath))
        {
            if (entries.Any(e => e.Number == row.Number && e.JudgeType == role))
                continue;

            var capture = await ReadCaptureAsync(run, row.Number, ct);
            if (capture != null && !(capture.Status == "Completed" && capture.Response.HasValue))
                continue; // The execution path will report this gap, not call either provider.
            var hasHuman = role == JudgeType.LLM && entries.Any(e => e.Number == row.Number && e.JudgeType == JudgeType.Human);
            if (capture == null && !hasHuman)
                captureNeeded = true;
            if (role == JudgeType.LLM && await run.ReadLogSectionAsync<JudgePhase>($"search-LLM-{row.Number}-judge", ct) == null)
                judgeNeeded = true;
        }

        return (captureNeeded, judgeNeeded);
    }

    /// <summary>Reads the shared capture state, falling back to legacy role-specific records.</summary>
    private static async Task<CapturePhase?> ReadCaptureAsync(EvaluationTestRun run, int number, CancellationToken ct)
    {
        var shared = await run.ReadLogSectionAsync<CapturePhase>($"search-target-{number}", ct);
        if (shared != null)
            return shared;

        // Older managed files must not authorize a second paid attempt across reviewer roles.
        var human = await run.ReadLogSectionAsync<CapturePhase>($"search-Human-{number}-capture", ct);
        var llm = await run.ReadLogSectionAsync<CapturePhase>($"search-LLM-{number}-capture", ct);
        if (human != null && llm != null)
            return new CapturePhase("AmbiguousLegacyAttempts");

        return human ?? llm;
    }

    /// <summary>Durable phase record for the LLM judgment of a captured answer.</summary>
    /// <param name="Status">Stored state of the judging attempt.</param>
    /// <param name="Rating">Validated rating, when judging completed.</param>
    /// <param name="Explanation">Validated rationale, when judging completed.</param>
    private sealed record JudgePhase(string Status, EvaluationRating? Rating = null, string? Explanation = null);

    /// <summary>Captures or reuses answers, then publishes entries without replaying prior attempts.</summary>
    public static async Task<SearchManagedResult> RunAsync(
        EvaluationTestRun run,
        JudgeType role,
        Func<EvaluationScenario, CancellationToken, Task<TimelineFactInformationResponse>> capture,
        Func<SearchComparisonInput, CancellationToken, Task<ComparisonJudgment>> judge,
        CancellationToken ct = default,
        SearchManagedScope? scope = null,
        Func<CancellationToken, Task>? prepare = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(judge);
        if (!Enum.IsDefined(role))
            throw new ArgumentException("Unknown judge role.", nameof(role));

        var scenarios = EvaluationScenarioCsv.ReadFile(run.CsvPath);
        if (scenarios.Count == 0)
            throw new FormatException("Search requires scenarios.");
        foreach (var scenario in scenarios)
            TimelineFactInformationSearch.ValidateQuestion(scenario.Question);

        // Separate runner lease serializes the log's read/start/call/write sequence. The store's
        // own lock still guards each publication and web edit independently.
        var leasePath = Path.Combine(run.DirectoryPath, "worker.lock");
        if (Path.Exists(leasePath) && (File.GetAttributes(leasePath) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Evaluation worker lock cannot be a symbolic link or reparse point.");
        await using var lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        await ValidateScopeAsync(run, scope, ct);
        if (prepare is not null)
            await prepare(ct);
        if (scope is not null && await run.ReadLogSectionAsync<SearchManagedScope>("search-scope", ct) is null)
            await run.WriteLogSectionAsync("search-scope", scope, ct);

        var failures = new List<SearchManagedFailure>();
        var published = 0;
        foreach (var scenario in scenarios)
        {
            using var caseActivity = RunnerTelemetry.Case(scenario.Number);
            ct.ThrowIfCancellationRequested();
            var entries = (await run.ReadAsync(ct)).Entries;
            var prior = entries.SingleOrDefault(e => e.Number == scenario.Number && e.JudgeType == role);
            if (prior is not null)
            {
                // The append-only store cannot safely replace an existing unrated LLM result.
                if (role == JudgeType.LLM && prior.Rating is null)
                    failures.Add(new(scenario.Number, "judge", "UnratedLlmRequiresNewTestId"));
                continue;
            }

            var captureKey = $"search-target-{scenario.Number}";
            var captured = await ReadCaptureAsync(run, scenario.Number, ct);
            var human = role == JudgeType.LLM ? entries.SingleOrDefault(e => e.Number == scenario.Number && e.JudgeType == JudgeType.Human) : null;
            JsonElement response;
            // Prefer the durable capture, then an existing Human answer, before starting a new call.
            if (captured?.Status == "Completed" && captured.Response is { } saved)
                response = saved;
            else if (captured is not null)
            {
                failures.Add(new(scenario.Number, "capture", "PreviousAttemptRequiresNewTestId"));
                continue;
            }
            else if (human != null)
                response = human.Response;
            else
            {
                // Record the attempt before calling the provider so interruption cannot trigger a replay.
                await run.WriteLogSectionAsync(captureKey, new CapturePhase("Started"), ct);
                using var captureActivity = RunnerTelemetry.Phase("capture");
                try
                {
                    var answer = await capture(scenario, ct);
                    response = JsonSerializer.SerializeToElement(answer);
                    captureActivity?.SetTag("judge.outcome", "success");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    captureActivity?.SetTag("judge.outcome", "cancelled");
                    throw;
                }
                catch (Exception ex)
                {
                    captureActivity?.SetTag("judge.outcome", "failure");
                    // Provider.Code is a closed vocabulary established by its constructor, never exception text.
                    var failureCode = ex is TimelineFactProviderException provider ? provider.Code : "CaptureFailed";
                    await run.WriteLogSectionAsync(captureKey, new CapturePhase("Failed", FailureCode: failureCode)
                    {
                        FailureDiagnostic = AgentFailureDiagnostic.FromException(ex)
                    }, CancellationToken.None);
                    failures.Add(new(scenario.Number, "capture", "CaptureFailed"));
                    if (ex is UnauthorizedAccessException or KeyNotFoundException or ScopeSafetyException or DbException)
                        break;
                    continue;
                }
                // Persistence errors stop the run; they must not be mistaken for provider failures.
                await run.WriteLogSectionAsync(captureKey, new CapturePhase("Completed", response), CancellationToken.None);
            }

            var target = new EvaluationEntry(DateTimeOffset.UtcNow, scenario.Number, scenario.Question, scenario.Category,
                scenario.ScenarioType, null, null, "", JudgeType.Human, response, scenario.Input);
            // Both reviewers evaluate the same captured answer, regardless of which runs first.
            try { await run.PublishCaseAsync(target, ct); }
            catch (Exception error)
            {
                SearchExecutionFailureDiagnostic.Report(error, "HumanPublication");
                throw;
            }
            if (role == JudgeType.Human)
            {
                published++;
                continue;
            }

            var judgeKey = $"search-{role}-{scenario.Number}-judge";
            var judged = await run.ReadLogSectionAsync<JudgePhase>(judgeKey, ct);
            if (judged is null)
            {
                var input = SearchComparisonInput.FromHuman(target);
                await run.WriteLogSectionAsync(judgeKey, new JudgePhase("Started"), ct);
                using var judgeActivity = RunnerTelemetry.Phase("judge");
                try
                {
                    var result = await judge(input, ct);
                    if (result is null || !Enum.IsDefined(result.Rating) || string.IsNullOrWhiteSpace(result.Explanation)
                        || result.Explanation.Length > 2000)
                        throw new ComparisonJudgeException("ResponseSchema");

                    judged = new JudgePhase("Completed", result.Rating, result.Explanation);
                    judgeActivity?.SetTag("judge.outcome", "success");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    judgeActivity?.SetTag("judge.outcome", "cancelled");
                    throw;
                }
                catch (Exception)
                {
                    judgeActivity?.SetTag("judge.outcome", "failure");
                    await run.WriteLogSectionAsync(judgeKey, new JudgePhase("Failed"), CancellationToken.None);
                    failures.Add(new(scenario.Number, "judge", "JudgeFailed"));
                    continue;
                }
                await run.WriteLogSectionAsync(judgeKey, judged, CancellationToken.None);
            }
            if (judged.Status != "Completed" || judged.Rating is null || string.IsNullOrWhiteSpace(judged.Explanation))
            {
                failures.Add(new(scenario.Number, "judge", "PreviousAttemptRequiresNewTestId"));
                continue;
            }

            // Publication can resume from a saved judgment without another model call.
            try
            {
                await run.PublishCaseAsync(new EvaluationEntry(DateTimeOffset.UtcNow, target.Number, target.Question,
                    target.Category, target.ScenarioType, judged.Rating, null, judged.Explanation, JudgeType.LLM,
                    target.Response, target.Input), ct);
            }
            catch (Exception error)
            {
                SearchExecutionFailureDiagnostic.Report(error, "LlmPublication");
                throw;
            }
            published++;
        }
        RunnerTelemetry.Summary(published, failures.Count);
        return new(published, failures.AsReadOnly());
    }
}
