using System.Text.Json;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.SearchFactsJudge;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks which fields from human evaluation rows reach the comparison judge and its published result.</summary>
public sealed class SearchComparisonInputTests
{
    /// <summary>Gets cases for absent, explicitly null, empty, and multilingual source context.</summary>
    public static TheoryData<string?> Contexts => new()
    {
        null, "null", "{}", "{\"Source\":\"Original context, 日本語\\nsecond line\"}"
    };

    /// <summary>Requires unknown context fields to fail validation rather than reach the judge.</summary>
    [Fact]
    public void Unsupported_scenario_context_is_rejected_before_judging()
    {
        var error = Assert.Throws<ComparisonJudgeException>(() =>
            SearchComparisonInput.FromHuman(Human("{\"unknownContext\":{\"nested\":true}}")));
        Assert.Equal("InvalidInput", error.ReasonCode);
    }

    /// <summary>Marks human-only annotations that must not appear in a judge input.</summary>
    private const string Annotation = "HUMAN_ANNOTATION_MUST_NOT_LEAK";

    /// <summary>Creates a human row containing legitimate answer evidence alongside annotation sentinels.</summary>
    private static EvaluationEntry Human(string? json)
    {
        var response = JsonSerializer.SerializeToElement(new
        {
            Content = "ORIGINAL_ANSWER", Unknown = Annotation, Rating = Annotation,
            Facts = new[] { new { Claim = "SOURCE_CLAIM", Explanation = Annotation } }
        });
        var input = json is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(json);
        return new(DateTimeOffset.UtcNow, 42, "Original question?", "category", "edge",
            EvaluationRating.Bad, null, Annotation, JudgeType.Human, response, input);
    }

    /// <summary>Checks the projected shape preserves source data while excluding both top-level and nested annotations.</summary>
    [Theory]
    [MemberData(nameof(Contexts))]
    public void Projection_retains_native_source_context_but_excludes_comparison_annotations(string? json)
    {
        var human = Human(json);
        var payload = SearchComparisonInput.FromHuman(human).Payload;
        Assert.Equal(human.Question, payload.GetProperty("Question").GetString());
        Assert.Equal(new[] { "Input", "Question", "Response" }, payload.EnumerateObject().Select(p => p.Name).Order());
        var input = payload.GetProperty("Input");
        Assert.Equal(human.Input?.ValueKind ?? JsonValueKind.Null, input.ValueKind);
        Assert.Equal(JsonSerializer.Serialize(human.Input), JsonSerializer.Serialize(input));
        Assert.DoesNotContain(Annotation, payload.GetRawText());
        var response = payload.GetProperty("Response");
        Assert.Equal("ORIGINAL_ANSWER", response.GetProperty("Content").GetString());
        Assert.Equal("SOURCE_CLAIM", response.GetProperty("Facts")[0].GetProperty("Claim").GetString());
        Assert.False(response.TryGetProperty("Unknown", out _));
        Assert.False(response.TryGetProperty("Rating", out _));
        Assert.False(response.GetProperty("Facts")[0].TryGetProperty("Explanation", out _));
    }

    /// <summary>Requires over-budget context to be rejected without shrinking the original input.</summary>
    [Fact]
    public void Native_context_counts_toward_existing_judge_payload_limit_without_clipping()
    {
        var human = Human(JsonSerializer.Serialize(new string('x', 768 * 1024)));
        Assert.Equal("InputLimit", Assert.Throws<ComparisonJudgeException>(() => SearchComparisonInput.FromHuman(human)).ReasonCode);
        Assert.Equal(768 * 1024, human.Input!.Value.GetString()!.Length);
    }

    /// <summary>Checks that publishing a verdict copies the question, answer, and context without rewriting the human row.</summary>
    [Theory]
    [MemberData(nameof(Contexts))]
    public async Task Judge_copies_native_context_and_complete_answer_without_mutating_human_annotations(string? json)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "search-input-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "suite.jsonl");
        var human = Human(json);
        var serialized = EvaluationJsonl.Serialize(human);
        if (json is null)
        {
            // Exercise a genuine pre-Input JSONL entry, not only the new explicit-null schema.
            using var document = JsonDocument.Parse(serialized);
            serialized = JsonSerializer.Serialize(document.RootElement.EnumerateObject()
                .Where(p => p.Name != "Input").ToDictionary(p => p.Name, p => p.Value));
        }
        await File.WriteAllTextAsync(path, serialized + "\n");
        var calls = 0;
        var result = await SearchComparisonRunner.RunAsync(path, (_, _) =>
        {
            calls++;
            return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded rationale"));
        });
        Assert.Equal((1, 1, 1, 0), (calls, result.Attempted, result.Published, result.Failures.Count));

        // Compare the persisted human row and the new judge row independently.
        var entries = (await new EvaluationFileStore(path).ReadAsync()).Entries;
        Assert.Equal(EvaluationJsonl.Serialize(human), EvaluationJsonl.Serialize(Assert.Single(entries, e => e.JudgeType == JudgeType.Human)));
        var llm = Assert.Single(entries, e => e.JudgeType == JudgeType.LLM);
        Assert.Equal(JsonSerializer.Serialize(human.Input), JsonSerializer.Serialize(llm.Input));
        Assert.Equal(human.Input?.ValueKind ?? JsonValueKind.Null, llm.Input?.ValueKind ?? JsonValueKind.Null);
        Assert.Equal(human.Response.GetRawText(), llm.Response.GetRawText());
        Assert.Equal((human.Number, human.Question, human.Category, human.ScenarioType),
            (llm.Number, llm.Question, llm.Category, llm.ScenarioType));
        Assert.Equal(EvaluationRating.Good, llm.Rating);
        Assert.Null(llm.Correction);
        Assert.Equal("Grounded rationale", llm.Explanation);
    }
}
