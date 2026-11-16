using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProjectTimeline.Evaluation;

/// <summary>Strict scenario-cell boundary. Does not evaluate semantics or manufacture production identities.</summary>
public static class FactScenarioJson
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        MaxDepth = 32,
        Converters =
        {
            new ExactEnum<FactScenarioSourceKind>(), new ExactEnum<FactScenarioQuestionReason>(),
            new ExactEnum<FactScenarioIssue>(), new ExactEnum<FactScenarioDisposition>(),
            new ExactEnum<FactScenarioEvidenceField>()
        }
    };

    public static FactScenarioInput ParseInput(JsonElement cell)
    {
        var input = Decode<FactScenarioInput>(cell);
        Require(input.Source is not null, "source is required.");
        Text(input.Source.Title, 200, allowEmpty: true);
        Text(input.Source.Content, 20000, allowEmpty: true);
        foreach (var name in new[] { "candidates", "clarifications" })
            Require(!cell.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Null, $"{name} cannot be null.");
        input = input with { Candidates = input.Candidates ?? [], Clarifications = input.Clarifications ?? [] };
        Items(input.Candidates, 199);
        foreach (var candidate in input.Candidates) Candidate(candidate);
        Require(input.Candidates.Distinct().Count() == input.Candidates.Count, "Duplicate candidate.");
        Items(input.Clarifications, 20);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var answer in input.Clarifications)
        {
            Text(answer.Key, 100); Text(answer.Question, 2000); Text(answer.Answer, 4000);
            Require(keys.Add(answer.Key), "Duplicate clarification key.");
        }
        if (input.Feedback is { } feedback) Feedback(feedback, input);
        return input;
    }

    public static FactScenarioExpected ParseExpected(JsonElement cell, int candidateCount)
    {
        Require(candidateCount is >= 0 and < 200, "Invalid candidate count.");
        var expected = Decode<FactScenarioExpected>(cell);
        Require(expected.Version == 1, "Unsupported rubric version.");
        foreach (var anchors in new[] { expected.RequiredAnchors, expected.ForbiddenAnchors, expected.PreservedSemantics })
        {
            Items(anchors, 200);
            foreach (var anchor in anchors) Text(anchor, 4000);
        }
        Items(expected.Questions, 20);
        foreach (var question in expected.Questions) Text(question.SemanticNeed, 2000);
        Items(expected.Candidates, 199);
        var indices = new HashSet<int>();
        foreach (var candidate in expected.Candidates)
        {
            Require(candidate.CandidateIndex >= 0 && candidate.CandidateIndex < candidateCount && indices.Add(candidate.CandidateIndex), "Invalid rubric index.");
            Issues(candidate.ExpectedIssues, candidate.Supported);
        }
        return expected;
    }

    public static FactScenario Parse(EvaluationScenario scenario, bool validation)
    {
        var input = ParseInput(scenario.Input ?? throw new FormatException("Input is required."));
        var expected = ParseExpected(scenario.Expected ?? throw new FormatException("Expected is required."), input.Candidates!.Count);
        Require(expected.Questions.Count + input.Clarifications!.Count <= 20, "Question/answer budget exceeded.");
        if (validation)
        {
            Require(expected.Candidates.Count == input.Candidates.Count, "Rubric must cover every candidate index.");
            var disposition = expected.Questions.Count > 0 ? FactScenarioDisposition.NeedsClarification
                : expected.Candidates.All(x => x.Supported && x.ExpectedIssues.Count == 0)
                    ? FactScenarioDisposition.Approved : FactScenarioDisposition.Rejected;
            Require(expected.Disposition == disposition, "Rubric disposition is inconsistent.");
        }
        else
        {
            Require(input.Candidates.Count == 0 && expected.Candidates.Count == 0 && expected.Disposition is null,
                "Extraction must not supply verification candidates/disposition.");
        }
        return new(input, expected);
    }

    private static void Feedback(FactScenarioFeedback feedback, FactScenarioInput input)
    {
        Require(feedback.Version == 1, "Unsupported feedback version.");
        Items(feedback.Findings, 199); Items(feedback.Questions, 20);
        Require(feedback.Findings.Count > 0 && feedback.Questions.Count + input.Clarifications!.Count <= 20, "Invalid predecessor budget.");
        var indices = new HashSet<int>();
        foreach (var finding in feedback.Findings)
        {
            Require(finding.CandidateIndex >= 0 && finding.CandidateIndex < feedback.Findings.Count && indices.Add(finding.CandidateIndex), "Invalid predecessor index.");
            Candidate(finding.Candidate); Issues(finding.Issues, finding.Supported);
            Selectors(finding.Evidence, input, finding.Supported);
        }
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var question in feedback.Questions)
        {
            Text(question.Key, 100); Text(question.Text, 2000);
            Require(keys.Add(question.Key) && question.Text.EndsWith('?'), "Invalid predecessor question.");
            Selectors(question.Evidence, input, required: true);
        }
        var disposition = feedback.Questions.Count > 0 ? FactScenarioDisposition.NeedsClarification
            : feedback.Findings.All(x => x.Supported && x.Issues.Count == 0)
                ? FactScenarioDisposition.Approved : FactScenarioDisposition.Rejected;
        Require(feedback.Disposition == disposition && disposition != FactScenarioDisposition.Approved,
            "Predecessor feedback must describe a non-approved generation.");
    }

    private static void Selectors(IReadOnlyList<FactScenarioEvidenceSelector> selectors, FactScenarioInput input, bool required)
    {
        Items(selectors, 81);
        Require(!required || selectors.Count > 0, "Evidence selector required.");
        Require(selectors.Distinct().Count() == selectors.Count, "Duplicate evidence selector.");
        foreach (var selector in selectors)
        {
            Text(selector.Quote, 20000);
            string? text;
            if (selector.Field == FactScenarioEvidenceField.Answer)
            {
                Text(selector.ClarificationKey, 100);
                text = input.Clarifications!.SingleOrDefault(x => x.Key == selector.ClarificationKey)?.Answer;
            }
            else
            {
                Require(selector.ClarificationKey is null, "Only Answer selectors have a clarification key.");
                text = selector.Field == FactScenarioEvidenceField.Title ? input.Source.Title : input.Source.Content;
            }
            Require(text is not null && text.Contains(selector.Quote, StringComparison.Ordinal), "Evidence selector does not locate current literal text.");
        }
        if (input.Clarifications!.Count == 0)
            Require(selectors.Select(x => x.Field).Distinct().Count() <= 1, "Legacy evidence cannot mix fields.");
    }

    private static void Candidate(FactScenarioCandidate candidate)
    {
        Require(candidate is not null, "Null candidate.");
        Text(candidate.Claim, 4000); Text(candidate.EntityKey, 300); Text(candidate.EntityType, 100);
        Text(candidate.SourceQuote, 20000);
        // Approximate citations and incorrect metadata are intentional verifier inputs, not parser errors.
    }

    private static void Issues(IReadOnlyList<FactScenarioIssue> issues, bool supported)
    {
        Items(issues, 5);
        Require(issues.Distinct().Count() == issues.Count && (!supported || issues.Count == 0), "Invalid issues.");
    }

    private static T Decode<T>(JsonElement cell)
    {
        try
        {
            Require(cell.ValueKind == JsonValueKind.Object, "Scenario cell must be an object.");
            UniqueProperties(cell, 0);
            return cell.Deserialize<T>(Json) ?? throw new FormatException("Scenario cell is required.");
        }
        catch (JsonException exception) { throw new FormatException("Invalid typed fact scenario cell.", exception); }
    }

    private static void UniqueProperties(JsonElement value, int depth)
    {
        Require(depth <= 32, "Scenario nesting limit exceeded.");
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                Require(names.Add(property.Name), "Duplicate JSON property.");
                UniqueProperties(property.Value, depth + 1);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) UniqueProperties(item, depth + 1);
    }

    private static void Items<T>(IReadOnlyList<T> items, int maximum)
    {
        Require(items is not null && items.Count <= maximum && items.All(x => x is not null), "Null or oversized list.");
    }

    private static void Text(string? text, int maximum, bool allowEmpty = false) =>
        Require(text is not null && text.Length <= maximum && (allowEmpty || !string.IsNullOrWhiteSpace(text)), "Null, empty or oversized text.");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new FormatException(message);
    }

    private sealed class ExactEnum<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && Enum.TryParse<T>(reader.GetString(), ignoreCase: false, out var value)
                && Enum.IsDefined(value) && Enum.GetName(value) == reader.GetString()) return value;
            throw new JsonException("Expected an exact enum name.");
        }
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(Enum.GetName(value));
    }
}
