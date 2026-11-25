using ProjectTimeline.Judges.Comparison;

namespace ProjectTimeline.Judges.SearchResponse;

/// <summary>Only allowlisted captured answer and tool evidence; no human annotations.</summary>
/// <param name="Question">The question the answer should address.</param>
/// <param name="Answer">The captured answer text, if the run produced one.</param>
/// <param name="ResponseEvidence">The evidence and research metadata attached to the answer.</param>
/// <param name="ToolEvidence">The projected tool messages available to the judge.</param>
public sealed record SearchResponseRequest(
    string Question,
    string? Answer,
    ResponseEvidence? ResponseEvidence,
    IReadOnlyList<ToolEvidence> ToolEvidence) : EvidenceWireShape;

/// <summary>The evidence and coverage reported with a captured search answer.</summary>
/// <param name="Facts">Facts included with the answer.</param>
/// <param name="Citations">References from the answer to facts or entries.</param>
/// <param name="SourceContexts">Source excerpts included as evidence.</param>
/// <param name="ContextCitations">Source excerpts cited by the answer.</param>
/// <param name="Coverage">Reported coverage of the search corpus.</param>
/// <param name="Research">Reported research execution and limits.</param>
public sealed record ResponseEvidence(
    IReadOnlyList<EvidenceFact?>? Facts = null,
    IReadOnlyList<EvidenceCitation?>? Citations = null,
    IReadOnlyList<EvidenceContext?>? SourceContexts = null,
    IReadOnlyList<EvidenceContext?>? ContextCitations = null,
    EvidenceCoverage? Coverage = null,
    EvidenceResearch? Research = null) : EvidenceWireShape;

/// <summary>A projected search fact and the provenance available to the judge.</summary>
/// <param name="Id">The fact identifier.</param>
/// <param name="EntryId">The source entry identifier.</param>
/// <param name="EntryNumber">The source entry's number within its timeline.</param>
/// <param name="Claim">The factual assertion.</param>
/// <param name="EntityKey">The key identifying the claim's subject.</param>
/// <param name="EntityType">The category of the subject.</param>
/// <param name="SourceQuote">The excerpt offered in support of the fact.</param>
/// <param name="SourceKind">The reported origin of the excerpt.</param>
/// <param name="SourceFingerprint">The fingerprint of the source version used as evidence.</param>
/// <param name="ClarificationEvidence">Captured clarification evidence backing the fact, if supplied.</param>
/// <param name="CreationReviewId">The identifier of the review that created the fact.</param>
/// <param name="ExtractionJobId">The associated extraction job identifier.</param>
public sealed record EvidenceFact(
    string? Id = null,
    string? EntryId = null,
    int? EntryNumber = null,
    string? Claim = null,
    string? EntityKey = null,
    string? EntityType = null,
    string? SourceQuote = null,
    string? SourceKind = null,
    string? SourceFingerprint = null,
    string? ClarificationEvidence = null,
    string? CreationReviewId = null,
    string? ExtractionJobId = null) : EvidenceWireShape;

/// <summary>A citation linking a search answer to captured evidence.</summary>
/// <param name="FactId">The cited fact identifier.</param>
/// <param name="EntryId">The cited entry identifier.</param>
/// <param name="EntryNumber">The cited entry's number within its timeline.</param>
/// <param name="CreationReviewId">The associated creation review identifier.</param>
/// <param name="ExtractionJobId">The associated extraction job identifier.</param>
public sealed record EvidenceCitation(
    string? FactId = null,
    string? EntryId = null,
    int? EntryNumber = null,
    string? CreationReviewId = null,
    string? ExtractionJobId = null) : EvidenceWireShape;

/// <summary>A captured source excerpt used to evaluate grounding.</summary>
/// <param name="EvidenceId">The identifier used to refer to the excerpt.</param>
/// <param name="EntryId">The source entry identifier.</param>
/// <param name="EntryNumber">The source entry's number within its timeline.</param>
/// <param name="SourceFingerprint">The fingerprint of the source version used for the excerpt.</param>
/// <param name="Text">The excerpt available to the answer.</param>
/// <param name="Truncated">Whether part of the excerpt was omitted.</param>
/// <param name="EvidenceKind">The reported category of source evidence.</param>
/// <param name="AnchorFactIds">The facts that led search to this excerpt.</param>
public sealed record EvidenceContext(
    string? EvidenceId = null,
    string? EntryId = null,
    int? EntryNumber = null,
    string? SourceFingerprint = null,
    string? Text = null,
    bool? Truncated = null,
    string? EvidenceKind = null,
    IReadOnlyList<string?>? AnchorFactIds = null) : EvidenceWireShape;

/// <summary>Reported coverage of the scoped search corpus.</summary>
/// <param name="Entries">The number of entries in scope.</param>
/// <param name="EntriesWithoutCompletedExtraction">The number of entries still lacking a completed extraction.</param>
/// <param name="PendingReviews">The number of reviews awaiting a decision.</param>
/// <param name="AcceptedValidFacts">The number of accepted facts reported as valid.</param>
/// <param name="Truncated">Whether coverage was reported as truncated.</param>
/// <param name="Warnings">Reported limitations of the available coverage.</param>
public sealed record EvidenceCoverage(
    int? Entries = null,
    int? EntriesWithoutCompletedExtraction = null,
    int? PendingReviews = null,
    int? AcceptedValidFacts = null,
    bool? Truncated = null,
    IReadOnlyList<string?>? Warnings = null) : EvidenceWireShape;

/// <summary>Execution metadata that helps explain why research did or did not return evidence.</summary>
/// <param name="Status">The reported research outcome.</param>
/// <param name="StopReason">Why evidence collection ended.</param>
/// <param name="ModelCalls">The reported number of model calls.</param>
/// <param name="ToolCalls">The reported number of tool calls.</param>
/// <param name="SearchQueries">The reported number of search queries.</param>
/// <param name="EvidenceTruncated">Whether evidence was cut to fit a limit.</param>
/// <param name="BudgetExhausted">Whether a research budget was exhausted.</param>
/// <param name="Warnings">Warnings reported by the research run.</param>
/// <param name="Limits">The configured limits reported for the run.</param>
public sealed record EvidenceResearch(
    string? Status = null,
    string? StopReason = null,
    int? ModelCalls = null,
    int? ToolCalls = null,
    int? SearchQueries = null,
    bool? EvidenceTruncated = null,
    bool? BudgetExhausted = null,
    IReadOnlyList<string?>? Warnings = null,
    EvidenceLimits? Limits = null) : EvidenceWireShape;

/// <summary>Captured research budgets, not limits imposed by this judge.</summary>
/// <param name="MaxModelCalls">The cap on research model calls.</param>
/// <param name="MaxToolCalls">The cap on research tool calls.</param>
/// <param name="MaxSearchQueries">The cap on search queries.</param>
/// <param name="MaxDistinctFacts">The cap on distinct facts collected.</param>
/// <param name="MaxHitsPerSearch">The cap on hits for a single search.</param>
/// <param name="MaxSourceContexts">The cap on source contexts collected.</param>
/// <param name="MaxCharsPerContext">The character limit for one source context.</param>
/// <param name="MaxTotalSourceContextChars">The combined character limit for source contexts.</param>
/// <param name="MaxTotalSerializedToolEvidenceChars">The combined character limit for serialized tool evidence.</param>
/// <param name="MaxOutputTokens">The output-token budget.</param>
/// <param name="DeadlineSeconds">The time budget in seconds.</param>
public sealed record EvidenceLimits(
    int? MaxModelCalls = null,
    int? MaxToolCalls = null,
    int? MaxSearchQueries = null,
    int? MaxDistinctFacts = null,
    int? MaxHitsPerSearch = null,
    int? MaxSourceContexts = null,
    int? MaxCharsPerContext = null,
    int? MaxTotalSourceContextChars = null,
    int? MaxTotalSerializedToolEvidenceChars = null,
    int? MaxOutputTokens = null,
    double? DeadlineSeconds = null) : EvidenceWireShape;

/// <summary>One projected message from the captured tool exchange.</summary>
/// <param name="Role">The role associated with the message.</param>
/// <param name="Content">The allowlisted content of the message, when supplied.</param>
public sealed record ToolEvidence(string Role, ToolContent? Content) : EvidenceWireShape;

/// <summary>One captured tool call or result and its correlation metadata.</summary>
/// <param name="Kind">The kind of tool content recorded.</param>
/// <param name="CallId">The identifier linking a call to its result.</param>
/// <param name="Name">The tool name, when supplied.</param>
/// <param name="Failed">Whether the operation was reported as failed.</param>
/// <param name="Payload">The allowlisted arguments or result fields.</param>
public sealed record ToolContent(
    string? Kind = null,
    string? CallId = null,
    string? Name = null,
    bool? Failed = null,
    ToolPayload? Payload = null) : EvidenceWireShape;

/// <summary>Allowlisted payload fields for both individual and batch tool messages.</summary>
/// <param name="Query">The query for an individual search.</param>
/// <param name="EntryId">The entry targeted by an individual operation.</param>
/// <param name="Queries">The queries in a batch operation.</param>
/// <param name="EntryIds">The entries targeted by a batch operation.</param>
/// <param name="Status">The reported operation outcome.</param>
/// <param name="Truncated">Whether the payload reports evidence was omitted.</param>
/// <param name="RemainingSearchQueries">The reported queries left in the search budget.</param>
/// <param name="Title">A title returned with the evidence.</param>
/// <param name="Content">Returned source content.</param>
/// <param name="Text">Returned evidence text.</param>
/// <param name="Facts">Facts returned by the operation.</param>
/// <param name="Fact">A fact returned by a single-fact operation.</param>
/// <param name="Contexts">Source excerpts returned by the operation.</param>
/// <param name="Results">Individual results from a batch; their shape does not nest further.</param>
/// <param name="OmittedEntryIds">Entries reported as omitted from the evidence.</param>
public sealed record ToolPayload(
    string? Query = null,
    string? EntryId = null,
    IReadOnlyList<string?>? Queries = null,
    IReadOnlyList<string?>? EntryIds = null,
    string? Status = null,
    bool? Truncated = null,
    int? RemainingSearchQueries = null,
    string? Title = null,
    string? Content = null,
    string? Text = null,
    IReadOnlyList<EvidenceFact?>? Facts = null,
    EvidenceFact? Fact = null,
    IReadOnlyList<EvidenceContext?>? Contexts = null,
    IReadOnlyList<ToolResult?>? Results = null,
    IReadOnlyList<string?>? OmittedEntryIds = null) : EvidenceWireShape;

/// <summary>A leaf tool result; further nested unknown shapes are rejected during projection.</summary>
/// <param name="Status">The reported outcome of this operation.</param>
/// <param name="Query">The query associated with the result, if applicable.</param>
/// <param name="Truncated">Whether this result reports evidence was omitted.</param>
/// <param name="RemainingSearchQueries">The reported queries left in the search budget.</param>
/// <param name="Title">A title returned with the evidence.</param>
/// <param name="Content">Returned source content.</param>
/// <param name="Text">Returned evidence text.</param>
/// <param name="Facts">Facts returned by the operation.</param>
/// <param name="Fact">A single fact returned by the operation.</param>
/// <param name="Contexts">Source excerpts returned by the operation.</param>
/// <param name="OmittedEntryIds">Entries reported as omitted from this result.</param>
public sealed record ToolResult(
    string? Status = null,
    string? Query = null,
    bool? Truncated = null,
    int? RemainingSearchQueries = null,
    string? Title = null,
    string? Content = null,
    string? Text = null,
    IReadOnlyList<EvidenceFact?>? Facts = null,
    EvidenceFact? Fact = null,
    IReadOnlyList<EvidenceContext?>? Contexts = null,
    IReadOnlyList<string?>? OmittedEntryIds = null) : EvidenceWireShape;

/// <summary>The admitted judgment of the captured search answer.</summary>
/// <param name="Reasoning">A brief rationale grounded in the supplied answer and evidence.</param>
/// <param name="Label">The binary quality label, good or bad.</param>
public sealed record SearchResponseResult(
    [property: System.ComponentModel.DataAnnotations.MinLength(1), System.ComponentModel.DataAnnotations.MaxLength(2000),
        System.ComponentModel.Description("Brief rationale grounded in the captured answer and evidence; not a chain of thought.")] string Reasoning,
    [property: ProjectTimeline.AgentFramework.SchemaValues("good", "bad")] string Label);
