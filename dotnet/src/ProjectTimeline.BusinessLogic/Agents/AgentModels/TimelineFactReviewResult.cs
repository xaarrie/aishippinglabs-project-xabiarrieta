namespace ProjectTimeline.BusinessLogic.Agents.AgentModels;

/// <summary>Model proposals without rewritten source or a readiness flag. The server checks them against delivered evidence.</summary>
public sealed class TimelineFactReviewResult
{
    /// <summary>Proposed additions, indexed by any invalidations and assessments that cite them as replacements.</summary>
    public List<TimelineFactCandidate> Additions { get; set; } = [];

    /// <summary>Proposed retractions of existing accepted facts.</summary>
    public List<TimelineFactRetraction> Invalidations { get; set; } = [];

    /// <summary>Clarification questions associated with the review.</summary>
    public List<TimelineFactQuestion> Questions { get; set; } = [];

    /// <summary>The model's explanations for the proposed invalidations.</summary>
    public List<TimelineFactInvalidationAssessment> InvalidationAssessments { get; set; } = [];
}

/// <summary>Model judgment bound to a specific pair and delivered source evidence, not independent semantic proof.</summary>
/// <param name="FactId">The existing fact proposed for invalidation.</param>
/// <param name="InvalidatingAdditionIndex">The zero-based position of the proposed replacement in the additions list.</param>
/// <param name="HistoricalClaim">The claim of the existing fact.</param>
/// <param name="HistoricalSourceFingerprint">The fingerprint identifying the historical source.</param>
/// <param name="HistoricalQuote">The quotation selected from the delivered historical source.</param>
/// <param name="ReplacementClaim">The claim in the proposed addition.</param>
/// <param name="ReplacementQuote">The proposed addition's exact source quote.</param>
/// <param name="Relationship">The model's classification of the relationship between the claims.</param>
/// <param name="SameScope">Whether the model judges the fact and addition to have the same scope.</param>
/// <param name="SharedScope">The stated subject, requirements, conditions, and time that the claims share.</param>
/// <param name="Explanation">The model's account of how the replacement contradicts or supersedes the existing claim.</param>
public sealed record TimelineFactInvalidationAssessment(
    Guid FactId,
    int InvalidatingAdditionIndex,
    string HistoricalClaim,
    string HistoricalSourceFingerprint,
    string HistoricalQuote,
    string ReplacementClaim,
    string ReplacementQuote,
    string Relationship,
    bool SameScope,
    string SharedScope,
    string Explanation);
