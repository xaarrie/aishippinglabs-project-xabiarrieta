using System.Text.Json.Serialization;

namespace ProjectTimeline.BusinessLogic.Agents.AgentModels;

/// <summary>Transient model assessments, not calibrated probabilities or persistence authorization receipts.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TimelineFactSemanticVerificationResult
{
    /// <summary>The provider's assessments, expected to cover every candidate exactly once.</summary>
    public required List<TimelineFactSemanticAssessment> Assessments { get; init; }

    /// <summary>Proposed clarification requests. The outbound schema requires this field; legacy responses may omit it.</summary>
    public List<TimelineFactExtractionQuestion> Questions { get; init; } = [];
}

/// <summary>The batch disposition derived by the server from the assessments and questions.</summary>
public enum TimelineFactVerificationDisposition
{
    /// <summary>The batch is empty or every candidate was marked supported with no issues and no questions.</summary>
    Approved,

    /// <summary>Validated clarification requests take precedence over the candidate assessments.</summary>
    NeedsClarification,

    /// <summary>At least one assessment does not support approval and there are no clarification requests.</summary>
    Rejected
}

/// <summary>Combines the derived disposition with the model's assessment details.</summary>
/// <param name="Disposition">The server-derived batch outcome.</param>
/// <param name="Result">The assessment and clarification payload associated with the outcome.</param>
public sealed record TimelineFactVerificationOutcome(
    TimelineFactVerificationDisposition Disposition,
    TimelineFactSemanticVerificationResult Result);

/// <summary>A provider judgment about one candidate and its proposed evidence.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TimelineFactSemanticAssessment
{
    /// <summary>The zero-based index of the candidate in the input batch.</summary>
    public required int CandidateIndex { get; init; }

    /// <summary>Whether the provider judges the complete claim and its citation supported.</summary>
    public required bool Supported { get; init; }

    /// <summary>A finite provider score from zero to one; it does not determine approval.</summary>
    public required double SupportScore { get; init; }

    /// <summary>Categories of problems identified by the provider.</summary>
    public required List<TimelineFactSemanticIssue> Issues { get; init; }

    /// <summary>IDs of current source spans selected by the provider.</summary>
    public required List<string> EvidenceIds { get; init; }
}

/// <summary>The closed set of problem categories admitted in a semantic assessment.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TimelineFactSemanticIssue>))]
public enum TimelineFactSemanticIssue
{
    /// <summary>A quantity, number, or unit issue.</summary>
    Numeric,

    /// <summary>A date or deadline issue.</summary>
    Date,

    /// <summary>An actor or role issue.</summary>
    Actor,

    /// <summary>A change in whether a statement is affirmed or denied.</summary>
    Negation,

    /// <summary>A claim detail or citation not supported by the supplied evidence.</summary>
    Unsupported
}
