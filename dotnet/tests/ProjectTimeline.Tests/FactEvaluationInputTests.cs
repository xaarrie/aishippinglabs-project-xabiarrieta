using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.FactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks source-context binding and versioned digests for fact evaluation reports.</summary>
public sealed class FactEvaluationInputTests
{
    /// <summary>Verifies that a fresh capture replaces stale human rows and binds the original CSV input in the report.</summary>
    [Fact]
    public async Task Capture_binds_original_CSV_Input_not_materialized_contract_or_stale_Humans()
    {
        var run = new FactTestRun();
        var store = new EvaluationFileStore(run.Comparison);
        await store.ReplaceJudgeEntriesAsync(JudgeType.Human,
            [EvaluationEntry.FromText(DateTimeOffset.UtcNow, 42, "stale", "C", "S", JudgeType.Human, "stale")],
            (await store.ReadAsync()).Version);
        var metadata = EvaluationScenarioCsv.ReadFile(run.Csv);
        using var http = run.Http(_ => FactTestRun.Extraction);
        Assert.Equal(0, await run.Target(http));
        var entries = (await store.ReadAsync()).Entries;
        foreach (var human in entries)
        {
            Assert.NotNull(human.Input);
            Assert.Equal(JsonValueKind.Object, human.Input.Value.ValueKind);
            Assert.Equal(metadata.Single(r => r.Number == human.Number).Input!.Value.GetRawText(), human.Input.Value.GetRawText());
            Assert.False(human.Input.Value.TryGetProperty("Expected", out _));
        }
        var report = FactRunReportJson.ReadFile(run.Report);
        Assert.Equal(2, report.SchemaVersion);
        Assert.Equal(FactRunReportJson.HumanDigest(entries, report.SchemaVersion), report.HumanContentDigest);
    }

    /// <summary>Checks the separate input validation rules for legacy and current reports after recomputing the digest.</summary>
    [Theory]
    [InlineData(1, "missing", true)]
    [InlineData(1, "null", true)]
    [InlineData(1, "matching", true)]
    [InlineData(1, "wrong", false)]
    [InlineData(2, "missing", false)]
    [InlineData(2, "null", false)]
    [InlineData(2, "matching", true)]
    [InlineData(2, "wrong", false)]
    public async Task Source_version_checks_context_even_with_rebound_digest(int version, string context, bool accepted)
    {
        var run = new FactTestRun();
        using var http = run.Http(_ => FactTestRun.Extraction);
        Assert.Equal(0, await run.Target(http));
        var report = FactRunReportJson.ReadFile(run.Report) with { SchemaVersion = version };
        var store = new EvaluationFileStore(run.Comparison);
        var snapshot = await store.ReadAsync();
        var entries = snapshot.Entries.Select(h => Copy(h, context switch
        {
            "matching" => h.Input,
            "wrong" => JsonSerializer.SerializeToElement("unrelated context"),
            "null" => JsonSerializer.SerializeToElement<object?>(null),
            _ => null
        })).ToArray();
        var changed = await store.ReplaceJudgeEntriesAsync(JudgeType.Human, entries, snapshot.Version);
        if (context == "missing") // An actual old JSONL without the optional Input field.
            await File.WriteAllTextAsync(run.Comparison, string.Join("\n", changed.Entries.Select(e =>
                EvaluationJsonl.Serialize(e).Replace("\"Input\":null,", "", StringComparison.Ordinal))) + "\n");
        report = report with { HumanContentDigest = FactRunReportJson.HumanDigest(entries, version) };
        await File.WriteAllTextAsync(run.Report, FactRunReportJson.Serialize(report)); // Synthetic report only.
        if (!accepted)
        {
            await Assert.ThrowsAsync<FormatException>(() => FactSuitePreparation.PrepareAsync(JudgeCommand(run)));
            return;
        }
        var reportBytes = await File.ReadAllBytesAsync(run.Report);
        using var suite = await FactSuitePreparation.PrepareAsync(JudgeCommand(run));
        var result = await FactComparisonRunner.RunAsync(suite, (_, _) => Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Supported.")));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, result.Report.SchemaVersion);
        Assert.Equal(FactRunReportJson.HumanDigest(suite.Snapshot.Entries, 2), result.Report.HumanContentDigest);
        Assert.Equal(reportBytes, await File.ReadAllBytesAsync(run.Report));
        foreach (var llm in (await store.ReadAsync()).Entries.Where(e => e.JudgeType == JudgeType.LLM))
            Assert.Equal(suite.Snapshot.Entries.Single(e => e.Number == llm.Number).Input?.GetRawText() ?? "null", llm.Input?.GetRawText() ?? "null");
    }

    /// <summary>Pins the legacy human digest against a known JSON preimage and verifies that input does not affect it.</summary>
    [Fact]
    public void Legacy_digest_has_frozen_byte_contract_and_excludes_Input_and_annotations()
    {
        var human = EvaluationEntry.FromResponse(DateTimeOffset.UtcNow, 7, "Q", "C", "S", JudgeType.Human,
            JsonSerializer.Deserialize<JsonElement>("{\"b\":[true,1],\"a\":\"text\"}"));
        // Frozen v1 preimage: never add Input or change ordering/encoding here.
        const string legacyBytes = """[{"Number":7,"Question":"Q","Category":"C","ScenarioType":"S","Response":{"a":"text","b":[true,1]}}]""";
        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(legacyBytes)));
        Assert.Equal(expected, FactRunReportJson.HumanDigest([human], 1));
        Assert.Equal(expected, FactRunReportJson.HumanDigest([Copy(human, JsonSerializer.SerializeToElement("migrated"))], 1));
    }

    /// <summary>Checks agreement between structural JSON context comparison and the version-two digest.</summary>
    [Theory]
    [InlineData(null, "null", true)]
    [InlineData("null", null, true)]
    [InlineData("\"line\\n日本語\"", "\"line\\n日本語\"", true)]
    [InlineData("{\"b\":[1,true,null],\"a\":{}}", "{ \"a\":{}, \"b\":[1,true,null] }", true)]
    [InlineData("[1,2]", "[2,1]", false)]
    [InlineData("1", "\"1\"", false)]
    [InlineData("true", "\"true\"", false)]
    [InlineData("false", "null", false)]
    [InlineData("\"\"", "null", false)]
    [InlineData("{}", "[]", false)]
    public async Task V2_compares_native_context_structurally_and_intentionally_equates_missing_with_null(
        string? expected, string? actual, bool equal)
    {
        var run = new FactTestRun();
        using var http = run.Http(_ => FactTestRun.Extraction);
        Assert.Equal(0, await run.Target(http));
        using var suite = await FactSuitePreparation.PrepareAsync(JudgeCommand(run));
        JsonElement? Parse(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
        // Synthetic prepared metadata isolates native comparison from the fact scenario's object-only grammar.
        var rows = suite.Rows.Select(r => r with { Metadata = r.Metadata with { Input = Parse(expected) } }).ToArray();
        var entries = suite.Snapshot.Entries.Select(h => Copy(h, Parse(actual))).ToArray();
        var report = FactRunReportJson.ReadFile(run.Report) with { HumanContentDigest = FactRunReportJson.HumanDigest(entries, 2) };
        void Validate() => FactRunReportJson.ValidateForJudge(report, FactRunMode.JudgeExtract, suite.CsvSha256, rows, entries);
        if (equal)
            Validate();
        else
            Assert.Throws<FormatException>(Validate);

        var expectedEntries = entries.Select(h => Copy(h, Parse(expected)));
        Assert.Equal(equal, FactRunReportJson.HumanDigest(expectedEntries, 2) == report.HumanContentDigest);
    }

    /// <summary>Requires the current digest to reject a changed input even if the prepared metadata was also changed.</summary>
    [Fact]
    public async Task V2_digest_rejects_Input_only_mutation_even_when_prepared_context_matches_it()
    {
        var run = new FactTestRun();
        using var http = run.Http(_ => FactTestRun.Extraction);
        Assert.Equal(0, await run.Target(http));
        using var suite = await FactSuitePreparation.PrepareAsync(JudgeCommand(run));
        var source = FactRunReportJson.ReadFile(run.Report);
        var changed = JsonSerializer.SerializeToElement(new { source = "mutated" });
        var entries = suite.Snapshot.Entries.Select(h => Copy(h, changed)).ToArray();
        var rows = suite.Rows.Select(r => r with { Metadata = r.Metadata with { Input = changed } }).ToArray();
        Assert.NotEqual(source.HumanContentDigest, FactRunReportJson.HumanDigest(entries, 2));
        Assert.Equal(FactRunReportJson.HumanDigest(entries, 1), FactRunReportJson.HumanDigest(suite.Snapshot.Entries, 1));
        Assert.Throws<FormatException>(() => FactRunReportJson.ValidateForJudge(source, FactRunMode.JudgeExtract, suite.CsvSha256, rows, entries));
    }

    /// <summary>Pins the runtime snapshot digest to the exact encoded payload.</summary>
    [Fact]
    public void Runtime_digest_retains_frozen_payload_semantics()
    {
        var runtime = new FactRuntimeSnapshot(Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Guid.Parse("22222222-2222-2222-2222-222222222222"), "source", "effective", [], [], []);
        const string bytes = """{"EntryId":"11111111-1111-1111-1111-111111111111","JobId":"22222222-2222-2222-2222-222222222222","SourceFingerprint":"source","EffectiveFingerprint":"effective","AnswerIdentities":[],"SourceSpans":[],"VerifierCandidates":[]}""";
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(bytes))), FactRunReportJson.RuntimeDigest(runtime));
    }

    /// <summary>Changes only the input context so digest differences can be attributed to that field.</summary>
    private static EvaluationEntry Copy(EvaluationEntry human, JsonElement? input) => new(human.Date, human.Number,
        human.Question, human.Category, human.ScenarioType, human.Rating, human.Correction, human.Explanation,
        human.JudgeType, human.Response, input: input);

    /// <summary>Builds judge extraction options pointing to the fixture's capture files.</summary>
    private static FactCommandOptions JudgeCommand(FactTestRun run) => FactEvaluatorCommand.Parse([
        "judge-extract", "--input", run.Csv, "--comparison", run.Comparison, "--source-report", run.Report,
        "--report", Path.Combine(run.DirectoryPath, "judge.json")]);
}
