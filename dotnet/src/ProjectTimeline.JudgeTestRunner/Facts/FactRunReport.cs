using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>The target or judge operation recorded in a fact report.</summary>
public enum FactRunMode
{
    /// <summary>Capture extraction responses.</summary>
    Extract,
    /// <summary>Capture verification responses.</summary>
    Validate,
    /// <summary>Judge captured extraction responses.</summary>
    JudgeExtract,
    /// <summary>Judge captured verification responses.</summary>
    JudgeValidate
}

/// <summary>Overall execution state, distinct from canonical publication.</summary>
public enum FactRunStatus
{
    /// <summary>All scenarios were processed, possibly with technical gaps.</summary>
    Completed,
    /// <summary>The caller cancelled execution.</summary>
    Cancelled,
    /// <summary>Execution or publication failed.</summary>
    Failed
}

/// <summary>Result of processing one scenario in the run.</summary>
public enum FactRowStatus
{
    /// <summary>The row produced an eligible response or judgment.</summary>
    Answer,
    /// <summary>A technical failure left a gap for this row.</summary>
    TechnicalFailure,
    /// <summary>Verification completed without a model response.</summary>
    NoModel,
    /// <summary>The caller cancelled while this row was active.</summary>
    Cancelled
}

/// <summary>Origin of a source evidence window.</summary>
public enum FactSpanKind
{
    /// <summary>Window from the entry title or content.</summary>
    Entry,
    /// <summary>Window from a saved clarification answer.</summary>
    Clarification
}

/// <summary>Production operation that produced a typed outcome.</summary>
public enum FactOutcomeKind
{
    /// <summary>Fact extraction.</summary>
    Extraction,
    /// <summary>Semantic verification.</summary>
    Verification
}

// This is an owned serialization contract, not a serialization of SDK/domain/DAL objects.
/// <summary>Report-safe codes describing a technical failure.</summary>
/// <param name="Code">Closed failure code for the operation.</param>
/// <param name="DiagnosticCode">Optional detail from the allowed diagnostic vocabulary.</param>
public sealed record FactFailureDto(string Code, string? DiagnosticCode);

/// <summary>Associates a production-shaped answer ID with its authored question key.</summary>
/// <param name="AnswerId">Identity assigned to the bound answer.</param>
/// <param name="ClarificationKey">Scenario key used to recover the answer text.</param>
public sealed record FactAnswerIdentity(Guid AnswerId, string ClarificationKey);

/// <summary>Locates an evidence window without duplicating its source text.</summary>
/// <param name="SpanId">Production evidence identifier.</param>
/// <param name="Field">Source field containing the window.</param>
/// <param name="Utf16Start">Start offset in UTF-16 code units.</param>
/// <param name="Utf16Length">Length in UTF-16 code units.</param>
/// <param name="Kind">Origin of the window.</param>
/// <param name="AnswerId">Bound answer identifier for an answer window.</param>
public sealed record FactSpanReference(string SpanId, FactScenarioEvidenceField Field, int Utf16Start,
    int Utf16Length, FactSpanKind Kind, Guid? AnswerId);

/// <summary>Ordered candidate as supplied to the production verifier.</summary>
/// <param name="CandidateIndex">Zero-based position in the verifier input.</param>
/// <param name="Claim">Candidate statement.</param>
/// <param name="EntityKey">Key of the candidate's entity.</param>
/// <param name="EntityType">Type of the candidate's entity.</param>
/// <param name="SourceQuote">Source quote associated with the candidate.</param>
/// <param name="SourceKind">Candidate provenance kind.</param>
public sealed record FactCandidateSnapshot(int CandidateIndex, string Claim, string EntityKey,
    string EntityType, string SourceQuote, FactScenarioSourceKind SourceKind);

/// <summary>Runtime provenance used to interpret and validate a captured response.</summary>
/// <param name="EntryId">Synthetic entry identity.</param>
/// <param name="JobId">Synthetic job identity.</param>
/// <param name="SourceFingerprint">Fingerprint of the entry source.</param>
/// <param name="EffectiveFingerprint">Fingerprint of the input bound to the job.</param>
/// <param name="AnswerIdentities">Bindings between answer IDs and authored keys.</param>
/// <param name="SourceSpans">References to production evidence windows.</param>
/// <param name="VerifierCandidates">Ordered candidates passed to verification.</param>
public sealed record FactRuntimeSnapshot(Guid EntryId, Guid JobId, string SourceFingerprint,
    string EffectiveFingerprint, IReadOnlyList<FactAnswerIdentity> AnswerIdentities,
    IReadOnlyList<FactSpanReference> SourceSpans, IReadOnlyList<FactCandidateSnapshot> VerifierCandidates)
{
    /// <summary>Projects the fixture's bound input and candidate order into the report contract.</summary>
    public static FactRuntimeSnapshot Capture(MaterializedFactScenario fixture)
    {
        // Use the same window generator production uses so response citations can be resolved later.
        var input = fixture.Source.Input ?? throw new InvalidOperationException("Bound input required.");
        return new(fixture.Source.EntryId, input.JobId, input.SourceFingerprint, input.EffectiveFingerprint,
            input.Answers.Select(a => new FactAnswerIdentity(a.Id, a.QuestionKey)).ToArray(),
            TimelineFactSourceEvidence.Create(fixture.Source).Select(s => new FactSpanReference(s.Id,
                Enum.Parse<FactScenarioEvidenceField>(s.Source), s.Start, s.Length,
                Enum.Parse<FactSpanKind>(s.SourceKind), s.AnswerId)).ToArray(),
            fixture.Candidates.Select((c, i) => new FactCandidateSnapshot(i, c.Claim, c.EntityKey,
                c.EntityType, c.SourceQuote, Enum.Parse<FactScenarioSourceKind>(c.SourceKind))).ToArray());
    }
}

/// <summary>Callback diagnostics kept apart from the canonical response.</summary>
/// <param name="Stage">Stage of the latest callback.</param>
/// <param name="CallbackCount">Number of callbacks observed.</param>
/// <param name="TextTruncated">Whether captured text was clipped.</param>
/// <param name="CallbackAdmittedJson">An admitted JSON object retained for diagnostics, when available.</param>
/// <param name="UnadmittedRawText">Bounded text from a pending or rejected callback.</param>
public sealed record FactCaptureSnapshot(FactCaptureStage Stage, int CallbackCount, bool TextTruncated,
    JsonElement? CallbackAdmittedJson, string? UnadmittedRawText);

/// <summary>Candidate returned by production extraction.</summary>
/// <param name="Claim">Extracted statement.</param>
/// <param name="EntityKey">Key of the candidate's entity.</param>
/// <param name="EntityType">Type of the candidate's entity.</param>
/// <param name="SourceQuote">Quote associated with the statement.</param>
/// <param name="SourceKind">Candidate provenance kind.</param>
public sealed record FactOutcomeCandidateDto(string Claim, string EntityKey, string EntityType,
    string SourceQuote, FactScenarioSourceKind SourceKind);

/// <summary>Entry clarification question returned by extraction.</summary>
/// <param name="Key">Question identity within the entry.</param>
/// <param name="Text">User-facing question text.</param>
public sealed record FactOutcomeEntryQuestionDto(string Key, string Text);

/// <summary>Clarification question with a reason and evidence references.</summary>
/// <param name="Key">Question identity within the result.</param>
/// <param name="Text">User-facing question text.</param>
/// <param name="Reason">Reason for asking the question.</param>
/// <param name="EvidenceIds">Source windows cited by the question.</param>
public sealed record FactOutcomeQuestionDto(string Key, string Text, FactScenarioQuestionReason Reason,
    IReadOnlyList<string> EvidenceIds);

/// <summary>Concrete evidence window recorded in an extraction outcome.</summary>
/// <param name="Id">Production evidence identifier.</param>
/// <param name="Source">Field containing the window.</param>
/// <param name="Start">UTF-16 start offset.</param>
/// <param name="Length">Length in UTF-16 code units.</param>
/// <param name="Text">Text reconstructed for the window.</param>
/// <param name="SourceKind">Origin of the window.</param>
/// <param name="AnswerId">Bound answer identity for an answer window.</param>
public sealed record FactOutcomeSpanDto(string Id, FactScenarioEvidenceField Source, int Start, int Length,
    string Text, FactSpanKind SourceKind, Guid? AnswerId);

/// <summary>Evidence windows associated with an extracted candidate.</summary>
/// <param name="CandidateIndex">Position in the extraction outcome's candidate list.</param>
/// <param name="PrimarySpanId">Identifier of the designated primary window.</param>
/// <param name="Spans">Evidence windows for the candidate.</param>
public sealed record FactOutcomeEvidenceDto(int CandidateIndex, string PrimarySpanId, IReadOnlyList<FactOutcomeSpanDto> Spans);

/// <summary>Verifier assessment of one input candidate.</summary>
/// <param name="CandidateIndex">Position in the verifier input.</param>
/// <param name="Supported">Whether the candidate was judged supported.</param>
/// <param name="SupportScore">Reported support score.</param>
/// <param name="Issues">Issues reported by verification.</param>
/// <param name="EvidenceIds">Source windows cited by the assessment.</param>
public sealed record FactOutcomeAssessmentDto(int CandidateIndex, bool Supported, double SupportScore,
    IReadOnlyList<FactScenarioIssue> Issues, IReadOnlyList<string> EvidenceIds);

/// <summary>Feedback assessment with the assessed candidate's text and identity.</summary>
/// <param name="CandidateIndex">Position of the original candidate.</param>
/// <param name="Claim">Assessed statement.</param>
/// <param name="EntityKey">Key of the assessed entity.</param>
/// <param name="EntityType">Type of the assessed entity.</param>
/// <param name="SourceQuote">Quote associated with the candidate.</param>
/// <param name="Supported">Whether the candidate was judged supported.</param>
/// <param name="SupportScore">Recorded support score.</param>
/// <param name="Issues">Issues recorded in the finding.</param>
/// <param name="EvidenceIds">Source windows cited by the finding.</param>
public sealed record FactOutcomeFindingDto(int CandidateIndex, string Claim, string EntityKey, string EntityType,
    string SourceQuote, bool Supported, double SupportScore, IReadOnlyList<FactScenarioIssue> Issues,
    IReadOnlyList<string> EvidenceIds);

/// <summary>Feedback returned alongside an extraction outcome and bound to a runtime source.</summary>
/// <param name="Version">Version of the feedback contract.</param>
/// <param name="GenerationId">Identity of the generation that owns the feedback.</param>
/// <param name="EntryId">Identity of the associated timeline entry.</param>
/// <param name="SourceFingerprint">Fingerprint of the entry source.</param>
/// <param name="EffectiveInputFingerprint">Fingerprint of the bound effective input.</param>
/// <param name="Disposition">Disposition recorded with the feedback.</param>
/// <param name="Findings">Assessments with their original candidate details.</param>
/// <param name="Questions">Clarification questions recorded in the feedback.</param>
public sealed record FactOutcomeFeedbackDto(int Version, Guid GenerationId, Guid EntryId, string SourceFingerprint,
    string EffectiveInputFingerprint, FactScenarioDisposition Disposition, IReadOnlyList<FactOutcomeFindingDto> Findings,
    IReadOnlyList<FactOutcomeQuestionDto> Questions);

/// <summary>Report representation of the typed extraction result.</summary>
/// <param name="Candidates">Candidates returned by the operation.</param>
/// <param name="Questions">Clarification questions for the entry.</param>
/// <param name="Evidence">Evidence recorded for candidates.</param>
/// <param name="Feedback">Optional feedback associated with the outcome.</param>
public sealed record FactExtractionOutcomeDto(IReadOnlyList<FactOutcomeCandidateDto> Candidates,
    IReadOnlyList<FactOutcomeEntryQuestionDto> Questions, IReadOnlyList<FactOutcomeEvidenceDto> Evidence,
    FactOutcomeFeedbackDto? Feedback);

/// <summary>Structured result returned by verification.</summary>
/// <param name="Assessments">Assessments of the verifier input candidates.</param>
/// <param name="Questions">Follow-up questions with their cited evidence.</param>
public sealed record FactVerificationResultDto(IReadOnlyList<FactOutcomeAssessmentDto> Assessments,
    IReadOnlyList<FactOutcomeQuestionDto> Questions);

/// <summary>Report representation of the typed verification outcome.</summary>
/// <param name="Disposition">Overall verification disposition.</param>
/// <param name="Result">Verification assessments and follow-up questions.</param>
public sealed record FactVerificationOutcomeDto(FactScenarioDisposition Disposition, FactVerificationResultDto Result);

/// <summary>Typed production outcome kept separate from the model's original response.</summary>
/// <param name="Kind">Operation that produced the outcome.</param>
/// <param name="Disposition">Overall disposition for verification, absent for extraction.</param>
/// <param name="CandidateCount">Count of extraction candidates or verification assessments.</param>
/// <param name="QuestionCount">Count of follow-up questions.</param>
/// <param name="Extraction">Outcome details for extraction only.</param>
/// <param name="Verification">Outcome details for verification only.</param>
public sealed record FactOutcomeSnapshot(FactOutcomeKind Kind, FactScenarioDisposition? Disposition,
    int CandidateCount, int QuestionCount, FactExtractionOutcomeDto? Extraction, FactVerificationOutcomeDto? Verification)
{
    /// <summary>Projects the domain extraction outcome into report-owned types.</summary>
    public static FactOutcomeSnapshot FromExtraction(TimelineFactExtractionOutcome outcome) => new(
        FactOutcomeKind.Extraction, null, outcome.Candidates.Count, outcome.Questions.Count,
        new(outcome.Candidates.Select(c => new FactOutcomeCandidateDto(c.Claim, c.EntityKey, c.EntityType,
                c.SourceQuote, Enum.Parse<FactScenarioSourceKind>(c.SourceKind))).ToArray(),
            outcome.Questions.Select(q => new FactOutcomeEntryQuestionDto(q.Key, q.Text)).ToArray(),
            outcome.Evidence.Select(e => new FactOutcomeEvidenceDto(e.CandidateIndex, e.PrimarySpanId,
                e.Spans.Select(s => new FactOutcomeSpanDto(s.Id, Enum.Parse<FactScenarioEvidenceField>(s.Source),
                    s.Start, s.Length, s.Text, Enum.Parse<FactSpanKind>(s.SourceKind), s.AnswerId)).ToArray())).ToArray(),
            outcome.Feedback is { } feedback ? Feedback(feedback) : null), null);

    /// <summary>Projects assessments and the verification disposition into report-owned types.</summary>
    public static FactOutcomeSnapshot FromVerification(TimelineFactVerificationOutcome outcome) => new(
        FactOutcomeKind.Verification, Enum.Parse<FactScenarioDisposition>(outcome.Disposition.ToString()),
        outcome.Result.Assessments.Count, outcome.Result.Questions.Count, null,
        new(Enum.Parse<FactScenarioDisposition>(outcome.Disposition.ToString()),
            new(outcome.Result.Assessments.Select(a => new FactOutcomeAssessmentDto(a.CandidateIndex, a.Supported,
                    a.SupportScore, a.Issues.Select(i => Enum.Parse<FactScenarioIssue>(i.ToString())).ToArray(), a.EvidenceIds.ToArray())).ToArray(),
                outcome.Result.Questions.Select(q => new FactOutcomeQuestionDto(q.Key, q.Text,
                    Enum.Parse<FactScenarioQuestionReason>(q.Reason), q.EvidenceIds.ToArray())).ToArray())));

    /// <summary>Copies feedback and its provenance into the report contract.</summary>
    private static FactOutcomeFeedbackDto Feedback(TimelineExtractionFeedback value) => new(value.Version,
        value.GenerationId, value.EntryId, value.SourceFingerprint, value.EffectiveInputFingerprint,
        Enum.Parse<FactScenarioDisposition>(value.Disposition), value.Findings.Select(f => new FactOutcomeFindingDto(
            f.CandidateIndex, f.Claim, f.EntityKey, f.EntityType, f.SourceQuote, f.Supported, f.SupportScore,
            f.Issues.Select(Enum.Parse<FactScenarioIssue>).ToArray(), f.EvidenceIds.ToArray())).ToArray(),
        value.Questions.Select(q => new FactOutcomeQuestionDto(q.Key, q.Text,
            Enum.Parse<FactScenarioQuestionReason>(q.Reason), q.EvidenceIds.ToArray())).ToArray());
}

/// <summary>Provenance, diagnostic state, and optional outcome for one processed row.</summary>
/// <param name="Number">Scenario number from the CSV.</param>
/// <param name="Question">Scenario question from the CSV.</param>
/// <param name="Category">Scenario category from the CSV.</param>
/// <param name="ScenarioType">Scenario type from the CSV.</param>
/// <param name="Runtime">Runtime provenance used for the row.</param>
/// <param name="RuntimeDigest">Digest binding the stored runtime payload.</param>
/// <param name="Status">Result of processing this row.</param>
/// <param name="Failure">Sanitized technical failure codes, if any.</param>
/// <param name="Capture">Response callback diagnostics.</param>
/// <param name="Outcome">Typed production outcome, when available.</param>
public sealed record FactRowDiagnostic(int Number, string Question, string Category, string ScenarioType,
    FactRuntimeSnapshot Runtime, string RuntimeDigest, FactRowStatus Status, FactFailureDto? Failure,
    FactCaptureSnapshot Capture, FactOutcomeSnapshot? Outcome);

/// <summary>Versioned local report for a fact suite or managed case.</summary>
/// <param name="SchemaVersion">Version of the report and digest contract.</param>
/// <param name="RunId">Identity assigned to this report's run.</param>
/// <param name="Mode">Target or judge operation.</param>
/// <param name="Status">Run execution status.</param>
/// <param name="Published">Whether the report marks the associated content as published.</param>
/// <param name="CsvSha256">Digest of the exact source CSV bytes.</param>
/// <param name="HumanContentDigest">Versioned digest of the associated human-role content.</param>
/// <param name="ScenarioCount">Number of scenarios expected in the report.</param>
/// <param name="Rows">Diagnostics for the rows that were processed.</param>
public sealed record FactRunReport(int SchemaVersion, Guid RunId, FactRunMode Mode, FactRunStatus Status,
    bool Published, string CsvSha256, string HumanContentDigest, int ScenarioCount,
    IReadOnlyList<FactRowDiagnostic> Rows)
{
    /// <summary>Readable legacy schema whose human-content digest does not bind input context.</summary>
    public const int LegacySchemaVersion = 1;

    /// <summary>Schema for new reports, including input in the human-content digest.</summary>
    public const int CurrentSchemaVersion = 2;
}

/// <summary>CLI outcome and final report for a legacy fact run.</summary>
/// <param name="ExitCode">Process status to return to the caller.</param>
/// <param name="Published">Whether canonical publication succeeded.</param>
/// <param name="ReportPath">Location of the reserved report.</param>
/// <param name="Report">Final report state returned by the runner.</param>
public sealed record FactRunResult(int ExitCode, bool Published, string ReportPath, FactRunReport Report);
