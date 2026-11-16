using System.Text.Json;
using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class EvaluationFactScenarioTests
{
    private const string Input = """{"source":{"title":"Title","content":"Saved source"},"candidates":[],"clarifications":[]}""";
    private const string Expected = """{"version":1,"requiredAnchors":[],"forbiddenAnchors":[],"preservedSemantics":[],"questions":[],"candidates":[],"disposition":null,"allowAdditionalGroundedClaims":true}""";
    private static JsonElement Cell(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void ExtractionCanOmitCandidatesAndClarificationsAndHasNoEntityTaxonomy()
    {
        var empty = FactScenarioJson.ParseInput(Cell("""{"source":{"title":"","content":""}}"""));
        Assert.Empty(empty.Candidates!);
        Assert.Empty(empty.Clarifications!);
        var candidate = """{"claim":"A fact","entityKey":"free:key","entityType":"Uncatalogued kind","sourceQuote":"source","sourceKind":"Entry"}""";
        var parsed = FactScenarioJson.ParseInput(Cell(Input.Replace("\"candidates\":[]", "\"candidates\":[" + candidate + "]")));
        Assert.Equal("Uncatalogued kind", Assert.Single(parsed.Candidates!).EntityType);
    }

    [Theory]
    [InlineData("{\"source\":{\"title\":\"x\",\"content\":\"y\",\"extra\":1}}")]
    [InlineData("{\"source\":{\"title\":\"x\",\"content\":\"y\"},\"relations\":[]}")]
    [InlineData("{\"source\":{\"title\":null,\"content\":\"y\"}}")]
    [InlineData("{\"source\":{\"title\":\"x\"}}")]
    [InlineData("{\"source\":null}")]
    [InlineData("{\"source\":{\"title\":\"x\",\"content\":\"y\"},\"candidates\":null}")]
    [InlineData("{\"source\":{\"title\":\"x\",\"content\":\"y\"},\"clarifications\":[null]}")]
    [InlineData("{\"source\":{\"title\":\"x\",\"title\":\"z\",\"content\":\"y\"}}")]
    public void StrictInputRejectsUnknownMissingNullAndDuplicateFields(string json) =>
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(json)));

    [Fact]
    public void SourceLimitsUseUtf16AndCandidateLimitIsExclusive()
    {
        string Source(int title, int content) => JsonSerializer.Serialize(new { source = new { title = new string('x', title), content = new string('y', content) } });
        Assert.Equal(200, FactScenarioJson.ParseInput(Cell(Source(200, 20000))).Source.Title.Length);
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(Source(201, 0))));
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(Source(0, 20001))));
        var astral = string.Concat(Enumerable.Repeat("\U0001F680", 101));
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(JsonSerializer.Serialize(new { source = new { title = astral, content = "" } }))));
        string Batch(int count) => JsonSerializer.Serialize(new { source = new { title = "T", content = "S" },
            candidates = Enumerable.Range(0, count).Select(index => new { claim = "A" + index, entityKey = "K", entityType = "Any", sourceQuote = "S", sourceKind = "Entry" }) });
        Assert.Equal(199, FactScenarioJson.ParseInput(Cell(Batch(199))).Candidates!.Count);
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(Batch(200))));
    }

    [Theory]
    [InlineData("version", "2")]
    [InlineData("requiredAnchors", "null")]
    [InlineData("questions", "[{\"reason\":\"Guess\",\"semanticNeed\":\"owner\"}]")]
    [InlineData("disposition", "\"approved\"")]
    [InlineData("disposition", "0")]
    [InlineData("candidates", "[{\"candidateIndex\":0,\"supported\":false,\"expectedIssues\":[\"Numeric\"]}]")]
    public void StrictRubricsRejectInvalidVersionNullEnumOrIndex(string field, string value)
    {
        var fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Expected)!;
        fields[field] = Cell(value);
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseExpected(Cell(JsonSerializer.Serialize(fields)), 0));
    }

    [Fact]
    public void ValidationRubricMustCoverEachCandidateExactlyOnceAndExtractionCannotSupplyCandidates()
    {
        var candidate = """{"claim":"A","entityKey":"K","entityType":"Any","sourceQuote":"Saved","sourceKind":"Entry"}""";
        var input = Cell(Input.Replace("\"candidates\":[]", "\"candidates\":[" + candidate + "]"));
        EvaluationScenario Scenario(string expected) => new(1, "¿Qué hechos?", "C", "T", input, Cell(expected), null, null, new Dictionary<string, string>());
        Assert.Throws<FormatException>(() => FactScenarioJson.Parse(Scenario(Expected), validation: true));
        Assert.Throws<FormatException>(() => FactScenarioJson.Parse(Scenario(Expected), validation: false));
        var indexed = Expected.Replace("\"candidates\":[]", "\"candidates\":[{\"candidateIndex\":0,\"supported\":true,\"expectedIssues\":[]}]").Replace("\"disposition\":null", "\"disposition\":\"Approved\"");
        Assert.True(Assert.Single(FactScenarioJson.Parse(Scenario(indexed), true).Expected.Candidates).Supported);
    }

    [Theory]
    [InlineData("\"sourceKind\":\"Entry\"", "\"sourceKind\":\"entry\"")]
    [InlineData("\"sourceKind\":\"Entry\"", "\"sourceKind\":0")]
    [InlineData("\"entityType\":\"Any\"", "\"entityType\":null")]
    [InlineData("\"entityType\":\"Any\"", "\"entityType\":\"\"")]
    [InlineData("\"entityType\":\"Any\"", "\"entityType\":\"Any\",\"relations\":[]")]
    public void CandidateFieldsAreStrictButDoNotRequireLiteralOrSemanticallyCorrectQuotes(string oldText, string replacement)
    {
        const string candidate = """{"claim":"Wrong but intentional","entityKey":"K","entityType":"Any","sourceQuote":"Approximate absent citation","sourceKind":"Entry"}""";
        var json = Input.Replace("\"candidates\":[]", "\"candidates\":[" + candidate + "]");
        Assert.Single(FactScenarioJson.ParseInput(Cell(json)).Candidates!);
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(json.Replace(oldText, replacement))));
    }

    [Fact]
    public void FeedbackSelectorsLocateLiteralSourceAndSavedAnswersNeverAuthoredRuntimeIds()
    {
        const string finding = """{"candidateIndex":0,"candidate":{"claim":"Nela owns the pilot","entityKey":"pilot","entityType":"pilot","sourceQuote":"Saved source","sourceKind":"Entry"},"supported":false,"issues":["Unsupported"],"evidence":[]}""";
        const string question = """{"key":"owner","text":"Who owns the pilot?","reason":"MissingInformation","evidence":[{"field":"Content","quote":"Saved source"}]}""";
        var feedback = "\"feedback\":{\"version\":1,\"disposition\":\"NeedsClarification\",\"findings\":[" + finding + "],\"questions\":[" + question + "]}";
        var json = Input[..^1] + "," + feedback + "}";
        var parsed = FactScenarioJson.ParseInput(Cell(json));
        Assert.Equal(FactScenarioDisposition.NeedsClarification, parsed.Feedback!.Disposition);
        Assert.Equal(FactScenarioEvidenceField.Content, parsed.Feedback.Questions[0].Evidence[0].Field);
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(json.Replace("\"quote\":\"Saved source\"", "\"quote\":\"Foreign source\""))));
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(json.Replace("\"field\":\"Content\"", "\"field\":\"Question\""))));
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(json.Replace("\"quote\":\"Saved source\"", "\"quote\":\"Saved source\",\"evidenceId\":\"authored-id\""))));
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(json.Replace("\"field\":\"Content\"", "\"field\":\"Answer\",\"clarificationKey\":\"missing\""))));
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(json.Replace("\"reason\":\"MissingInformation\"", "\"reason\":\"missinginformation\""))));
        var answered = json.Replace("\"clarifications\":[]", "\"clarifications\":[{\"key\":\"owner\",\"question\":\"Who owns the pilot?\",\"answer\":\"Nela owns the pilot\"}]")
            .Replace("\"field\":\"Content\",\"quote\":\"Saved source\"", "\"field\":\"Answer\",\"quote\":\"Nela owns the pilot\",\"clarificationKey\":\"owner\"");
        Assert.Equal(FactScenarioEvidenceField.Answer, FactScenarioJson.ParseInput(Cell(answered)).Feedback!.Questions[0].Evidence[0].Field);
    }

    [Theory]
    [InlineData("\"version\":1", "\"version\":1,\"extra\":true")]
    [InlineData("\"requiredAnchors\":[]", "\"requiredAnchors\":[null]")]
    [InlineData("\"candidates\":[]", "\"candidates\":[{\"candidateIndex\":0,\"supported\":true,\"expectedIssues\":[\"Numeric\"]}]")]
    [InlineData("\"candidates\":[]", "\"candidates\":[{\"candidateIndex\":0,\"supported\":false,\"expectedIssues\":[\"Numeric\",\"Numeric\"]}]")]
    [InlineData("\"candidates\":[]", "\"candidates\":[{\"candidateIndex\":0,\"supported\":true,\"expectedIssues\":[]},{\"candidateIndex\":0,\"supported\":true,\"expectedIssues\":[]}]")]
    public void RubricListsAndIssueRelationshipsRejectBadMutants(string oldText, string replacement) =>
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseExpected(Cell(Expected.Replace(oldText, replacement)), 1));

    [Fact]
    public void QuestionsAndFeedbackAreTypedButNeverAutomaticallyEvidence()
    {
        var input = Input.Replace("\"clarifications\":[]", "\"clarifications\":[{\"key\":\"owner\",\"question\":\"¿Quién es responsable?\",\"answer\":\"Nela\"}]");
        Assert.Equal("Nela", Assert.Single(FactScenarioJson.ParseInput(Cell(input)).Clarifications!).Answer);
        var invalid = input.Replace("\"answer\":\"Nela\"", "\"answer\":null");
        Assert.Throws<FormatException>(() => FactScenarioJson.ParseInput(Cell(invalid)));
    }
}
