using System.Diagnostics;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Identifies a known budget admission counter without carrying evidence.</summary>
public enum TimelineFactBudgetKind
{
    ReviewSearchAttempts,
    ReviewReads,
    ReviewSerializedBytes,
    IsolatedSearchAttempts,
    StandaloneSearchAttempts,
    RawToolCalls,
    IsolatedOutputChars,
    ReviewExpansionBytes,
    ReviewCatalogueBytes,
    ReviewInputEstimate,
    ReviewInputLimitUnknown,
    StandaloneOutputChars,
    StandaloneDistinctFacts,
    StandaloneEvidenceUnknown
}

/// <summary>Values measured at a rejected budget admission.</summary>
public sealed record TimelineFactBudgetDiagnostic(TimelineFactBudgetKind Kind, long? Consumed, long? Requested, long? Limit)
{
    /// <summary>The fixed unit of the counter.</summary>
    public string Unit => Kind switch
    {
        TimelineFactBudgetKind.ReviewSearchAttempts or TimelineFactBudgetKind.IsolatedSearchAttempts or TimelineFactBudgetKind.StandaloneSearchAttempts => "attempts",
        TimelineFactBudgetKind.ReviewReads => "reads",
        TimelineFactBudgetKind.RawToolCalls => "calls",
        TimelineFactBudgetKind.ReviewSerializedBytes or TimelineFactBudgetKind.ReviewExpansionBytes or TimelineFactBudgetKind.ReviewCatalogueBytes => "bytes",
        TimelineFactBudgetKind.IsolatedOutputChars or TimelineFactBudgetKind.StandaloneOutputChars => "characters",
        TimelineFactBudgetKind.StandaloneDistinctFacts => "facts",
        TimelineFactBudgetKind.ReviewInputEstimate => "estimated_units",
        TimelineFactBudgetKind.ReviewInputLimitUnknown or TimelineFactBudgetKind.StandaloneEvidenceUnknown => "unknown",
        _ => throw new InvalidOperationException("Unknown budget kind.")
    };

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Exception, TimelineFactBudgetDiagnostic> ExceptionDiagnostics = new();

    internal static TimelineFactBudgetDiagnostic? For(Exception error) => ExceptionDiagnostics.TryGetValue(error, out var diagnostic) ? diagnostic : null;

    internal void Attach(Exception error) => ExceptionDiagnostics.GetValue(error, _ => this);

    internal TimelineFactBudgetExceededException Reject()
    {
        Emit();
        return new TimelineFactBudgetExceededException(this);
    }

    internal void Emit()
    {
        var tags = new ActivityTagsCollection
        {
            { "budget.kind", Kind.ToString() },
            { "budget.unit", Unit },
            { "budget.consumed", Consumed },
            { "budget.requested", Requested },
            { "budget.limit", Limit }
        };
        Activity.Current?.AddEvent(new ActivityEvent("budget.exceeded", tags: tags));
    }
}
