namespace ProjectTimeline.BusinessLogic;

/// <summary>Signals a terminal budget violation without carrying source evidence.</summary>
public sealed class TimelineFactBudgetExceededException : TimelineFactProviderException
{
    /// <summary>Measured rejection details, or null when the source is unknown.</summary>
    public TimelineFactBudgetDiagnostic? Diagnostic { get; }

    /// <summary>Preserves compatibility for callers without a measured cause.</summary>
    public TimelineFactBudgetExceededException() : base("BudgetExceeded") { }

    internal TimelineFactBudgetExceededException(TimelineFactBudgetDiagnostic? diagnostic) : base("BudgetExceeded")
        => Diagnostic = diagnostic;
}
