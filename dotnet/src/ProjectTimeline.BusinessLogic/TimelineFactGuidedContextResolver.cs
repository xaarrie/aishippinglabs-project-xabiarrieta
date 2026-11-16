namespace ProjectTimeline.BusinessLogic;

internal abstract record TimelineFactGuidedContext
{
    private TimelineFactGuidedContext() { }
    internal sealed record Unavailable : TimelineFactGuidedContext;
    // Fact metadata/its quote is not a complete historical source passage catalogue.
    internal sealed record HistoricalContextRequired(TimelineFactSearchHit Fact) : TimelineFactGuidedContext;
    internal sealed record VirtualProof(TimelineFactGuidedOutputProof Proof,
        TimelineFactGuidedResponse OriginalResponse) : TimelineFactGuidedContext;
}

/// <summary>Value-only context lookup. No freshness, authorization, native admission or conversation delivery proof.</summary>
internal static class TimelineFactGuidedContextResolver
{
    internal static TimelineFactGuidedContext Resolve(TimelineFactGuidedEffectiveState state,
        TimelineFactGuidedAnchor expectedAnchor, TimelineFactGuidedReference reference,
        TimelineFactSearchHit? expectedHistorical = null)
    {
        if (!ReferenceEquals(state.Anchor, expectedAnchor)) return new TimelineFactGuidedContext.Unavailable();
        switch (reference)
        {
            case TimelineFactGuidedReference.Historical historical:
                var fact = state.Anchor.OriginalFacts.SingleOrDefault(x => x.Id == historical.Id.Value);
                if (fact is null || expectedHistorical is not null && expectedHistorical != fact)
                    return new TimelineFactGuidedContext.Unavailable();
                // Even provisionally deactivated metadata remains resolvable; an authorized persisted
                // source reader is future integration. Never invent full text from the fact's quote.
                return new TimelineFactGuidedContext.HistoricalContextRequired(fact);
            case TimelineFactGuidedReference.Virtual output when expectedHistorical is null:
                var proof = state.Catalogue.SingleOrDefault(x => x.Id == output.Id
                    && output.Id.SessionId == state.Anchor.SessionId);
                return proof is null ? new TimelineFactGuidedContext.Unavailable()
                    : new TimelineFactGuidedContext.VirtualProof(proof, state.Responses.Single(x => x.Id == proof.ResponseId));
            default:
                return new TimelineFactGuidedContext.Unavailable();
        }
    }

    internal static IReadOnlyList<TimelineFactGuidedReference> Discover(TimelineFactGuidedEffectiveState state,
        TimelineFactGuidedAnchor expectedAnchor)
    {
        if (!ReferenceEquals(state.Anchor, expectedAnchor)) throw TimelineFactGuidedValues.Invalid();
        return TimelineFactGuidedValues.Copy(state.ActiveHistory.Select(x =>
            (TimelineFactGuidedReference)new TimelineFactGuidedReference.Historical(new(x.Id)))
            .Concat(state.ActiveOutputs.Select(x => new TimelineFactGuidedReference.Virtual(x.Id))));
    }
}
