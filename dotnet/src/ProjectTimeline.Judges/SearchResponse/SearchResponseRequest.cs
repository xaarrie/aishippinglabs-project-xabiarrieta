using ProjectTimeline.Judges.Comparison;

namespace ProjectTimeline.Judges.SearchResponse;

/// <summary>Only allowlisted captured answer and tool evidence; no human annotations.</summary>
public sealed record SearchResponseRequest(string Question, string? Answer, ResponseEvidence? ResponseEvidence,
    IReadOnlyList<ToolEvidence> ToolEvidence) : EvidenceWireShape;
public sealed record ResponseEvidence(IReadOnlyList<EvidenceFact?>? Facts = null,
    IReadOnlyList<EvidenceCitation?>? Citations = null, IReadOnlyList<EvidenceContext?>? SourceContexts = null,
    IReadOnlyList<EvidenceContext?>? ContextCitations = null, EvidenceCoverage? Coverage = null,
    EvidenceResearch? Research = null) : EvidenceWireShape;
public sealed record EvidenceFact(string? Id = null, string? EntryId = null, int? EntryNumber = null,
    string? Claim = null, string? EntityKey = null, string? EntityType = null, string? SourceQuote = null,
    string? SourceKind = null, string? SourceFingerprint = null, string? ClarificationEvidence = null,
    string? CreationReviewId = null, string? ExtractionJobId = null) : EvidenceWireShape;
public sealed record EvidenceCitation(string? FactId = null, string? EntryId = null, int? EntryNumber = null,
    string? CreationReviewId = null, string? ExtractionJobId = null) : EvidenceWireShape;
public sealed record EvidenceContext(string? EvidenceId = null, string? EntryId = null, int? EntryNumber = null,
    string? SourceFingerprint = null, string? Text = null, bool? Truncated = null, string? EvidenceKind = null,
    IReadOnlyList<string?>? AnchorFactIds = null) : EvidenceWireShape;
public sealed record EvidenceCoverage(int? Entries = null, int? EntriesWithoutCompletedExtraction = null,
    int? PendingReviews = null, int? AcceptedValidFacts = null, bool? Truncated = null,
    IReadOnlyList<string?>? Warnings = null) : EvidenceWireShape;
public sealed record EvidenceResearch(string? Status = null, string? StopReason = null, int? ModelCalls = null,
    int? ToolCalls = null, int? SearchQueries = null, bool? EvidenceTruncated = null, bool? BudgetExhausted = null,
    IReadOnlyList<string?>? Warnings = null, EvidenceLimits? Limits = null) : EvidenceWireShape;
public sealed record EvidenceLimits(int? MaxModelCalls = null, int? MaxToolCalls = null, int? MaxSearchQueries = null,
    int? MaxDistinctFacts = null, int? MaxHitsPerSearch = null, int? MaxSourceContexts = null,
    int? MaxCharsPerContext = null, int? MaxTotalSourceContextChars = null, int? MaxTotalSerializedToolEvidenceChars = null,
    int? MaxOutputTokens = null, double? DeadlineSeconds = null) : EvidenceWireShape;
public sealed record ToolEvidence(string Role, ToolContent? Content) : EvidenceWireShape;
public sealed record ToolContent(string? Kind = null, string? CallId = null, string? Name = null,
    bool? Failed = null, ToolPayload? Payload = null) : EvidenceWireShape;
public sealed record ToolPayload(string? Query = null, string? EntryId = null, IReadOnlyList<string?>? Queries = null,
    IReadOnlyList<string?>? EntryIds = null, string? Status = null, bool? Truncated = null,
    int? RemainingSearchQueries = null, string? Title = null, string? Content = null, string? Text = null,
    IReadOnlyList<EvidenceFact?>? Facts = null, EvidenceFact? Fact = null,
    IReadOnlyList<EvidenceContext?>? Contexts = null, IReadOnlyList<ToolResult?>? Results = null,
    IReadOnlyList<string?>? OmittedEntryIds = null) : EvidenceWireShape;
// Batch results contain leaf tool results; further nested unknown shapes fail closed at projection.
public sealed record ToolResult(string? Status = null, string? Query = null, bool? Truncated = null,
    int? RemainingSearchQueries = null, string? Title = null, string? Content = null, string? Text = null,
    IReadOnlyList<EvidenceFact?>? Facts = null, EvidenceFact? Fact = null,
    IReadOnlyList<EvidenceContext?>? Contexts = null, IReadOnlyList<string?>? OmittedEntryIds = null) : EvidenceWireShape;
public sealed record SearchResponseResult(
    [property: System.ComponentModel.DataAnnotations.MinLength(1), System.ComponentModel.DataAnnotations.MaxLength(2000),
        System.ComponentModel.Description("Brief rationale grounded in the captured answer and evidence; not a chain of thought.")] string Reasoning,
    [property: ProjectTimeline.AgentFramework.SchemaValues("good", "bad")] string Label);
