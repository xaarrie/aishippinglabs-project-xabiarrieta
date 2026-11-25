using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ProjectTimeline.EvaluationLabeler;

/// <summary>Describes a labeler error that can be reported by the CLI or HTTP handlers.</summary>
/// <param name="code">Stable identifier for the failure.</param>
/// <param name="line">One-based file line, or zero when not applicable.</param>
/// <param name="status">HTTP status used when reporting the failure through the web app.</param>
public sealed class LabelerException(string code, int line = 0, int status = 400) : Exception(code)
{
    /// <summary>Gets the stable failure identifier.</summary>
    public string Code { get; } = code;

    /// <summary>Gets the one-based file line, or zero when not applicable.</summary>
    public int Line { get; } = line;

    /// <summary>Gets the HTTP status associated with the failure.</summary>
    public int Status { get; } = status;
}

/// <summary>Represents one validated evaluation row and its original JSON payload.</summary>
/// <param name="Index">Zero-based position in the input dataset.</param>
/// <param name="RunId">Identifier of the evaluation run.</param>
/// <param name="ScenarioId">Scenario identifier, paired with the run identifier to identify the row.</param>
/// <param name="Ordinal">One-based scenario ordinal saved in the input.</param>
/// <param name="Question">Question posed to the agent.</param>
/// <param name="Raw">Independent copy of the row's original JSON element.</param>
public sealed record EvaluationRecord(
    int Index,
    string RunId,
    string ScenarioId,
    int Ordinal,
    string Question,
    JsonElement Raw)
{
    /// <summary>Gets the saved final answer, or <see langword="null"/> when the response is absent.</summary>
    public string? Content => Raw.GetProperty("response").ValueKind == JsonValueKind.Null
        ? null
        : Raw.GetProperty("response").GetProperty("content").GetString();

    /// <summary>Gets the value of the first scenario field with the header <c>type</c>, or a placeholder.</summary>
    public string ScenarioType
    {
        get
        {
            var scenario = Raw.GetProperty("scenario");
            if (!scenario.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array)
                return "Not available";

            // Search the field headers rather than assuming the type appears at a fixed position.
            foreach (var item in fields.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("header", out var header) || header.ValueKind != JsonValueKind.String
                    || !string.Equals(header.GetString(), "type", StringComparison.OrdinalIgnoreCase))
                    continue;

                return item.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString()! : "Not available";
            }

            return "Not available";
        }
    }

    /// <summary>Gets the recorded evaluation outcome, not a human annotation.</summary>
    public string Outcome => Raw.GetProperty("outcome").GetString()!;

    /// <summary>Gets the recorded response status or a placeholder if no status was saved.</summary>
    public string ResearchStatus => Raw.GetProperty("response").ValueKind == JsonValueKind.Object
        && Raw.GetProperty("response").TryGetProperty("status", out var status) ? status.ToString() : "Not available";

    /// <summary>Returns a top-level payload field as raw JSON or a placeholder if it is absent.</summary>
    public string Detail(string name) => Raw.TryGetProperty(name, out var value) ? value.GetRawText() : "Not saved";
}

/// <summary>Represents a validated input file whose original bytes identify the corresponding labels.</summary>
/// <param name="Path">Absolute path of the input JSONL file.</param>
/// <param name="Sha256">Lowercase hexadecimal SHA-256 digest of the original file bytes.</param>
/// <param name="Records">Evaluation records in file order.</param>
public sealed record Dataset(string Path, string Sha256, ImmutableArray<EvaluationRecord> Records)
{
    /// <summary>UTF-8 encoding that rejects invalid input and does not emit a byte-order mark.</summary>
    public static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Reads and validates each input row before constructing the dataset.</summary>
    public static Dataset Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new LabelerException("input-utf8");
        }
        if (text.StartsWith('\uFEFF'))
            text = text[1..];

        var records = ImmutableArray.CreateBuilder<EvaluationRecord>();
        var identities = new HashSet<(string, string)>();
        using var reader = new StringReader(text);
        var line = 0;
        while (reader.ReadLine() is { } row)
        {
            line++;
            try
            {
                using var doc = JsonDocument.Parse(row);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new LabelerException("input-object", line);

                // Reject ambiguous duplicate keys before looking up individual fields.
                CheckUniqueProperties(root, line);
                var run = RequiredString(root, "runId", line);
                var id = RequiredString(root, "scenarioId", line);
                _ = RequiredString(root, "outcome", line);
                if (!root.TryGetProperty("scenario", out var scenario) || scenario.ValueKind != JsonValueKind.Object)
                    throw new LabelerException("input-scenario", line);
                var question = RequiredString(scenario, "question", line);
                if (!scenario.TryGetProperty("ordinal", out var ordinal) || ordinal.ValueKind != JsonValueKind.Number
                    || !ordinal.TryGetInt32(out var number) || number < 1)
                    throw new LabelerException("input-ordinal", line);
                if (!root.TryGetProperty("response", out var response)
                    || response.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
                    throw new LabelerException("input-response", line);
                if (response.ValueKind == JsonValueKind.Object
                    && (!response.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String))
                    throw new LabelerException("input-content", line);
                if (!identities.Add((run, id)))
                    throw new LabelerException("input-duplicate-identity", line);

                // Clone the payload so the record outlives this row's JSON document.
                records.Add(new(records.Count, run, id, number, question, root.Clone()));
            }
            catch (JsonException)
            {
                throw new LabelerException("input-json", line);
            }
        }
        if (records.Count == 0)
            throw new LabelerException("input-empty");

        // Hash the original bytes, not the decoded text or reserialized objects.
        return new(System.IO.Path.GetFullPath(path), Convert.ToHexStringLower(SHA256.HashData(bytes)), records.ToImmutable());
    }

    /// <summary>Reads a required nonblank string, reporting the file line if validation fails.</summary>
    private static string RequiredString(JsonElement value, string name, int line)
    {
        if (!value.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
            throw new LabelerException("input-required-" + name, line);
        return property.GetString()!;
    }

    /// <summary>Checks for duplicate property names within each object, including nested objects.</summary>
    private static void CheckUniqueProperties(JsonElement value, int line)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new LabelerException("input-duplicate-property", line);
                CheckUniqueProperties(property.Value, line);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in value.EnumerateArray())
                CheckUniqueProperties(child, line);
        }
    }
}
