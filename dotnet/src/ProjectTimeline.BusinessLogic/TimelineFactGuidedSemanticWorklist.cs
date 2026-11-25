namespace ProjectTimeline.BusinessLogic;

/// <summary>Identifies two outputs to compare without providing source proof or a judgment.</summary>
/// <param name="SourceView">The prospective view from which both outputs were selected.</param>
/// <param name="Left">The output earlier in the worklist.</param>
/// <param name="Right">The output later in the worklist.</param>
internal readonly record struct TimelineFactGuidedSemanticPair(
    TimelineFactGuidedViewId SourceView,
    TimelineFactGuidedOutputId Left,
    TimelineFactGuidedOutputId Right);

/// <summary>
/// Frozen comparison coverage for a supplied prospective view, not contradiction judgment,
/// native ownership, installed-view freshness or permission to publish/install effects.
/// </summary>
internal sealed class TimelineFactGuidedSemanticWorklist
{
    /// <summary>Gets the identity of the supplied prospective view.</summary>
    public TimelineFactGuidedViewId SourceView { get; }

    /// <summary>Gets the active output identities in view order.</summary>
    public IReadOnlyList<TimelineFactGuidedOutputId> OutputIds { get; }

    /// <summary>Snapshots the active output identities without retaining the prospective view.</summary>
    internal TimelineFactGuidedSemanticWorklist(TimelineFactGuidedEffectiveState prospectiveView)
    {
        ArgumentNullException.ThrowIfNull(prospectiveView);
        SourceView = prospectiveView.Identity;
        OutputIds = TimelineFactGuidedValues.Copy(prospectiveView.ActiveOutputs.Select(x => x.Id));
    }

    /// <summary>Enumerates each distinct pair of output positions once, in worklist order.</summary>
    public IEnumerable<TimelineFactGuidedSemanticPair> Pairs()
    {
        // Snapshot identities only: no target, text, source or claimant filtering.
        // Yielding one value at a time keeps pair storage independent of pair count.
        for (var left = 0; left < OutputIds.Count; left++)
            for (var right = left + 1; right < OutputIds.Count; right++)
                yield return new(SourceView, OutputIds[left], OutputIds[right]);
    }
}
