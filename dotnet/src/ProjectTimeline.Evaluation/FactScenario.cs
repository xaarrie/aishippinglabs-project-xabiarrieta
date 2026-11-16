namespace ProjectTimeline.Evaluation;

public enum FactScenarioSourceKind { Entry, Clarification }
public enum FactScenarioQuestionReason { MissingInformation, AmbiguousReference }
public enum FactScenarioIssue { Numeric, Date, Actor, Negation, Unsupported }
public enum FactScenarioDisposition { Approved, NeedsClarification, Rejected }
public enum FactScenarioEvidenceField { Title, Content, Answer }

public sealed record FactScenarioSource(string Title, string Content);
public sealed record FactScenarioCandidate(string Claim, string EntityKey, string EntityType,
    string SourceQuote, FactScenarioSourceKind SourceKind);
public sealed record FactScenarioClarification(string Key, string Question, string Answer);

// Select literal text, never a runtime fingerprint or evidence ID. Answer requires ClarificationKey.
public sealed record FactScenarioEvidenceSelector(FactScenarioEvidenceField Field, string Quote,
    string? ClarificationKey = null);
public sealed record FactScenarioFinding(int CandidateIndex, FactScenarioCandidate Candidate,
    bool Supported, IReadOnlyList<FactScenarioIssue> Issues,
    IReadOnlyList<FactScenarioEvidenceSelector> Evidence);
public sealed record FactScenarioFeedbackQuestion(string Key, string Text, FactScenarioQuestionReason Reason,
    IReadOnlyList<FactScenarioEvidenceSelector> Evidence);
public sealed record FactScenarioFeedback(int Version, FactScenarioDisposition Disposition,
    IReadOnlyList<FactScenarioFinding> Findings, IReadOnlyList<FactScenarioFeedbackQuestion> Questions);
public sealed record FactScenarioInput(FactScenarioSource Source,
    IReadOnlyList<FactScenarioCandidate>? Candidates = null,
    IReadOnlyList<FactScenarioClarification>? Clarifications = null, FactScenarioFeedback? Feedback = null);

public sealed record FactScenarioQuestionExpectation(FactScenarioQuestionReason Reason, string SemanticNeed);
public sealed record FactScenarioCandidateExpectation(int CandidateIndex, bool Supported,
    IReadOnlyList<FactScenarioIssue> ExpectedIssues);

// Semantic seed rubric, not an exact response, exhaustive claim count, or support-score threshold.
public sealed record FactScenarioExpected(int Version, IReadOnlyList<string> RequiredAnchors,
    IReadOnlyList<string> ForbiddenAnchors, IReadOnlyList<string> PreservedSemantics,
    IReadOnlyList<FactScenarioQuestionExpectation> Questions,
    IReadOnlyList<FactScenarioCandidateExpectation> Candidates,
    FactScenarioDisposition? Disposition, bool AllowAdditionalGroundedClaims);
public sealed record FactScenario(FactScenarioInput Input, FactScenarioExpected Expected);
