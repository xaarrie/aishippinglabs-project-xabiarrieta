using System.ComponentModel;
using System.Text.Json.Serialization;

namespace ProjectTimeline.BusinessLogic.Agents.AgentModels;

/// <summary>Draft synthesis and its separate fact and context citation lists.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TimelineFactInformationResult
{
    /// <summary>The proposed answer text, before final evidence validation.</summary>
    public string Content { get; set; } = "";

    /// <summary>IDs of accepted facts cited from this operation's research results.</summary>
    [Description("Fact Id GUIDs from Facts returned by research tools in this operation, without duplicates. Never context EvidenceIds, entry IDs or fingerprints.")]
    public List<Guid> CitedFactIds { get; set; } = [];

    /// <summary>Evidence IDs of separately fetched entry contexts cited by the answer.</summary>
    [Description("Only EvidenceId GUIDs from Contexts returned by fetch_source_entry(entryIds) in this operation, without duplicates; each distinct entry has its own context identity. No fetched context or no context used => []. Never fingerprints, entry IDs or fact Id GUIDs.")]
    public List<Guid> CitedContextEvidenceIds { get; set; } = [];
}

/// <summary>Identifies a cited accepted fact and its timeline and creation provenance.</summary>
/// <param name="FactId">The accepted fact ID.</param>
/// <param name="EntryId">The originating entry ID.</param>
/// <param name="EntryNumber">The originating entry's display number.</param>
/// <param name="CreationReviewId">The review that created the fact, if known.</param>
/// <param name="ExtractionJobId">The originating extraction job, if known.</param>
public sealed record TimelineFactInformationCitation(
    Guid FactId,
    Guid EntryId,
    int EntryNumber,
    Guid? CreationReviewId,
    Guid? ExtractionJobId = null);

/// <summary>Public entry context, not fact proof. The projection deliberately omits the internal author ID.</summary>
/// <param name="EvidenceId">The context's citation ID, distinct from the entry and fact IDs.</param>
/// <param name="EntryId">The entry supplying the context.</param>
/// <param name="EntryNumber">The entry's display number.</param>
/// <param name="AnchorFactIds">The fact IDs linking this entry to the research results.</param>
/// <param name="SourceFingerprint">The fingerprint of the source used to verify the context.</param>
/// <param name="Text">The delivered entry text, which may be a prefix.</param>
/// <param name="Truncated">Whether the delivered text is incomplete.</param>
/// <param name="EvidenceKind">The label distinguishing entry context from accepted fact evidence.</param>
public sealed record TimelineFactInformationSourceContext(
    Guid EvidenceId,
    Guid EntryId,
    int EntryNumber,
    IReadOnlyList<Guid> AnchorFactIds,
    string SourceFingerprint,
    string Text,
    bool Truncated,
    string EvidenceKind);

/// <summary>References cited entry context without duplicating its text.</summary>
/// <param name="EvidenceId">The cited context's evidence ID.</param>
/// <param name="EntryId">The entry supplying the context.</param>
/// <param name="EntryNumber">The entry's display number.</param>
/// <param name="AnchorFactIds">The fact IDs linking this entry to the research results.</param>
/// <param name="SourceFingerprint">The fingerprint of the cited source.</param>
/// <param name="EvidenceKind">The label identifying the citation as context rather than fact evidence.</param>
public sealed record TimelineFactInformationContextCitation(
    Guid EvidenceId,
    Guid EntryId,
    int EntryNumber,
    IReadOnlyList<Guid> AnchorFactIds,
    string SourceFingerprint,
    string EvidenceKind);

/// <summary>The configured research bounds exposed to consumers.</summary>
/// <param name="MaxModelCalls">Maximum provider-call admissions.</param>
/// <param name="MaxToolCalls">Maximum tool-call budget.</param>
/// <param name="MaxSearchQueries">Configured query limit, when explicitly set.</param>
/// <param name="MaxDistinctFacts">Maximum distinct facts in the evidence ledger.</param>
/// <param name="MaxHitsPerSearch">Maximum hits per search.</param>
/// <param name="MaxSourceContexts">Maximum distinct entry contexts.</param>
/// <param name="MaxCharsPerContext">Maximum characters per entry context.</param>
/// <param name="MaxTotalSourceContextChars">Maximum combined entry-context characters.</param>
/// <param name="MaxTotalSerializedToolEvidenceChars">Maximum characters of serialized tool evidence.</param>
/// <param name="MaxOutputTokens">Maximum model output tokens per call.</param>
/// <param name="DeadlineSeconds">Execution time budget, in seconds.</param>
public sealed record TimelineFactInformationResearchLimits(
    int MaxModelCalls,
    int MaxToolCalls,
    int? MaxSearchQueries,
    int MaxDistinctFacts,
    int MaxHitsPerSearch,
    int MaxSourceContexts,
    int MaxCharsPerContext,
    int MaxTotalSourceContextChars,
    int MaxTotalSerializedToolEvidenceChars,
    int MaxOutputTokens,
    double DeadlineSeconds);

/// <summary>Server-reported outcome, usage, and coverage limitations for one research run.</summary>
/// <param name="Status">The application outcome label.</param>
/// <param name="StopReason">A reason code, when the operation reports one.</param>
/// <param name="ModelCalls">Provider-call admissions counted by the budget.</param>
/// <param name="ToolCalls">Tool calls recorded in the final ledger.</param>
/// <param name="SearchQueries">Search queries recorded in the final ledger.</param>
/// <param name="EvidenceTruncated">Whether the ledger reports truncated evidence.</param>
/// <param name="BudgetExhausted">Whether provider admission or the evidence ledger reports exhaustion.</param>
/// <param name="Warnings">Retrieval and coverage caveats.</param>
/// <param name="Limits">The configured bounds for the run.</param>
public sealed record TimelineFactInformationResearchStatus(
    string Status,
    string? StopReason,
    int ModelCalls,
    int ToolCalls,
    int SearchQueries,
    bool EvidenceTruncated,
    bool BudgetExhausted,
    IReadOnlyList<string> Warnings,
    TimelineFactInformationResearchLimits Limits);

/// <summary>The public research response. Its original four constructor arguments remain available to older consumers.</summary>
/// <param name="Content">The grounded answer or a fixed application message.</param>
/// <param name="Facts">The revalidated accepted facts available to the operation, not just those cited.</param>
/// <param name="Citations">References to accepted facts cited by the answer.</param>
/// <param name="Coverage">Coverage and caveats for the authorized search scope.</param>
public sealed record TimelineFactInformationResponse(
    string Content,
    IReadOnlyList<TimelineFactSearchHit> Facts,
    IReadOnlyList<TimelineFactInformationCitation> Citations,
    TimelineFactInformationCoverage Coverage)
{
    /// <summary>Revalidated source-entry contexts, listed separately from accepted facts.</summary>
    public IReadOnlyList<TimelineFactInformationSourceContext> SourceContexts { get; init; } = [];

    /// <summary>References to source-entry contexts that the answer cites.</summary>
    public IReadOnlyList<TimelineFactInformationContextCitation> ContextCitations { get; init; } = [];

    /// <summary>Optional research status with usage, limits, and coverage warnings.</summary>
    public TimelineFactInformationResearchStatus? Research { get; init; }
}
