using System.Text.Json.Serialization;
using ProjectTimeline.Judges.Reconciliation;
using ProjectTimeline.Judges.IsolatedReconciliation;
using ProjectTimeline.Judges.GuidedPair;

namespace ProjectTimeline.Judges.Comparison;

/// <summary>Expected semantic outcomes, separate from observed answers.</summary>
public sealed record AdditionalExpected(string? State = null, string? ReasonContainsMeaning = null,
    IReadOnlyList<Guid>? RelatedIds = null, IReadOnlyList<AdditionalExpectedInvalidation>? Invalidations = null,
    Guid? CandidateId = null, RegeneratedFact? Fact = null, bool? Admitted = null,
    string? RationaleContainsMeaning = null, string? Reason = null);

/// <summary>An expected invalidation and its semantic rationale.</summary>
public sealed record AdditionalExpectedInvalidation(Guid FactId, string? ReasonContainsMeaning);
/// <summary>A fact actually emitted by the isolated fixture search.</summary>
public sealed record AdditionalEmittedFact(Guid Id, string Claim);
/// <summary>An invalidation from the admitted decision.</summary>
public sealed record AdditionalInvalidation(Guid FactId, string Reason);
/// <summary>The admitted reconciliation decision after domain mapping.</summary>
public sealed record AdditionalDecision(string State, string? Reason, IReadOnlyList<Guid> RelatedIds,
    IReadOnlyList<AdditionalInvalidation>? Invalidations = null);
/// <summary>The admitted pair judgment after domain mapping.</summary>
public sealed record AdditionalPairAnswer(string State, string Rationale);
/// <summary>Links authored pair identifiers to runtime output identifiers.</summary>
public sealed record AdditionalPairBinding(Guid AuthoredLeftId, Guid RuntimeLeftId, Guid AuthoredRightId, Guid RuntimeRightId);

/// <summary>Reconciliation evidence and its admitted decision.</summary>
public sealed record ReconciliationComparisonRequest(string AdditionalSuite, string Question, ReconciliationRequest Authored,
    ReconciliationRequest Runtime, AdditionalExpected Expected, AdditionalDecision Response,
    IReadOnlyList<AdditionalEmittedFact>? EmittedFacts, AdditionalPairBinding? Binding) : ComparisonRequest;
/// <summary>Isolated reconciliation evidence including only facts actually returned by search.</summary>
public sealed record IsolatedComparisonRequest(string AdditionalSuite, string Question, IsolatedRequest Authored,
    IsolatedRequest Runtime, AdditionalExpected Expected, AdditionalDecision Response,
    IReadOnlyList<AdditionalEmittedFact> EmittedFacts, AdditionalPairBinding? Binding) : ComparisonRequest;
/// <summary>Regeneration source and its admitted updated fact.</summary>
public sealed record RegenerationComparisonRequest(string AdditionalSuite, string Question, RegenerationRequest Authored,
    RegenerationRequest Runtime, AdditionalExpected Expected, RegeneratedFact Response,
    IReadOnlyList<AdditionalEmittedFact>? EmittedFacts, AdditionalPairBinding? Binding,
    RegenerationResponse? ProposedResponse = null) : ComparisonRequest;
/// <summary>Guided pair source and bound runtime evidence.</summary>
public sealed record GuidedPairComparisonRequest(string AdditionalSuite, string Question, GuidedPairRequest Authored,
    GuidedPairRequest Runtime, AdditionalExpected Expected, AdditionalPairAnswer Response,
    IReadOnlyList<AdditionalEmittedFact>? EmittedFacts, AdditionalPairBinding Binding) : ComparisonRequest;

/// <summary>Projects a search case onto the evidence fields allowed across the judge boundary.</summary>
/// <param name="Question">The question the search response should answer.</param>
/// <param name="Input">Optional source context supplied with the question.</param>
/// <param name="Response">The captured search answer and evidence.</param>
public sealed record SearchComparisonRequest(string Question, SearchContext? Input, SearchAnswer Response) : ComparisonRequest;

/// <summary>Source context supplied as input to a search comparison.</summary>
/// <param name="Source">The captured source reference.</param>
/// <param name="Title">The captured source title.</param>
/// <param name="Content">The captured source text.</param>
public sealed record SearchContext(string? Source, string? Title, string? Content) : EvidenceWireShape;

/// <summary>Answer text and optional evidence projected from a captured search response.</summary>
/// <param name="Content">The answer shown to the search user.</param>
/// <param name="Facts">Facts included in the response.</param>
/// <param name="Citations">References from the answer to facts or entries.</param>
/// <param name="SourceContexts">Source excerpts included as evidence.</param>
/// <param name="ContextCitations">Source excerpts cited by the answer.</param>
/// <param name="Coverage">Reported coverage of the search corpus.</param>
/// <param name="Research">Reported research execution and limits.</param>
public sealed record SearchAnswer(
    string Content,
    IReadOnlyList<SearchFact>? Facts = null,
    IReadOnlyList<SearchCitation>? Citations = null,
    IReadOnlyList<SearchSourceContext>? SourceContexts = null,
    IReadOnlyList<SearchSourceContext>? ContextCitations = null,
    SearchCoverage? Coverage = null,
    SearchResearch? Research = null) : EvidenceWireShape;

/// <summary>A captured fact and its source and extraction provenance.</summary>
/// <param name="Id">The fact identifier.</param>
/// <param name="EntryId">The source entry identifier.</param>
/// <param name="EntryNumber">The source entry's number within its timeline.</param>
/// <param name="Claim">The factual assertion.</param>
/// <param name="EntityKey">The key identifying the claim's subject.</param>
/// <param name="EntityType">The category of the subject.</param>
/// <param name="SourceQuote">The literal excerpt supporting the claim.</param>
/// <param name="SourceKind">The category of source from which the quote was drawn.</param>
/// <param name="SourceFingerprint">The fingerprint of the source version used as evidence.</param>
/// <param name="ClarificationEvidence">Captured evidence from clarification, if supplied.</param>
/// <param name="CreationReviewId">The identifier of the review that created the fact.</param>
/// <param name="ExtractionJobId">The identifier of the associated extraction job.</param>
/// <param name="ClarificationEvidenceReference">A reference to the clarification evidence.</param>
/// <param name="AdditionId">The identifier of the addition that produced the fact.</param>
/// <param name="CandidateKey">The key of the underlying extraction candidate.</param>
public sealed record SearchFact(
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
    string? ExtractionJobId = null,
    string? ClarificationEvidenceReference = null,
    string? AdditionId = null,
    string? CandidateKey = null) : EvidenceWireShape;

/// <summary>A citation pointing to a fact, its entry, or its provenance.</summary>
/// <param name="FactId">The cited fact identifier.</param>
/// <param name="EntryId">The cited entry identifier.</param>
/// <param name="EntryNumber">The cited entry's number within its timeline.</param>
/// <param name="CreationReviewId">The associated creation review identifier.</param>
/// <param name="ExtractionJobId">The associated extraction job identifier.</param>
public sealed record SearchCitation(
    string? FactId = null,
    string? EntryId = null,
    int? EntryNumber = null,
    string? CreationReviewId = null,
    string? ExtractionJobId = null) : EvidenceWireShape;

/// <summary>A source excerpt captured during search, with identifiers for tracing it back to evidence.</summary>
/// <param name="EvidenceId">The identifier of this excerpt in the captured evidence.</param>
/// <param name="EntryId">The source entry identifier.</param>
/// <param name="EntryNumber">The source entry's number within its timeline.</param>
/// <param name="AnchorFactIds">The facts that led search to this excerpt.</param>
/// <param name="SourceFingerprint">The fingerprint of the source version used for the excerpt.</param>
/// <param name="Text">The excerpt available to the answer.</param>
/// <param name="Truncated">Whether part of the excerpt was omitted.</param>
/// <param name="EvidenceKind">The reported category of source evidence.</param>
public sealed record SearchSourceContext(
    string? EvidenceId = null,
    string? EntryId = null,
    int? EntryNumber = null,
    IReadOnlyList<string>? AnchorFactIds = null,
    string? SourceFingerprint = null,
    string? Text = null,
    bool? Truncated = null,
    string? EvidenceKind = null) : EvidenceWireShape;

/// <summary>Reported corpus coverage, useful for spotting gaps in the facts available to search.</summary>
/// <param name="Entries">The number of entries in scope.</param>
/// <param name="EntriesWithoutCompletedExtraction">The number of entries still lacking a completed extraction.</param>
/// <param name="PendingReviews">The number of reviews awaiting a decision.</param>
/// <param name="AcceptedValidFacts">The number of accepted facts reported as valid.</param>
/// <param name="Truncated">Whether coverage was reported as truncated.</param>
/// <param name="Warnings">Reported limitations of the available coverage.</param>
public sealed record SearchCoverage(
    int? Entries = null,
    int? EntriesWithoutCompletedExtraction = null,
    int? PendingReviews = null,
    int? AcceptedValidFacts = null,
    bool? Truncated = null,
    IReadOnlyList<string>? Warnings = null) : EvidenceWireShape;

/// <summary>Reported search execution, including limits that may explain missing evidence.</summary>
/// <param name="Status">The reported research outcome.</param>
/// <param name="StopReason">Why evidence collection ended.</param>
/// <param name="ModelCalls">The reported number of model calls.</param>
/// <param name="ToolCalls">The reported number of tool calls.</param>
/// <param name="SearchQueries">The reported number of search queries.</param>
/// <param name="EvidenceTruncated">Whether evidence was cut to fit a limit.</param>
/// <param name="BudgetExhausted">Whether a research budget was exhausted.</param>
/// <param name="Warnings">Warnings reported by the research run.</param>
/// <param name="Limits">The configured limits reported for the run.</param>
public sealed record SearchResearch(
    string? Status = null,
    string? StopReason = null,
    int? ModelCalls = null,
    int? ToolCalls = null,
    int? SearchQueries = null,
    bool? EvidenceTruncated = null,
    bool? BudgetExhausted = null,
    IReadOnlyList<string>? Warnings = null,
    SearchLimits? Limits = null) : EvidenceWireShape;

/// <summary>Captured research budgets, not limits imposed by the comparison judge.</summary>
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
public sealed record SearchLimits(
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

/// <summary>Compares captured extraction output with source evidence and evaluation expectations.</summary>
/// <param name="Question">The evaluation question.</param>
/// <param name="Input">The source and clarification answers supplied to extraction.</param>
/// <param name="Expected">The expected behaviors for this case.</param>
/// <param name="Runtime">Evidence captured during the case run.</param>
/// <param name="OriginalResponse">The extractor's original claims and questions.</param>
public sealed record ExtractionComparisonRequest(
    string Question,
    FactSource Input,
    FactExpected Expected,
    FactRuntime Runtime,
    ExtractionAnswer OriginalResponse) : ComparisonRequest;

/// <summary>Compares captured validation output with source evidence and evaluation expectations.</summary>
/// <param name="Question">The evaluation question.</param>
/// <param name="Input">The source and clarification answers available to the validator.</param>
/// <param name="Expected">The expected behaviors for this case.</param>
/// <param name="Runtime">The cited spans, answer identifiers, and candidates captured during the case run.</param>
/// <param name="OriginalResponse">The validator's original assessments and questions.</param>
public sealed record ValidationComparisonRequest(
    string Question,
    FactSource Input,
    FactExpected Expected,
    FactRuntime Runtime,
    ValidationAnswer OriginalResponse) : ComparisonRequest;

/// <summary>Source entry text and any clarification exchanges supplied with it.</summary>
/// <param name="Source">The original entry's text fields.</param>
/// <param name="Clarifications">The questions and answers available as supplementary evidence.</param>
public sealed record FactSource(FactSourceText Source, IReadOnlyList<FactClarification> Clarifications);

/// <summary>The source entry's unmodified text fields.</summary>
/// <param name="Title">The entry title.</param>
/// <param name="Content">The entry body.</param>
public sealed record FactSourceText(string Title, string Content);

/// <summary>A clarification exchange in the source evidence.</summary>
/// <param name="Key">The key used to associate the exchange with runtime evidence.</param>
/// <param name="Question">The clarification asked about the source.</param>
/// <param name="Answer">The response to that clarification.</param>
public sealed record FactClarification(string Key, string Question, string Answer);

/// <summary>Versioned expectations used as the evaluation rubric for a fact case.</summary>
/// <param name="Version">The expectation contract version.</param>
/// <param name="RequiredAnchors">Evidence anchors the result should retain.</param>
/// <param name="ForbiddenAnchors">Evidence anchors the result should not assert.</param>
/// <param name="PreservedSemantics">Qualifiers and distinctions that must survive extraction or validation.</param>
/// <param name="Questions">Expected clarification needs.</param>
/// <param name="Candidates">Expected support decisions for particular candidates.</param>
/// <param name="Disposition">The expected overall outcome, when specified.</param>
/// <param name="AllowAdditionalGroundedClaims">Whether other claims backed by the source are permitted.</param>
public sealed record FactExpected(
    int Version,
    IReadOnlyList<string> RequiredAnchors,
    IReadOnlyList<string> ForbiddenAnchors,
    IReadOnlyList<string> PreservedSemantics,
    IReadOnlyList<FactQuestionExpectation> Questions,
    IReadOnlyList<FactCandidateExpectation> Candidates,
    string? Disposition,
    bool AllowAdditionalGroundedClaims);

/// <summary>Describes what a clarification question should resolve rather than prescribing its exact wording.</summary>
/// <param name="Reason">The expected reason for asking.</param>
/// <param name="SemanticNeed">The missing distinction the question should clarify.</param>
public sealed record FactQuestionExpectation(string Reason, string SemanticNeed);

/// <summary>Expected assessment of one candidate in the verifier input.</summary>
/// <param name="CandidateIndex">The index linking the expectation to its candidate.</param>
/// <param name="Supported">Whether the source is expected to support the candidate.</param>
/// <param name="ExpectedIssues">The issues the assessment should identify.</param>
public sealed record FactCandidateExpectation(int CandidateIndex, bool Supported, IReadOnlyList<string> ExpectedIssues);

/// <summary>Evidence produced during the evaluated fact run, separate from the expected outcome.</summary>
/// <param name="AnswerIdentities">Runtime answer identifiers mapped to clarification keys.</param>
/// <param name="CitedSpans">Text spans that can be traced to a source field or answer.</param>
/// <param name="VerifierCandidates">The candidates presented to the verifier.</param>
public sealed record FactRuntime(
    IReadOnlyList<FactAnswerIdentity> AnswerIdentities,
    IReadOnlyList<FactCitedSpan> CitedSpans,
    IReadOnlyList<FactCandidate> VerifierCandidates);

/// <summary>Links a runtime answer identifier to the clarification supplied in the input.</summary>
/// <param name="AnswerId">The runtime identifier assigned to the answer.</param>
/// <param name="ClarificationKey">The key of the corresponding clarification exchange.</param>
public sealed record FactAnswerIdentity(Guid AnswerId, string ClarificationKey);

/// <summary>Locates cited text in its source using UTF-16 code-unit offsets.</summary>
/// <param name="SpanId">The identifier used to cite this span.</param>
/// <param name="Field">The source text field containing the span.</param>
/// <param name="Kind">The category of source for the span.</param>
/// <param name="Utf16Start">The starting offset in UTF-16 code units.</param>
/// <param name="Utf16Length">The length in UTF-16 code units.</param>
/// <param name="AnswerId">The originating answer identifier for clarification evidence.</param>
/// <param name="Text">The exact text covered by the span.</param>
public sealed record FactCitedSpan(
    string SpanId,
    string Field,
    string Kind,
    int Utf16Start,
    int Utf16Length,
    Guid? AnswerId,
    string Text);

/// <summary>A fact candidate as presented to the verifier.</summary>
/// <param name="CandidateIndex">The index used by verifier assessments.</param>
/// <param name="Claim">The proposed factual assertion.</param>
/// <param name="EntityKey">The key identifying the claim's subject.</param>
/// <param name="EntityType">The category of the subject.</param>
/// <param name="SourceQuote">The excerpt offered as support.</param>
/// <param name="SourceKind">The reported origin of the excerpt.</param>
public sealed record FactCandidate(
    int CandidateIndex,
    string Claim,
    string EntityKey,
    string EntityType,
    string SourceQuote,
    string SourceKind);

/// <summary>The captured response from an extraction run.</summary>
/// <param name="Claims">The assertions returned by extraction.</param>
/// <param name="Questions">Clarifications requested instead of guessing missing evidence.</param>
public sealed record ExtractionAnswer(
    [property: JsonPropertyName("claims")] IReadOnlyList<FactClaim> Claims,
    [property: JsonPropertyName("questions")] IReadOnlyList<FactQuestion> Questions);

/// <summary>The captured response from a fact validation run.</summary>
/// <param name="Assessments">Support decisions and issues reported for candidates.</param>
/// <param name="Questions">Clarifications requested by the validator.</param>
public sealed record ValidationAnswer(
    [property: JsonPropertyName("assessments")] IReadOnlyList<FactAssessment> Assessments,
    [property: JsonPropertyName("questions")] IReadOnlyList<FactQuestion> Questions);

/// <summary>A claim and supporting quote returned by the extractor.</summary>
/// <param name="Claim">The assertion proposed for extraction.</param>
/// <param name="EntityKey">The key identifying the claim's subject.</param>
/// <param name="EntityType">The category of the subject.</param>
/// <param name="SourceQuote">The text the extractor cites in support of the claim.</param>
public sealed record FactClaim(
    [property: JsonPropertyName("claim")] string Claim,
    [property: JsonPropertyName("entityKey")] string EntityKey,
    [property: JsonPropertyName("entityType")] string EntityType,
    [property: JsonPropertyName("sourceQuote")] string SourceQuote);

/// <summary>A clarification question returned by an extractor or validator.</summary>
/// <param name="Key">The identifier used to associate a later answer with the question.</param>
/// <param name="Text">The question to ask.</param>
/// <param name="Reason">The reported reason clarification is needed.</param>
/// <param name="EvidenceIds">The evidence references motivating the question.</param>
public sealed record FactQuestion(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("evidenceIds")] IReadOnlyList<string> EvidenceIds);

/// <summary>A validator's assessment of one candidate and its cited evidence.</summary>
/// <param name="CandidateIndex">The index of the candidate being assessed.</param>
/// <param name="Supported">The validator's support decision.</param>
/// <param name="SupportScore">The numeric degree of support reported by the validator.</param>
/// <param name="Issues">Problems the validator identified.</param>
/// <param name="EvidenceIds">The evidence references cited for the assessment.</param>
public sealed record FactAssessment(
    [property: JsonPropertyName("candidateIndex")] int CandidateIndex,
    [property: JsonPropertyName("supported")] bool Supported,
    [property: JsonPropertyName("supportScore")] double SupportScore,
    [property: JsonPropertyName("issues")] IReadOnlyList<string> Issues,
    [property: JsonPropertyName("evidenceIds")] IReadOnlyList<string> EvidenceIds);
