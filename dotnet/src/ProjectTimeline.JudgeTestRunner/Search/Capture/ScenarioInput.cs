using System.Security.Cryptography;
using System.Text;
using ProjectTimeline.BusinessLogic;

namespace ProjectTimeline.SearchFactsEvaluator;

/// <summary>Preserves one field from a scenario record.</summary>
/// <param name="Header">Original column name.</param>
/// <param name="Value">Decoded field text.</param>
public sealed record ScenarioField(string Header, string Value);

/// <summary>A search question and its source CSV fields.</summary>
/// <param name="Ordinal">One-based position among scenario records.</param>
/// <param name="Question">Validated search question.</param>
/// <param name="Fields">Source fields in header order.</param>
public sealed record Scenario(int Ordinal, string Question, IReadOnlyList<ScenarioField> Fields);

/// <summary>Validated scenario input with the identity of the original CSV bytes.</summary>
/// <param name="Path">Absolute source path.</param>
/// <param name="Sha256">Hexadecimal SHA-256 fingerprint of the source bytes.</param>
/// <param name="Scenarios">Scenarios in CSV order.</param>
public sealed record ScenarioInput(string Path, string Sha256, IReadOnlyList<Scenario> Scenarios)
{
    /// <summary>Decodes strict UTF-8 and validates headers, field counts, and search questions.</summary>
    public static ScenarioInput Parse(byte[] bytes, string path)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new FormatException("CSV must be valid UTF-8.");
        }

        // Strip a leading BOM for parsing; the fingerprint still covers the original bytes.
        if (text.StartsWith('\uFEFF'))
            text = text[1..];
        var rows = ReadRecords(text);
        if (rows.Count < 2)
            throw new FormatException("CSV requires a header and scenarios.");

        var headers = rows[0];
        if (headers.Any(string.IsNullOrWhiteSpace)
            || headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length
            || Array.IndexOf(headers, "question") < 0)
            throw new FormatException("CSV requires unique nonblank headers and an exact question header.");

        var questionIndex = Array.IndexOf(headers, "question");
        var scenarios = new List<Scenario>();
        foreach (var row in rows.Skip(1))
        {
            var ordinal = scenarios.Count + 1;
            if (row.Length != headers.Length)
                throw new FormatException($"CSV field count at scenario {ordinal}.");

            try
            {
                TimelineFactInformationSearch.ValidateQuestion(row[questionIndex]);
            }
            catch (ArgumentException)
            {
                throw new FormatException($"Invalid question at scenario {ordinal}.");
            }

            scenarios.Add(new(ordinal, row[questionIndex], headers.Select((h, i) => new ScenarioField(h, row[i])).ToArray()));
        }

        return new(System.IO.Path.GetFullPath(path), Convert.ToHexString(SHA256.HashData(bytes)), scenarios);
    }

    /// <summary>Reads records with strict quote handling and rejects blank records outside quoted fields.</summary>
    private static List<string[]> ReadRecords(string text)
    {
        var rows = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var closed = false;
        var recordStarted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                // Inside quotes, separators are literal and a doubled quote decodes to one quote.
                if (c != '"')
                    field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                    closed = true;
                }
                continue;
            }
            if (c is ',' or '\r' or '\n')
            {
                fields.Add(field.ToString());
                field.Clear();
                closed = false;
                if (c == ',')
                {
                    recordStarted = true;
                    continue;
                }

                // Treat CRLF as one record terminator.
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                if (!recordStarted)
                    throw new FormatException("Blank CSV records are not allowed.");

                rows.Add(fields.ToArray());
                fields.Clear();
                recordStarted = false;
                continue;
            }

            if (closed)
                throw new FormatException("Unexpected text after a quoted CSV field.");
            if (c == '"')
            {
                if (field.Length != 0)
                    throw new FormatException("Unexpected quote in CSV field.");
                quoted = true;
            }
            else
                field.Append(c);
            recordStarted = true;
        }

        if (quoted)
            throw new FormatException("Unclosed quoted CSV field.");
        if (recordStarted)
        {
            fields.Add(field.ToString());
            rows.Add(fields.ToArray());
        }

        return rows;
    }
}
