using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.SearchFactsEvaluator;

/// <summary>A single opt-in Human batch, published only after the legacy run has fully finalized.</summary>
public sealed class SearchComparisonExporter
{
    private readonly EvaluationFileStore store;
    private readonly string version;
    private readonly IReadOnlyDictionary<int, EvaluationScenario> definitions;
    private readonly List<EvaluationEntry> entries = [];

    /// <summary>Retains the target store, original version, and validated scenario mapping.</summary>
    private SearchComparisonExporter(
        EvaluationFileStore store,
        string version,
        IReadOnlyDictionary<int, EvaluationScenario> definitions)
    {
        this.store = store;
        this.version = version;
        this.definitions = definitions;
    }

    /// <summary>Reads canonical definitions and builds the corresponding legacy capture input.</summary>
    public static (ScenarioInput Input, IReadOnlyList<EvaluationScenario> Definitions) ParseInput(byte[] bytes, string path)
    {
        var text = new UTF8Encoding(false, true).GetString(bytes);
        var definitions = EvaluationScenarioCsv.Read(new StringReader(text));
        if (definitions.Count == 0)
            throw new FormatException("Search requires scenarios.");
        foreach (var definition in definitions)
            TimelineFactInformationSearch.ValidateQuestion(definition.Question);

        ScenarioInput input;
        try
        {
            input = ScenarioInput.Parse(bytes, path);
        }
        catch (FormatException)
        {
            // The opt-in path also accepts the common PascalCase and legacy whole-row CSV.
            // The original strict legacy parser and all non-opt-in callers remain unchanged.
            input = new(
                Path.GetFullPath(path),
                Convert.ToHexString(SHA256.HashData(bytes)),
                definitions.Select((row, index) => new Scenario(
                    index + 1,
                    row.Question,
                    new ScenarioField[]
                    {
                        new("Number", row.Number.ToString(CultureInfo.InvariantCulture)),
                        new("Question", row.Question),
                        new("Category", row.Category),
                        new("Type", row.ScenarioType)
                    }
                    .Concat(row.Metadata.Select(pair => new ScenarioField(pair.Key, pair.Value)))
                    .ToArray())).ToArray());
        }

        return (input, definitions);
    }

    /// <summary>Checks the destination and scenario correspondence before taking a store snapshot.</summary>
    public static async Task<SearchComparisonExporter> PrepareAsync(
        string path,
        ScenarioInput input,
        IReadOnlyList<EvaluationScenario> definitions,
        string legacyOutput,
        CancellationToken ct = default)
    {
        EvaluationTestRun.RejectLegacyDestination(path);
        ValidatePath(path, input.Path, legacyOutput);
        if (definitions.Count != input.Scenarios.Count)
            throw new FormatException("Scenario metadata mismatch.");

        var mapped = new Dictionary<int, EvaluationScenario>();
        for (var index = 0; index < definitions.Count; index++)
        {
            var actual = input.Scenarios[index];
            var expected = definitions[index];

            // Match metadata headers without changing the original field values.
            string Field(string header) => actual.Fields.Single(f => string.Equals(f.Header, header, StringComparison.OrdinalIgnoreCase)).Value;

            if (actual.Ordinal != index + 1 || actual.Question != expected.Question
                || !int.TryParse(Field("Number"), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                || number != expected.Number || Field("Category") != expected.Category || Field("Type") != expected.ScenarioType)
                throw new FormatException("Scenario metadata mismatch.");
            mapped.Add(actual.Ordinal, expected);
        }

        var store = new EvaluationFileStore(path);
        var snapshot = await store.ReadAsync(ct); // Validate the original version before backend/configuration access.
        return new(store, snapshot.Version, mapped);
    }

    /// <summary>Queues a comparison entry only for a returned, non-null response.</summary>
    public void Capture(ScenarioOutcome outcome)
    {
        var definition = definitions[outcome.Scenario.Ordinal];
        if (outcome.Outcome == "Returned" && outcome.Response is not null)
            entries.Add(EvaluationEntry.FromResponse(outcome.EndedUtc, definition.Number, definition.Question,
                definition.Category, definition.ScenarioType, JudgeType.Human, outcome.Response, input: definition.Input));
    }

    /// <summary>Replaces Human entries against the original version only after a completed capture run.</summary>
    public async Task PublishAsync(RunManifest manifest, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (manifest.Status != "Completed")
            return; // Never publish a partial/interrupted attempt.

        await store.ReplaceJudgeEntriesAsync(JudgeType.Human, entries, version, ct);
    }

    /// <summary>Rejects collisions with source files, legacy outputs, and their lock paths.</summary>
    private static void ValidatePath(string path, string input, string legacy)
    {
        path = Path.GetFullPath(path);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var reserved = new[] { input, legacy, EvaluationRunner.ManifestPath(legacy) }
            .SelectMany(p => new[] { Path.GetFullPath(p), Path.GetFullPath(p) + ".lock" }).ToHashSet(comparer);
        if (!path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || reserved.Contains(path) || reserved.Contains(path + ".lock")
            || !Directory.Exists(Path.GetDirectoryName(path)))
            throw new ArgumentException("Invalid comparison path.");

        // Reject observable aliases and unsafe sidecars, including linked parent directories.
        foreach (var candidate in new[] { path, path + ".lock", Path.GetFullPath(input), Path.GetFullPath(legacy) })
        {
            for (var current = candidate; current is not null; current = Path.GetDirectoryName(current))
                if (Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("Linked comparison paths are not supported.");
        }

        if (Directory.Exists(path) || Directory.Exists(path + ".lock"))
            throw new ArgumentException("Invalid comparison path.");
    }
}
