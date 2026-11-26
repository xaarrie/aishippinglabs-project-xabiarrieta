using System.Text.Json;
using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks compatibility and validation for evaluation scenario CSV files.</summary>
public sealed class EvaluationComparisonCsvTests
{
    /// <summary>Decodes quoted and multiline cells, native JSON, and metadata in a BOM-prefixed file.</summary>
    [Fact]
    public void ConventionalCsvSupportsBomQuotesNewlinesJsonAndUnknownMetadata()
    {
        var csv = "\uFEFFNumber,Question,Category,Type,Input,Expected,SourceReferences,Assertions,Owner\r\n" +
            "1,\"Which, \"\"quoted\"\" café?\r\nNext line\",search,happy_path," +
            "\"{\"\"Text\"\":\"\"value, x\"\"}\",null,\"[\"\"spec-1\"\"]\",\"[{\"\"Kind\"\":\"\"contains\"\"}]\",team\r\n";
        var scenario = Assert.Single(EvaluationScenarioCsv.Read(new StringReader(csv)));
        Assert.Equal(1, scenario.Number);
        Assert.Equal("Which, \"quoted\" café?\r\nNext line", scenario.Question);
        Assert.Equal("happy_path", scenario.ScenarioType);
        Assert.Equal("value, x", scenario.Input!.Value.GetProperty("Text").GetString());
        Assert.Equal(JsonValueKind.Null, scenario.Expected!.Value.ValueKind);
        Assert.Equal("spec-1", scenario.SourceReferences!.Value[0].GetString());
        Assert.Equal("contains", scenario.Assertions!.Value[0].GetProperty("Kind").GetString());
        Assert.Equal("team", scenario.Metadata["Owner"]);
    }

    /// <summary>Verifies case-insensitive headers in the legacy format that quotes each whole record.</summary>
    [Fact]
    public void ExistingCaseInsensitiveNestedWholeRecordCsvIsReadWithoutRewriting()
    {
        var conventional = "number,question,\"category\",\"type\"\r\n" +
            "1,Which screen?,\"authentication\",\"happy_path\"\r\n" +
            "2,\"What, exactly?\",\"search\",\"edge\"\r\n";
        var legacy = string.Join("\r\n", conventional.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(line => "\"" + line.Replace("\"", "\"\"") + "\"")) + "\r\n";
        var scenarios = EvaluationScenarioCsv.Read(new StringReader(legacy));
        Assert.Equal(2, scenarios.Count);
        Assert.Equal("What, exactly?", scenarios[1].Question);
        Assert.Equal("authentication", scenarios[0].Category);
        Assert.Null(scenarios[0].Input);
        Assert.Empty(scenarios[0].Metadata);
    }

    /// <summary>Checks the shipped search corpus for preserved scenario data and byte-for-byte read-only access.</summary>
    [Fact]
    public void ExistingSearchFileReadsAllFiftyScenariosWithoutChangingItsBytes()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "evals")))
            root = root.Parent;

        var path = Path.Combine(root!.FullName, "evals", "search_facts_evaluation_scenarios.csv");
        var before = File.ReadAllBytes(path);
        var scenarios = EvaluationScenarioCsv.ReadFile(path);
        Assert.Equal(50, scenarios.Count);
        Assert.Contains("differ, and", scenarios[0].Question);
        Assert.Equal("happy_path", scenarios[0].ScenarioType);
        Assert.Equal(50, scenarios[^1].Number);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    /// <summary>Checks that nested record quoting preserves delimiters inside the question cell.</summary>
    [Fact]
    public void NestedQuotedQuestionCanContainAnEmbeddedNewlineAndComma()
    {
        // Apply the legacy record quoting around a question that is already escaped as a CSV cell.
        var inner = "number,question,category,type\n1,\"First, line\nSecond\",C,T";
        var legacy = "\"number,question,category,type\"\n\"" +
            inner[(inner.IndexOf('\n') + 1)..].Replace("\"", "\"\"") + "\"";
        var scenario = Assert.Single(EvaluationScenarioCsv.Read(new StringReader(legacy)));
        Assert.Equal("First, line\nSecond", scenario.Question);
    }

    /// <summary>Rejects invalid scenario numbers, malformed CSV, missing fields, and invalid JSON cells.</summary>
    [Theory]
    [InlineData("Number,Question,Category,Type\n1,Q,C,T\n1,Other,C,T")]
    [InlineData("Number,Question,Category,Type\n0,Q,C,T")]
    [InlineData("Number,Question,Category,Type\nno,Q,C,T")]
    [InlineData("Number,Question,Category,Type\n1,Q,C")]
    [InlineData("Number,Question,Category,Type\n1,Q,C,T,extra")]
    [InlineData("Number,Question,Category,Type\n1,\"unterminated,C,T")]
    [InlineData("Number,Question,Category,Type\n1,un\"quoted,C,T")]
    [InlineData("Number,Question,Category,Type\n1,\"Q\"junk,C,T")]
    [InlineData("Number,Question,Category\n1,Q,C")]
    [InlineData("Number,Question,Category,Type,NUMBER\n1,Q,C,T,2")]
    [InlineData("Number,Question,Category,Type,Input\n1,Q,C,T,not-json")]
    [InlineData("Number,Question,Category,Type,\n1,Q,C,T,x")]
    [InlineData("\"Number,Question,Category,Type\"\n1,Q,C,T")]
    [InlineData("\"Number,Question,Category,Type\"\n\"1,Q,C\"")]
    public void InvalidRecordsAreRejected(string csv) =>
        Assert.Throws<FormatException>(() => EvaluationScenarioCsv.Read(new StringReader(csv)));

    /// <summary>Preserves JSON values rather than flattening them to strings when transferring CSV scenes to JSONL.</summary>
    [Theory]
    [InlineData("\"text, with \\\"quotes\\\"\"")]
    [InlineData("{\"source\":{\"Text\":\"context\"}}")]
    [InlineData("[1,true,null]")]
    [InlineData("\"\"")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void InputCellsUseStrictNativeJsonIncludingStringLiterals(string json)
    {
        var cell = "\"" + json.Replace("\"", "\"\"") + "\"";
        var scenario = Assert.Single(EvaluationScenarioCsv.Read(new StringReader(
            "Number,Question,Category,Type,Input\n1,Q,C,T," + cell)));
        Assert.Equal(json, scenario.Input!.Value.GetRawText());
        var entry = EvaluationEntry.FromText(DateTimeOffset.UtcNow, scenario.Number, scenario.Question,
            scenario.Category, scenario.ScenarioType, JudgeType.Human, "Answer", input: scenario.Input);
        var restored = EvaluationJsonl.Deserialize(EvaluationJsonl.Serialize(entry));
        Assert.Equal(JsonSerializer.Serialize(scenario.Input), JsonSerializer.Serialize(restored.Input));
    }

    /// <summary>Distinguishes absent optional cells and a headers-only file from a file with no header.</summary>
    [Fact]
    public void EmptyOptionalCellsAreAbsentAndEmptyFileIsInvalid()
    {
        var scenario = Assert.Single(EvaluationScenarioCsv.Read(new StringReader(
            "NUMBER,QUESTION,CATEGORY,TYPE,Input,Expected,SourceReferences,Assertions\n1,Q,C,T,,,,")));
        Assert.Null(scenario.Input);
        Assert.Null(scenario.Expected);
        Assert.Null(scenario.SourceReferences);
        Assert.Null(scenario.Assertions);
        Assert.Throws<FormatException>(() => EvaluationScenarioCsv.Read(new StringReader("")));
        Assert.Empty(EvaluationScenarioCsv.Read(new StringReader("Number,Question,Category,Type\n")));
    }
}
