using System.Text.Json;

namespace ProjectTimeline.Evaluation;

public enum EvaluationRating { Good, Bad }
public enum JudgeType { Human, LLM }

public sealed class EvaluationEntry
{
    public DateTimeOffset Date { get; }
    public int Number { get; }
    public string Question { get; }
    public string Category { get; }
    public string ScenarioType { get; }
    public EvaluationRating? Rating { get; }
    public EvaluationRating? Correction { get; }
    public string Explanation { get; }
    public JudgeType JudgeType { get; }
    public JsonElement Response { get; }
    /// <summary>Immutable scenario context, cloned independently of the caller's document.</summary>
    public JsonElement? Input { get; }

    public EvaluationEntry(DateTimeOffset date, int number, string question, string category,
        string scenarioType, EvaluationRating? rating, EvaluationRating? correction,
        string explanation, JudgeType judgeType, JsonElement response, JsonElement? input = null)
    {
        if (number <= 0) throw new ArgumentException("Number must be a positive integer.", nameof(number));
        if (!Enum.IsDefined(judgeType)) throw new ArgumentException("Unknown judge type.", nameof(judgeType));
        ValidateRating(rating, nameof(rating));
        ValidateRating(correction, nameof(correction));
        if (judgeType == JudgeType.Human && correction != null)
            throw new ArgumentException("Human entries cannot have a Correction.", nameof(correction));
        if (response.ValueKind == JsonValueKind.Undefined)
            throw new ArgumentException("Response must be a defined JSON value.", nameof(response));
        if (input.HasValue && input.Value.ValueKind == JsonValueKind.Undefined)
            throw new ArgumentException("Input must be a defined JSON value or absent.", nameof(input));

        // The wire format has second precision. Normalize here so memory and disk agree.
        var utc = date.ToUniversalTime();
        Date = utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerSecond));
        Number = number;
        Question = question ?? throw new ArgumentNullException(nameof(question));
        Category = category ?? throw new ArgumentNullException(nameof(category));
        ScenarioType = scenarioType ?? throw new ArgumentNullException(nameof(scenarioType));
        Rating = rating;
        Correction = correction;
        Explanation = explanation ?? throw new ArgumentNullException(nameof(explanation));
        JudgeType = judgeType;
        Response = response.Clone();
        Input = input?.Clone();
    }

    public static EvaluationEntry FromResponse<T>(DateTimeOffset date, int number, string question,
        string category, string scenarioType, JudgeType judgeType, T response,
        EvaluationRating? rating = null, EvaluationRating? correction = null, string explanation = "",
        JsonElement? input = null) =>
        new(date, number, question, category, scenarioType, rating, correction, explanation,
            judgeType, JsonSerializer.SerializeToElement(response), input);

    public static EvaluationEntry FromText(DateTimeOffset date, int number, string question,
        string category, string scenarioType, JudgeType judgeType, string text,
        EvaluationRating? rating = null, EvaluationRating? correction = null, string explanation = "",
        JsonElement? input = null) =>
        FromResponse(date, number, question, category, scenarioType, judgeType,
            new { Text = text ?? throw new ArgumentNullException(nameof(text)) }, rating, correction, explanation, input);

    internal EvaluationEntry WithAnnotations(EvaluationRating? rating, EvaluationRating? correction, string explanation) =>
        new(Date, Number, Question, Category, ScenarioType, rating, correction, explanation, JudgeType, Response, Input);

    internal static void ValidateRating(EvaluationRating? rating, string parameterName)
    {
        if (rating.HasValue && !Enum.IsDefined(rating.Value))
            throw new ArgumentException("Rating must be Good, Bad, or null.", parameterName);
    }

    internal static EvaluationEntry[] MaterializeUnique(IEnumerable<EvaluationEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var materialized = entries.ToArray();
        var identities = new HashSet<(int, JudgeType)>();
        foreach (var entry in materialized)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (!identities.Add((entry.Number, entry.JudgeType)))
                throw new ArgumentException($"Duplicate identity ({entry.Number}, {entry.JudgeType}).", nameof(entries));
        }
        return materialized;
    }
}
