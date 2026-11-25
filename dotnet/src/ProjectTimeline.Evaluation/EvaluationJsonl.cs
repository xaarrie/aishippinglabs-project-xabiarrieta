using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ProjectTimeline.Evaluation;

/// <summary>Strict, case-sensitive typed-root JSONL serialization. Input and Response JSON stay opaque.</summary>
public static class EvaluationJsonl
{
    /// <summary>The invariant, second-precision format for UTC timestamps on disk.</summary>
    private const string DateFormat = "yyyyMMdd-HH:mm:ss";

    /// <summary>The allowed case-sensitive property names at the entry root.</summary>
    private static readonly HashSet<string> Properties = new(StringComparer.Ordinal)
    {
        "Date", "Number", "Question", "Category", "ScenarioType", "Rating", "Correction",
        "Explanation", "JudgeType", "Response", "Input"
    };

    /// <summary>Writes one entry as a JSON object without a trailing line terminator.</summary>
    public static string Serialize(EvaluationEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("Date", entry.Date.ToString(DateFormat, CultureInfo.InvariantCulture));
            writer.WriteNumber("Number", entry.Number);
            writer.WriteString("Question", entry.Question);
            writer.WriteString("Category", entry.Category);
            writer.WriteString("ScenarioType", entry.ScenarioType);
            WriteRating(writer, "Rating", entry.Rating);
            WriteRating(writer, "Correction", entry.Correction);
            writer.WriteString("Explanation", entry.Explanation);
            writer.WriteString("JudgeType", entry.JudgeType.ToString());

            // Preserve the JSON payloads without imposing the typed entry schema on their contents.
            writer.WritePropertyName("Input");
            if (entry.Input.HasValue)
                entry.Input.Value.WriteTo(writer);
            else
                writer.WriteNullValue();
            writer.WritePropertyName("Response");
            entry.Response.WriteTo(writer);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Reads one entry, requiring exact root names and validating the typed fields.</summary>
    public static EvaluationEntry Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new FormatException("Entry must be an object.");

            // Enumerate first: keyed JSON lookups alone would not reveal duplicate properties.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (!Properties.Contains(property.Name))
                    throw new FormatException($"Unknown root property: {property.Name}.");
                if (!seen.Add(property.Name))
                    throw new FormatException($"Duplicate root property: {property.Name}.");
            }

            if (Properties.Any(name => name != "Input" && !seen.Contains(name)))
                throw new FormatException("All root properties except Input are required.");

            var dateText = ReadString(root, "Date");
            if (!DateTimeOffset.TryParseExact(dateText, DateFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
                throw new FormatException("Date must be a valid UTC yyyyMMdd-HH:mm:ss value.");

            var judge = ReadString(root, "JudgeType") switch
            {
                "Human" => JudgeType.Human,
                "LLM" => JudgeType.LLM,
                _ => throw new FormatException("JudgeType must be Human or LLM.")
            };
            var number = root.GetProperty("Number");
            if (number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out var id))
                throw new FormatException("Number must be a positive integer.");

            // The entry constructor validates shared invariants and clones the JSON before this document is disposed.
            return new EvaluationEntry(
                date,
                id,
                ReadString(root, "Question"),
                ReadString(root, "Category"),
                ReadString(root, "ScenarioType"),
                ReadRating(root, "Rating"),
                ReadRating(root, "Correction"),
                ReadString(root, "Explanation"),
                judge,
                root.GetProperty("Response"),
                root.TryGetProperty("Input", out var input) ? input : null);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new FormatException("Invalid evaluation entry.", exception);
        }
    }

    /// <summary>Writes unique entries in input order with LF separators and a final LF for nonempty output.</summary>
    public static string SerializeFile(IEnumerable<EvaluationEntry> entries)
    {
        var materialized = EvaluationEntry.MaterializeUnique(entries);
        return materialized.Length == 0 ? "" : string.Join('\n', materialized.Select(Serialize)) + "\n";
    }

    /// <summary>Reads unique entries in file order, skipping blank lines and reporting malformed line numbers.</summary>
    public static IReadOnlyList<EvaluationEntry> DeserializeFile(string jsonl)
    {
        ArgumentNullException.ThrowIfNull(jsonl);
        var entries = new List<EvaluationEntry>();
        var identities = new HashSet<(int, JudgeType)>();
        using var reader = new StringReader(jsonl.TrimStart('\uFEFF'));
        var lineNumber = 0;
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
                continue;

            try
            {
                var entry = Deserialize(line);
                if (!identities.Add((entry.Number, entry.JudgeType)))
                    throw new FormatException($"Duplicate identity ({entry.Number}, {entry.JudgeType}).");
                entries.Add(entry);
            }
            catch (FormatException exception)
            {
                throw new FormatException($"Invalid JSONL line {lineNumber}: {exception.Message}", exception);
            }
        }

        return entries.AsReadOnly();
    }

    /// <summary>Reads a required JSON string without coercing other JSON kinds.</summary>
    private static string ReadString(JsonElement root, string name)
    {
        var value = root.GetProperty(name);
        return value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new FormatException($"{name} must be a string.");
    }

    /// <summary>Reads a rating by exact name, treating JSON null and the empty string as absent.</summary>
    private static EvaluationRating? ReadRating(JsonElement root, string name)
    {
        var value = root.GetProperty(name);
        if (value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new FormatException($"{name} must be Good, Bad, or null.");

        return value.GetString() switch
        {
            "Good" => EvaluationRating.Good,
            "Bad" => EvaluationRating.Bad,
            "" => null,
            _ => throw new FormatException($"{name} must be Good, Bad, or null.")
        };
    }

    /// <summary>Writes a named rating as an enum string or an explicit JSON null.</summary>
    private static void WriteRating(Utf8JsonWriter writer, string name, EvaluationRating? rating)
    {
        if (rating.HasValue)
            writer.WriteString(name, rating.Value.ToString());
        else
            writer.WriteNull(name);
    }
}
