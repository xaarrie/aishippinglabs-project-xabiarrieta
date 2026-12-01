using System.Diagnostics;

namespace ProjectTimeline.SearchFactsJudge;

/// <summary>Closed-vocabulary failure evidence, independent of transactional evaluation storage.</summary>
public sealed record SearchExecutionFailureDiagnostic
{
    public const string EventName = "search.execution.failure";
    public string Category { get; }
    public string Phase { get; }
    public string Operation { get; }
    public int? NativeCode { get; }

    private SearchExecutionFailureDiagnostic(string category, string phase, string operation, int? nativeCode)
        => (Category, Phase, Operation, NativeCode) = (category, phase, operation, nativeCode);

    private static bool ValidPhase(string value) => value is "Unknown" or "HumanPublication" or "LlmPublication";
    private static bool ValidOperation(string value) => value is "Unknown" or "CreateTemporary" or "WriteTemporary" or "FlushTemporary" or "AtomicReplace";

    /// <summary>Best-effort telemetry; never changes the original exception, console, or storage.</summary>
    public static void Report(Exception exception, string phase = "Unknown")
    {
        try
        {
            if (exception is OperationCanceledException) return;
            var category = exception is UnauthorizedAccessException ? "AccessDenied" : exception is IOException ? "IO" : "Other";
            var operation = "Unknown";
            if (category != "Other")
            {
                try
                {
                    if (exception.Data["Operation"] is string value && ValidOperation(value)) operation = value;
                }
                catch { /* Arbitrary exception metadata is not a trusted diagnostic source. */ }
            }
            var tags = new ActivityTagsCollection
            {
                ["failure.category"] = category,
                ["failure.phase"] = ValidPhase(phase) ? phase : "Unknown",
                ["failure.operation"] = operation
            };
            if (category != "Other") tags["failure.native_code"] = exception.HResult & 0xffff;
            Activity.Current?.AddEvent(new ActivityEvent(EventName, tags: tags));
        }
        catch { /* Diagnostic availability cannot replace the primary failure. */ }
    }

    /// <summary>Reads only validated events; unknown fields, duplicates and invalid values are rejected.</summary>
    public static SearchExecutionFailureDiagnostic? Read(ActivityEvent item)
    {
        try
        {
            if (item.Name != EventName) return null;
            var values = new Dictionary<string, object?>();
            foreach (var tag in item.Tags)
            {
                if (tag.Key is not ("failure.category" or "failure.phase" or "failure.operation" or "failure.native_code")
                    || !values.TryAdd(tag.Key, tag.Value)) return null;
            }
            if (!values.TryGetValue("failure.category", out var c) || c is not string category
                || category is not ("IO" or "AccessDenied" or "Other")
                || !values.TryGetValue("failure.phase", out var p) || p is not string phase || !ValidPhase(phase)
                || !values.TryGetValue("failure.operation", out var o) || o is not string operation || !ValidOperation(operation)) return null;
            int? code = null;
            if (values.TryGetValue("failure.native_code", out var n))
            {
                if (category == "Other" || n is not int number || number is < 0 or > 65535) return null;
                code = number;
            }
            if (category != "Other" && code is null) return null;
            return new(category, phase, operation, code);
        }
        catch { return null; }
    }

    /// <summary>Collects suite or case events without allowing a failing observer to affect execution.</summary>
    public static void Observe(Activity activity, Action<SearchExecutionFailureDiagnostic> sink)
    {
        try
        {
            foreach (var item in activity.Events)
                if (Read(item) is { } diagnostic)
                    try { sink(diagnostic); } catch { /* Observer failure is secondary. */ }
        }
        catch { /* Listener diagnostics are optional. */ }
    }
}
