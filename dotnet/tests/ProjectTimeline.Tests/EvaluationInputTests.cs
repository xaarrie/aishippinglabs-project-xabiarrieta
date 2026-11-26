using System.Text.Json;
using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks native JSON input, legacy compatibility, and input immutability in evaluation entries.</summary>
public sealed class EvaluationInputTests
{
    /// <summary>Provides a valid legacy JSONL record with no input field.</summary>
    private const string Legacy = """
        {"Date":"20261102-12:30:15","Number":1,"Question":"Q","Category":"C","ScenarioType":"S","Rating":null,"Correction":null,"Explanation":"","JudgeType":"Human","Response":{"Text":"Answer"}}
        """;

    /// <summary>Adds a raw JSON input value while leaving the rest of the legacy record intact.</summary>
    private static string WithInput(string input) => Legacy.Insert(1, "\"Input\":" + input + ",");

    /// <summary>Preserves the native representation of input values from deserialization through factory and serialization.</summary>
    [Theory]
    [InlineData("\"plain text, not a Text wrapper\"")]
    [InlineData("\"\"")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"source\":[1,true,null,{\"Text\":\"nested\"}]}")]
    [InlineData("[\"text\",{},[]]")]
    [InlineData("{\"same\":1,\"same\":2}")]
    [InlineData("1.2300e+40")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    public void NativeInputRoundTripsWithoutWrappingOrStringifying(string input)
    {
        var entry = EvaluationJsonl.Deserialize(WithInput(input));
        Assert.Equal(input, entry.Input!.Value.GetRawText());
        var captured = EvaluationEntry.FromResponse(entry.Date, entry.Number, entry.Question,
            entry.Category, entry.ScenarioType, entry.JudgeType, entry.Response, input: entry.Input);
        Assert.Equal(input, captured.Input!.Value.GetRawText());
        var json = EvaluationJsonl.Serialize(captured);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(input, document.RootElement.GetProperty("Input").GetRawText());
        Assert.Equal("Answer", entry.Response.GetProperty("Text").GetString());
        Assert.Equal(json, EvaluationJsonl.Serialize(EvaluationJsonl.Deserialize(json)));
    }

    /// <summary>Distinguishes missing input from a JSON null in memory and writes an explicit null for legacy rows.</summary>
    [Fact]
    public void LegacyEntryIsReadableAndReserializesWithExplicitNullInput()
    {
        var entry = EvaluationJsonl.Deserialize(Legacy);
        Assert.Null(entry.Input);
        Assert.Equal(JsonValueKind.Null, EvaluationJsonl.Deserialize(WithInput("null")).Input!.Value.ValueKind);
        using var document = JsonDocument.Parse(EvaluationJsonl.Serialize(entry));
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("Input").ValueKind);
        Assert.Equal(11, document.RootElement.EnumerateObject().Count());
    }

    /// <summary>Checks that constructor and factory results own their JSON and retain native string input.</summary>
    [Fact]
    public void ConstructorAndFactoriesCloneContextAndKeepTextInputNative()
    {
        EvaluationEntry direct, typed, text;
        using (var source = JsonDocument.Parse("{\"nested\":[1,true,null]}"))
        using (var response = JsonDocument.Parse("[\"answer\"]"))
        using (var context = JsonDocument.Parse("\"Line 1\\n日本語 \\\"quoted\\\"\""))
        {
            direct = new(DateTimeOffset.UtcNow, 1, "Q", "C", "S", null, null, "",
                JudgeType.Human, response.RootElement, source.RootElement);
            typed = EvaluationEntry.FromResponse(direct.Date, 1, "Q", "C", "S", JudgeType.LLM,
                new { Answer = true }, input: source.RootElement);
            text = EvaluationEntry.FromText(direct.Date, 1, "Q", "C", "S", JudgeType.Human,
                "response", input: context.RootElement);
        }

        // The source documents are disposed here; every retained value must be independent of them.
        Assert.Equal(1, direct.Input!.Value.GetProperty("nested")[0].GetInt32());
        Assert.Equal(direct.Input.Value.GetRawText(), typed.Input!.Value.GetRawText());
        Assert.Equal("answer", direct.Response[0].GetString());
        Assert.True(typed.Response.GetProperty("Answer").GetBoolean());
        Assert.Equal(JsonValueKind.String, text.Input!.Value.ValueKind);
        Assert.Equal("Line 1\n日本語 \"quoted\"", text.Input.Value.GetString());
        var restored = EvaluationJsonl.Deserialize(EvaluationJsonl.Serialize(text));
        Assert.Equal(text.Input.Value.GetString(), restored.Input!.Value.GetString());
        Assert.Equal("response", restored.Response.GetProperty("Text").GetString());
    }

    /// <summary>Checks that the constructor and factories reject invalid elements rather than retaining disposed data.</summary>
    [Fact]
    public void UndefinedAndDisposedContextAreRejectedConsistentlyWithResponse()
    {
        var response = JsonSerializer.SerializeToElement(new { Answer = true });
        var date = DateTimeOffset.UtcNow;
        Func<JsonElement, EvaluationEntry>[] factories = [
            input => new(date, 1, "Q", "C", "S", null, null, "", JudgeType.Human, response, input),
            input => EvaluationEntry.FromResponse(date, 1, "Q", "C", "S", JudgeType.Human, response, input: input),
            input => EvaluationEntry.FromText(date, 1, "Q", "C", "S", JudgeType.Human, "answer", input: input)
        ];
        var document = JsonDocument.Parse("{}");
        var disposed = document.RootElement;
        document.Dispose();
        foreach (var factory in factories)
        {
            Assert.Equal("input", Assert.Throws<ArgumentException>(() => factory(default)).ParamName);
            Assert.Throws<ObjectDisposedException>(() => factory(disposed));
        }
        Assert.Equal("response", Assert.Throws<ArgumentException>(() => new EvaluationEntry(
            date, 1, "Q", "C", "S", null, null, "", JudgeType.Human, default)).ParamName);
        Assert.Throws<ObjectDisposedException>(() => new EvaluationEntry(
            date, 1, "Q", "C", "S", null, null, "", JudgeType.Human, disposed));
        Assert.Null(EvaluationEntry.FromText(date, 1, "Q", "C", "S", JudgeType.Human, "answer").Input);
        Assert.Null(EvaluationEntry.FromResponse(date, 1, "Q", "C", "S", JudgeType.Human, response).Input);
    }

    /// <summary>Requires every previously mandatory property even when the optional input property is present.</summary>
    [Theory]
    [InlineData("Date")]
    [InlineData("Number")]
    [InlineData("Question")]
    [InlineData("Category")]
    [InlineData("ScenarioType")]
    [InlineData("Rating")]
    [InlineData("Correction")]
    [InlineData("Explanation")]
    [InlineData("JudgeType")]
    [InlineData("Response")]
    public void InputDoesNotMakeAnyLegacyRequiredFieldOptional(string missing)
    {
        using var document = JsonDocument.Parse(WithInput("{}"));
        var fields = document.RootElement.EnumerateObject().Where(p => p.Name != missing)
            .ToDictionary(p => p.Name, p => p.Value);
        Assert.Throws<FormatException>(() => EvaluationJsonl.Deserialize(JsonSerializer.Serialize(fields)));
    }

    /// <summary>Rejects duplicate input keys and unknown root properties.</summary>
    [Theory]
    [InlineData("\"Input\":null,")]
    [InlineData("\"input\":null,")]
    [InlineData("\"Extra\":null,")]
    public void DuplicateOrUnknownInputRootFieldsRemainInvalid(string extra) =>
        Assert.Throws<FormatException>(() => EvaluationJsonl.Deserialize(WithInput("{}").Insert(1, extra)));

    /// <summary>Verifies that annotations and judge replacement leave the original input and response unchanged.</summary>
    [Fact]
    public async Task StoreEditsAndRoleReplacementPreserveImmutableInputAndResponse()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "evaluation-input-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = new EvaluationFileStore(Path.Combine(directory, "suite.jsonl"));
        var human = EvaluationJsonl.Deserialize(WithInput("{\"source\":[1,\"context\"]}"));
        var llm = EvaluationEntry.FromText(human.Date, 1, "Q", "C", "S", JudgeType.LLM, "Answer",
            rating: EvaluationRating.Bad, input: human.Input);
        var snapshot = await store.ReplaceJudgeEntriesAsync(JudgeType.Human, [human], (await store.ReadAsync()).Version);
        snapshot = await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [llm], snapshot.Version);
        snapshot = await store.EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Good, "human review"), snapshot.Version);
        snapshot = await store.EditAnnotationAsync(new LlmCorrectionEdit(1, EvaluationRating.Good, "llm review"), snapshot.Version);
        var annotated = await store.ReadAsync();
        Assert.Equal(snapshot.Version, annotated.Version);
        Assert.Equal(EvaluationRating.Good, annotated.Entries.Single(e => e.JudgeType == JudgeType.Human).Rating);
        Assert.Equal(EvaluationRating.Good, annotated.Entries.Single(e => e.JudgeType == JudgeType.LLM).Correction);
        Assert.Null(human.Rating); // Earlier immutable instances are not changed by annotation edits.
        var reset = await store.ReplaceJudgeEntriesAsync(JudgeType.Human,
            annotated.Entries.Where(e => e.JudgeType == JudgeType.Human), annotated.Version);
        Assert.Null(reset.Entries.Single(e => e.JudgeType == JudgeType.Human).Rating);
        Assert.Equal(EvaluationRating.Good, reset.Entries.Single(e => e.JudgeType == JudgeType.LLM).Correction);
        foreach (var entry in annotated.Entries.Concat((await store.ReadAsync()).Entries))
        {
            Assert.Equal(human.Input!.Value.GetRawText(), entry.Input!.Value.GetRawText());
            Assert.Equal(human.Response.GetRawText(), entry.Response.GetRawText());
        }
        Assert.Null(typeof(EvaluationEntry).GetProperty(nameof(EvaluationEntry.Input))!.SetMethod);
        Assert.DoesNotContain(typeof(HumanRatingEdit).GetProperties(), p => p.Name == "Input");
        Assert.DoesNotContain(typeof(LlmCorrectionEdit).GetProperties(), p => p.Name == "Input");
    }
}
