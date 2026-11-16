namespace ProjectTimeline.BusinessLogic;

// Potential comparison DATA only; source proof and authority must be resolved separately.
internal readonly record struct TimelineFactGuidedSemanticPair(TimelineFactGuidedViewId SourceView,
    TimelineFactGuidedOutputId Left, TimelineFactGuidedOutputId Right);

/// <summary>
/// Frozen comparison coverage for a supplied prospective view, not contradiction judgment,
/// native ownership, installed-view freshness or permission to publish/install effects.
/// </summary>
internal sealed class TimelineFactGuidedSemanticWorklist
{
    public TimelineFactGuidedViewId SourceView { get; }
    public IReadOnlyList<TimelineFactGuidedOutputId> OutputIds { get; }

    internal TimelineFactGuidedSemanticWorklist(TimelineFactGuidedEffectiveState prospectiveView)
    {
        ArgumentNullException.ThrowIfNull(prospectiveView);
        SourceView = prospectiveView.Identity;
        OutputIds = TimelineFactGuidedValues.Copy(prospectiveView.ActiveOutputs.Select(x => x.Id));
    }

    public IEnumerable<TimelineFactGuidedSemanticPair> Pairs()
    {
        // Snapshot identities only: no target, text, source or claimant filtering.
        // Yielding one value at a time keeps pair storage independent of pair count.
        for (var left = 0; left < OutputIds.Count; left++)
            for (var right = left + 1; right < OutputIds.Count; right++)
                yield return new(SourceView, OutputIds[left], OutputIds[right]);
    }
}
