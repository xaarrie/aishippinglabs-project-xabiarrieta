using System.Text.Json.Serialization;

namespace ProjectTimeline.BusinessLogic.Agents.AgentModels;

/// <summary>
/// Unadmitted provider-authored values. Construction/deserialization proves neither evidence
/// membership, delivery, contradiction, installed state nor permission to publish anything.
/// IDs are supplied references, never identities derived from text or local array positions.
/// </summary>
/// <param name="Additions">Proposed claims with their supplied evidence origins.</param>
/// <param name="Invalidations">Proposed removals referencing their actual cause in the additions list.</param>
/// <param name="Questions">The model's clarification requests.</param>
/// <param name="InvalidationAssessments">The model's assessment of each target and replacement pair.</param>
internal sealed record TimelineFactGuidedReviewResult(
    IReadOnlyList<TimelineFactGuidedWireAddition> Additions,
    IReadOnlyList<TimelineFactGuidedWireInvalidation> Invalidations,
    IReadOnlyList<TimelineFactGuidedWireQuestion> Questions,
    IReadOnlyList<TimelineFactGuidedWireAssessment> InvalidationAssessments);

/// <summary>
/// Historical: FactId + SourceFingerprint, null SessionId/OutputId.
/// Virtual: SessionId + OutputId, null FactId/SourceFingerprint. A virtual output is not a
/// persisted fact and must never acquire a manufactured historical fingerprint.
/// </summary>
/// <param name="Namespace">The discriminator for a historical fact or a virtual output.</param>
/// <param name="FactId">The historical fact ID.</param>
/// <param name="SourceFingerprint">The historical fact's source fingerprint.</param>
/// <param name="SessionId">The session owning the virtual output.</param>
/// <param name="OutputId">The virtual output ID.</param>
internal sealed record TimelineFactGuidedWireTarget(
    string Namespace,
    Guid? FactId,
    string? SourceFingerprint,
    Guid? SessionId,
    Guid? OutputId);

/// <summary>A proposed addition and the provider's references to its support.</summary>
/// <param name="Text">The proposed claim.</param>
/// <param name="EntityKey">The proposed entity identifier.</param>
/// <param name="EntityType">The proposed entity category.</param>
/// <param name="SourceQuote">The proposed literal support.</param>
/// <param name="Origins">The model's ordered origin references.</param>
internal sealed record TimelineFactGuidedWireAddition(
    string Text,
    string EntityKey,
    string EntityType,
    string SourceQuote,
    IReadOnlyList<TimelineFactGuidedWireOrigin> Origins);

/// <summary>
/// Current/Original/Imported use Source and null Guided; GUIDED uses Guided and null Source.
/// Historical uses HistoricalSource and null Source/Guided; other variants omit HistoricalSource.
/// Start/Length are ordinal UTF-16 units in the referenced original, not normalized offsets.
/// Structural checking cannot locate Quote or check a boundary in unavailable source text.
/// Order and repeated evidence references are intentional and must survive parsing.
/// </summary>
/// <param name="Namespace">The discriminator that determines which source reference is valid.</param>
/// <param name="Source">The source passage reference for current, original, or imported evidence.</param>
/// <param name="Guided">The reference for an actual guided answer.</param>
/// <param name="Start">The starting UTF-16 offset in the referenced original.</param>
/// <param name="Length">The length of the selected text in UTF-16 units.</param>
/// <param name="Quote">The literal text claimed for the selected range.</param>
/// <param name="HistoricalSource">The retained historical delivery reference, for historical evidence only.</param>
[JsonConverter(typeof(TimelineFactGuidedWireOriginConverter))]
internal sealed record TimelineFactGuidedWireOrigin(
    string Namespace,
    TimelineFactGuidedWireSource? Source,
    TimelineFactGuidedAnswerReference? Guided,
    int Start,
    int Length,
    string Quote,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    TimelineFactGuidedWireHistoricalSource? HistoricalSource = null)
{
    /// <summary>Deconstructs the original six fields without including the optional historical reference.</summary>
    public void Deconstruct(
        out string ns,
        out TimelineFactGuidedWireSource? source,
        out TimelineFactGuidedAnswerReference? guided,
        out int start,
        out int length,
        out string quote)
        => (ns, source, guided, start, length, quote) = (Namespace, Source, Guided, Start, Length, Quote);
}

/// <summary>
/// Actual retained historical delivery root plus exact opaque passage, never extraction lineage.
/// No field assertion: authentic passage metadata/authority is a later admission concern.
/// </summary>
/// <param name="ReturnId">The retained delivery's identifier.</param>
/// <param name="PassageId">The exact opaque identifier of the passage in that delivery.</param>
internal sealed record TimelineFactGuidedWireHistoricalSource(Guid ReturnId, string PassageId);

/// <summary>
/// Preserve the exact original passage/answer reference, including imported attribution.
/// CandidateId identifies the carrying extraction candidate, not an inferred output identity.
/// AnswerReference is the original opaque reference; it is not a GUIDED answer reference.
/// </summary>
/// <param name="CandidateId">The extraction candidate carrying the source.</param>
/// <param name="SourceFingerprint">The fingerprint of the referenced original source.</param>
/// <param name="PassageId">The exact source passage identifier.</param>
/// <param name="Field">The field to which the supplied offsets refer.</param>
/// <param name="AnswerReference">The original opaque answer reference, when present.</param>
internal sealed record TimelineFactGuidedWireSource(
    TimelineFactGuidedCandidateId CandidateId,
    string SourceFingerprint,
    string PassageId,
    string Field,
    string? AnswerReference);

/// <summary>A proposed invalidation tied to a specific replacement in the same reply.</summary>
/// <param name="Target">The historical fact or virtual output proposed for invalidation.</param>
/// <param name="Reason">The model's explanation for invalidation.</param>
/// <param name="InvalidatingAdditionIndex">The zero-based index of the addition causing the invalidation.</param>
internal sealed record TimelineFactGuidedWireInvalidation(
    TimelineFactGuidedWireTarget Target,
    string Reason,
    int InvalidatingAdditionIndex);

/// <summary>A clarification request proposed by the provider.</summary>
/// <param name="Question">The question as written by the provider.</param>
/// <param name="Reason">The provider's explanation of the ambiguity.</param>
internal sealed record TimelineFactGuidedWireQuestion(
    string Question,
    string Reason);

/// <summary>
/// Assessment claims and explanations are model judgments, not independently established facts.
/// Target/cause must match an invalidation, and replacement literals that exact addition.
/// TargetOrigins retain the model's evidence references without asserting source membership.
/// </summary>
/// <param name="Target">The invalidation's exact target reference.</param>
/// <param name="InvalidatingAdditionIndex">The invalidation's zero-based replacement index.</param>
/// <param name="TargetClaim">The claim attributed to the existing target.</param>
/// <param name="TargetQuote">The quote attributed to the existing target.</param>
/// <param name="TargetOrigins">The model's references for the existing claim.</param>
/// <param name="ReplacementClaim">The proposed replacement claim.</param>
/// <param name="ReplacementQuote">The proposed replacement's literal quote.</param>
/// <param name="Relationship">The relationship asserted by the model.</param>
/// <param name="SameScope">Whether the model judges the claims to share scope.</param>
/// <param name="SharedScope">The model's description of the common scope.</param>
/// <param name="Explanation">The model's explanation of the asserted relationship.</param>
internal sealed record TimelineFactGuidedWireAssessment(
    TimelineFactGuidedWireTarget Target,
    int InvalidatingAdditionIndex,
    string TargetClaim,
    string TargetQuote,
    IReadOnlyList<TimelineFactGuidedWireOrigin> TargetOrigins,
    string ReplacementClaim,
    string ReplacementQuote,
    string Relationship,
    bool SameScope,
    string SharedScope,
    string Explanation);
