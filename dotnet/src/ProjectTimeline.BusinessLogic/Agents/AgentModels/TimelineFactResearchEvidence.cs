using System.Collections.Immutable;

namespace ProjectTimeline.BusinessLogic.Agents.AgentModels;

/// <summary>Current-entry context, not proof of an accepted fact (especially one derived from clarification).</summary>
/// <param name="EvidenceId">The distinct citation ID for this context.</param>
/// <param name="EntryId">The entry supplying the context.</param>
/// <param name="EntryNumber">The entry's display number.</param>
/// <param name="AuthorId">The internal entry author ID, not part of the public projection.</param>
/// <param name="AnchorFactIds">The accepted facts that led to this entry being fetched.</param>
/// <param name="SourceFingerprint">The existing source fingerprint used to verify the entry.</param>
/// <param name="Text">A bounded prefix of the title, a newline, and the content.</param>
/// <param name="Truncated">Whether the text is shorter than the full source.</param>
/// <param name="EvidenceKind">The label distinguishing this context from accepted fact proof.</param>
public sealed record TimelineFactResearchContext(
    Guid EvidenceId,
    Guid EntryId,
    int EntryNumber,
    Guid AuthorId,
    ImmutableArray<Guid> AnchorFactIds,
    string SourceFingerprint,
    string Text,
    bool Truncated,
    string EvidenceKind = "SeparateSourceEntryContextNotFactProof");

/// <summary>Internal tool envelope retaining original entry and clarification provenance before projection.</summary>
/// <param name="Status">The application-defined outcome of the tool call.</param>
/// <param name="Facts">Accepted fact hits returned internally by the tool.</param>
/// <param name="Contexts">Separately represented entry contexts.</param>
/// <param name="Truncated">Whether the result omits evidence because of a bound.</param>
public sealed record TimelineFactResearchToolResult(
    string Status,
    ImmutableArray<TimelineFactSearchHit> Facts,
    ImmutableArray<TimelineFactResearchContext> Contexts,
    bool Truncated);

/// <summary>Immutable server-owned citation allowlist returned after current authorization and evidence validation.</summary>
/// <param name="InitialFactRevision">The accepted-fact revision captured at the start of research.</param>
/// <param name="Facts">The revalidated accepted fact hits.</param>
/// <param name="Contexts">The revalidated source-entry contexts.</param>
/// <param name="ToolCalls">Tool attempts counted by the operation.</param>
/// <param name="SearchQueries">Search queries counted by the operation.</param>
/// <param name="EmittedEvidenceChars">Serialized evidence characters, not provider tokens.</param>
/// <param name="SourceContextChars">Entry-context characters, not provider tokens.</param>
/// <param name="BudgetExhausted">Whether the operation reached a research budget.</param>
/// <param name="Truncated">Whether evidence was clipped or omitted.</param>
public sealed record TimelineFactResearchEvidence(
    long InitialFactRevision,
    ImmutableArray<TimelineFactSearchHit> Facts,
    ImmutableArray<TimelineFactResearchContext> Contexts,
    int ToolCalls,
    int SearchQueries,
    int EmittedEvidenceChars,
    int SourceContextChars,
    bool BudgetExhausted,
    bool Truncated = false)
{
    /// <summary>Warnings collected during evidence retrieval.</summary>
    public ImmutableArray<string> RetrievalWarnings { get; init; } = [];
}
