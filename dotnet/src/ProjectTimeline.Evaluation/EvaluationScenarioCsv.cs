using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ProjectTimeline.Evaluation;

/// <summary>One scenario row, with structured cells and any extra columns kept separately.</summary>
/// <param name="Number">The positive scenario number, unique within the CSV.</param>
/// <param name="Question">The text from the Question column.</param>
/// <param name="Category">The text from the Category column.</param>
/// <param name="ScenarioType">The text from the Type column.</param>
/// <param name="Input">The optional JSON input for the operation under evaluation.</param>
/// <param name="Expected">The optional JSON describing the expected result.</param>
/// <param name="SourceReferences">The optional JSON source references for the scenario.</param>
/// <param name="Assertions">The optional JSON assertions for the scenario.</param>
/// <param name="Metadata">Extra CSV columns keyed by their header names.</param>
public sealed record EvaluationScenario(
    int Number,
    string Question,
    string Category,
    string ScenarioType,
    JsonElement? Input,
    JsonElement? Expected,
    JsonElement? SourceReferences,
    JsonElement? Assertions,
    IReadOnlyDictionary<string, string> Metadata);

/// <summary>Reads conventional CSV and the existing whole-record quoted search CSV without changing it.</summary>
public static class EvaluationScenarioCsv
{
    /// <summary>The required column names, in the order used by the four-column legacy format.</summary>
    private static readonly string[] Required = ["Number", "Question", "Category", "Type"];

    /// <summary>The required and optional schema columns, excluding arbitrary metadata.</summary>
    private static readonly HashSet<string> Known = new(
        Required.Concat(["Input", "Expected", "SourceReferences", "Assertions"]),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads and validates a UTF-8 scenario CSV file without falling back to another encoding.</summary>
    public static IReadOnlyList<EvaluationScenario> ReadFile(string path)
    {
        using var reader = new StreamReader(path, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        try
        {
            return Read(reader);
        }
        catch (DecoderFallbackException exception)
        {
            throw new FormatException("Scenario CSV must be valid UTF-8.", exception);
        }
    }

    /// <summary>Reads scenarios in row order without taking ownership of the text reader.</summary>
    public static IReadOnlyList<EvaluationScenario> Read(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        using var records = ParseRecords(reader).GetEnumerator();
        if (!records.MoveNext())
            throw new FormatException("Scenario CSV requires a header.");

        var header = records.Current;
        // A single comma-containing header cell selects the legacy wrapper for the whole file.
        var nested = header.Length == 1 && header[0].Contains(',');
        if (nested)
            header = Unwrap(header);

        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < header.Length; index++)
        {
            if (string.IsNullOrWhiteSpace(header[index]) || !columns.TryAdd(header[index], index))
                throw new FormatException("CSV header names must be nonempty and unique (case-insensitive).");
        }
        if (Required.Any(name => !columns.ContainsKey(name)))
            throw new FormatException("CSV requires Number, Question, Category, Type columns.");

        var legacyFourColumns = nested && header.SequenceEqual(Required, StringComparer.OrdinalIgnoreCase);
        var scenarios = new List<EvaluationScenario>();
        var numbers = new HashSet<int>();
        var rowNumber = 1;
        while (records.MoveNext())
        {
            rowNumber++;
            var cells = nested ? Unwrap(records.Current) : records.Current;
            // The old search writer did not quote commas inside Question before wrapping the entire row.
            // Only that exact four-column legacy layout can safely recover the middle cells as Question.
            if (legacyFourColumns && cells.Length > 4)
                cells = [cells[0], string.Join(',', cells.Skip(1).Take(cells.Length - 3)), cells[^2], cells[^1]];
            if (cells.Length != header.Length)
                throw new FormatException($"CSV record {rowNumber} has the wrong number of cells.");

            // Use the validated header index rather than assuming a column order.
            string Cell(string name) => cells[columns[name]];
            if (!int.TryParse(Cell("Number"), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0)
                throw new FormatException($"CSV record {rowNumber} requires a positive integer Number.");
            if (!numbers.Add(number))
                throw new FormatException($"Duplicate scenario Number {number} at record {rowNumber}.");

            // Empty or absent optional cells are allowed; present JSON must outlive its parsing document.
            JsonElement? JsonCell(string name)
            {
                if (!columns.TryGetValue(name, out var index) || string.IsNullOrWhiteSpace(cells[index]))
                    return null;

                try
                {
                    using var document = JsonDocument.Parse(cells[index]);
                    return document.RootElement.Clone();
                }
                catch (JsonException exception)
                {
                    throw new FormatException($"Invalid JSON in CSV record {rowNumber}, column {name}.", exception);
                }
            }

            var metadata = columns.Where(column => !Known.Contains(column.Key))
                .ToDictionary(column => column.Key, column => cells[column.Value], StringComparer.OrdinalIgnoreCase);
            scenarios.Add(new EvaluationScenario(
                number,
                Cell("Question"),
                Cell("Category"),
                Cell("Type"),
                JsonCell("Input"),
                JsonCell("Expected"),
                JsonCell("SourceReferences"),
                JsonCell("Assertions"),
                new ReadOnlyDictionary<string, string>(metadata)));
        }

        return scenarios.AsReadOnly();
    }

    /// <summary>Parses the single CSV row encoded inside a legacy wrapper cell.</summary>
    private static string[] Unwrap(string[] outer)
    {
        if (outer.Length != 1)
            throw new FormatException("Every legacy CSV record must wrap exactly one whole row.");

        var records = ParseRecords(new StringReader(outer[0])).ToArray();
        if (records.Length != 1)
            throw new FormatException("Invalid nested CSV record.");

        return records[0];
    }

    /// <summary>Yields CSV records while respecting quoted fields, escaped quotes, and embedded newlines.</summary>
    private static IEnumerable<string[]> ParseRecords(TextReader reader)
    {
        if (reader.Peek() == '\uFEFF')
            reader.Read();

        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var closedQuote = false;
        var fieldStarted = false;

        while (reader.Read() is var next && next != -1)
        {
            var character = (char)next;
            // Only outside quotes can a comma or newline terminate a field.
            if (quoted)
            {
                if (character != '"')
                    field.Append(character);
                else if (reader.Peek() == '"')
                {
                    reader.Read();
                    field.Append('"');
                }
                else
                {
                    quoted = false;
                    closedQuote = true;
                }
                continue;
            }

            if (character is ',' or '\r' or '\n')
            {
                if (character == '\r' && reader.Peek() == '\n')
                    reader.Read();

                // Empty physical lines are harmless; empty cells in a real row are preserved.
                var emptyLine = character != ',' && row.Count == 0 && !fieldStarted;
                if (!emptyLine)
                    row.Add(field.ToString());
                field.Clear();
                fieldStarted = false;
                closedQuote = false;
                if (character != ',')
                {
                    if (!emptyLine)
                        yield return row.ToArray();
                    row.Clear();
                }
                continue;
            }

            if (closedQuote)
                throw new FormatException("Only a delimiter or newline may follow a closing CSV quote.");
            if (character == '"')
            {
                if (fieldStarted)
                    throw new FormatException("A CSV quote must begin a field.");
                quoted = true;
            }
            else
                field.Append(character);
            fieldStarted = true;
        }

        if (quoted)
            throw new FormatException("Unterminated quoted CSV field.");
        if (fieldStarted || row.Count > 0)
        {
            row.Add(field.ToString());
            yield return row.ToArray();
        }
    }
}
