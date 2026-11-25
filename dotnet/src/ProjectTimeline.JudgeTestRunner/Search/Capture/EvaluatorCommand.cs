using ProjectTimeline.Evaluation;

namespace ProjectTimeline.SearchFactsEvaluator;

/// <summary>Options for legacy search capture, scope inspection, or scope listing.</summary>
/// <param name="Input">Scenario CSV path, when supplied.</param>
/// <param name="Output">New adjacent JSONL path, when supplied.</param>
/// <param name="ActorId">Actor whose permissions apply to search.</param>
/// <param name="TimelineId">Timeline to search.</param>
/// <param name="ExpectedProjectId">Project the timeline must belong to.</param>
/// <param name="Preflight">Whether to inspect the scope without capturing answers.</param>
/// <param name="ListScopes">Whether to list candidate scopes instead of using one.</param>
public sealed record EvaluatorCommand(
    string? Input,
    string? Output,
    Guid ActorId,
    Guid TimelineId,
    Guid ExpectedProjectId,
    bool Preflight,
    bool ListScopes)
{
    /// <summary>Optional canonical destination for a Human comparison batch.</summary>
    public string? ComparisonOutput { get; init; }

    /// <summary>Help text for legacy capture and its managed alternative.</summary>
    public const string Usage = "JudgeTestRunner search-evaluate --list-scopes | --input <csv> --actor-id <guid> --timeline-id <guid> --expected-project-id <guid> --output <new-adjacent.jsonl> [--comparison-output <canonical.jsonl>] [--preflight]\nFor managed test-ID capture, use JudgeTestRunner search-judge --judge human; see its --help.";

    /// <summary>Validates capture flags and resolves paths before backend access.</summary>
    public static EvaluatorCommand Parse(string[] args, EvaluationDirectorySettings? settings = null)
    {
        // Listing is a standalone mode and does not require a single actor or timeline.
        if (args is ["--list-scopes"])
            return new(null, null, Guid.Empty, Guid.Empty, Guid.Empty, false, true);

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var preflight = false;
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (key == "--preflight" && !preflight)
            {
                preflight = true;
                continue;
            }

            if (key is not ("--input" or "--output" or "--actor-id" or "--timeline-id" or "--expected-project-id" or "--comparison-output")
                || ++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(args[i]) || !values.TryAdd(key, args[i]))
                throw new ArgumentException(Usage);
        }

        // Every capture flag read through this helper must have been supplied.
        string Required(string key) => values.GetValueOrDefault(key) ?? throw new ArgumentException(Usage);

        // Reject empty GUIDs before scope inspection, just like malformed IDs.
        Guid Id(string key) => Guid.TryParse(Required(key), out var id) && id != Guid.Empty ? id : throw new ArgumentException(Usage);

        return new(
            Path.GetFullPath(Required("--input")),
            Path.GetFullPath(Required("--output")),
            Id("--actor-id"),
            Id("--timeline-id"),
            Id("--expected-project-id"),
            preflight,
            false)
        {
            ComparisonOutput = values.TryGetValue("--comparison-output", out var comparison)
                ? settings?.ResolveCanonicalPath(comparison) ?? Path.GetFullPath(comparison)
                : null
        };
    }
}
