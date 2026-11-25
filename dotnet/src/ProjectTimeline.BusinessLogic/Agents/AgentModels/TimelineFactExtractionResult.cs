using System.Text.Json.Serialization;

namespace ProjectTimeline.BusinessLogic.Agents.AgentModels;

/// <summary>Provider output containing proposed claims and requests for missing information.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TimelineFactExtractionResult
{
    /// <summary>Proposed claims, before server admission and independent verification.</summary>
    public required List<TimelineFactExtractionClaim> Claims { get; init; }

    /// <summary>Clarification requests. Legacy responses may omit this list; no answer or suggestion field is admitted.</summary>
    public List<TimelineFactExtractionQuestion> Questions { get; init; } = [];
}

/// <summary>A provider-proposed question tied to a gap in the supplied evidence.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TimelineFactExtractionQuestion
{
    /// <summary>The provider's stable key for the question.</summary>
    public required string Key { get; init; }

    /// <summary>The proposed question text.</summary>
    public required string Text { get; init; }

    /// <summary>The proposed reason: missing information or an ambiguous reference.</summary>
    public required string Reason { get; init; }

    /// <summary>References to supplied spans locating the information gap.</summary>
    public required List<string> EvidenceIds { get; init; }
}

/// <summary>A provider-authored claim with entity metadata and a proposed supporting quotation.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TimelineFactExtractionClaim
{
    /// <summary>The statement proposed as a self-contained fact.</summary>
    public required string Claim { get; init; }

    /// <summary>The proposed normalized identifier of the entity described by the claim.</summary>
    public required string EntityKey { get; init; }

    /// <summary>The proposed category of the entity.</summary>
    public required string EntityType { get; init; }

    /// <summary>The proposed quotation, which may be approximate until verified.</summary>
    public required string SourceQuote { get; init; }
}
