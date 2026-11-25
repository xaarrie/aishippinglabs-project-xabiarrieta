using System.Globalization;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.SearchFactsJudge;

public sealed record SearchManagedCommand(string Root, string? TestId, JudgeType Role,
    Guid ActorId, Guid TimelineId, Guid ProjectId, string Model, string? Prompt, int TimeoutSeconds)
{
    public static SearchManagedCommand Parse(string[] args, EvaluationDirectorySettings? settings)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (key is not ("--test-id" or "--evaluations-root" or "--judge" or "--actor-id" or "--timeline-id"
                or "--expected-project-id" or "--model" or "--prompt" or "--timeout-seconds")
                || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal)
                || !values.TryAdd(key, args[i])) throw new ArgumentException("InvalidArguments");
        }
        var role = values.GetValueOrDefault("--judge") switch
        {
            null or "llm" or "LLM" => JudgeType.LLM,
            "human" or "Human" => JudgeType.Human,
            _ => throw new ArgumentException("InvalidArguments")
        };
        Guid Id(string key) => values.TryGetValue(key, out var value)
            ? Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new ArgumentException("InvalidArguments")
            : Guid.Empty;
        var seconds = 60;
        if (values.TryGetValue("--timeout-seconds", out var raw) &&
            (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds is < 1 or > 600))
            throw new ArgumentException("InvalidArguments");
        var root = values.GetValueOrDefault("--evaluations-root") ?? "Evaluations";
        return new(Path.GetFullPath(root), values.GetValueOrDefault("--test-id"), role,
            Id("--actor-id"), Id("--timeline-id"), Id("--expected-project-id"),
            values.GetValueOrDefault("--model") ?? SearchResponseJudge.DefaultModel,
            values.TryGetValue("--prompt", out var prompt) ? Path.GetFullPath(prompt) : null, seconds);
    }
}
