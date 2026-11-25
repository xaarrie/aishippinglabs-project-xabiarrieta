namespace ProjectTimeline.Evaluation;

/// <summary>Identifies whether a candidate claim cites the entry or a clarification.</summary>
public enum FactScenarioSourceKind
{
    /// <summary>The original entry.</summary>
    Entry,

    /// <summary>A clarification answer.</summary>
    Clarification
}

/// <summary>Classifies why a verification question is needed.</summary>
public enum FactScenarioQuestionReason
{
    /// <summary>Information needed for verification is absent.</summary>
    MissingInformation,

    /// <summary>A reference does not clearly identify what it means.</summary>
    AmbiguousReference
}

/// <summary>Classifies a problem with a candidate fact.</summary>
public enum FactScenarioIssue
{
    /// <summary>A problem with a number in the claim.</summary>
    Numeric,

    /// <summary>A problem with a date in the claim.</summary>
    Date,

    /// <summary>A problem with who performed or was involved in an action.</summary>
    Actor,

    /// <summary>A problem with whether the claim affirms or denies something.</summary>
    Negation,

    /// <summary>The available evidence does not support the claim.</summary>
    Unsupported
}

/// <summary>The overall outcome of fact verification.</summary>
public enum FactScenarioDisposition
{
    /// <summary>The candidates meet the verification criteria.</summary>
    Approved,

    /// <summary>Verification calls for additional answers.</summary>
    NeedsClarification,

    /// <summary>The candidates do not meet the verification criteria.</summary>
    Rejected
}

/// <summary>Identifies the field that must contain an evidence selector's literal quote.</summary>
public enum FactScenarioEvidenceField
{
    /// <summary>The source title.</summary>
    Title,

    /// <summary>The source content.</summary>
    Content,

    /// <summary>The answer from a keyed clarification.</summary>
    Answer
}

/// <summary>The original entry text supplied to a fact scenario.</summary>
/// <param name="Title">The source entry's title.</param>
/// <param name="Content">The source entry's body.</param>
public sealed record FactScenarioSource(string Title, string Content);

/// <summary>A candidate claim with its stated entity and citation.</summary>
/// <param name="Claim">The candidate fact as text.</param>
/// <param name="EntityKey">The candidate's key for the entity.</param>
/// <param name="EntityType">The candidate's classification of the entity.</param>
/// <param name="SourceQuote">The text the candidate cites for the claim.</param>
/// <param name="SourceKind">Whether the citation points to the entry or a clarification.</param>
public sealed record FactScenarioCandidate(
    string Claim,
    string EntityKey,
    string EntityType,
    string SourceQuote,
    FactScenarioSourceKind SourceKind);

/// <summary>A keyed answer to a clarification question.</summary>
/// <param name="Key">The key used to refer to this clarification within the scenario.</param>
/// <param name="Question">The question that was asked.</param>
/// <param name="Answer">The answer supplied as scenario context.</param>
public sealed record FactScenarioClarification(string Key, string Question, string Answer);

/// <summary>Locates evidence by literal text, without supplying a runtime fingerprint or evidence ID.</summary>
/// <param name="Field">The field in which to find the quote.</param>
/// <param name="Quote">The exact substring to locate.</param>
/// <param name="ClarificationKey">The clarification key, required for Answer and absent for other fields.</param>
public sealed record FactScenarioEvidenceSelector(
    FactScenarioEvidenceField Field,
    string Quote,
    string? ClarificationKey = null);

/// <summary>A prior verification finding about one candidate.</summary>
/// <param name="CandidateIndex">The zero-based index in the preceding candidate generation.</param>
/// <param name="Candidate">The candidate evaluated in that generation.</param>
/// <param name="Supported">Whether the finding considered the claim supported.</param>
/// <param name="Issues">The problems recorded by the finding.</param>
/// <param name="Evidence">Literal evidence selectors associated with the finding.</param>
public sealed record FactScenarioFinding(
    int CandidateIndex,
    FactScenarioCandidate Candidate,
    bool Supported,
    IReadOnlyList<FactScenarioIssue> Issues,
    IReadOnlyList<FactScenarioEvidenceSelector> Evidence);

/// <summary>A prior verification question with the evidence that led to it.</summary>
/// <param name="Key">The question's key within the preceding feedback.</param>
/// <param name="Text">The wording of the question.</param>
/// <param name="Reason">The kind of clarification needed.</param>
/// <param name="Evidence">Literal selectors grounding the question in the scenario.</param>
public sealed record FactScenarioFeedbackQuestion(
    string Key,
    string Text,
    FactScenarioQuestionReason Reason,
    IReadOnlyList<FactScenarioEvidenceSelector> Evidence);

/// <summary>Feedback from a preceding, non-approved candidate generation.</summary>
/// <param name="Version">The feedback format version.</param>
/// <param name="Disposition">The outcome of the preceding verification.</param>
/// <param name="Findings">The preceding findings by candidate index.</param>
/// <param name="Questions">The preceding requests for clarification.</param>
public sealed record FactScenarioFeedback(
    int Version,
    FactScenarioDisposition Disposition,
    IReadOnlyList<FactScenarioFinding> Findings,
    IReadOnlyList<FactScenarioFeedbackQuestion> Questions);

/// <summary>The source and optional context supplied to a fact scenario.</summary>
/// <param name="Source">The original entry text.</param>
/// <param name="Candidates">The candidates supplied for verification, if specified.</param>
/// <param name="Clarifications">The clarification answers already available, if specified.</param>
/// <param name="Feedback">The preceding verification feedback, if supplied.</param>
public sealed record FactScenarioInput(
    FactScenarioSource Source,
    IReadOnlyList<FactScenarioCandidate>? Candidates = null,
    IReadOnlyList<FactScenarioClarification>? Clarifications = null,
    FactScenarioFeedback? Feedback = null);

/// <summary>An expected clarification need rather than an exact question string.</summary>
/// <param name="Reason">The expected category of clarification.</param>
/// <param name="SemanticNeed">What the question needs to clarify.</param>
public sealed record FactScenarioQuestionExpectation(FactScenarioQuestionReason Reason, string SemanticNeed);

/// <summary>The expected support judgment and issues for a candidate in the input.</summary>
/// <param name="CandidateIndex">The zero-based index of the input candidate.</param>
/// <param name="Supported">Whether the candidate is expected to be supported.</param>
/// <param name="ExpectedIssues">The issues expected for the candidate.</param>
public sealed record FactScenarioCandidateExpectation(
    int CandidateIndex,
    bool Supported,
    IReadOnlyList<FactScenarioIssue> ExpectedIssues);

/// <summary>A semantic rubric, not an exact response, exhaustive claim count, or support-score threshold.</summary>
/// <param name="Version">The rubric format version.</param>
/// <param name="RequiredAnchors">Content anchors the result should include.</param>
/// <param name="ForbiddenAnchors">Content anchors the result should exclude.</param>
/// <param name="PreservedSemantics">Meanings the result should retain.</param>
/// <param name="Questions">Expected clarification needs.</param>
/// <param name="Candidates">Expected support judgments by input candidate index.</param>
/// <param name="Disposition">The expected verification outcome, absent for extraction.</param>
/// <param name="AllowAdditionalGroundedClaims">Whether the rubric permits other claims supported by the source.</param>
public sealed record FactScenarioExpected(
    int Version,
    IReadOnlyList<string> RequiredAnchors,
    IReadOnlyList<string> ForbiddenAnchors,
    IReadOnlyList<string> PreservedSemantics,
    IReadOnlyList<FactScenarioQuestionExpectation> Questions,
    IReadOnlyList<FactScenarioCandidateExpectation> Candidates,
    FactScenarioDisposition? Disposition,
    bool AllowAdditionalGroundedClaims);

/// <summary>A fact evaluation scenario with its input and semantic rubric kept separate.</summary>
/// <param name="Input">The source and context supplied to the operation being evaluated.</param>
/// <param name="Expected">The rubric used to assess the resulting behavior.</param>
public sealed record FactScenario(FactScenarioInput Input, FactScenarioExpected Expected);
