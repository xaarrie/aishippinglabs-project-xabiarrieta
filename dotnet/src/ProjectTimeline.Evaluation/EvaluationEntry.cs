using System.Text.Json;

namespace ProjectTimeline.Evaluation;

/// <summary>The judgment assigned to an evaluated response when a rating is available.</summary>
public enum EvaluationRating
{
    /// <summary>The judge accepted the response.</summary>
    Good,

    /// <summary>The judge did not accept the response.</summary>
    Bad
}

/// <summary>Identifies the origin of an evaluation entry.</summary>
public enum JudgeType
{
    /// <summary>A human evaluation entry.</summary>
    Human,

    /// <summary>A language-model evaluation entry.</summary>
    LLM
}

/// <summary>A single judge's response and annotations for one numbered evaluation case.</summary>
public sealed class EvaluationEntry
{
    /// <summary>Gets the entry timestamp in UTC, truncated to whole seconds.</summary>
    public DateTimeOffset Date { get; }

    /// <summary>Gets the positive case number, which identifies the entry together with the judge type.</summary>
    public int Number { get; }

    /// <summary>Gets the question associated with the case.</summary>
    public string Question { get; }

    /// <summary>Gets the category label associated with the case.</summary>
    public string Category { get; }

    /// <summary>Gets the scenario type label associated with the case.</summary>
    public string ScenarioType { get; }

    /// <summary>Gets the judge's rating, or null when the entry is unrated.</summary>
    public EvaluationRating? Rating { get; }

    /// <summary>Gets the optional correction to an LLM rating; human entries cannot carry corrections.</summary>
    public EvaluationRating? Correction { get; }

    /// <summary>Gets the explanation attached to the entry.</summary>
    public string Explanation { get; }

    /// <summary>Gets the judge type associated with the entry.</summary>
    public JudgeType JudgeType { get; }

    /// <summary>Gets the response JSON, which is retained independently of the caller's document.</summary>
    public JsonElement Response { get; }

    /// <summary>Gets the optional scenario context, cloned independently of the caller's document.</summary>
    public JsonElement? Input { get; }

    /// <summary>Creates an entry after validating its identity, annotations, and JSON values.</summary>
    public EvaluationEntry(
        DateTimeOffset date,
        int number,
        string question,
        string category,
        string scenarioType,
        EvaluationRating? rating,
        EvaluationRating? correction,
        string explanation,
        JudgeType judgeType,
        JsonElement response,
        JsonElement? input = null)
    {
        if (number <= 0)
            throw new ArgumentException("Number must be a positive integer.", nameof(number));
        if (!Enum.IsDefined(judgeType))
            throw new ArgumentException("Unknown judge type.", nameof(judgeType));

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

        // Detach both payloads so they outlive any source JsonDocument.
        Response = response.Clone();
        Input = input?.Clone();
    }

    /// <summary>Serializes a typed response to JSON and creates an evaluation entry from it.</summary>
    public static EvaluationEntry FromResponse<T>(
        DateTimeOffset date,
        int number,
        string question,
        string category,
        string scenarioType,
        JudgeType judgeType,
        T response,
        EvaluationRating? rating = null,
        EvaluationRating? correction = null,
        string explanation = "",
        JsonElement? input = null) =>
        new(date, number, question, category, scenarioType, rating, correction, explanation,
            judgeType, JsonSerializer.SerializeToElement(response), input);

    /// <summary>Creates an entry with the response text stored in a JSON object under <c>Text</c>.</summary>
    public static EvaluationEntry FromText(
        DateTimeOffset date,
        int number,
        string question,
        string category,
        string scenarioType,
        JudgeType judgeType,
        string text,
        EvaluationRating? rating = null,
        EvaluationRating? correction = null,
        string explanation = "",
        JsonElement? input = null) =>
        FromResponse(date, number, question, category, scenarioType, judgeType,
            new { Text = text ?? throw new ArgumentNullException(nameof(text)) }, rating, correction, explanation, input);

    /// <summary>Creates a copy with new annotations and the same response and scenario data.</summary>
    internal EvaluationEntry WithAnnotations(EvaluationRating? rating, EvaluationRating? correction, string explanation) =>
        new(Date, Number, Question, Category, ScenarioType, rating, correction, explanation, JudgeType, Response, Input);

    /// <summary>Rejects undefined enum values while allowing an absent rating.</summary>
    internal static void ValidateRating(EvaluationRating? rating, string parameterName)
    {
        if (rating.HasValue && !Enum.IsDefined(rating.Value))
            throw new ArgumentException("Rating must be Good, Bad, or null.", parameterName);
    }

    /// <summary>Materializes entries in input order and rejects duplicate case-number and judge-type pairs.</summary>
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
