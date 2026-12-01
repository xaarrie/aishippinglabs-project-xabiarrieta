using System.Text.Json;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.FactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks how the judge binds captured responses and runtime evidence before publishing comparisons.</summary>
public sealed class FactComparisonRunnerTests
{
    /// <summary>Verifies that judging starts from captured human responses and runtime evidence, not target execution or annotations.</summary>
    [Fact]
    public async Task Judge_reuses_original_Human_and_runtime_without_target_or_annotation_leakage()
    {
        var run = await Captured();
        var store = new EvaluationFileStore(run.Comparison);
        var snapshot = await store.ReadAsync();
        var annotated = await store.EditAnnotationAsync(new HumanRatingEdit(42, EvaluationRating.Bad, "INJECT_ANNOTATION"), snapshot.Version);
        var command = Command(run);
        using var suite = await FactSuitePreparation.PrepareAsync(command);
        Assert.Equal(2, suite.Cases.Count);
        var source = FactRunReportJson.ReadFile(run.Report);

        // Inspect the final judge input, not just the source report, for annotation and internal metadata leaks.
        foreach (var item in suite.Cases)
        {
            Assert.Equal(source.Rows.Single(r => r.Number == item.Human.Number).RuntimeDigest, FactRunReportJson.RuntimeDigest(item.Row.Runtime!));
            var text = item.Input.Payload.GetRawText();
            Assert.DoesNotContain("INJECT_", text);
            Assert.DoesNotContain("Feedback", text);
            Assert.DoesNotContain("SourceFingerprint", text);
            Assert.True(JsonElement.DeepEquals(item.Human.Response, item.Input.Payload.GetProperty("OriginalResponse")));
        }
        var calls = 0;
        var result = await FactComparisonRunner.RunAsync(suite, (_, _) =>
        {
            calls++;
            return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Supported response."));
        });
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, calls);
        var saved = (await store.ReadAsync()).Entries;
        Assert.Equal(4, saved.Count);
        foreach (var human in annotated.Entries)
        {
            Assert.Equal(EvaluationJsonl.Serialize(human), EvaluationJsonl.Serialize(saved.Single(e => e.Number == human.Number && e.JudgeType == JudgeType.Human)));
            var llm = saved.Single(e => e.Number == human.Number && e.JudgeType == JudgeType.LLM);
            Assert.True(JsonElement.DeepEquals(human.Response, llm.Response));
            Assert.Equal(JsonValueKind.Object, human.Input!.Value.ValueKind);
            Assert.NotNull(llm.Input);
            Assert.Equal(human.Input.Value.GetRawText(), llm.Input.Value.GetRawText());
            Assert.Equal(EvaluationRating.Good, llm.Rating);
            Assert.Null(llm.Correction);
        }
    }

    /// <summary>Checks that changes outside the digest's content contract do not break report binding.</summary>
    [Fact]
    public async Task Report_roundtrip_digest_ignores_annotations_date_whitespace_and_property_order()
    {
        var run = await Captured();
        var report = FactRunReportJson.ReadFile(run.Report);
        Assert.Equal(FactRunReportJson.Serialize(report), FactRunReportJson.Serialize(FactRunReportJson.Parse(FactRunReportJson.Serialize(report))));
        var entries = (await new EvaluationFileStore(run.Comparison).ReadAsync()).Entries;
        var modified = entries.Select(e => new EvaluationEntry(DateTimeOffset.UtcNow.AddDays(2), e.Number, e.Question, e.Category,
            e.ScenarioType, EvaluationRating.Bad, null, "Changed annotations", JudgeType.Human,
            JsonSerializer.Deserialize<JsonElement>("{\"questions\":[], \"claims\":[{\"sourceQuote\":\"Content\",\"entityType\":\"Thing\",\"entityKey\":\"item\",\"claim\":\"Content\"}]}"), input: e.Input)).ToArray();
        Assert.Equal(report.HumanContentDigest, FactRunReportJson.HumanDigest(modified, report.SchemaVersion));
        Assert.NotEqual(report.HumanContentDigest, FactRunReportJson.HumanDigest(modified.Select(e => EvaluationEntry.FromText(
            e.Date, e.Number, e.Question, e.Category, e.ScenarioType, JudgeType.Human, "changed", input: e.Input)), report.SchemaVersion));
    }

    /// <summary>Rejects stale, mismatched, or incomplete source bindings before reading the environment or creating agents.</summary>
    [Theory]
    [InlineData("csv")]
    [InlineData("human")]
    [InlineData("mode")]
    [InlineData("unpublished")]
    [InlineData("cancelled")]
    [InlineData("missing-human")]
    public async Task Invalid_binding_fails_before_environment_or_factories(string mutation)
    {
        var run = await Captured();
        if (mutation == "csv") await File.AppendAllTextAsync(run.Csv, "\n");
        else if (mutation is "human" or "missing-human")
        {
            var store = new EvaluationFileStore(run.Comparison); var snapshot = await store.ReadAsync();
            await store.ReplaceJudgeEntriesAsync(JudgeType.Human, mutation == "human"
                ? snapshot.Entries.Select(e => EvaluationEntry.FromText(e.Date, e.Number, e.Question, e.Category, e.ScenarioType, JudgeType.Human, "changed")) : [], snapshot.Version);
        }
        else
        {
            var report = FactRunReportJson.ReadFile(run.Report);
            report = mutation switch
            {
                "mode" => report with { Mode = FactRunMode.Validate },
                "unpublished" => report with { Published = false },
                _ => report with { Published = false, Status = FactRunStatus.Cancelled }
            };
            await File.WriteAllTextAsync(run.Report, mutation == "mode"
                ? (await File.ReadAllTextAsync(run.Report)).Replace("\"Mode\":\"Extract\"", "\"Mode\":\"Validate\"", StringComparison.Ordinal)
                : FactRunReportJson.Serialize(report));
        }
        var reads = 0;
        var exit = await FactEvaluatorCommand.ExecuteAsync(["judge-extract", "--input", run.Csv, "--comparison", run.Comparison,
            "--source-report", run.Report], TextWriter.Null, TextWriter.Null, _ => { reads++; return "offline"; },
            (_, _) => throw new InvalidOperationException("Must not create target."),
            (_, _, _) => throw new InvalidOperationException("Must not create judge."));
        Assert.Equal(2, exit); Assert.Equal(0, reads);
    }

    /// <summary>Rejects malformed report fields, invalid enum values, duplicate cases, and missing model information.</summary>
    [Theory]
    [InlineData("unknown")]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("enum")]
    [InlineData("number-enum")]
    [InlineData("version")]
    [InlineData("code")]
    [InlineData("diagnostic-code")]
    [InlineData("metadata")]
    [InlineData("duplicate-number")]
    [InlineData("null-row")]
    [InlineData("field-enum")]
    [InlineData("count")]
    [InlineData("no-model")]
    public async Task Strict_report_reader_rejects_malformed_contract(string mutation)
    {
        var run = await Captured();
        var text = await File.ReadAllTextAsync(run.Report);
        text = mutation switch
        {
            "unknown" => text.Insert(1, "\"Unknown\":true,"),
            "duplicate" => text.Insert(1, "\"SchemaVersion\":2,"),
            "missing" => text.Replace("\"SchemaVersion\":2,", ""),
            "enum" => text.Replace("\"Mode\":\"Extract\"", "\"Mode\":\"extract\""),
            "number-enum" => text.Replace("\"Mode\":\"Extract\"", "\"Mode\":0"),
            "version" => text.Replace("\"SchemaVersion\":2", "\"SchemaVersion\":3"),
            "code" => text.Replace("\"Status\":\"Answer\",\"Failure\":null", "\"Status\":\"TechnicalFailure\",\"Failure\":{\"Code\":\"PRIVATE\",\"DiagnosticCode\":null}"),
            "diagnostic-code" => text.Replace("\"Status\":\"Answer\",\"Failure\":null", "\"Status\":\"TechnicalFailure\",\"Failure\":{\"Code\":\"InvalidResponse\",\"DiagnosticCode\":\"PRIVATE\"}"),
            "metadata" => text.Replace("\"Category\":\"INJECT_CATEGORY\",", ""),
            "duplicate-number" => text.Replace("\"Number\":42", "\"Number\":7"),
            "null-row" => text.Replace("\"Rows\":[{", "\"Rows\":[null,{"),
            "field-enum" => text.Replace("\"Field\":\"Title\"", "\"Field\":\"title\""),
            "count" => text.Replace("\"ScenarioCount\":2", "\"ScenarioCount\":3"),
            _ => text.Replace("\"Status\":\"Answer\"", "\"Status\":\"NoModel\"")
        };
        Assert.Throws<FormatException>(() => FactRunReportJson.Parse(text));
    }

    /// <summary>Rejects tampering with evidence spans, candidate binding, or the runtime digest before provider work.</summary>
    [Theory]
    [InlineData("span-id")]
    [InlineData("range")]
    [InlineData("candidate")]
    [InlineData("candidate-index")]
    [InlineData("runtime-digest")]
    public async Task Runtime_corruption_is_rejected_before_provider(string mutation)
    {
        var run = await Captured();
        var report = FactRunReportJson.ReadFile(run.Report);
        var row = report.Rows[0]; var runtime = row.Runtime;
        runtime = mutation switch
        {
            "span-id" => runtime with { SourceSpans = [runtime.SourceSpans[0], runtime.SourceSpans[0]] },
            "range" => runtime with { SourceSpans = runtime.SourceSpans.Select(s => s with { Utf16Start = 999 }).ToArray() },
            "candidate" => runtime with { VerifierCandidates = [new(0, "invented", "item", "Thing", "Content", FactScenarioSourceKind.Entry)] },
            "candidate-index" => runtime with { VerifierCandidates = [new(0, "invented", "item", "Thing", "Content", FactScenarioSourceKind.Entry),
                new(0, "invented", "item", "Thing", "Content", FactScenarioSourceKind.Entry)] },
            _ => runtime with { EntryId = Guid.NewGuid() }
        };
        row = row with { Runtime = runtime, RuntimeDigest = mutation == "runtime-digest" ? row.RuntimeDigest : FactRunReportJson.RuntimeDigest(runtime) };
        var changed = report with { Rows = [row, report.Rows[1]] };
        if (mutation is "runtime-digest" or "span-id" or "candidate-index") Assert.Throws<FormatException>(() => FactRunReportJson.Serialize(changed));
        else
        {
            await File.WriteAllTextAsync(run.Report, FactRunReportJson.Serialize(changed));
            await Assert.ThrowsAsync<FormatException>(() => FactSuitePreparation.PrepareAsync(Command(run)));
        }
    }

    /// <summary>Checks that each typed judge failure survives publication as a coverage gap.</summary>
    [Theory]
    [InlineData("ResponseLimit")]
    [InlineData("ResponseSchema")]
    [InlineData("ResponseRefused")]
    [InlineData("ResponseTruncated")]
    [InlineData("ResponseEnvelope")]
    [InlineData("ProviderFailure")]
    [InlineData("Timeout")]
    [InlineData("InputLimit")]
    [InlineData("InvalidInput")]
    public async Task Every_native_judge_failure_code_roundtrips_as_a_published_gap(string code)
    {
        var run = await Captured();
        using var suite = await FactSuitePreparation.PrepareAsync(Command(run));
        var result = await FactComparisonRunner.RunAsync(suite, (_, _) => throw new ComparisonJudgeException(code));
        Assert.Equal(2, result.ExitCode); Assert.True(result.Published);
        suite.Dispose(); // Release the retained writer before opening a conventional FileShare.Read reader.
        var report = FactRunReportJson.ReadFile(result.ReportPath);
        Assert.All(report.Rows, r => Assert.Equal(code, r.Failure!.Code));
        Assert.DoesNotContain((await new EvaluationFileStore(run.Comparison).ReadAsync()).Entries, e => e.JudgeType == JudgeType.LLM);
    }

    /// <summary>Checks that schema failures become gaps and that cancellation or write conflicts do not trigger retries.</summary>
    [Fact]
    public async Task Judge_technical_schema_failure_is_gap_and_cancellation_or_conflict_never_retries()
    {
        var run = await Captured();
        var store = new EvaluationFileStore(run.Comparison);
        var initial = await store.ReadAsync();
        await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, initial.Entries.Select(h => new EvaluationEntry(h.Date,
            h.Number, h.Question, h.Category, h.ScenarioType, EvaluationRating.Bad, EvaluationRating.Good,
            "stale judge annotation", JudgeType.LLM, h.Response)), initial.Version);
        using (var suite = await FactSuitePreparation.PrepareAsync(Command(run)))
        {
            var calls = 0;
            var result = await FactComparisonRunner.RunAsync(suite, (_, _) => ++calls == 1
                ? Task.FromResult(new ComparisonJudgment((EvaluationRating)44, "invalid"))
                : Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "supported")));
            Assert.Equal(2, result.ExitCode); Assert.True(result.Published);
            Assert.Equal("ResponseSchema", result.Report.Rows[0].Failure!.Code);
        }
        var selected = Assert.Single((await store.ReadAsync()).Entries, e => e.JudgeType == JudgeType.LLM);
        Assert.Equal(7, selected.Number); Assert.Null(selected.Correction); Assert.Equal("supported", selected.Explanation);
        var before = await File.ReadAllBytesAsync(run.Comparison);
        using (var suite = await FactSuitePreparation.PrepareAsync(Command(run, "cancelled.json")))
        using (var cancellation = new CancellationTokenSource())
        {
            var result = await FactComparisonRunner.RunAsync(suite, (_, _) =>
            { cancellation.Cancel(); return Task.FromResult(new ComparisonJudgment(EvaluationRating.Bad, "unused")); }, cancellation.Token);
            Assert.Equal(130, result.ExitCode);
        }
        Assert.Equal(before, await File.ReadAllBytesAsync(run.Comparison));
        using (var suite = await FactSuitePreparation.PrepareAsync(Command(run, "conflict.json")))
        {
            var calls = 0;
            var result = await FactComparisonRunner.RunAsync(suite, async (_, _) =>
            {
                calls++;
                if (calls == 1) { var snapshot = await store.ReadAsync(); await store.EditAnnotationAsync(new HumanRatingEdit(42, EvaluationRating.Good, "new annotation"), snapshot.Version); }
                return new(EvaluationRating.Good, "supported");
            });
            Assert.Equal(2, result.ExitCode); Assert.False(result.Published); Assert.Equal(2, calls);
        }
        Assert.Single((await store.ReadAsync()).Entries, x => x.JudgeType == JudgeType.LLM);
    }

    /// <summary>Checks that a real verifier's rejection or clarification assessment retains the original evidence identity.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_verifier_rejected_or_clarification_response_reuses_original_assessment_and_question_IDs(bool ask)
    {
        var run = new FactTestRun(validation: true, clarification: true);
        var cited = new List<string>();
        using var target = run.Http(request =>
        {
            using var envelope = JsonDocument.Parse(request);
            using var input = JsonDocument.Parse(envelope.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!);
            var spans = input.RootElement.GetProperty("sourceSpans").EnumerateArray().ToArray();
            var contentId = spans.Single(s => s.GetProperty("source").GetString() == "Content").GetProperty("id").GetString()!;
            var answerId = spans.Single(s => s.GetProperty("source").GetString() == "Answer").GetProperty("id").GetString()!;
            cited.Add(contentId); if (ask) cited.Add(answerId);
            return JsonSerializer.Serialize(new { assessments = new[] { new { candidateIndex = 0, supported = false, supportScore = 0.0,
                issues = new[] { "Unsupported" }, evidenceIds = new[] { contentId } } },
                questions = ask ? new[] { new { key = "gap", text = "Who owns the pilot?", reason = "MissingInformation", evidenceIds = new[] { answerId, contentId } } } : [] });
        });
        Assert.Equal(0, await run.Target(target, mode: "validate"));
        var source = FactRunReportJson.ReadFile(run.Report);
        var metadata = EvaluationScenarioCsv.ReadFile(run.Csv);
        Assert.Equal(2, source.SchemaVersion);
        foreach (var human in (await new EvaluationFileStore(run.Comparison).ReadAsync()).Entries)
            Assert.Equal(metadata.Single(r => r.Number == human.Number).Input!.Value.GetRawText(), human.Input!.Value.GetRawText());
        Assert.All(source.Rows, r => Assert.Equal(ask ? FactScenarioDisposition.NeedsClarification : FactScenarioDisposition.Rejected, r.Outcome!.Disposition));
        using (var persisted = JsonDocument.Parse(FactRunReportJson.Serialize(source)))
        {
            var rowIndex = 0;
            foreach (var row in persisted.RootElement.GetProperty("Rows").EnumerateArray())
            {
                var runtime = source.Rows[rowIndex++].Runtime!;
                var canonicalContent = runtime.SourceSpans.Single(s => s.Field.ToString() == "Content").SpanId;
                Assert.True(row.GetProperty("Outcome").TryGetProperty("Verification", out var verification), "Actual verifier result must persist, not just counts/disposition.");
                var result = verification.GetProperty("Result");
                var assessment = Assert.Single(result.GetProperty("Assessments").EnumerateArray());
                Assert.Equal(0, assessment.GetProperty("CandidateIndex").GetInt32());
                Assert.False(assessment.GetProperty("Supported").GetBoolean());
                Assert.Equal(0, assessment.GetProperty("SupportScore").GetDouble());
                Assert.Equal("Unsupported", assessment.GetProperty("Issues")[0].GetString());
                Assert.Equal(canonicalContent, assessment.GetProperty("EvidenceIds")[0].GetString());
                Assert.DoesNotContain(canonicalContent, cited);
                Assert.Equal(ask ? 1 : 0, result.GetProperty("Questions").GetArrayLength());
                if (ask)
                {
                    var question = result.GetProperty("Questions")[0];
                    Assert.Equal("gap", question.GetProperty("Key").GetString());
                    Assert.Equal("Who owns the pilot?", question.GetProperty("Text").GetString());
                    Assert.Equal("MissingInformation", question.GetProperty("Reason").GetString());
                    Assert.Equal(2, question.GetProperty("EvidenceIds").GetArrayLength());
                    var canonicalAnswer = runtime.SourceSpans.Single(s => s.AnswerId is not null).SpanId;
                    Assert.Equal(new[] { canonicalAnswer, canonicalContent }, question.GetProperty("EvidenceIds").EnumerateArray().Select(id => id.GetString()));
                    Assert.DoesNotContain(canonicalAnswer, cited);
                }
            }
        }
        var completeJson = FactRunReportJson.Serialize(source);
        Assert.Throws<FormatException>(() => FactRunReportJson.Parse(completeJson.Replace("\"Issues\":[\"Unsupported\"]", "\"Issues\":[\"unsupported\"]", StringComparison.Ordinal)));
        Assert.Throws<FormatException>(() => FactRunReportJson.Parse(completeJson.Replace("\"SupportScore\":0", "\"SupportScore\":2", StringComparison.Ordinal)));
        Assert.Throws<FormatException>(() => FactRunReportJson.Parse(completeJson.Replace("\"CandidateIndex\":0,\"Supported\"", "\"CandidateIndex\":1,\"Supported\"", StringComparison.Ordinal)));
        var judgeCalls = 0;
        using var judgeHttp = run.Http(request =>
        {
            judgeCalls++;
            using var envelope = JsonDocument.Parse(request);
            using var payload = JsonDocument.Parse(envelope.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!);
            var runtime = payload.RootElement.GetProperty("Runtime");
            var ids = runtime.GetProperty("CitedSpans").EnumerateArray().Select(s => s.GetProperty("SpanId").GetString()).ToArray();
            Assert.Equal(ask ? 2 : 1, ids.Length);
            var expectedIds = source.Rows[judgeCalls - 1].Runtime!.SourceSpans
                .Where(s => s.Field.ToString() == "Content" || ask && s.AnswerId is not null).Select(s => s.SpanId);
            Assert.Equal(expectedIds.Order(StringComparer.Ordinal), ids.Order(StringComparer.Ordinal));
            Assert.All(ids, id => Assert.DoesNotContain(id!, cited));
            Assert.All(runtime.GetProperty("CitedSpans").EnumerateArray(), s => Assert.False(string.IsNullOrEmpty(s.GetProperty("Text").GetString())));
            Assert.Equal("Entry", runtime.GetProperty("VerifierCandidates")[0].GetProperty("SourceKind").GetString());
            Assert.Single(runtime.GetProperty("AnswerIdentities").EnumerateArray());
            return "{\"Rating\":\"Good\",\"Explanation\":\"Correct response, not candidate acceptance.\"}";
        });
        var environmentNames = new List<string>();
        Assert.Equal(0, await FactEvaluatorCommand.ExecuteAsync(["judge-validate", "--input", run.Csv, "--comparison", run.Comparison,
            "--source-report", run.Report], TextWriter.Null, TextWriter.Null, name => { environmentNames.Add(name); return "offline"; },
            (_, _) => throw new InvalidOperationException("Never regenerate target."),
            (key, model, seconds) => StructuredComparisonJudge.CreateOpenAI(key, FactComparisonInput.Instructions, model, TimeSpan.FromSeconds(seconds), judgeHttp)));
        Assert.Equal(2, judgeCalls); Assert.Equal(new[] { "OPENAI_API_KEY" }, environmentNames);
    }

    /// <summary>Checks that a too-large final projection publishes an input-limit gap without calling the judge.</summary>
    [Fact]
    public async Task Oversized_final_projection_leaves_typed_InputLimit_gaps_without_judge_calls()
    {
        var run = new FactTestRun(hugeRubric: true);
        using var target = run.Http(_ => FactTestRun.Extraction);
        Assert.Equal(0, await run.Target(target));
        using var suite = await FactSuitePreparation.PrepareAsync(Command(run));
        Assert.All(suite.Cases, c => Assert.True(c.Input.Utf8Bytes > FactComparisonInput.MaximumUtf8Bytes));
        var calls = 0;
        var result = await FactComparisonRunner.RunAsync(suite, (_, _) => { calls++; throw new InvalidOperationException(); });
        Assert.Equal(0, calls); Assert.Equal(2, result.ExitCode); Assert.True(result.Published);
        Assert.All(result.Report.Rows, r => Assert.Equal("InputLimit", r.Failure!.Code));
        Assert.DoesNotContain((await new EvaluationFileStore(run.Comparison).ReadAsync()).Entries, e => e.JudgeType == JudgeType.LLM);
    }

    /// <summary>Pins the inclusive input limit against the final UTF-8 byte count.</summary>
    [Theory]
    [InlineData(786432, true)]
    [InlineData(786433, false)]
    public async Task Shared_judge_guard_is_final_UTF8_bytes_and_inclusive(int bytes, bool admitted)
    {
        var run = new FactTestRun();
        // One non-ASCII scalar makes character count an incorrect substitute for UTF-8 size.
        const string prefix = "{\"Question\":\"Q\",\"Response\":{\"Content\":\"é";
        const string suffix = "\"}}";
        var text = prefix + new string('x', bytes - System.Text.Encoding.UTF8.GetByteCount(prefix + suffix)) + suffix;
        var input = new FactComparisonInput(JsonSerializer.Deserialize<JsonElement>(text));
        Assert.Equal(bytes, input.Utf8Bytes);
        using var http = run.Http(_ => "{\"Rating\":\"Good\",\"Explanation\":\"Within the byte guard.\"}");
        using var judge = StructuredComparisonJudge.CreateOpenAI("offline", FactComparisonInput.Instructions, transport: http);
        if (admitted) Assert.Equal(EvaluationRating.Good, (await judge.JudgeAsync(input.Payload)).Rating);
        else Assert.Equal("InputLimit", (await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeAsync(input.Payload))).ReasonCode);
        Assert.Equal(admitted ? 1 : 0, run.Calls);
    }

    /// <summary>Rejects inconsistent saved-answer identity, ranges, and cited evidence before the judge can run.</summary>
    [Theory]
    [InlineData("answer-id")]
    [InlineData("answer-key")]
    [InlineData("unknown-key")]
    [InlineData("split-pair")]
    [InlineData("cited-id")]
    public async Task Identity_key_range_and_cited_ID_mutants_are_rejected_before_provider(string mutation)
    {
        var run = new FactTestRun(clarification: true, content: "A" + char.ConvertFromUtf32(0x1F642) + "Content");
        using var target = run.Http(request =>
        {
            using var envelope = JsonDocument.Parse(request);
            using var input = JsonDocument.Parse(envelope.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!);
            var id = input.RootElement.GetProperty("sourceSpans")[0].GetProperty("id").GetString();
            return JsonSerializer.Serialize(new { claims = Array.Empty<object>(), questions = new[] { new {
                key = "gap", text = "Who owns the pilot?", reason = "MissingInformation", evidenceIds = new[] { id } } } });
        });
        Assert.Equal(0, await run.Target(target));
        var report = FactRunReportJson.ReadFile(run.Report);
        var row = report.Rows[0]; var runtime = row.Runtime;
        if (mutation == "cited-id")
        {
            // Preserve byte/metadata binding to isolate unresolved original-response evidence validation.
            var text = await File.ReadAllTextAsync(run.Comparison);
            text = text.Replace(runtime.SourceSpans[0].SpanId, "unknown-original-span", StringComparison.Ordinal);
            await File.WriteAllTextAsync(run.Comparison, text);
            report = report with { HumanContentDigest = FactRunReportJson.HumanDigest((await new EvaluationFileStore(run.Comparison).ReadAsync()).Entries, report.SchemaVersion) };
        }
        else
        {
            runtime = mutation switch
            {
                "answer-id" => runtime with { AnswerIdentities = [runtime.AnswerIdentities[0], runtime.AnswerIdentities[0]] },
                "answer-key" => runtime with { AnswerIdentities = [runtime.AnswerIdentities[0], new(Guid.NewGuid(), runtime.AnswerIdentities[0].ClarificationKey)] },
                "unknown-key" => runtime with { AnswerIdentities = [runtime.AnswerIdentities[0] with { ClarificationKey = "unknown" }] },
                _ => runtime with { SourceSpans = runtime.SourceSpans.Select(s => s.Field == FactScenarioEvidenceField.Content ? s with { Utf16Length = 2 } : s).ToArray() }
            };
            row = row with { Runtime = runtime, RuntimeDigest = FactRunReportJson.RuntimeDigest(runtime) };
            report = report with { Rows = [row, report.Rows[1]] };
        }
        if (mutation is "answer-id" or "answer-key") Assert.Throws<FormatException>(() => FactRunReportJson.Serialize(report));
        else
        {
            await File.WriteAllTextAsync(run.Report, FactRunReportJson.Serialize(report));
            await Assert.ThrowsAsync<FormatException>(() => FactSuitePreparation.PrepareAsync(Command(run)));
        }
    }

    /// <summary>Builds judge options against the fixture's original capture and the named output report.</summary>
    private static FactCommandOptions Command(FactTestRun run, string name = "judge.json") =>
        FactEvaluatorCommand.Parse(["judge-extract", "--input", run.Csv, "--comparison", run.Comparison, "--source-report", run.Report,
            "--report", Path.Combine(run.DirectoryPath, name)]);
    /// <summary>Creates a completed target capture with a scripted extraction response.</summary>
    private static async Task<FactTestRun> Captured()
    {
        var run = new FactTestRun();
        using var http = run.Http(_ => FactTestRun.Extraction);
        Assert.Equal(0, await run.Target(http));
        return run;
    }
}
