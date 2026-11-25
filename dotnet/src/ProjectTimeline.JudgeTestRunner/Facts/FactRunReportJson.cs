using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Strict local content binding. Digests are not signatures or historical authority.</summary>
public static class FactRunReportJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false,
        MaxDepth = 32,
        Converters = { new ClosedEnumConverterFactory() }
    };

    /// <summary>Validates a report before serializing it with the owned JSON contract.</summary>
    public static string Serialize(FactRunReport report)
    {
        Validate(report);
        return JsonSerializer.Serialize(report, Options);
    }

    /// <summary>Parses a report and checks its internal consistency.</summary>
    public static FactRunReport Parse(string json)
    {
        try
        {
            var report = JsonSerializer.Deserialize<FactRunReport>(json, Options) ?? throw Invalid();
            Validate(report);
            return report;
        }
        catch (JsonException)
        {
            throw Invalid();
        }
        catch (ArgumentException)
        {
            throw Invalid();
        }
    }

    /// <summary>Reads a report file through the same strict parser used for in-memory reports.</summary>
    public static FactRunReport ReadFile(string path) => Parse(File.ReadAllText(path));

    /// <summary>Deserializes the original response using camel-case model field names.</summary>
    internal static T ParseResponse<T>(JsonElement response) where T : class
    {
        try
        {
            return response.Deserialize<T>(new JsonSerializerOptions(Options) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }) ?? throw Invalid();
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    /// <summary>Computes the lower-case hexadecimal SHA-256 digest of exact bytes.</summary>
    public static string HashBytes(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Hashes runtime provenance as serialized by the report contract.</summary>
    public static string RuntimeDigest(FactRuntimeSnapshot runtime) => HashBytes(JsonSerializer.SerializeToUtf8Bytes(runtime, Options));

    /// <summary>Hashes the schema-specific human-role content in scenario-number order.</summary>
    public static string HumanDigest(IEnumerable<EvaluationEntry> entries, int schemaVersion)
    {
        if (schemaVersion is not (FactRunReport.LegacySchemaVersion or FactRunReport.CurrentSchemaVersion)) throw Invalid();

        // Bind stable case content, not timestamps or judge output.
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var entry in entries.Where(e => e.JudgeType == JudgeType.Human).OrderBy(e => e.Number))
            {
                writer.WriteStartObject();
                writer.WriteNumber("Number", entry.Number);
                writer.WriteString("Question", entry.Question);
                writer.WriteString("Category", entry.Category);
                writer.WriteString("ScenarioType", entry.ScenarioType);
                if (schemaVersion == FactRunReport.CurrentSchemaVersion)
                {
                    writer.WritePropertyName("Input");
                    if (entry.Input is { } input) WriteNormalized(writer, input);
                    else writer.WriteNullValue();
                }
                writer.WritePropertyName("Response");
                WriteNormalized(writer, entry.Response);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return HashBytes(buffer.ToArray());
    }

    /// <summary>Checks that a published target report matches the CSV and canonical responses to be judged.</summary>
    public static void ValidateForJudge(FactRunReport report, FactRunMode judgeMode, string csvSha256,
        IReadOnlyList<FactPreparedRow> rows, IReadOnlyList<EvaluationEntry> entries)
    {
        Validate(report);
        var expectedMode = judgeMode switch
        {
            FactRunMode.JudgeExtract => FactRunMode.Extract,
            FactRunMode.JudgeValidate => FactRunMode.Validate,
            _ => throw Invalid()
        };

        // Bind the entire target snapshot before checking individual row evidence.
        var humans = entries.Where(e => e.JudgeType == JudgeType.Human).ToArray();
        if (report.Mode != expectedMode || report.Status != FactRunStatus.Completed || !report.Published
            || report.CsvSha256 != csvSha256 || report.HumanContentDigest != HumanDigest(humans, report.SchemaVersion)
            || report.ScenarioCount != rows.Count || report.Rows.Count != rows.Count
            || humans.Length == 0 || humans.Length != report.Rows.Count(r => r.Status == FactRowStatus.Answer)) throw Invalid();

        foreach (var row in rows)
        {
            var diagnostic = report.Rows.SingleOrDefault(r => r.Number == row.Metadata.Number) ?? throw Invalid();
            if (diagnostic.Question != row.Metadata.Question || diagnostic.Category != row.Metadata.Category
                || diagnostic.ScenarioType != row.Metadata.ScenarioType) throw Invalid();
            ValidateRuntime(diagnostic.Runtime, row.Scenario);

            // Evidence text in an extraction report must match the original scenario slice.
            if (diagnostic.Outcome?.Extraction is { } extraction)
                foreach (var span in extraction.Evidence.SelectMany(e => e.Spans))
                {
                    var reference = diagnostic.Runtime.SourceSpans.Single(s => s.SpanId == span.Id);
                    var text = ResolveText(row.Scenario, diagnostic.Runtime, reference);
                    if (span.Text != text.Substring(span.Start, span.Length)) throw Invalid();
                }

            var human = humans.SingleOrDefault(h => h.Number == row.Metadata.Number);
            if (diagnostic.Status != FactRowStatus.Answer)
            {
                if (human is not null) throw Invalid();
                continue;
            }
            if (human is null || human.Question != diagnostic.Question || human.Category != diagnostic.Category
                || human.ScenarioType != diagnostic.ScenarioType || human.Response.ValueKind != JsonValueKind.Object) throw Invalid();
            // v1 did not bind Input. Only absent/null legacy context is exempt from the CSV check.
            if ((report.SchemaVersion == FactRunReport.CurrentSchemaVersion || human.Input is { ValueKind: not JsonValueKind.Null })
                && !SameInput(human.Input, row.Metadata.Input)) throw Invalid();
            _ = FactComparisonInput.CitedSpans(row.Scenario, diagnostic.Runtime, human.Response, expectedMode == FactRunMode.Validate);
        }
    }

    /// <summary>Compares input JSON, treating missing and explicit null as equivalent.</summary>
    private static bool SameInput(JsonElement? left, JsonElement? right)
    {
        // Missing and defined JSON null both serialize as Input:null.
        if (left is null || left.Value.ValueKind == JsonValueKind.Null)
            return right is null || right.Value.ValueKind == JsonValueKind.Null;
        return right is { } value && JsonElement.DeepEquals(left.Value, value);
    }

    /// <summary>Checks runtime identities, source coverage, and verifier order against the authored scenario.</summary>
    public static void ValidateRuntime(FactRuntimeSnapshot runtime, FactScenario scenario)
    {
        ValidateRuntimeShape(runtime);
        var clarifications = scenario.Input.Clarifications ?? [];
        if (runtime.AnswerIdentities.Count != clarifications.Count
            || runtime.AnswerIdentities.Any(a => a.AnswerId == Guid.Empty || a.AnswerId == runtime.EntryId || a.AnswerId == runtime.JobId
                || !clarifications.Any(c => c.Key == a.ClarificationKey))
            || runtime.AnswerIdentities.Select(a => a.AnswerId).Distinct().Count() != runtime.AnswerIdentities.Count
            || runtime.AnswerIdentities.Select(a => a.ClarificationKey).Distinct(StringComparer.Ordinal).Count() != runtime.AnswerIdentities.Count
            || runtime.SourceSpans.Select(s => s.SpanId).Distinct(StringComparer.Ordinal).Count() != runtime.SourceSpans.Count) throw Invalid();
        foreach (var span in runtime.SourceSpans)
        {
            if (string.IsNullOrWhiteSpace(span.SpanId) || !Enum.IsDefined(span.Field) || !Enum.IsDefined(span.Kind)) throw Invalid();
            var text = ResolveText(scenario, runtime, span);
            if (span.Utf16Start < 0 || span.Utf16Length <= 0 || span.Utf16Start > text.Length - span.Utf16Length
                || SplitsPair(text, span.Utf16Start) || SplitsPair(text, span.Utf16Start + span.Utf16Length)) throw Invalid();
        }
        // All original source/answer strings must be covered, not just the cited subset.
        CheckCoverage(FactScenarioEvidenceField.Title, null, scenario.Input.Source.Title);
        CheckCoverage(FactScenarioEvidenceField.Content, null, scenario.Input.Source.Content);
        foreach (var answer in runtime.AnswerIdentities)
            CheckCoverage(FactScenarioEvidenceField.Answer, answer.AnswerId, clarifications.Single(c => c.Key == answer.ClarificationKey).Answer);

        // Candidate indices in the response refer to this exact sequence.
        var candidates = scenario.Input.Candidates ?? [];
        if (runtime.VerifierCandidates.Count != candidates.Count) throw Invalid();
        for (var i = 0; i < candidates.Count; i++)
        {
            var a = candidates[i];
            var b = runtime.VerifierCandidates[i];
            if (b.CandidateIndex != i || b.Claim != a.Claim || b.EntityKey != a.EntityKey || b.EntityType != a.EntityType
                || b.SourceQuote != a.SourceQuote || b.SourceKind != FactScenarioSourceKind.Entry || a.SourceKind != FactScenarioSourceKind.Entry) throw Invalid();
        }

        // Require a complete partition: no gaps, overlaps, or missing tail text.
        void CheckCoverage(FactScenarioEvidenceField field, Guid? answerId, string text)
        {
            var end = 0;
            foreach (var span in runtime.SourceSpans.Where(s => s.Field == field && s.AnswerId == answerId).OrderBy(s => s.Utf16Start))
            {
                if (span.Utf16Start != end) throw Invalid();
                end += span.Utf16Length;
            }
            if (end != text.Length) throw Invalid();
        }
    }

    /// <summary>Checks intrinsic runtime constraints before binding to a particular scenario.</summary>
    private static void ValidateRuntimeShape(FactRuntimeSnapshot runtime)
    {
        if (runtime.EntryId == Guid.Empty || runtime.JobId == Guid.Empty || runtime.EntryId == runtime.JobId
            || !IsDigest(runtime.SourceFingerprint.ToLowerInvariant()) || !IsDigest(runtime.EffectiveFingerprint.ToLowerInvariant())
            || runtime.AnswerIdentities.Any(a => a is null || a.AnswerId == Guid.Empty || a.AnswerId == runtime.EntryId
                || a.AnswerId == runtime.JobId || string.IsNullOrWhiteSpace(a.ClarificationKey))
            || runtime.SourceSpans.Any(s => s is null || string.IsNullOrWhiteSpace(s.SpanId) || !Enum.IsDefined(s.Field)
                || !Enum.IsDefined(s.Kind) || s.Utf16Start < 0 || s.Utf16Length is < 1 or > 256
                || (s.Field == FactScenarioEvidenceField.Answer
                    ? s.Kind != FactSpanKind.Clarification || s.AnswerId is null
                    : s.Kind != FactSpanKind.Entry || s.AnswerId is not null))
            || runtime.AnswerIdentities.Select(a => a.AnswerId).Distinct().Count() != runtime.AnswerIdentities.Count
            || runtime.AnswerIdentities.Select(a => a.ClarificationKey).Distinct(StringComparer.Ordinal).Count() != runtime.AnswerIdentities.Count
            || runtime.SourceSpans.Select(s => s.SpanId).Distinct(StringComparer.Ordinal).Count() != runtime.SourceSpans.Count
            || runtime.SourceSpans.Any(s => s.AnswerId is { } id && !runtime.AnswerIdentities.Any(a => a.AnswerId == id))
            || runtime.VerifierCandidates.Count >= 200) throw Invalid();
        for (var i = 0; i < runtime.VerifierCandidates.Count; i++)
        {
            var c = runtime.VerifierCandidates[i];
            if (c is null || c.CandidateIndex != i || c.SourceKind != FactScenarioSourceKind.Entry
                || string.IsNullOrWhiteSpace(c.Claim) || string.IsNullOrWhiteSpace(c.EntityKey)
                || string.IsNullOrWhiteSpace(c.EntityType) || string.IsNullOrWhiteSpace(c.SourceQuote)) throw Invalid();
        }
    }

    /// <summary>Finds the full source string addressed by a span reference.</summary>
    internal static string ResolveText(FactScenario scenario, FactRuntimeSnapshot runtime, FactSpanReference span)
    {
        if (span.Field != FactScenarioEvidenceField.Answer)
        {
            if (span.Kind != FactSpanKind.Entry || span.AnswerId is not null) throw Invalid();
            return span.Field switch
            {
                FactScenarioEvidenceField.Title => scenario.Input.Source.Title,
                FactScenarioEvidenceField.Content => scenario.Input.Source.Content,
                _ => throw Invalid()
            };
        }
        if (span.Kind != FactSpanKind.Clarification || span.AnswerId is null) throw Invalid();
        var identity = runtime.AnswerIdentities.SingleOrDefault(a => a.AnswerId == span.AnswerId) ?? throw Invalid();
        return (scenario.Input.Clarifications ?? []).SingleOrDefault(c => c.Key == identity.ClarificationKey)?.Answer ?? throw Invalid();
    }

    /// <summary>Checks the report envelope and consistency among its status, rows, and outcomes.</summary>
    private static void Validate(FactRunReport report)
    {
        if (report.SchemaVersion is not (FactRunReport.LegacySchemaVersion or FactRunReport.CurrentSchemaVersion) || report.RunId == Guid.Empty || !Enum.IsDefined(report.Mode) || !Enum.IsDefined(report.Status)
            || report.ScenarioCount < 0 || report.Rows.Count > report.ScenarioCount || !IsDigest(report.CsvSha256)
            || !IsDigest(report.HumanContentDigest) || (report.Published && report.Status != FactRunStatus.Completed)
            || (report.Status == FactRunStatus.Completed && report.Rows.Count != report.ScenarioCount)
            || report.Rows.Any(r => r is null) || report.Rows.Select(r => r.Number).Distinct().Count() != report.Rows.Count) throw Invalid();
        foreach (var row in report.Rows)
        {
            if (row.Runtime is null || row.Capture is null || row.Question is null || row.Category is null || row.ScenarioType is null) throw Invalid();
            ValidateRuntimeShape(row.Runtime);
            if (row.Number <= 0 || !Enum.IsDefined(row.Status) || !IsDigest(row.RuntimeDigest)
                || row.RuntimeDigest != RuntimeDigest(row.Runtime) || !Enum.IsDefined(row.Capture.Stage) || row.Capture.CallbackCount < 0
                || (row.Capture.Stage == FactCaptureStage.NoResponse) != (row.Capture.CallbackCount == 0)
                || (row.Status == FactRowStatus.TechnicalFailure) != (row.Failure is not null)) throw Invalid();

            // Comparison judging does not capture another target response or typed fact outcome.
            var target = report.Mode is FactRunMode.Extract or FactRunMode.Validate;
            ValidateCapture(row.Capture);
            if (!target && (row.Outcome is not null || row.Capture.Stage != FactCaptureStage.NoResponse)) throw Invalid();
            if (row.Status == FactRowStatus.Cancelled && row.Outcome is not null) throw Invalid();
            if (report.Status == FactRunStatus.Completed && row.Status == FactRowStatus.Cancelled) throw Invalid();
            if (row.Status == FactRowStatus.NoModel && (report.Mode != FactRunMode.Validate || row.Runtime.VerifierCandidates.Count != 0
                || row.Capture.Stage != FactCaptureStage.NoResponse || row.Outcome is not { Kind: FactOutcomeKind.Verification,
                    Disposition: FactScenarioDisposition.Approved, CandidateCount: 0, QuestionCount: 0 })) throw Invalid();
            if (target && row.Status == FactRowStatus.Answer && (row.Capture.Stage != FactCaptureStage.CallbackAdmitted
                || row.Capture.TextTruncated || row.Outcome is null)) throw Invalid();
            if (target && row.Outcome is { } targetOutcome && (targetOutcome.Kind != (report.Mode == FactRunMode.Extract
                ? FactOutcomeKind.Extraction : FactOutcomeKind.Verification) || (targetOutcome.Kind == FactOutcomeKind.Extraction
                    ? targetOutcome.Disposition is not null : targetOutcome.Disposition is null))) throw Invalid();
            if (row.Failure is { } failure)
            {
                var safe = new TimelineFactProviderException(failure.Code, failure.DiagnosticCode);
                // Judge failures use a separate closed vocabulary, never arbitrary exception text.
                if (report.Mode is FactRunMode.JudgeExtract or FactRunMode.JudgeValidate)
                {
                    if (new ComparisonJudgeException(failure.Code).ReasonCode != failure.Code || failure.DiagnosticCode is not null) throw Invalid();
                }
                else if (safe.Code != failure.Code || safe.DiagnosticCode != failure.DiagnosticCode) throw Invalid();
            }
            if (row.Capture.CallbackAdmittedJson is { } json)
            {
                if (row.Capture.Stage != FactCaptureStage.CallbackAdmitted || row.Capture.TextTruncated
                    || json.ValueKind != JsonValueKind.Object || row.Status == FactRowStatus.Answer) throw Invalid();
                CheckJson(json);
            }
            if (row.Outcome is { } outcome) ValidateOutcome(outcome, row.Runtime);
        }
    }

    /// <summary>Checks that retained diagnostic text and JSON match the callback stage.</summary>
    private static void ValidateCapture(FactCaptureSnapshot capture)
    {
        var unadmitted = capture.Stage is FactCaptureStage.Captured or FactCaptureStage.CallbackRejected;
        if (unadmitted != (capture.UnadmittedRawText is not null)) throw Invalid();
        if (capture.Stage == FactCaptureStage.NoResponse && (capture.TextTruncated || capture.CallbackAdmittedJson is not null)) throw Invalid();
        if (unadmitted)
        {
            var text = capture.UnadmittedRawText!;
            if (text.Length > CapturingStructuredAgent.MaxDiagnosticTextCharacters || !WellFormedUtf16(text)
                || (capture.TextTruncated && text.Length < CapturingStructuredAgent.MaxDiagnosticTextCharacters - 1)
                || capture.CallbackAdmittedJson is not null) throw Invalid();
        }
    }

    /// <summary>Checks the typed outcome variant, its counts, and references into runtime provenance.</summary>
    private static void ValidateOutcome(FactOutcomeSnapshot outcome, FactRuntimeSnapshot runtime)
    {
        if (!Enum.IsDefined(outcome.Kind) || outcome.CandidateCount is < 0 or >= 200 || outcome.QuestionCount is < 0 or > 20
            || (outcome.Disposition is { } disposition && !Enum.IsDefined(disposition))) throw Invalid();
        var spans = runtime.SourceSpans.ToDictionary(s => s.SpanId, StringComparer.Ordinal);
        if (outcome.Kind == FactOutcomeKind.Extraction)
        {
            if (outcome.Extraction is not { } value || outcome.Verification is not null || outcome.Disposition is not null
                || value.Candidates is null || value.Questions is null || value.Evidence is null
                || outcome.CandidateCount != value.Candidates.Count || outcome.QuestionCount != value.Questions.Count
                || value.Candidates.Any(c => c is null) || value.Questions.Any(q => q is null)
                || value.Evidence.Any(e => e is null) || value.Questions.Count + runtime.AnswerIdentities.Count > 20
                || value.Questions.Select(q => q.Key).Distinct(StringComparer.Ordinal).Count() != value.Questions.Count
                || value.Evidence.Select(e => e.CandidateIndex).Distinct().Count() != value.Evidence.Count) throw Invalid();
            foreach (var c in value.Candidates)
            {
                ValidateCandidate(c.Claim, c.EntityKey, c.EntityType, c.SourceQuote);
                if (!Enum.IsDefined(c.SourceKind)) throw Invalid();
            }
            foreach (var q in value.Questions) ValidateQuestion(q.Key, q.Text);
            foreach (var e in value.Evidence)
            {
                if (e.CandidateIndex < 0 || e.CandidateIndex >= value.Candidates.Count || e.Spans is null || e.Spans.Count is < 1 or > 81
                    || e.Spans.Any(s => s is null) || e.Spans.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() != e.Spans.Count
                    || !e.Spans.Any(s => s.Id == e.PrimarySpanId)) throw Invalid();
                foreach (var s in e.Spans)
                    if (!spans.TryGetValue(s.Id, out var original) || s.Source != original.Field || s.Start != original.Utf16Start
                        || s.Length != original.Utf16Length || s.SourceKind != original.Kind || s.AnswerId != original.AnswerId
                        || s.Text is null || s.Text.Length != s.Length || !WellFormedUtf16(s.Text)) throw Invalid();
            }

            // Bind feedback to the recorded runtime identities and fingerprints before checking its findings.
            if (value.Feedback is { } feedback)
            {
                if (feedback.Version != 1 || feedback.GenerationId != runtime.JobId || feedback.EntryId != runtime.EntryId
                    || feedback.SourceFingerprint != runtime.SourceFingerprint || feedback.EffectiveInputFingerprint != runtime.EffectiveFingerprint
                    || feedback.Disposition is not (FactScenarioDisposition.Rejected or FactScenarioDisposition.NeedsClarification)
                    || feedback.Findings is null || feedback.Findings.Count is < 1 or >= 200 || feedback.Findings.Any(f => f is null)
                    || feedback.Findings.Select(f => f.CandidateIndex).Distinct().Count() != feedback.Findings.Count) throw Invalid();
                foreach (var f in feedback.Findings)
                {
                    ValidateCandidate(f.Claim, f.EntityKey, f.EntityType, f.SourceQuote);
                    ValidateAssessment(f.CandidateIndex, feedback.Findings.Count, f.Supported, f.SupportScore, f.Issues, f.EvidenceIds, spans);
                }
                ValidateQuestions(feedback.Questions, runtime, spans);
            }
        }
        else
        {
            if (outcome.Verification is not { } value || outcome.Extraction is not null || outcome.Disposition != value.Disposition
                || !Enum.IsDefined(value.Disposition) || value.Result is null || value.Result.Assessments is null
                || value.Result.Assessments.Any(a => a is null) || outcome.CandidateCount != value.Result.Assessments.Count
                || value.Result.Assessments.Count != runtime.VerifierCandidates.Count
                || value.Result.Assessments.Select(a => a.CandidateIndex).Distinct().Count() != value.Result.Assessments.Count
                || value.Result.Questions is null || outcome.QuestionCount != value.Result.Questions.Count) throw Invalid();
            foreach (var a in value.Result.Assessments)
                ValidateAssessment(a.CandidateIndex, value.Result.Assessments.Count, a.Supported, a.SupportScore, a.Issues, a.EvidenceIds, spans);
            ValidateQuestions(value.Result.Questions, runtime, spans);
        }
    }

    /// <summary>Checks the text bounds of a candidate stored in an outcome.</summary>
    private static void ValidateCandidate(string claim, string key, string type, string quote)
    {
        if (!BoundedText(claim, 4000) || !BoundedText(key, 300) || !BoundedText(type, 100) || !BoundedText(quote, 20000)) throw Invalid();
    }

    /// <summary>Checks a single question's key, length, and terminal question mark.</summary>
    private static void ValidateQuestion(string key, string text)
    {
        if (!BoundedText(key, 100) || !BoundedText(text, 2000) || !text.EndsWith("?", StringComparison.Ordinal)) throw Invalid();
    }

    /// <summary>Checks question uniqueness, shared capacity with saved answers, and cited evidence.</summary>
    private static void ValidateQuestions(IReadOnlyList<FactOutcomeQuestionDto> questions, FactRuntimeSnapshot runtime,
        IReadOnlyDictionary<string, FactSpanReference> spans)
    {
        if (questions is null || questions.Count + runtime.AnswerIdentities.Count > 20 || questions.Any(q => q is null)
            || questions.Select(q => q.Key).Distinct(StringComparer.Ordinal).Count() != questions.Count) throw Invalid();
        foreach (var q in questions)
        {
            ValidateQuestion(q.Key, q.Text);
            if (!Enum.IsDefined(q.Reason)) throw Invalid();
            ValidateEvidenceIds(q.EvidenceIds, true, spans);
        }
    }

    /// <summary>Checks an assessment's candidate index, score, issues, and evidence.</summary>
    private static void ValidateAssessment(int index, int count, bool supported, double score,
        IReadOnlyList<FactScenarioIssue> issues, IReadOnlyList<string> ids, IReadOnlyDictionary<string, FactSpanReference> spans)
    {
        if (index < 0 || index >= count || !double.IsFinite(score) || score is < 0 or > 1 || issues is null || issues.Count > 5
            || issues.Any(i => !Enum.IsDefined(i)) || issues.Distinct().Count() != issues.Count) throw Invalid();
        ValidateEvidenceIds(ids, supported, spans);
    }

    /// <summary>Checks that citations are known, unique, and present when required.</summary>
    private static void ValidateEvidenceIds(IReadOnlyList<string> ids, bool required, IReadOnlyDictionary<string, FactSpanReference> spans)
    {
        if (ids is null || ids.Count > 81 || (required && ids.Count == 0) || ids.Any(id => string.IsNullOrWhiteSpace(id) || !spans.ContainsKey(id))
            || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) throw Invalid();
    }

    /// <summary>Checks that text is nonblank, within its limit, and well-formed UTF-16.</summary>
    private static bool BoundedText(string value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && WellFormedUtf16(value);

    /// <summary>Rejects unpaired UTF-16 surrogate code units.</summary>
    private static bool WellFormedUtf16(string value)
    {
        for (var i = 0; i < value.Length; i++)
            if (char.IsHighSurrogate(value[i]))
            {
                if (++i >= value.Length || !char.IsLowSurrogate(value[i])) return false;
            }
            else if (char.IsLowSurrogate(value[i]))
                return false;
        return true;
    }

    /// <summary>Checks the format of a lower-case SHA-256 hex digest.</summary>
    private static bool IsDigest(string value) => value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>Checks whether a UTF-16 offset cuts through a surrogate pair.</summary>
    private static bool SplitsPair(string text, int index) => index > 0 && index < text.Length
        && char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]);

    /// <summary>Creates the shared validation error without echoing report content.</summary>
    internal static FormatException Invalid() => new("Invalid or unbound fact run report.");

    /// <summary>Rejects duplicate property names recursively in a JSON value.</summary>
    internal static void CheckJson(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var properties = element.EnumerateObject().ToArray();
            if (properties.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length) throw Invalid();
            foreach (var p in properties) CheckJson(p.Value);
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray())
                CheckJson(item);
    }

    /// <summary>Writes JSON for hashing with object properties sorted and array order preserved.</summary>
    private static void WriteNormalized(Utf8JsonWriter writer, JsonElement element)
    {
        CheckJson(element);
        if (element.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var p in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                writer.WritePropertyName(p.Name);
                WriteNormalized(writer, p.Value);
            }
            writer.WriteEndObject();
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in element.EnumerateArray())
                WriteNormalized(writer, item);
            writer.WriteEndArray();
        }
        else
            element.WriteTo(writer);
    }

    /// <summary>Provides strict string converters for enum properties in the report.</summary>
    private sealed class ClosedEnumConverterFactory : JsonConverterFactory
    {
        /// <summary>Identifies enum types supported by the factory.</summary>
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

        /// <summary>Constructs the strict converter for the requested enum type.</summary>
        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(ClosedEnumConverter<>).MakeGenericType(typeToConvert))!;
    }

    /// <summary>Restricts enum JSON to exact declared names.</summary>
    /// <typeparam name="T">The enum type being converted.</typeparam>
    private sealed class ClosedEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        /// <summary>Accepts an exact named value, not a number or a differently cased name.</summary>
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String || !Enum.TryParse<T>(reader.GetString(), false, out var value)
                || Enum.GetName(value) != reader.GetString()) throw new JsonException();
            return value;
        }
        /// <summary>Writes the declared name of a defined enum value.</summary>
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (!Enum.IsDefined(value)) throw new JsonException();
            writer.WriteStringValue(value.ToString());
        }
    }
}
