using System.Diagnostics;
using OpenTelemetry;
using ProjectTimeline.BusinessLogic;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Restricts runner activities to a small immutable vocabulary in Production.</summary>
internal sealed class LogfireRunnerPrivacyProcessor : BaseProcessor<Activity>
{
    public override void OnEnd(Activity activity)
    {
        if (activity.Source.Name != LogfireTelemetry.RunnerSourceName) return;
        var tags = activity.TagObjects.ToArray();
        foreach (var tag in tags) activity.SetTag(tag.Key, null);
        activity.DisplayName = activity.OperationName is "judge.run" or "judge.suite" or "judge.case" or "judge.phase"
            ? activity.OperationName : "judge.other";
        activity.TraceStateString = null;
        activity.SetStatus(activity.Status);
        foreach (var (key, value) in tags)
        {
            if (key == "judge.run.id" && value is string id && Guid.TryParseExact(id, "N", out _)) activity.SetTag(key, id);
            else if (key == "judge.suite" && value is string suite && suite is "extraction" or "validation" or "search" or "reconciliation" or "isolated-reconciliation" or "regeneration" or "guided-pair") activity.SetTag(key, suite);
            else if (key is "judge.case.number" or "judge.published" or "judge.failures" && value is int number && number >= 0) activity.SetTag(key, number);
            else if (key == "judge.phase" && value is string phase && phase is "capture" or "judge") activity.SetTag(key, phase);
            else if (key == "judge.outcome" && value is string outcome && outcome is "success" or "failure" or "cancelled") activity.SetTag(key, outcome);
        }
        if (activity.Events.Any(e => !SafeBudgetEvent(e)) || activity.Links.Any() || activity.Source.Tags?.Any() == true ||
            activity.Source.Version is not (null or ""))
            activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
    }

    private static bool SafeBudgetEvent(ActivityEvent e)
    {
        if (e.Name != "budget.exceeded") return false;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        TimelineFactBudgetKind? kind = null;
        string? unit = null;
        foreach (var (key, value) in e.Tags)
        {
            if (!keys.Add(key)) return false;
            if (key == "budget.kind" && value is string name && Enum.TryParse<TimelineFactBudgetKind>(name, out var parsed)
                && Enum.IsDefined(parsed) && string.Equals(parsed.ToString(), name, StringComparison.Ordinal)) { kind = parsed; continue; }
            if (key == "budget.unit" && value is string unitValue) { unit = unitValue; continue; }
            if (key is "budget.consumed" or "budget.requested" or "budget.limit" && (value is null || value is long and >= 0)) continue;
            return false;
        }
        return kind is { } known && unit == new TimelineFactBudgetDiagnostic(known, null, null, null).Unit;
    }
}
