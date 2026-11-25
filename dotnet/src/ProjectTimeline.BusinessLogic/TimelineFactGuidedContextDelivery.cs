using System.Text.Json;

namespace ProjectTimeline.BusinessLogic;

/// <summary>The closed set of results from preparing one context lookup.</summary>
internal abstract record TimelineFactGuidedContextReturn
{
    /// <summary>Restricts construction to the result variants declared here.</summary>
    private TimelineFactGuidedContextReturn() { }

    /// <summary>No context can be prepared for the supplied reference.</summary>
    internal sealed record Unavailable : TimelineFactGuidedContextReturn;

    /// <summary>The historical fact needs separate source passage preparation.</summary>
    /// <param name="FactId">The historical fact that requires source context.</param>
    internal sealed record HistoricalContextRequired(TimelineFactHistoricalId FactId) : TimelineFactGuidedContextReturn;

    /// <summary>A successful preparation; only the payload is the wire value.</summary>
    /// <param name="Payload">The virtual context or reference to an earlier preparation.</param>
    /// <param name="SerializedBytes">The measured payload size in UTF-8 bytes.</param>
    internal sealed record Prepared(
        TimelineFactGuidedContextPayload Payload,
        int SerializedBytes) : TimelineFactGuidedContextReturn;
}

/// <summary>Wire projection for one virtual output, without the anchor or effective view.</summary>
/// <param name="Kind">Distinguishes full proof from a reference to a previous preparation.</param>
/// <param name="ReturnId">The identity of this preparation.</param>
/// <param name="OutputId">The issued virtual output.</param>
/// <param name="ResponseId">The response that produced the output.</param>
/// <param name="BatchId">The producing response's batch identifier.</param>
/// <param name="LocalIndex">The addition index within that response.</param>
/// <param name="PreviousSuccessfulReturnId">The first successful preparation for this output, when repeated.</param>
/// <param name="Proof">The full structural proof, present on the first preparation.</param>
internal sealed record TimelineFactGuidedContextPayload(
    string Kind,
    Guid ReturnId,
    TimelineFactGuidedOutputId OutputId,
    Guid ResponseId,
    int BatchId,
    int LocalIndex,
    Guid? PreviousSuccessfulReturnId,
    TimelineFactGuidedVirtualProofPayload? Proof);

/// <summary>The output, its evidence and the response that issued it.</summary>
/// <param name="Addition">The model's proposed addition.</param>
/// <param name="Evidence">The retained origin metadata for the addition.</param>
/// <param name="OriginalResponse">The producing response alone, not the full response catalogue.</param>
internal sealed record TimelineFactGuidedVirtualProofPayload(
    TimelineFactCandidate Addition,
    TimelineFactGuidedOutputEvidence Evidence,
    TimelineFactGuidedOriginalResponsePayload OriginalResponse);

/// <summary>The parsed response and its response-local identity mappings.</summary>
/// <param name="ResponseId">The server-issued response identity.</param>
/// <param name="BatchId">The response's batch identifier.</param>
/// <param name="ParsedResponse">The retained parsed response values.</param>
/// <param name="Assignments">The durable candidates assigned to the response.</param>
/// <param name="OutputMappings">Mappings from addition indices to issued output identities.</param>
/// <param name="IntentMappings">Mappings from invalidation indices to typed targets and causes.</param>
internal sealed record TimelineFactGuidedOriginalResponsePayload(
    Guid ResponseId,
    int BatchId,
    JsonElement ParsedResponse,
    IReadOnlyList<TimelineFactGuidedCandidateId> Assignments,
    IReadOnlyList<TimelineFactGuidedOutputMapping> OutputMappings,
    IReadOnlyList<TimelineFactGuidedIntentMapping> IntentMappings);

/// <summary>Links a response-local addition to its issued virtual identity.</summary>
/// <param name="LocalIndex">The addition index within the response.</param>
/// <param name="OutputId">The issued output identity.</param>
internal sealed record TimelineFactGuidedOutputMapping(int LocalIndex, TimelineFactGuidedOutputId OutputId);

/// <summary>Links a response-local invalidation to its target and proposed cause.</summary>
/// <param name="LocalIndex">The invalidation index within the response.</param>
/// <param name="Target">The wire projection of the typed invalidation target.</param>
/// <param name="Cause">The issued output proposed as the cause.</param>
internal sealed record TimelineFactGuidedIntentMapping(
    int LocalIndex,
    TimelineFactGuidedContextReferencePayload Target,
    TimelineFactGuidedOutputId Cause);

/// <summary>The wire identity of a historical fact or virtual output.</summary>
/// <param name="Namespace">The target namespace discriminator.</param>
/// <param name="Value">The fact or output identifier in that namespace.</param>
/// <param name="SessionId">The issuing session for a virtual output; otherwise null.</param>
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

    /// <summary>Binds a conversation's context preparation to its anchor and byte limits.</summary>
    internal TimelineFactGuidedContextDelivery(TimelineFactGuidedAnchor anchor, TimelineFactReviewOptions? options = null)
    {
        _anchor = anchor ?? throw new ArgumentNullException(nameof(anchor));
        _options = options ?? new();
        _options.Validate();
    }

    /// <summary>Gets a detached snapshot of successful preparations, not receipts or admission authority.</summary>
    internal IReadOnlyList<TimelineFactGuidedContextPayload> PreparedReturns
    {
        get
        {
            lock (_gate)
                return TimelineFactGuidedValues.Copy(_preparedReturns);
        }
    }

    /// <summary>Resolves a reference and prepares virtual proof, or indicates why it cannot do so.</summary>
    internal TimelineFactGuidedContextReturn PrepareReturn(
        TimelineFactGuidedEffectiveState state,
        TimelineFactGuidedReference reference,
        TimelineFactSearchHit? expectedHistorical = null)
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

    /// <summary>Records a size-checked virtual proof or a reference to its first successful preparation.</summary>
    private TimelineFactGuidedContextReturn.Prepared PrepareVirtual(TimelineFactGuidedContext.VirtualProof resolved)
    {
        var original = resolved.Proof;
        // The first successful return for this exact issued output always contains its full proof.
        var earlier = _preparedReturns.FirstOrDefault(x => x.OutputId == original.Id);
        var payload = new TimelineFactGuidedContextPayload(
            earlier is null ? "RetainedVirtualModelProof" : "PreviousSuccessfulVirtualProofReturn",
            Guid.NewGuid(),
            original.Id,
            original.ResponseId,
            original.BatchId,
            original.LocalIndex,
            earlier?.ReturnId,
            earlier is null ? ProjectVirtualProof(resolved) : null);
        // Both default and Web serialization must finish and fit BEFORE recording any success.
        // No truncation, provider send, source mutation or effective-state installation happens here.
        var bytes = _options.RequireBytes(payload, _options.MaximumToolReplyBytes);
        var result = new TimelineFactGuidedContextReturn.Prepared(payload, bytes);
        _preparedReturns.Add(payload);
        return result;
    }

    /// <summary>Copies the retained evidence and projects only the producing response's mappings.</summary>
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
        // Include response-local links so a caller can match parsed additions and invalidations to issued IDs.
        var originalResponse = new TimelineFactGuidedOriginalResponsePayload(
            response.Id,
            response.BatchId,
            response.ParsedResponse.Clone(),
            TimelineFactGuidedValues.Copy(response.Assignments),
            TimelineFactGuidedValues.Copy(response.Outputs.Select(x => new TimelineFactGuidedOutputMapping(x.LocalIndex, x.Id))),
            TimelineFactGuidedValues.Copy(response.Intents.Select(x => new TimelineFactGuidedIntentMapping(
                x.Id.LocalIndex,
                ProjectReference(x.Target),
                x.Cause))));
        return new(resolved.Proof.Addition, evidence, originalResponse);
    }

    /// <summary>Projects a typed reference without dropping the namespace or virtual session identity.</summary>
    private static TimelineFactGuidedContextReferencePayload ProjectReference(TimelineFactGuidedReference reference)
        => reference switch
        {
            TimelineFactGuidedReference.Historical historical => new("Historical", historical.Id.Value, null),
            TimelineFactGuidedReference.Virtual output => new("Virtual", output.Id.Value, output.Id.SessionId),
            _ => throw TimelineFactGuidedValues.Invalid()
        };
}
