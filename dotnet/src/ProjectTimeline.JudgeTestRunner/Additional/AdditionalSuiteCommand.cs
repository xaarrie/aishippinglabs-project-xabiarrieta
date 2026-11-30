using ProjectTimeline.Evaluation;

namespace ProjectTimeline.JudgeTestRunner.Additional;

/// <summary>Runs an additional managed suite using launch-process configuration.</summary>
public static class AdditionalSuiteCommand
{
    internal static Task<int> DispatchAsync(string[] args, TextWriter output, TextWriter error, CancellationToken ct, Func<string, string?>? environment = null)
    {
        var id = args[2];
        var root = args.Length == 5 ? args[4] : Path.Combine(Environment.CurrentDirectory, "Evaluations");
        return RunAsync(args[0], id, root, output, error, environment, ct);
    }

    /// <summary>Checks prerequisites before initializing or resuming a managed suite.</summary>
    public static async Task<int> RunAsync(string suite, string testId, string root, TextWriter output, TextWriter error,
        Func<string, string?>? environment = null, CancellationToken ct = default)
    {
        EvaluationTestRun.ValidateId(testId);
        if (suite is not ("reconciliation" or "isolated-reconciliation" or "regeneration" or "guided-pair"))
            throw new ArgumentException("Unknown additional suite.", nameof(suite));
        var key = (environment ?? Environment.GetEnvironmentVariable)("OPENAI_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            await error.WriteLineAsync("Missing launch-process API key.");
            return 2;
        }
        return await AdditionalManagedRunner.RunAsync(root, testId, suite, key, output, error, ct);
    }
}
