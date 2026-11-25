using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using ProjectTimeline.EvaluationLabeler;

namespace ProjectTimeline.SearchFactsJudge;

/// <summary>Identifies a search response in a particular dataset snapshot.</summary>
/// <param name="DatasetSha256">Fingerprint of the source dataset.</param>
/// <param name="RunId">Run that produced the response.</param>
/// <param name="ScenarioId">Scenario identifier within the run.</param>
/// <param name="Ordinal">Scenario position recorded by the source run.</param>
public sealed record SearchResponseIdentity(string DatasetSha256, string RunId, string ScenarioId, int Ordinal);

/// <summary>Stores the human judgment and its revision metadata.</summary>
/// <param name="Label">Human rating.</param>
/// <param name="FailureCategory">Failure category associated with the label.</param>
/// <param name="Revision">Positive label revision number.</param>
/// <param name="UpdatedUtc">When the label revision was recorded, in UTC.</param>
public sealed record HumanSearchAnnotation(string Label, string FailureCategory, long Revision, DateTimeOffset UpdatedUtc);

/// <summary>Pairs a source response with its human annotation and separate judge input.</summary>
/// <param name="Identity">Source response identity.</param>
/// <param name="Human">Reference annotation, kept out of the judge input.</param>
/// <param name="Input">Allowlisted evidence for judging.</param>
public sealed record LabeledSearchResponse(SearchResponseIdentity Identity, HumanSearchAnnotation Human, SearchJudgeInput Input);

/// <summary>Represents the validated join of saved responses and their annotations.</summary>
/// <param name="DatasetPath">Source dataset path.</param>
/// <param name="DatasetSha256">Fingerprint of the source dataset.</param>
/// <param name="SourceRowCount">Total source rows, including those without labels.</param>
/// <param name="Rows">Responses that have labels, in CSV order.</param>
public sealed record LabeledSearchDataset(
    string DatasetPath,
    string DatasetSha256,
    int SourceRowCount,
    ImmutableArray<LabeledSearchResponse> Rows);

/// <summary>Reads exactly the two supplied files; never opens LabelStore, locks, or output files.</summary>
public static class ReadOnlyLabeledDataset
{
    /// <summary>Required version-one label CSV columns, in order.</summary>
    private static readonly string[] Header = ["version", "datasetSha256", "runId", "scenarioId", "ordinal",
        "question", "label", "failureCategory", "revision", "updatedUtc"];

    /// <summary>Reads the dataset and strict UTF-8 label CSV, then validates their join.</summary>
    public static LabeledSearchDataset Load(string jsonlPath, string labelsPath, string? expectedDatasetSha256 = null)
    {
        var dataset = Dataset.Load(jsonlPath);
        string csv;
        try
        {
            csv = Dataset.StrictUtf8.GetString(File.ReadAllBytes(labelsPath));
        }
        catch (DecoderFallbackException)
        {
            throw new LabelerException("csv-utf8");
        }

        return Join(dataset, csv, expectedDatasetSha256);
    }

    /// <summary>Validates and joins in-memory input without opening the writable label store.</summary>
    public static LabeledSearchDataset Join(Dataset dataset, string csv, string? expectedDatasetSha256 = null)
    {
        if (expectedDatasetSha256 is not null && !string.Equals(dataset.Sha256, expectedDatasetSha256, StringComparison.Ordinal))
            throw new LabelerException("csv-dataset");

        var parsed = Csv.Parse(csv);
        if (parsed.Count == 0 || !parsed[0].Cells.SequenceEqual(Header))
            throw new LabelerException("csv-schema", 1);

        // Require unambiguous source identities before matching any annotation.
        var records = new Dictionary<(string, string), EvaluationRecord>();
        foreach (var record in dataset.Records)
            if (!records.TryAdd((record.RunId, record.ScenarioId), record))
                throw new LabelerException("input-duplicate-identity");

        var seen = new HashSet<(string, string)>();
        var rows = ImmutableArray.CreateBuilder<LabeledSearchResponse>();
        foreach (var (line, cells) in parsed.Skip(1))
        {
            if (cells.Length != Header.Length || cells[0] != "1")
                throw new LabelerException("csv-schema", line);
            if (cells[1] != dataset.Sha256)
                throw new LabelerException("csv-dataset", line);

            // The labeler's v1 codec removes exactly ONE reversible prefix on these three columns.
            // In particular, never TrimStart apostrophes or apply spreadsheet decoding to source JSON.
            var key = (Csv.DecodeMetadata(cells[2], line), Csv.DecodeMetadata(cells[3], line));
            if (!records.TryGetValue(key, out var record))
                throw new LabelerException("csv-identity", line);
            if (cells[4] != record.Ordinal.ToString(CultureInfo.InvariantCulture)
                || Csv.DecodeMetadata(cells[5], line) != record.Question)
                throw new LabelerException("csv-record", line);
            if (!seen.Add(key))
                throw new LabelerException("csv-duplicate-identity", line);

            // Static validation does not construct the writable store or acquire its sidecar lock.
            try
            {
                LabelStore.ValidateLabel(cells[6], cells[7]);
            }
            catch (LabelerException)
            {
                throw new LabelerException("csv-label-category", line);
            }

            if (!long.TryParse(cells[8], NumberStyles.None, CultureInfo.InvariantCulture, out var revision) || revision < 1)
                throw new LabelerException("csv-revision", line);
            if (!DateTimeOffset.TryParseExact(cells[9], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var updated)
                || updated.Offset != TimeSpan.Zero)
                throw new LabelerException("csv-time", line);

            rows.Add(new(
                new(dataset.Sha256, record.RunId, record.ScenarioId, record.Ordinal),
                new(cells[6], cells[7], revision, updated),
                SearchJudgeInput.FromRecord(record)));
        }

        return new(dataset.Path, dataset.Sha256, dataset.Records.Length, rows.ToImmutable());
    }
}
