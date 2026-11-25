using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.FactsEvaluator;

public enum FactRunMode { Extract, Validate, JudgeExtract, JudgeValidate }
public enum FactRunStatus { Completed, Cancelled, Failed }
public enum FactRowStatus { Answer, TechnicalFailure, NoModel, Cancelled }
public enum FactSpanKind { Entry, Clarification }
public enum FactOutcomeKind { Extraction, Verification }

// This is an owned serialization contract, not a serialization of SDK/domain/DAL objects.
public sealed record FactFailureDto(string Code, string? DiagnosticCode);
public sealed record FactAnswerIdentity(Guid AnswerId, string ClarificationKey);
public sealed record FactSpanReference(string SpanId, FactScenarioEvidenceField Field, int Utf16Start,
    int Utf16Length, FactSpanKind Kind, Guid? AnswerId);
public sealed record FactCandidateSnapshot(int CandidateIndex, string Claim, string EntityKey,
    string EntityType, string SourceQuote, FactScenarioSourceKind SourceKind);
public sealed record FactRuntimeSnapshot(Guid EntryId, Guid JobId, string SourceFingerprint,
    string EffectiveFingerprint, IReadOnlyList<FactAnswerIdentity> AnswerIdentities,
    IReadOnlyList<FactSpanReference> SourceSpans, IReadOnlyList<FactCandidateSnapshot> VerifierCandidates)
{
    public static FactRuntimeSnapshot Capture(MaterializedFactScenario fixture)
    {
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
public sealed record FactCaptureSnapshot(FactCaptureStage Stage, int CallbackCount, bool TextTruncated,
    JsonElement? CallbackAdmittedJson, string? UnadmittedRawText);

public sealed record FactOutcomeCandidateDto(string Claim, string EntityKey, string EntityType,
    string SourceQuote, FactScenarioSourceKind SourceKind);
public sealed record FactOutcomeEntryQuestionDto(string Key, string Text);
public sealed record FactOutcomeQuestionDto(string Key, string Text, FactScenarioQuestionReason Reason,
    IReadOnlyList<string> EvidenceIds);
public sealed record FactOutcomeSpanDto(string Id, FactScenarioEvidenceField Source, int Start, int Length,
    string Text, FactSpanKind SourceKind, Guid? AnswerId);
public sealed record FactOutcomeEvidenceDto(int CandidateIndex, string PrimarySpanId, IReadOnlyList<FactOutcomeSpanDto> Spans);
public sealed record FactOutcomeAssessmentDto(int CandidateIndex, bool Supported, double SupportScore,
    IReadOnlyList<FactScenarioIssue> Issues, IReadOnlyList<string> EvidenceIds);
public sealed record FactOutcomeFindingDto(int CandidateIndex, string Claim, string EntityKey, string EntityType,
    string SourceQuote, bool Supported, double SupportScore, IReadOnlyList<FactScenarioIssue> Issues,
    IReadOnlyList<string> EvidenceIds);
public sealed record FactOutcomeFeedbackDto(int Version, Guid GenerationId, Guid EntryId, string SourceFingerprint,
    string EffectiveInputFingerprint, FactScenarioDisposition Disposition, IReadOnlyList<FactOutcomeFindingDto> Findings,
    IReadOnlyList<FactOutcomeQuestionDto> Questions);
public sealed record FactExtractionOutcomeDto(IReadOnlyList<FactOutcomeCandidateDto> Candidates,
    IReadOnlyList<FactOutcomeEntryQuestionDto> Questions, IReadOnlyList<FactOutcomeEvidenceDto> Evidence,
    FactOutcomeFeedbackDto? Feedback);
public sealed record FactVerificationResultDto(IReadOnlyList<FactOutcomeAssessmentDto> Assessments,
    IReadOnlyList<FactOutcomeQuestionDto> Questions);
public sealed record FactVerificationOutcomeDto(FactScenarioDisposition Disposition, FactVerificationResultDto Result);

public sealed record FactOutcomeSnapshot(FactOutcomeKind Kind, FactScenarioDisposition? Disposition,
    int CandidateCount, int QuestionCount, FactExtractionOutcomeDto? Extraction, FactVerificationOutcomeDto? Verification)
{
    public static FactOutcomeSnapshot FromExtraction(TimelineFactExtractionOutcome outcome) => new(
        FactOutcomeKind.Extraction, null, outcome.Candidates.Count, outcome.Questions.Count,
        new(outcome.Candidates.Select(c => new FactOutcomeCandidateDto(c.Claim, c.EntityKey, c.EntityType,
                c.SourceQuote, Enum.Parse<FactScenarioSourceKind>(c.SourceKind))).ToArray(),
            outcome.Questions.Select(q => new FactOutcomeEntryQuestionDto(q.Key, q.Text)).ToArray(),
            outcome.Evidence.Select(e => new FactOutcomeEvidenceDto(e.CandidateIndex, e.PrimarySpanId,
                e.Spans.Select(s => new FactOutcomeSpanDto(s.Id, Enum.Parse<FactScenarioEvidenceField>(s.Source),
                    s.Start, s.Length, s.Text, Enum.Parse<FactSpanKind>(s.SourceKind), s.AnswerId)).ToArray())).ToArray(),
            outcome.Feedback is { } feedback ? Feedback(feedback) : null), null);

    public static FactOutcomeSnapshot FromVerification(TimelineFactVerificationOutcome outcome) => new(
        FactOutcomeKind.Verification, Enum.Parse<FactScenarioDisposition>(outcome.Disposition.ToString()),
        outcome.Result.Assessments.Count, outcome.Result.Questions.Count, null,
        new(Enum.Parse<FactScenarioDisposition>(outcome.Disposition.ToString()),
            new(outcome.Result.Assessments.Select(a => new FactOutcomeAssessmentDto(a.CandidateIndex, a.Supported,
                    a.SupportScore, a.Issues.Select(i => Enum.Parse<FactScenarioIssue>(i.ToString())).ToArray(), a.EvidenceIds.ToArray())).ToArray(),
                outcome.Result.Questions.Select(q => new FactOutcomeQuestionDto(q.Key, q.Text,
                    Enum.Parse<FactScenarioQuestionReason>(q.Reason), q.EvidenceIds.ToArray())).ToArray())));

    private static FactOutcomeFeedbackDto Feedback(TimelineExtractionFeedback value) => new(value.Version,
        value.GenerationId, value.EntryId, value.SourceFingerprint, value.EffectiveInputFingerprint,
        Enum.Parse<FactScenarioDisposition>(value.Disposition), value.Findings.Select(f => new FactOutcomeFindingDto(
            f.CandidateIndex, f.Claim, f.EntityKey, f.EntityType, f.SourceQuote, f.Supported, f.SupportScore,
            f.Issues.Select(Enum.Parse<FactScenarioIssue>).ToArray(), f.EvidenceIds.ToArray())).ToArray(),
        value.Questions.Select(q => new FactOutcomeQuestionDto(q.Key, q.Text,
            Enum.Parse<FactScenarioQuestionReason>(q.Reason), q.EvidenceIds.ToArray())).ToArray());
}
public sealed record FactRowDiagnostic(int Number, string Question, string Category, string ScenarioType,
    FactRuntimeSnapshot Runtime, string RuntimeDigest, FactRowStatus Status, FactFailureDto? Failure,
    FactCaptureSnapshot Capture, FactOutcomeSnapshot? Outcome);
public sealed record FactRunReport(int SchemaVersion, Guid RunId, FactRunMode Mode, FactRunStatus Status,
    bool Published, string CsvSha256, string HumanContentDigest, int ScenarioCount,
    IReadOnlyList<FactRowDiagnostic> Rows)
{
    public const int LegacySchemaVersion = 1;
    public const int CurrentSchemaVersion = 2;
}
public sealed record FactRunResult(int ExitCode, bool Published, string ReportPath, FactRunReport Report);
