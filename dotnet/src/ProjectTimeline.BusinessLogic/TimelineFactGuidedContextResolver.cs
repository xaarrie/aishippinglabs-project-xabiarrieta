namespace ProjectTimeline.BusinessLogic;

/// <summary>The closed set of results from a structural context lookup.</summary>
internal abstract record TimelineFactGuidedContext
{
    /// <summary>Restricts construction to the result variants declared here.</summary>
    private TimelineFactGuidedContext() { }

    /// <summary>The reference could not be resolved against the requested anchor.</summary>
    internal sealed record Unavailable : TimelineFactGuidedContext;

    /// <summary>Historical metadata was found, but a source reader is needed for literal passages.</summary>
    /// <param name="Fact">The original fact metadata, not its complete source.</param>
    internal sealed record HistoricalContextRequired(TimelineFactSearchHit Fact) : TimelineFactGuidedContext;

    /// <summary>An issued virtual output and the response that produced it.</summary>
    /// <param name="Proof">The retained structural evidence for the output.</param>
    /// <param name="OriginalResponse">The response that issued the output.</param>
    internal sealed record VirtualProof(
        TimelineFactGuidedOutputProof Proof,
        TimelineFactGuidedResponse OriginalResponse) : TimelineFactGuidedContext;
}

/// <summary>Value-only context lookup. No freshness, authorization, native admission or conversation delivery proof.</summary>
internal static class TimelineFactGuidedContextResolver
{
    /// <summary>Resolves a typed reference against the exact anchor, optionally checking expected historical metadata.</summary>
    internal static TimelineFactGuidedContext Resolve(
        TimelineFactGuidedEffectiveState state,
        TimelineFactGuidedAnchor expectedAnchor,
        TimelineFactGuidedReference reference,
        TimelineFactSearchHit? expectedHistorical = null)
    {
        if (!ReferenceEquals(state.Anchor, expectedAnchor))
            return new TimelineFactGuidedContext.Unavailable();

        switch (reference)
        {
            case TimelineFactGuidedReference.Historical historical:
                // Use the original facts rather than active history so provisional removals do not hide metadata.
                var fact = state.Anchor.OriginalFacts.SingleOrDefault(x => x.Id == historical.Id.Value);
                if (fact is null || expectedHistorical is not null && expectedHistorical != fact)
                    return new TimelineFactGuidedContext.Unavailable();
                // Leave literal passage retrieval to a separate authorized source reader.
                return new TimelineFactGuidedContext.HistoricalContextRequired(fact);
            case TimelineFactGuidedReference.Virtual output when expectedHistorical is null:
                var proof = state.Catalogue.SingleOrDefault(x => x.Id == output.Id
                    && output.Id.SessionId == state.Anchor.SessionId);
                return proof is null
                    ? new TimelineFactGuidedContext.Unavailable()
                    : new TimelineFactGuidedContext.VirtualProof(
                        proof,
                        state.Responses.Single(x => x.Id == proof.ResponseId));
            default:
                return new TimelineFactGuidedContext.Unavailable();
        }
    }

    /// <summary>Lists active historical facts followed by active virtual outputs as typed references.</summary>
    internal static IReadOnlyList<TimelineFactGuidedReference> Discover(
        TimelineFactGuidedEffectiveState state,
        TimelineFactGuidedAnchor expectedAnchor)
    {
        if (!ReferenceEquals(state.Anchor, expectedAnchor))
            throw TimelineFactGuidedValues.Invalid();

        // Discovery uses the active view; explicit resolution can still find inactive evidence.
        return TimelineFactGuidedValues.Copy(
            state.ActiveHistory
                .Select(x => (TimelineFactGuidedReference)new TimelineFactGuidedReference.Historical(new(x.Id)))
                .Concat(state.ActiveOutputs.Select(x => new TimelineFactGuidedReference.Virtual(x.Id))));
    }
}
