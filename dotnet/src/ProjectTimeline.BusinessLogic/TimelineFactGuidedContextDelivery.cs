using System.Text.Json;

namespace ProjectTimeline.BusinessLogic;

internal abstract record TimelineFactGuidedContextReturn
{
    private TimelineFactGuidedContextReturn() { }
    internal sealed record Unavailable : TimelineFactGuidedContextReturn;
    internal sealed record HistoricalContextRequired(TimelineFactHistoricalId FactId) : TimelineFactGuidedContextReturn;
    // Payload alone is the wire value; this operation result is not a transport envelope.
    internal sealed record Prepared(TimelineFactGuidedContextPayload Payload, int SerializedBytes) : TimelineFactGuidedContextReturn;
}

// Explicit projection: no Anchor, baseline, effective view or unrelated response catalogue.
internal sealed record TimelineFactGuidedContextPayload(string Kind, Guid ReturnId,
    TimelineFactGuidedOutputId OutputId, Guid ResponseId, int BatchId, int LocalIndex,
    Guid? PreviousSuccessfulReturnId, TimelineFactGuidedVirtualProofPayload? Proof);
internal sealed record TimelineFactGuidedVirtualProofPayload(TimelineFactCandidate Addition,
    TimelineFactGuidedOutputEvidence Evidence, TimelineFactGuidedOriginalResponsePayload OriginalResponse);
internal sealed record TimelineFactGuidedOriginalResponsePayload(Guid ResponseId, int BatchId,
    JsonElement ParsedResponse, IReadOnlyList<TimelineFactGuidedCandidateId> Assignments,
    IReadOnlyList<TimelineFactGuidedOutputMapping> OutputMappings,
    IReadOnlyList<TimelineFactGuidedIntentMapping> IntentMappings);
internal sealed record TimelineFactGuidedOutputMapping(int LocalIndex, TimelineFactGuidedOutputId OutputId);
internal sealed record TimelineFactGuidedIntentMapping(int LocalIndex,
    TimelineFactGuidedContextReferencePayload Target, TimelineFactGuidedOutputId Cause);
internal sealed record TimelineFactGuidedContextReferencePayload(string Namespace, Guid Value, Guid? SessionId);

/// <summary>
/// One conversation's successful tool-result preparations, NOT provider receipt. Retained virtual/model
/// proof is neither complete source context nor semantic validation. GUIDED origins are metadata,
/// not delivery of the actual answer. Native retention and failure poisoning remain separate work.
/// </summary>
internal sealed class TimelineFactGuidedContextDelivery
{
    private readonly object _gate = new();
    private readonly TimelineFactGuidedAnchor _anchor;
    private readonly TimelineFactReviewOptions _options;
    private readonly List<TimelineFactGuidedContextPayload> _preparedReturns = [];

    internal TimelineFactGuidedContextDelivery(TimelineFactGuidedAnchor anchor, TimelineFactReviewOptions? options = null)
    {
        _anchor = anchor ?? throw new ArgumentNullException(nameof(anchor));
        _options = options ?? new();
        _options.Validate();
    }

    // A detached read-only snapshot, not a mutable receipt ledger or admission capability.
    internal IReadOnlyList<TimelineFactGuidedContextPayload> PreparedReturns
    {
        get
        {
            lock (_gate) return TimelineFactGuidedValues.Copy(_preparedReturns);
        }
    }

    internal TimelineFactGuidedContextReturn PrepareReturn(TimelineFactGuidedEffectiveState state,
        TimelineFactGuidedReference reference, TimelineFactSearchHit? expectedHistorical = null)
    {
        lock (_gate)
        {
            var resolved = TimelineFactGuidedContextResolver.Resolve(state, _anchor, reference, expectedHistorical);
            switch (resolved)
            {
                case TimelineFactGuidedContext.HistoricalContextRequired historical:
                    // No source text or historical delivery record is fabricated from metadata.
                    return new TimelineFactGuidedContextReturn.HistoricalContextRequired(new(historical.Fact.Id));
                case TimelineFactGuidedContext.VirtualProof virtualProof:
                    return PrepareVirtual(virtualProof);
                default:
                    return new TimelineFactGuidedContextReturn.Unavailable();
            }
        }
    }

    private TimelineFactGuidedContextReturn.Prepared PrepareVirtual(TimelineFactGuidedContext.VirtualProof resolved)
    {
        var original = resolved.Proof;
        // The first successful return for this exact issued output always contains its full proof.
        var earlier = _preparedReturns.FirstOrDefault(x => x.OutputId == original.Id);
        var payload = new TimelineFactGuidedContextPayload(
            earlier is null ? "RetainedVirtualModelProof" : "PreviousSuccessfulVirtualProofReturn",
            Guid.NewGuid(), original.Id, original.ResponseId, original.BatchId, original.LocalIndex,
            earlier?.ReturnId, earlier is null ? ProjectVirtualProof(resolved) : null);
        // Both default and Web serialization must finish and fit BEFORE recording any success.
        // No truncation, provider send, source mutation or effective-state installation happens here.
        var bytes = _options.RequireBytes(payload, _options.MaximumToolReplyBytes);
        var result = new TimelineFactGuidedContextReturn.Prepared(payload, bytes);
        _preparedReturns.Add(payload);
        return result;
    }

    private static TimelineFactGuidedVirtualProofPayload ProjectVirtualProof(TimelineFactGuidedContext.VirtualProof resolved)
    {
        var response = resolved.OriginalResponse;
        var source = resolved.Proof.Evidence;
        var evidence = source with
        {
            OriginalOrigins = TimelineFactGuidedValues.Copy(source.OriginalOrigins),
            ImportedOrigins = TimelineFactGuidedValues.Copy(source.ImportedOrigins),
            GuidedOrigins = TimelineFactGuidedValues.Copy(source.GuidedOrigins),
            ExistingProvenance = source.ExistingProvenance?.Clone()
        };
        var originalResponse = new TimelineFactGuidedOriginalResponsePayload(response.Id, response.BatchId,
            response.ParsedResponse.Clone(), TimelineFactGuidedValues.Copy(response.Assignments),
            TimelineFactGuidedValues.Copy(response.Outputs.Select(x => new TimelineFactGuidedOutputMapping(x.LocalIndex, x.Id))),
            TimelineFactGuidedValues.Copy(response.Intents.Select(x => new TimelineFactGuidedIntentMapping(
                x.Id.LocalIndex, ProjectReference(x.Target), x.Cause))));
        return new(resolved.Proof.Addition, evidence, originalResponse);
    }

    private static TimelineFactGuidedContextReferencePayload ProjectReference(TimelineFactGuidedReference reference)
        => reference switch
        {
            TimelineFactGuidedReference.Historical historical => new("Historical", historical.Id.Value, null),
            TimelineFactGuidedReference.Virtual output => new("Virtual", output.Id.Value, output.Id.SessionId),
            _ => throw TimelineFactGuidedValues.Invalid()
        };
}
