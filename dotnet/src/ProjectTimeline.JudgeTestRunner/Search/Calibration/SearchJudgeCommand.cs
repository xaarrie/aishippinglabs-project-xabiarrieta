using System.Globalization;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.SearchFactsJudge;

/// <summary>Options for either legacy search judging mode.</summary>
/// <param name="Input">Source JSONL path for calibration.</param>
/// <param name="Labels">Annotation CSV path for calibration.</param>
/// <param name="Output">New report directory for calibration.</param>
/// <param name="Model">Model used for judging.</param>
/// <param name="Prompt">Rubric path; empty selects the built-in comparison rubric in comparison mode.</param>
/// <param name="ExpectedSha256">Optional expected fingerprint of the calibration dataset.</param>
/// <param name="TimeoutSeconds">Timeout per judgment in seconds.</param>
public sealed record SearchJudgeCommand(
    string Input,
    string Labels,
    string Output,
    string Model,
    string Prompt,
    string? ExpectedSha256,
    int TimeoutSeconds)
{
    /// <summary>Canonical JSONL path when running the legacy comparison mode.</summary>
    public string? Comparison { get; init; }

    /// <summary>Help text for managed and legacy search judging.</summary>
    public const string Usage = """
        JudgeTestRunner search-judge [--test-id <id>] [--evaluations-root <directory>] [--judge human|llm]
          --actor-id <guid> --timeline-id <guid> --expected-project-id <guid>
          [--model <id>] [--prompt <rubric.md>] [--timeout-seconds <1..600>]
        Managed mode prompts for test ID when omitted. Default role is llm; human captures unrated answers.
        The root defaults to ./Evaluations. Missing search responses
        require an authorized read-only database connection and OPENAI_API_KEY in the launching process.
        Completed/previously attempted paid phases are not replayed.
        New runs: run.log.json is a manifest; state records are under .run-state/.
        ReadLogSnapshotAsync reads logical state; legacy v1 keeps its mutable run.log.json.
        Legacy calibration (explicit):
        JudgeTestRunner search-judge --input <source.jsonl> --output <new-directory>
          [--labels <annotations.csv>] [--model <id>] [--prompt <rubric.md>]
          [--expected-sha256 <dataset-sha256>] [--timeout-seconds <1..600>]
        JudgeTestRunner search-judge --comparison <canonical.jsonl> [--model <id>] [--prompt <rubric.md>]
          [--timeout-seconds <1..600>]
        Legacy comparison mode judges all captured Human answers (including unrated), replacing only LLM.
        It cannot be combined with --input, --labels, --output or --expected-sha256.
        JudgeTestRunner search-judge --help
        Defaults: gpt-5.6-luna; 60 seconds per row. Legacy: sibling .labels.csv and copied Prompts/SearchResponseJudge.md.
        Legacy comparison: built-in captured-search rubric, or explicit --prompt; no answer generation/database access.
        Uses only launching-process OPENAI_API_KEY. Results are calibration, not held-out evaluation.
        """;

    /// <summary>Validates legacy flags and resolves mode-specific paths and defaults.</summary>
    public static SearchJudgeCommand Parse(string[] args, EvaluationDirectorySettings? settings = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (key is not ("--input" or "--labels" or "--output" or "--model" or "--prompt" or "--expected-sha256" or "--timeout-seconds" or "--comparison")
                || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal)
                || !values.TryAdd(key, args[i]))
                throw new ArgumentException("InvalidArguments");
        }

        // Require calibration-only paths when building the calibration command.
        string Required(string key) => values.GetValueOrDefault(key) ?? throw new ArgumentException("InvalidArguments");

        var comparison = values.GetValueOrDefault("--comparison");
        if (comparison is not null && new[] { "--input", "--labels", "--output", "--expected-sha256" }.Any(values.ContainsKey))
            throw new ArgumentException("InvalidArguments");
        var input = comparison is null ? Path.GetFullPath(Required("--input")) : "";
        var sha = values.GetValueOrDefault("--expected-sha256");
        if (sha is not null && (sha.Length != 64 || sha.Any(c => !char.IsAsciiHexDigit(c))))
            throw new ArgumentException("InvalidArguments");

        var seconds = 60;
        if (values.TryGetValue("--timeout-seconds", out var raw)
            && (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds is < 1 or > 600))
            throw new ArgumentException("InvalidArguments");

        return new(
            input,
            comparison is null ? Path.GetFullPath(values.GetValueOrDefault("--labels") ?? Path.ChangeExtension(input, ".labels.csv")) : "",
            comparison is null ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(Required("--output"))) : "",
            values.GetValueOrDefault("--model") ?? SearchResponseJudge.DefaultModel,
            values.TryGetValue("--prompt", out var prompt) ? Path.GetFullPath(prompt)
                : comparison is null ? Path.Combine(AppContext.BaseDirectory, "Prompts", "SearchResponseJudge.md") : "",
            sha?.ToLowerInvariant(),
            seconds)
        {
            Comparison = comparison is null ? null : settings?.ResolveCanonicalPath(comparison) ?? Path.GetFullPath(comparison)
        };
    }
}
