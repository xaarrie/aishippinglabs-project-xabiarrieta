using System.Text.Json.Serialization;

namespace ProjectTimeline.BusinessLogic.Agents.AgentModels;

/// <summary>
/// Unadmitted provider-authored values. Construction/deserialization proves neither evidence
/// membership, delivery, contradiction, installed state nor permission to publish anything.
/// IDs are supplied references, never identities derived from text or local array positions.
/// </summary>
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
internal sealed record TimelineFactGuidedWireTarget(
    string Namespace,
    Guid? FactId,
    string? SourceFingerprint,
    Guid? SessionId,
    Guid? OutputId);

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
    // Keep the original six-value deconstruction API as well as the optional Historical root.
    public void Deconstruct(out string ns, out TimelineFactGuidedWireSource? source,
        out TimelineFactGuidedAnswerReference? guided, out int start, out int length, out string quote)
        => (ns, source, guided, start, length, quote) = (Namespace, Source, Guided, Start, Length, Quote);
}

/// <summary>
/// Actual retained historical delivery root plus exact opaque passage, never extraction lineage.
/// No field assertion: authentic passage metadata/authority is a later admission concern.
/// </summary>
internal sealed record TimelineFactGuidedWireHistoricalSource(Guid ReturnId, string PassageId);

/// <summary>
/// Preserve the exact original passage/answer reference, including imported attribution.
/// CandidateId identifies the carrying extraction candidate, not an inferred output identity.
/// AnswerReference is the original opaque reference; it is not a GUIDED answer reference.
/// </summary>
internal sealed record TimelineFactGuidedWireSource(
    TimelineFactGuidedCandidateId CandidateId,
    string SourceFingerprint,
    string PassageId,
    string Field,
    string? AnswerReference);

internal sealed record TimelineFactGuidedWireInvalidation(
    TimelineFactGuidedWireTarget Target,
    string Reason,
    int InvalidatingAdditionIndex);

internal sealed record TimelineFactGuidedWireQuestion(
    string Question,
    string Reason);

/// <summary>
/// Assessment claims and explanations are model judgments, not independently established facts.
/// Target/cause must match an invalidation, and replacement literals that exact addition.
/// TargetOrigins retain the model's evidence references without asserting source membership.
/// </summary>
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
