using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.DataAccessLogic;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using ProjectTimeline.Evaluation;
using ProjectTimeline.FactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks offline fact evaluation batches, publication, and strict separation of retained report layers.</summary>
[Collection(AgentTelemetryCollection.Name)]
public sealed class FactEvaluationRunnerTests
{
    /// <summary>Checks declared scenario numbers, a single original response per case, and a new report.</summary>
    [Fact]
    public async Task Batch_uses_declared_numbers_original_response_once_and_new_report()
    {
        var run = new FactTestRun();
        using var http = run.Http(_ => FactTestRun.Extraction);
        var exit = await run.Target(http);
        Assert.Equal(0, exit);
        Assert.Equal(2, run.Calls);
        var rows = (await new EvaluationFileStore(run.Comparison).ReadAsync()).Entries;
        Assert.Equal(new[] { 7, 42 }, rows.Select(x => x.Number).Order().ToArray());
        Assert.All(rows, x => { Assert.Equal(JudgeType.Human, x.JudgeType); Assert.Null(x.Rating); Assert.Null(x.Correction);
            Assert.Equal("", x.Explanation); Assert.True(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(FactTestRun.Extraction), x.Response)); });
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(run.Report));
        Assert.True(report.RootElement.GetProperty("Published").GetBoolean());
        Assert.Equal("Completed", report.RootElement.GetProperty("Status").GetString());
        var before = await File.ReadAllBytesAsync(run.Report);
        Assert.Equal(2, await run.Target(http));
        Assert.Equal(before, await File.ReadAllBytesAsync(run.Report));
        Assert.Equal(2, run.Calls);
    }

    /// <summary>Records technical failure as a gap and replaces only the human side of the comparison.</summary>
    [Fact]
    public async Task Technical_failure_is_a_gap_resets_only_Human_and_preserves_LLM()
    {
        var run = new FactTestRun();
        var store = new EvaluationFileStore(run.Comparison);
        var initial = await store.ReadAsync();
        var llm = EvaluationEntry.FromText(DateTimeOffset.UtcNow, 99, "old", "old", "old", JudgeType.LLM, "old", EvaluationRating.Bad);
        var withLlm = await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [llm], initial.Version);
        var staleHuman = EvaluationEntry.FromText(DateTimeOffset.UtcNow, 7, "old", "old", "old", JudgeType.Human, "old");
        var withHuman = await store.ReplaceJudgeEntriesAsync(JudgeType.Human, [staleHuman], withLlm.Version);
        await store.EditAnnotationAsync(new HumanRatingEdit(7, EvaluationRating.Bad, "old annotation"), withHuman.Version);
        using var http = run.Http(_ => run.Calls == 1 ? FactTestRun.Extraction : "not JSON");
        Assert.Equal(2, await run.Target(http));
        var rows = (await store.ReadAsync()).Entries;
        var human = Assert.Single(rows, x => x.JudgeType == JudgeType.Human);
        Assert.Equal(42, human.Number); Assert.Null(human.Rating); Assert.Equal("", human.Explanation);
        var report = FactRunReportJson.ReadFile(run.Report);
        Assert.Equal(2, report.SchemaVersion);
        Assert.Equal(FactRunReportJson.HumanDigest(rows, report.SchemaVersion), report.HumanContentDigest);
        Assert.Equal(EvaluationJsonl.Serialize(llm), EvaluationJsonl.Serialize(rows.Single(x => x.JudgeType == JudgeType.LLM)));
        Assert.DoesNotContain(rows, x => x.Explanation.Contains("ResponseSchema", StringComparison.Ordinal));
    }

    /// <summary>Keeps callback JSON as a diagnostic after typed or domain failure and binds the input's BOM bytes.</summary>
    [Fact]
    public async Task Typed_domain_failure_keeps_callback_JSON_diagnostic_only_and_UTF8_BOM_is_bound()
    {
        var run = new FactTestRun();
        await File.WriteAllTextAsync(run.Csv, await File.ReadAllTextAsync(run.Csv), new UTF8Encoding(true));
        using var http = run.Http(_ => run.Calls == 1 ? FactTestRun.Extraction : FactTestRun.Extraction.Replace("\"entityKey\":", "\"unknown\":true,\"entityKey\":"));
        Assert.Equal(2, await run.Target(http));
        var report = FactRunReportJson.ReadFile(run.Report);
        Assert.Equal(FactRunReportJson.HashBytes(await File.ReadAllBytesAsync(run.Csv)), report.CsvSha256);
        var failure = Assert.Single(report.Rows, r => r.Status == FactRowStatus.TechnicalFailure);
        Assert.Equal("InvalidResponse", failure.Failure!.Code);
        Assert.Equal("CandidateShape", failure.Failure.DiagnosticCode);
        Assert.NotNull(failure.Capture.CallbackAdmittedJson);
        var human = Assert.Single((await new EvaluationFileStore(run.Comparison).ReadAsync()).Entries);
        Assert.Equal(42, human.Number);
        Assert.False(human.Response.TryGetProperty("Candidates", out _));
    }

    /// <summary>Checks failed report writes stop canonical publication and remain observable.</summary>
    [Fact]
    public async Task Report_write_failure_is_visible_and_prevents_canonical_publication()
    {
        var run = new FactTestRun();
        await File.WriteAllTextAsync(run.Comparison, "\n");
        var options = FactEvaluatorCommand.Parse(["extract", "--input", run.Csv, "--output", run.Comparison, "--report", run.Report]);
        using var suite = await FactSuitePreparation.PrepareAsync(options);
        suite.Dispose(); // Deterministic report I/O fault, without permissions, races or filesystem deletion.
        using var http = run.Http(_ => FactTestRun.Extraction);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => FactEvaluationRunner.RunAsync(suite,
            () => FactEvaluationAgents.CreateOpenAI("offline", transport: http)));
        Assert.Equal("\n", await File.ReadAllTextAsync(run.Comparison));
        Assert.Equal(2, run.Calls);
    }

    /// <summary>Checks that a conflicting write neither retries the target nor publishes its batch.</summary>
    [Fact]
    public async Task Conflict_does_not_retry_or_publish_target_batch()
    {
        var run = new FactTestRun();
        const string changed = "\n";
        using var http = run.Http(_ => { File.WriteAllText(run.Comparison, changed); return FactTestRun.Extraction; });
        Assert.Equal(2, await run.Target(http));
        Assert.Equal(2, run.Calls);
        Assert.Equal(changed, await File.ReadAllTextAsync(run.Comparison));
    }

    /// <summary>Retains callback admission evidence after cancellation without recording a canonical answer.</summary>
    [Fact]
    public async Task Postcallback_native_cancellation_records_diagnostic_admission_without_canonical_answer()
    {
        var run = new FactTestRun();
        await File.WriteAllTextAsync(run.Comparison, "\n");
        using var cancellation = new CancellationTokenSource();
        using var http = run.Http(_ => FactTestRun.Extraction);
        var client = new CustomOpenAIClient("offline", http, isolateHarnessFacilities: true, telemetryOptions: new(false));
        Assert.Equal(130, await FactEvaluatorCommand.ExecuteAsync(["extract", "--input", run.Csv, "--output", run.Comparison, "--report", run.Report],
            TextWriter.Null, TextWriter.Null, _ => "offline", (_, model) => new FactEvaluationAgents(client, model,
                () => new CancelAfterRun(client, cancellation)), ct: cancellation.Token));
        Assert.Equal("\n", await File.ReadAllTextAsync(run.Comparison));
        var diagnostic = Assert.Single(FactRunReportJson.ReadFile(run.Report).Rows);
        Assert.Equal(FactRowStatus.Cancelled, diagnostic.Status);
        Assert.Equal(FactCaptureStage.CallbackAdmitted, diagnostic.Capture.Stage);
        Assert.NotNull(diagnostic.Capture.CallbackAdmittedJson);
        Assert.Null(diagnostic.Outcome);
    }

    /// <summary>Records empty verification as a separate no-model diagnostic rather than an Approved answer.</summary>
    [Fact]
    public async Task Empty_verifier_has_separate_no_model_diagnostics_not_Approved_answers()
    {
        var run = new FactTestRun(validation: true, empty: true);
        using var http = run.Http(_ => throw new InvalidOperationException("No HTTP permitted."));
        Assert.Equal(0, await run.Target(http, mode: "validate"));
        Assert.Equal(0, run.Calls);
        Assert.Empty((await new EvaluationFileStore(run.Comparison).ReadAsync()).Entries);
        var report = FactRunReportJson.ReadFile(run.Report);
        Assert.Equal(2, report.SchemaVersion);
        Assert.All(report.Rows, r => { Assert.Equal(FactRowStatus.NoModel, r.Status); Assert.Null(r.Failure); Assert.Equal(0, r.Capture.CallbackCount); });
    }

    /// <summary>Checks that generated report paths are distinct, reported, and never clobber earlier runs.</summary>
    [Fact]
    public async Task Derived_report_names_are_unique_and_printed_and_prior_reports_are_retained()
    {
        var run = new FactTestRun();
        using var http = run.Http(_ => FactTestRun.Extraction);
        using var output = new StringWriter();
        for (var i = 0; i < 2; i++)
            Assert.Equal(0, await FactEvaluatorCommand.ExecuteAsync(["extract", "--input", run.Csv, "--output", run.Comparison],
                output, TextWriter.Null, _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, http)));
        var reports = Directory.GetFiles(run.DirectoryPath, "*.report.json");
        Assert.Equal(2, reports.Length);
        Assert.All(reports, p => Assert.Contains(p, output.ToString()));
    }

    /// <summary>Checks that pre-cancellation avoids preparation side effects, credential reads, and report reservation.</summary>
    [Fact]
    public async Task Cancellation_before_preparation_does_not_read_credentials_or_reserve_report()
    {
        var run = new FactTestRun();
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Equal(130, await FactEvaluatorCommand.ExecuteAsync(["extract", "--input", run.Csv, "--output", run.Comparison],
            TextWriter.Null, TextWriter.Null, _ => throw new InvalidOperationException("No credentials."), ct: cancelled.Token));
        Assert.Empty(Directory.GetFiles(run.DirectoryPath, "*.report.json"));
        Assert.False(File.Exists(run.Comparison));
    }

    /// <summary>Preserves the canonical comparison when the caller cancels during the batch.</summary>
    [Fact]
    public async Task Caller_cancellation_mid_batch_keeps_original_canonical()
    {
        var run = new FactTestRun();
        await File.WriteAllTextAsync(run.Comparison, "\n");
        using var cancellation = new CancellationTokenSource();
        using var http = run.Http(_ => { cancellation.Cancel(); return FactTestRun.Extraction; });
        Assert.Equal(130, await run.Target(http, cancellation.Token));
        Assert.Equal("\n", await File.ReadAllTextAsync(run.Comparison));
        Assert.Equal(1, run.Calls);
    }
    /// <summary>Round-trips bounded unadmitted text as a diagnostic rather than an answer.</summary>
    [Theory]
    [InlineData("non-json")]
    [InlineData("schema")]
    [InlineData("long")]
    public async Task Report_roundtrip_retains_bounded_unadmitted_model_text_not_an_answer(string mode)
    {
        var run = new FactTestRun();
        var raw = mode switch
        {
            "schema" => "{\"notTheSchema\":\"REJECTED_MODEL_DIAGNOSTIC\"}",
            "long" => new string('x', CapturingStructuredAgent.MaxDiagnosticTextCharacters - 1) + char.ConvertFromUtf32(0x1F642) + "tail",
            _ => "REJECTED_MODEL_DIAGNOSTIC non-JSON"
        };
        using var http = run.Http(_ => raw);
        Assert.Equal(2, await run.Target(http));
        var typed = FactRunReportJson.ReadFile(run.Report);
        Assert.All(typed.Rows, row =>
        {
            Assert.Equal(new FactFailureDto("InvalidResponse", "ResponseSchema"), row.Failure);
            Assert.Equal(mode == "long" ? raw[..(CapturingStructuredAgent.MaxDiagnosticTextCharacters - 1)] : raw, row.Capture.UnadmittedRawText);
            Assert.Null(row.Outcome);
        });
        var roundtrip = FactRunReportJson.Serialize(typed);
        using var document = JsonDocument.Parse(roundtrip);
        foreach (var row in document.RootElement.GetProperty("Rows").EnumerateArray())
        {
            Assert.Equal("InvalidResponse", row.GetProperty("Failure").GetProperty("Code").GetString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("Outcome").ValueKind);
            var capture = row.GetProperty("Capture");
            Assert.Equal("CallbackRejected", capture.GetProperty("Stage").GetString());
            Assert.Equal(1, capture.GetProperty("CallbackCount").GetInt32());
            Assert.Equal(mode == "long", capture.GetProperty("TextTruncated").GetBoolean());
            Assert.True(capture.TryGetProperty("UnadmittedRawText", out var persisted), "Bounded rejected model text must survive the report roundtrip.");
            Assert.Equal(mode == "long" ? raw[..(CapturingStructuredAgent.MaxDiagnosticTextCharacters - 1)] : raw, persisted.GetString());
        }
        Assert.Empty((await new EvaluationFileStore(run.Comparison).ReadAsync()).Entries);
    }

    /// <summary>Retains rejected callback text when native cancellation or timeout occurs afterward.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_cancel_or_timeout_after_rejected_callback_retains_snapshot_text(bool cancel)
    {
        var run = new FactTestRun();
        await File.WriteAllTextAsync(run.Comparison, "\n");
        const string raw = "REJECTED_MODEL_DIAGNOSTIC before interruption";
        using var cancellation = new CancellationTokenSource();
        using var http = run.Http(_ => raw);
        var client = new CustomOpenAIClient("offline", http, true, new(false));
        Assert.Equal(cancel ? 130 : 2, await FactEvaluatorCommand.ExecuteAsync(["extract", "--input", run.Csv,
            "--output", run.Comparison, "--report", run.Report, "--timeout-seconds", "1"], TextWriter.Null, TextWriter.Null,
            _ => "offline", (_, model) => new FactEvaluationAgents(client, model,
                () => new InterruptRejected(client, cancel ? cancellation : null)), ct: cancellation.Token));
        using var document = JsonDocument.Parse(FactRunReportJson.Serialize(FactRunReportJson.ReadFile(run.Report)));
        foreach (var row in document.RootElement.GetProperty("Rows").EnumerateArray())
        {
            var capture = row.GetProperty("Capture");
            Assert.Equal("CallbackRejected", capture.GetProperty("Stage").GetString());
            Assert.True(capture.TryGetProperty("UnadmittedRawText", out var text), "Cancellation/timeout must preserve the native capture snapshot.");
            Assert.Equal(raw, text.GetString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("Outcome").ValueKind);
            Assert.Equal(cancel ? "Cancelled" : "TechnicalFailure", row.GetProperty("Status").GetString());
        }
        if (cancel) Assert.Equal("\n", await File.ReadAllTextAsync(run.Comparison));
        else Assert.Empty((await new EvaluationFileStore(run.Comparison).ReadAsync()).Entries);
    }

    /// <summary>Checks that persisted extraction outcomes retain claims and feedback detail rather than just totals.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Report_persists_complete_native_extraction_outcome_not_only_counts(bool ask)
    {
        var run = new FactTestRun();
        using var http = run.Http(request =>
        {
            if (!ask) return FactTestRun.Extraction;
            using var envelope = JsonDocument.Parse(request);
            using var input = JsonDocument.Parse(envelope.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!);
            return JsonSerializer.Serialize(new { claims = Array.Empty<object>(), questions = new[] { new {
                key = "gap", text = "Who owns the pilot?", reason = "MissingInformation",
                evidenceIds = new[] { input.RootElement.GetProperty("sourceSpans")[0].GetProperty("id").GetString() } } } });
        });
        Assert.Equal(0, await run.Target(http));
        using var document = JsonDocument.Parse(FactRunReportJson.Serialize(FactRunReportJson.ReadFile(run.Report)));
        foreach (var row in document.RootElement.GetProperty("Rows").EnumerateArray())
        {
            var outcome = row.GetProperty("Outcome");
            Assert.True(outcome.TryGetProperty("Extraction", out var extraction), "Full owned extraction outcome must persist separately from Response.");
            Assert.Equal(ask ? 0 : 1, extraction.GetProperty("Candidates").GetArrayLength());
            if (!ask) Assert.Equal("Content", extraction.GetProperty("Candidates")[0].GetProperty("Claim").GetString());
            else Assert.Equal("Who owns the pilot?", extraction.GetProperty("Questions")[0].GetProperty("Text").GetString());
            Assert.Empty(extraction.GetProperty("Evidence").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, extraction.GetProperty("Feedback").ValueKind);
        }
    }

    /// <summary>Checks that provider exception text, error bodies, and credentials are omitted from reports and telemetry.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HTTP_provider_exception_or_body_and_key_never_enter_reports_or_telemetry(bool body)
    {
        var stopped = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("ProjectTimeline.Agents", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Enqueue
        };
        ActivitySource.AddActivityListener(listener);
        var run = new FactTestRun();
        using var http = new HttpClient(new ProviderFailureHandler(body));
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(2, await FactEvaluatorCommand.ExecuteAsync(["extract", "--input", run.Csv, "--output", run.Comparison,
            "--report", run.Report], output, error, _ => "PROVIDER_PRIVATE_KEY_CANARY",
            (key, model) => FactEvaluationAgents.CreateOpenAI(key, model, http)));
        var report = await File.ReadAllTextAsync(run.Report);
        Assert.DoesNotContain("PROVIDER_PRIVATE", report + output + error);
        Assert.NotEmpty(stopped);
        var telemetry = string.Join("\n", stopped.Select(a => a.DisplayName + " " + a.StatusDescription + " " +
            string.Join(" ", a.TagObjects.Select(t => t.Key + "=" + t.Value)) + " " +
            string.Join(" ", a.Events.Select(e => e.Name + string.Join(" ", e.Tags.Select(t => t.Key + "=" + t.Value))))));
        Assert.DoesNotContain("PROVIDER_PRIVATE", telemetry);
    }

    /// <summary>Round-trips native grounding, rejection, and clarification evidence in the owned extraction projection.</summary>
    [Theory]
    [InlineData("grounded")]
    [InlineData("rejected")]
    [InlineData("clarification")]
    public void Owned_extraction_projection_roundtrips_every_native_evidence_and_feedback_field(string kind)
    {
        var fixture = new FactScenarioMaterializer().Materialize(new FactScenario(
            new(new("Title", "Content"), Clarifications: [new("owner", "Who owns it?", "Nela owns it.")]),
            new(1, [], [], [], [], [], null, true)));
        var spans = TimelineFactSourceEvidence.Create(fixture.Source);
        var answer = spans.Single(s => s.Source == "Answer");
        var content = spans.Single(s => s.Source == "Content");
        TimelineFactExtractionOutcome original;
        if (kind == "grounded")
            original = new([new("Nela owns it.", "pilot", "Thing", answer.Text, "Clarification")], [],
                [new(0, answer.Id, [answer, content])]);
        else
        {
            var questions = kind == "clarification"
                ? new[] { new TimelineExtractionFeedbackQuestion("gap", "Who owns the pilot?", "MissingInformation", [answer.Id]) } : [];
            var input = fixture.Source.Input!;
            var feedback = new TimelineExtractionFeedback(1, input.JobId, fixture.Source.EntryId, input.SourceFingerprint,
                input.EffectiveFingerprint, kind == "clarification" ? "NeedsClarification" : "Rejected",
                [new(0, "Unsupported pilot claim", "pilot", "Thing", content.Text, false, 0.25, ["Unsupported"], [content.Id])], questions);
            TimelineExtractionFeedbackCodec.Validate(feedback, fixture.Job, fixture.Entry, input);
            original = new([], questions.Select(q => new TimelineEntryQuestion(q.Key, q.Text)).ToArray(), [], feedback);
        }
        var report = ReportWithOutcome(fixture, FactOutcomeSnapshot.FromExtraction(original));
        var json = FactRunReportJson.Serialize(report);
        var restored = FactRunReportJson.Parse(json);
        Assert.Equal(json, FactRunReportJson.Serialize(restored));
        var extraction = restored.Rows[0].Outcome!.Extraction!;
        Assert.Equal(original.Questions.Select(q => (q.Key, q.Text)), extraction.Questions.Select(q => (q.Key, q.Text)));
        if (kind == "grounded")
        {
            Assert.Equal(new FactOutcomeCandidateDto("Nela owns it.", "pilot", "Thing", answer.Text, FactScenarioSourceKind.Clarification), Assert.Single(extraction.Candidates));
            var evidence = Assert.Single(extraction.Evidence);
            Assert.Equal(0, evidence.CandidateIndex); Assert.Equal(answer.Id, evidence.PrimarySpanId);
            Assert.Equal(new[] { answer, content }.Select(s => (s.Id, s.Source, s.Start, s.Length, s.Text, s.SourceKind, s.AnswerId)),
                evidence.Spans.Select(s => (s.Id, s.Source.ToString(), s.Start, s.Length, s.Text, s.SourceKind.ToString(), s.AnswerId)));
            Assert.Null(extraction.Feedback);
        }
        else
        {
            var expected = original.Feedback!; var actual = extraction.Feedback!;
            Assert.Equal(expected.Version, actual.Version); Assert.Equal(expected.GenerationId, actual.GenerationId);
            Assert.Equal(expected.EntryId, actual.EntryId); Assert.Equal(expected.SourceFingerprint, actual.SourceFingerprint);
            Assert.Equal(expected.EffectiveInputFingerprint, actual.EffectiveInputFingerprint); Assert.Equal(expected.Disposition, actual.Disposition.ToString());
            var finding = Assert.Single(actual.Findings);
            Assert.Equal((0, "Unsupported pilot claim", "pilot", "Thing", content.Text, false, 0.25),
                (finding.CandidateIndex, finding.Claim, finding.EntityKey, finding.EntityType, finding.SourceQuote, finding.Supported, finding.SupportScore));
            Assert.Equal(new[] { FactScenarioIssue.Unsupported }, finding.Issues); Assert.Equal(new[] { content.Id }, finding.EvidenceIds);
            if (kind == "clarification")
            {
                var question = Assert.Single(actual.Questions);
                Assert.Equal(("gap", "Who owns the pilot?", FactScenarioQuestionReason.MissingInformation), (question.Key, question.Text, question.Reason));
                Assert.Equal(new[] { answer.Id }, question.EvidenceIds);
            }
            else Assert.Empty(actual.Questions);
        }
    }

    /// <summary>Requires both writer and reader to reject inconsistent outcome, capture, and evidence layers.</summary>
    [Theory]
    [InlineData("count")]
    [InlineData("missing-detail")]
    [InlineData("wrong-kind")]
    [InlineData("cancelled-outcome")]
    [InlineData("raw-on-admitted")]
    [InlineData("missing-raw")]
    [InlineData("oversize-raw")]
    [InlineData("truncated-short")]
    [InlineData("split-surrogate")]
    [InlineData("span-range")]
    [InlineData("unresolved-evidence")]
    public void Strict_report_rejects_inconsistent_retained_layers_on_write_and_read(string mutation)
    {
        var fixture = new FactScenarioMaterializer().Materialize(new FactScenario(new(new("Title", "Content")), new(1, [], [], [], [], [], null, true)));
        var span = TimelineFactSourceEvidence.Create(fixture.Source).Single(s => s.Source == "Content");
        var projection = FactOutcomeSnapshot.FromExtraction(new([new("Content", "item", "Thing", "Content")], [], [new(0, span.Id, [span])]));
        var report = ReportWithOutcome(fixture, projection); var row = report.Rows[0];
        if (mutation is "missing-raw" or "oversize-raw" or "truncated-short" or "split-surrogate")
            row = row with { Status = FactRowStatus.TechnicalFailure, Failure = new("InvalidResponse", "ResponseSchema"), Outcome = null,
                Capture = new(FactCaptureStage.CallbackRejected, 1, mutation == "truncated-short", null,
                    mutation switch { "missing-raw" => null, "oversize-raw" => new string('x', 16385),
                        "split-surrogate" => new string((char)0xD800, 1), _ => "short" }) };
        else if (mutation == "raw-on-admitted") row = row with { Capture = row.Capture with { UnadmittedRawText = "not admitted" } };
        else if (mutation == "cancelled-outcome") { report = report with { Status = FactRunStatus.Cancelled }; row = row with { Status = FactRowStatus.Cancelled }; }
        else
        {
            projection = mutation switch
            {
                "count" => projection with { CandidateCount = 2 },
                "missing-detail" => projection with { Extraction = null },
                "wrong-kind" => projection with { Kind = FactOutcomeKind.Verification },
                "span-range" => projection with { Extraction = projection.Extraction! with { Evidence = [new(0, span.Id,
                    [projection.Extraction!.Evidence[0].Spans[0] with { Start = 1 }])] } },
                _ => projection with { Extraction = projection.Extraction! with { Evidence = [new(0, "unknown",
                    [projection.Extraction!.Evidence[0].Spans[0] with { Id = "unknown" }])] } }
            };
            row = row with { Outcome = projection };
        }
        report = report with { Rows = [row] };
        Assert.Throws<FormatException>(() => FactRunReportJson.Serialize(report));
        var malformed = JsonSerializer.Serialize(report, new JsonSerializerOptions
        { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
        if (mutation == "split-surrogate")
        {
            // The ordinary serializer repairs lone code units; preserve a real malformed JSON escape for the reader probe.
            Assert.Contains("\\uFFFD", malformed);
            malformed = malformed.Replace("\\uFFFD", "\\uD800", StringComparison.Ordinal);
        }
        Assert.Throws<FormatException>(() => FactRunReportJson.Parse(malformed));
    }

    /// <summary>Round-trips pending capture text but rejects records missing the required capture fields.</summary>
    [Fact]
    public void Captured_pending_text_roundtrips_but_missing_new_required_fields_are_rejected()
    {
        var fixture = new FactScenarioMaterializer().Materialize(new FactScenario(new(new("Title", "Content")), new(1, [], [], [], [], [], null, true)));
        var report = ReportWithOutcome(fixture, FactOutcomeSnapshot.FromExtraction(new([], [], [])));
        report = report with { Status = FactRunStatus.Cancelled, Rows = [report.Rows[0] with { Status = FactRowStatus.Cancelled,
            Outcome = null, Capture = new(FactCaptureStage.Captured, 1, false, null, "pending model text") }] };
        var text = FactRunReportJson.Serialize(report);
        Assert.Equal("pending model text", FactRunReportJson.Parse(text).Rows[0].Capture.UnadmittedRawText);
        Assert.Throws<FormatException>(() => FactRunReportJson.Parse(text.Replace(",\"UnadmittedRawText\":\"pending model text\"", "", StringComparison.Ordinal)));
        var completed = FactRunReportJson.Serialize(ReportWithOutcome(fixture, FactOutcomeSnapshot.FromExtraction(new([], [], []))));
        Assert.Throws<FormatException>(() => FactRunReportJson.Parse(completed.Replace(",\"Verification\":null", "", StringComparison.Ordinal)));
    }

    /// <summary>Confines retained raw diagnostics to the report rather than exposing them to the judge, console, or telemetry.</summary>
    [Fact]
    public async Task Retained_raw_diagnostic_stays_out_of_judge_projection_console_and_native_telemetry()
    {
        var stopped = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("ProjectTimeline.Agents", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Enqueue
        };
        ActivitySource.AddActivityListener(listener);
        var run = new FactTestRun();
        const string raw = "RAW_MODEL_DIAGNOSTIC_CANARY";
        using var http = run.Http(_ => run.Calls == 1 ? FactTestRun.Extraction : raw);
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(2, await FactEvaluatorCommand.ExecuteAsync(["extract", "--input", run.Csv, "--output", run.Comparison,
            "--report", run.Report], output, error, _ => "offline", (key, model) => FactEvaluationAgents.CreateOpenAI(key, model, http)));
        var source = FactRunReportJson.ReadFile(run.Report);
        Assert.Equal(raw, source.Rows.Single(r => r.Status == FactRowStatus.TechnicalFailure).Capture.UnadmittedRawText);
        Assert.DoesNotContain(raw, output.ToString() + error);
        using var suite = await FactSuitePreparation.PrepareAsync(FactEvaluatorCommand.Parse(["judge-extract", "--input", run.Csv,
            "--comparison", run.Comparison, "--source-report", run.Report]));
        Assert.Single(suite.Cases);
        var judged = await FactComparisonRunner.RunAsync(suite, (input, _) =>
        {
            var payload = input.Payload.GetRawText();
            Assert.DoesNotContain(raw, payload); Assert.DoesNotContain("INJECT_", payload);
            Assert.DoesNotContain("UnadmittedRawText", payload); Assert.DoesNotContain("CallbackAdmittedJson", payload);
            return Task.FromResult(new ProjectTimeline.EvaluationAgents.ComparisonJudgment(EvaluationRating.Good, "Original answer supported."));
        });
        Assert.Equal(0, judged.ExitCode);
        Assert.NotEmpty(stopped);
        var telemetry = string.Join("\n", stopped.Select(a => a.DisplayName + " " + a.StatusDescription + " " +
            string.Join(" ", a.TagObjects.Select(t => t.Key + "=" + t.Value)) + " " +
            string.Join(" ", a.Events.Select(e => e.Name + string.Join(" ", e.Tags.Select(t => t.Key + "=" + t.Value))))));
        Assert.DoesNotContain(raw, telemetry);
    }

    /// <summary>Builds a one-row report binding the supplied outcome to the fixture's runtime evidence.</summary>
    private static FactRunReport ReportWithOutcome(MaterializedFactScenario fixture, FactOutcomeSnapshot outcome)
    {
        var runtime = FactRuntimeSnapshot.Capture(fixture);
        var hash = FactRunReportJson.HashBytes([]);
        return new(1, Guid.NewGuid(), FactRunMode.Extract, FactRunStatus.Completed, false, hash, hash, 1,
            [new(42, "Question", "Category", "Type", runtime, FactRunReportJson.RuntimeDigest(runtime), FactRowStatus.Answer,
                null, new(FactCaptureStage.CallbackAdmitted, 1, false, null, null), outcome)]);
    }

    /// <summary>Simulates a provider failure carrying data that safe diagnostics must not expose.</summary>
    /// <param name="body">Whether to return an HTTP error body rather than throw a transport exception.</param>
    private sealed class ProviderFailureHandler(bool body) : HttpMessageHandler
    {
        /// <summary>Returns the selected safe-logging test failure without using network transport.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!body) throw new HttpRequestException("PROVIDER_PRIVATE_EXCEPTION_CANARY");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            { Content = new StringContent("{\"error\":{\"message\":\"PROVIDER_PRIVATE_BODY_CANARY\"}}", Encoding.UTF8, "application/json") });
        }
    }

    /// <summary>Lets a structured callback reject the answer before the run is interrupted.</summary>
    /// <param name="client">Client used by the real inner agent.</param>
    /// <param name="cancellation">Optional caller source used instead of waiting for the deadline.</param>
    private sealed class InterruptRejected(CustomOpenAIClient client, CancellationTokenSource? cancellation) : ICustomAgent
    {
        private readonly ICustomAgent inner = new LocalCustomAgent(client);
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled
        {
            add => inner.FunctionCalled += value;
            remove => inner.FunctionCalled -= value;
        }

        /// <summary>Forwards initialization to the inner agent.</summary>
        public void Init(string agentName, string model, string instructions, List<AITool> tools) => inner.Init(agentName, model, instructions, tools);

        /// <summary>Forwards the uncancelled text overload.</summary>
        public Task<AgentResponse> RunAsync(string message) => inner.RunAsync(message);

        /// <summary>Forwards the uncancelled typed overload.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => inner.RunAsync<T>(message);

        /// <summary>Forwards the text run and its caller token.</summary>
        public Task<AgentResponse> RunAsync(string message, CancellationToken ct) => inner.RunAsync(message, ct);

        /// <summary>Forwards the typed run and its caller token.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class => inner.RunAsync<T>(message, ct);

        /// <summary>After a provider rejection, waits for caller cancellation or the existing deadline.</summary>
        public async Task<StructuredAgentResult<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
        {
            try
            {
                return await inner.RunAsync<T>(message, options, ct);
            }
            catch (TimelineFactProviderException)
            {
                cancellation?.Cancel();
                await Task.Delay(Timeout.Infinite, ct);
                throw new OperationCanceledException(ct);
            }
        }
    }

    /// <summary>Injects cancellation only after the real structured run has completed successfully.</summary>
    /// <param name="client">Client used by the real inner agent.</param>
    /// <param name="cancellation">Source cancelled before returning the completed result.</param>
    private sealed class CancelAfterRun(CustomOpenAIClient client, CancellationTokenSource cancellation) : ICustomAgent
    {
        private readonly ICustomAgent inner = new LocalCustomAgent(client);
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled
        {
            add => inner.FunctionCalled += value;
            remove => inner.FunctionCalled -= value;
        }

        /// <summary>Forwards initialization to the inner agent.</summary>
        public void Init(string agentName, string model, string instructions, List<AITool> tools) => inner.Init(agentName, model, instructions, tools);

        /// <summary>Forwards the uncancelled text overload.</summary>
        public Task<AgentResponse> RunAsync(string message) => inner.RunAsync(message);

        /// <summary>Forwards the uncancelled typed overload.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => inner.RunAsync<T>(message);

        /// <summary>Forwards the text run and its caller token.</summary>
        public Task<AgentResponse> RunAsync(string message, CancellationToken ct) => inner.RunAsync(message, ct);

        /// <summary>Forwards the typed run and its caller token.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class => inner.RunAsync<T>(message, ct);

        /// <summary>Cancels after the inner agent has returned its structured response.</summary>
        public async Task<StructuredAgentResult<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
        {
            var result = await inner.RunAsync<T>(message, options, ct);
            cancellation.Cancel();
            return result;
        }
    }
}

/// <summary>Creates synthetic CSV and report paths and drives the real fact evaluator through an offline transport.</summary>
internal sealed class FactTestRun
{
    /// <summary>Fixed successful extraction response with a claim grounded in the default source.</summary>
    internal const string Extraction = "{ \"claims\" : [{\"claim\":\"Content\",\"entityKey\":\"item\",\"entityType\":\"Thing\",\"sourceQuote\":\"Content\"}], \"questions\" : [] }";
    internal readonly string DirectoryPath = Path.Combine(Path.GetTempPath(), "fact-t5b-" + Guid.NewGuid().ToString("N"));

    /// <summary>Gets the generated source CSV path.</summary>
    internal string Csv => Path.Combine(DirectoryPath, "input.csv");

    /// <summary>Gets the canonical comparison output path.</summary>
    internal string Comparison => Path.Combine(DirectoryPath, "comparison.jsonl");

    /// <summary>Gets the default target report path.</summary>
    internal string Report => Path.Combine(DirectoryPath, "target.json");
    internal int Calls;

    /// <summary>Writes the requested scenario shape with nonsequential identifiers and distinct metadata probes.</summary>
    internal FactTestRun(bool validation = false, bool empty = false, bool clarification = false, string content = "Content", bool hugeRubric = false)
    {
        Directory.CreateDirectory(DirectoryPath);
        var input = new { source = new { title = "Title", content }, clarifications = clarification
            ? new[] { new { key = "owner", question = "Who owns it?", answer = "Nela owns it." } } : [], candidates = validation && !empty
            ? new[] { new { claim = "Content", entityKey = "item", entityType = "Thing", sourceQuote = "Content", sourceKind = "Entry" } } : [] };
        var expected = new { version = 1, requiredAnchors = hugeRubric ? Enumerable.Repeat(new string('x', 4000), 200).ToArray() : new[] { "Content" }, forbiddenAnchors = Array.Empty<string>(),
            preservedSemantics = Array.Empty<string>(), questions = Array.Empty<object>(),
            candidates = validation && !empty ? new[] { new { candidateIndex = 0, supported = true, expectedIssues = Array.Empty<string>() } } : [],
            disposition = validation ? "Approved" : null, allowAdditionalGroundedClaims = true };

        // JSON inside a CSV cell needs a second layer of quoting.
        static string Cell(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var data = "Number,Question,Category,Type,Input,Expected,Metadata\n" + string.Join("\n", new[] { 42, 7 }.Select(n =>
            $"{n},Question {n},INJECT_CATEGORY,INJECT_TYPE,{Cell(JsonSerializer.Serialize(input))},{Cell(JsonSerializer.Serialize(expected))},INJECT_METADATA")) + "\n";
        File.WriteAllText(Csv, data, new UTF8Encoding(false));
    }

    /// <summary>Creates a transport that records each request and supplies scripted response text.</summary>
    internal HttpClient Http(Func<string, string> response) => new(new OfflineHandler(async request =>
    {
        Calls++;
        return response(await request.Content!.ReadAsStringAsync());
    }));

    /// <summary>Runs the selected target mode over the fixture paths with the supplied offline client.</summary>
    internal Task<int> Target(HttpClient http, CancellationToken ct = default, string mode = "extract", string? report = null) =>
        FactEvaluatorCommand.ExecuteAsync([mode, "--input", Csv, "--output", Comparison, "--report", report ?? Report],
            TextWriter.Null, TextWriter.Null, _ => "offline-only", (_, model) => FactEvaluationAgents.CreateOpenAI("offline-only", model, http), ct: ct);

    /// <summary>Encodes a complete SDK response envelope around the fixture's answer.</summary>
    internal static string Completion(string text) => JsonSerializer.Serialize(new { id = "offline", model = "gpt-4o-mini", created = 0,
        choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = text } } },
        usage = new { prompt_tokens = 1, completion_tokens = 1, total_tokens = 2 } });

    /// <summary>Adapts the scripted answer callback to the SDK's HTTP transport contract.</summary>
    /// <param name="respond">Callback supplying the answer text for the received request.</param>
    private sealed class OfflineHandler(Func<HttpRequestMessage, Task<string>> respond) : HttpMessageHandler
    {
        /// <summary>Wraps the scripted answer in a successful HTTP completion response.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            new(HttpStatusCode.OK) { Content = new StringContent(Completion(await respond(request)), Encoding.UTF8, "application/json") };
    }
}
