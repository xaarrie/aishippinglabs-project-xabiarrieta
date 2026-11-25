using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;

namespace ProjectTimeline.SearchFactsJudge;

/// <summary>Pairs a validated judge input with the source entry used for publication.</summary>
/// <param name="Human">Original captured entry for the Human role.</param>
/// <param name="Input">Evidence-only input to the judge.</param>
public sealed record SearchComparisonCase(EvaluationEntry Human, SearchComparisonInput Input);

/// <summary>Holds the admitted comparison cases and publication version.</summary>
/// <param name="Path">Canonical comparison file path.</param>
/// <param name="Version">Snapshot version required for replacement.</param>
/// <param name="Cases">Validated Human cases from that snapshot.</param>
public sealed record SearchComparisonBatch(string Path, string Version, IReadOnlyList<SearchComparisonCase> Cases);

/// <summary>Reports a row failure without including provider exception details.</summary>
/// <param name="Number">Scenario number.</param>
/// <param name="ReasonCode">Code describing the failure.</param>
public sealed record SearchComparisonFailure(int Number, string ReasonCode);

/// <summary>Summarizes a completed comparison publication.</summary>
/// <param name="Attempted">Number of admitted cases processed.</param>
/// <param name="Published">Number of LLM entries written.</param>
/// <param name="Failures">Cases that produced no judgment.</param>
/// <param name="Version">Store version after replacement.</param>
public sealed record SearchComparisonResult(
    int Attempted,
    int Published,
    IReadOnlyList<SearchComparisonFailure> Failures,
    string Version)
{
    /// <summary>Returns zero for no row failures or two if any row failed.</summary>
    public int ExitCode => Failures.Count == 0 ? 0 : 2;
}

/// <summary>Judges captured answers and replaces only the LLM entries in the comparison store.</summary>
public static class SearchComparisonRunner
{
    /// <summary>Exactly one snapshot; every Human response is admitted before key/client creation.</summary>
    public static async Task<SearchComparisonBatch> PrepareAsync(string path, CancellationToken ct = default)
    {
        path = System.IO.Path.GetFullPath(path);
        EvaluationTestRun.RejectLegacyDestination(path);
        if (!path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)
            || Directory.Exists(path + ".lock"))
            throw new ArgumentException("Invalid comparison file.");

        // Check both the file and lock path, including their ancestors.
        foreach (var candidate in new[] { path, path + ".lock" })
            for (var current = candidate; current is not null; current = System.IO.Path.GetDirectoryName(current))
                if (System.IO.Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("Linked comparison paths are not supported.");

        var snapshot = await new EvaluationFileStore(path).ReadAsync(ct);
        var cases = snapshot.Entries
            .Where(e => e.JudgeType == JudgeType.Human)
            .Select(e => new SearchComparisonCase(e, SearchComparisonInput.FromHuman(e)))
            .ToArray();
        return new(path, snapshot.Version, Array.AsReadOnly(cases));
    }

    /// <summary>Validates a comparison snapshot before running the supplied judge.</summary>
    public static async Task<SearchComparisonResult> RunAsync(
        string path,
        Func<SearchComparisonInput, CancellationToken, Task<ComparisonJudgment>> judge,
        CancellationToken ct = default) =>
        await RunAsync(await PrepareAsync(path, ct), judge, ct);

    /// <summary>Judges an admitted batch and publishes successes against its original version.</summary>
    public static async Task<SearchComparisonResult> RunAsync(
        SearchComparisonBatch batch,
        Func<SearchComparisonInput, CancellationToken, Task<ComparisonJudgment>> judge,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(judge);
        EvaluationTestRun.RejectLegacyDestination(batch.Path);
        var entries = new List<EvaluationEntry>();
        var failures = new List<SearchComparisonFailure>();
        foreach (var row in batch.Cases)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var judgment = await judge(row.Input, ct);
                // The fake/injected seam is held to the same closed response contract as the SDK adapter.
                if (judgment is null || !Enum.IsDefined(judgment.Rating) || string.IsNullOrWhiteSpace(judgment.Explanation)
                    || judgment.Explanation.Length > 2000)
                    throw new ComparisonJudgeException("ResponseSchema");

                ct.ThrowIfCancellationRequested();
                var human = row.Human;
                entries.Add(new(DateTimeOffset.UtcNow, human.Number, human.Question, human.Category, human.ScenarioType,
                    judgment.Rating, null, judgment.Explanation, JudgeType.LLM, human.Response, human.Input));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (ComparisonJudgeException error)
            {
                failures.Add(new(row.Human.Number, error.ReasonCode));
            }
            catch (OperationCanceledException)
            {
                failures.Add(new(row.Human.Number, "Timeout"));
            }
            catch (Exception)
            {
                failures.Add(new(row.Human.Number, "ProviderFailure"));
            }
        }

        ct.ThrowIfCancellationRequested();
        // No re-read/rebase/retry: stale publication fails the whole attempt, retaining both old roles.
        var saved = await new EvaluationFileStore(batch.Path).ReplaceJudgeEntriesAsync(JudgeType.LLM, entries, batch.Version, ct);
        return new(batch.Cases.Count, entries.Count, failures.AsReadOnly(), saved.Version);
    }
}
