using System.Text.Json.Serialization;

namespace ProjectTimeline.Judges.Comparison;

// Only evidence explicitly represented here can cross the judge boundary.
public sealed record SearchComparisonRequest(string Question, SearchContext? Input, SearchAnswer Response) : ComparisonRequest;
public sealed record SearchContext(string? Source, string? Title, string? Content) : EvidenceWireShape;
public sealed record SearchAnswer(
    string Content,
    IReadOnlyList<SearchFact>? Facts = null,
    IReadOnlyList<SearchCitation>? Citations = null,
    IReadOnlyList<SearchSourceContext>? SourceContexts = null,
    IReadOnlyList<SearchSourceContext>? ContextCitations = null,
    SearchCoverage? Coverage = null,
    SearchResearch? Research = null) : EvidenceWireShape;
public sealed record SearchFact(
    string? Id = null, string? EntryId = null, int? EntryNumber = null, string? Claim = null,
    string? EntityKey = null, string? EntityType = null, string? SourceQuote = null, string? SourceKind = null,
    string? SourceFingerprint = null, string? ClarificationEvidence = null, string? CreationReviewId = null,
    string? ExtractionJobId = null, string? ClarificationEvidenceReference = null, string? AdditionId = null,
    string? CandidateKey = null) : EvidenceWireShape;
public sealed record SearchCitation(string? FactId = null, string? EntryId = null, int? EntryNumber = null,
    string? CreationReviewId = null, string? ExtractionJobId = null) : EvidenceWireShape;
public sealed record SearchSourceContext(string? EvidenceId = null, string? EntryId = null, int? EntryNumber = null,
    IReadOnlyList<string>? AnchorFactIds = null, string? SourceFingerprint = null, string? Text = null,
    bool? Truncated = null, string? EvidenceKind = null) : EvidenceWireShape;
public sealed record SearchCoverage(int? Entries = null, int? EntriesWithoutCompletedExtraction = null,
    int? PendingReviews = null, int? AcceptedValidFacts = null, bool? Truncated = null,
    IReadOnlyList<string>? Warnings = null) : EvidenceWireShape;
public sealed record SearchResearch(string? Status = null, string? StopReason = null, int? ModelCalls = null,
    int? ToolCalls = null, int? SearchQueries = null, bool? EvidenceTruncated = null, bool? BudgetExhausted = null,
    IReadOnlyList<string>? Warnings = null, SearchLimits? Limits = null) : EvidenceWireShape;
public sealed record SearchLimits(int? MaxModelCalls = null, int? MaxToolCalls = null, int? MaxSearchQueries = null,
    int? MaxDistinctFacts = null, int? MaxHitsPerSearch = null, int? MaxSourceContexts = null,
    int? MaxCharsPerContext = null, int? MaxTotalSourceContextChars = null, int? MaxTotalSerializedToolEvidenceChars = null,
    int? MaxOutputTokens = null, double? DeadlineSeconds = null) : EvidenceWireShape;

public sealed record ExtractionComparisonRequest(string Question, FactSource Input, FactExpected Expected,
    FactRuntime Runtime, ExtractionAnswer OriginalResponse) : ComparisonRequest;
public sealed record ValidationComparisonRequest(string Question, FactSource Input, FactExpected Expected,
    FactRuntime Runtime, ValidationAnswer OriginalResponse) : ComparisonRequest;
public sealed record FactSource(FactSourceText Source, IReadOnlyList<FactClarification> Clarifications);
public sealed record FactSourceText(string Title, string Content);
public sealed record FactClarification(string Key, string Question, string Answer);
public sealed record FactExpected(int Version, IReadOnlyList<string> RequiredAnchors, IReadOnlyList<string> ForbiddenAnchors,
    IReadOnlyList<string> PreservedSemantics, IReadOnlyList<FactQuestionExpectation> Questions,
    IReadOnlyList<FactCandidateExpectation> Candidates, string? Disposition, bool AllowAdditionalGroundedClaims);
public sealed record FactQuestionExpectation(string Reason, string SemanticNeed);
public sealed record FactCandidateExpectation(int CandidateIndex, bool Supported, IReadOnlyList<string> ExpectedIssues);
public sealed record FactRuntime(IReadOnlyList<FactAnswerIdentity> AnswerIdentities, IReadOnlyList<FactCitedSpan> CitedSpans,
    IReadOnlyList<FactCandidate> VerifierCandidates);
public sealed record FactAnswerIdentity(Guid AnswerId, string ClarificationKey);
public sealed record FactCitedSpan(string SpanId, string Field, string Kind, int Utf16Start, int Utf16Length,
    Guid? AnswerId, string Text);
public sealed record FactCandidate(int CandidateIndex, string Claim, string EntityKey, string EntityType,
    string SourceQuote, string SourceKind);
public sealed record ExtractionAnswer(
    [property: JsonPropertyName("claims")] IReadOnlyList<FactClaim> Claims,
    [property: JsonPropertyName("questions")] IReadOnlyList<FactQuestion> Questions);
public sealed record ValidationAnswer(
    [property: JsonPropertyName("assessments")] IReadOnlyList<FactAssessment> Assessments,
    [property: JsonPropertyName("questions")] IReadOnlyList<FactQuestion> Questions);
public sealed record FactClaim(
    [property: JsonPropertyName("claim")] string Claim,
    [property: JsonPropertyName("entityKey")] string EntityKey,
    [property: JsonPropertyName("entityType")] string EntityType,
    [property: JsonPropertyName("sourceQuote")] string SourceQuote);
public sealed record FactQuestion(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("evidenceIds")] IReadOnlyList<string> EvidenceIds);
public sealed record FactAssessment(
    [property: JsonPropertyName("candidateIndex")] int CandidateIndex,
    [property: JsonPropertyName("supported")] bool Supported,
    [property: JsonPropertyName("supportScore")] double SupportScore,
    [property: JsonPropertyName("issues")] IReadOnlyList<string> Issues,
    [property: JsonPropertyName("evidenceIds")] IReadOnlyList<string> EvidenceIds);
