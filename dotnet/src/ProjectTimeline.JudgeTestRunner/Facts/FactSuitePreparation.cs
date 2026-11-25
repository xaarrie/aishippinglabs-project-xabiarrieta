using System.Text;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.FactsEvaluator;

public sealed record FactPreparedRow(EvaluationScenario Metadata, FactScenario Scenario,
    MaterializedFactScenario? Fixture, FactRuntimeSnapshot? Runtime);
public sealed record FactComparisonCase(FactPreparedRow Row, EvaluationEntry Human, FactComparisonInput Input);

public sealed class FactPreparedSuite : IDisposable
{
    public FactCommandOptions Command { get; }
    public IReadOnlyList<FactPreparedRow> Rows { get; }
    public EvaluationSnapshot Snapshot { get; }
    public string CsvSha256 { get; }
    public string ReportPath { get; }
    public IReadOnlyList<FactComparisonCase> Cases { get; }
    private readonly FileStream report;
    internal FactPreparedSuite(FactCommandOptions command, IReadOnlyList<FactPreparedRow> rows,
        EvaluationSnapshot snapshot, string csvSha256, string reportPath, FileStream report,
        IReadOnlyList<FactComparisonCase> cases)
    {
        Command = command; Rows = rows; Snapshot = snapshot; CsvSha256 = csvSha256;
        ReportPath = reportPath; this.report = report; Cases = cases;
    }
    internal async Task WriteReportAsync(FactRunReport value)
    {
        // The sole CreateNew handle remains owned until completion. Never reopen/clobber a report.
        var bytes = Encoding.UTF8.GetBytes(FactRunReportJson.Serialize(value));
        report.Position = 0;
        report.SetLength(0);
        await report.WriteAsync(bytes, CancellationToken.None);
        await report.FlushAsync(CancellationToken.None);
        report.Flush(flushToDisk: true);
    }
    public void Dispose() => report.Dispose();
}

public static class FactSuitePreparation
{
    public static async Task<FactPreparedSuite> PrepareAsync(FactCommandOptions command, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EvaluationTestRun.RejectLegacyDestination(command.Comparison);
        var input = SafePath(command.Input, ".csv", required: true);
        var comparison = SafePath(command.Comparison, ".jsonl", required: command.IsJudge);
        var sourceReport = command.SourceReport is null ? null : SafePath(command.SourceReport, ".json", required: true);
        var reportPath = SafePath(command.Report ?? Path.Combine(Path.GetDirectoryName(comparison)!,
            Path.GetFileNameWithoutExtension(comparison) + "-" + DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffZ", System.Globalization.CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N") + ".report.json"), ".json", required: false);
        var paths = new[] { input, comparison, sourceReport, reportPath }.OfType<string>().ToArray();
        var identities = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var path in paths)
            foreach (var identity in new[] { path, path + ".lock" })
                if (!identities.Add(identity)) throw new ArgumentException("Conflicting file identities.");
        if (File.Exists(reportPath)) throw new ArgumentException("Report already exists.");
        var bytes = await File.ReadAllBytesAsync(input, ct);
        var sha = FactRunReportJson.HashBytes(bytes);
        // Parse the exact same byte snapshot that is hashed, including a possible UTF-8 BOM.
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        var metadata = EvaluationScenarioCsv.Read(reader);
        var rows = metadata.Select(row => new FactPreparedRow(row,
            FactScenarioJson.Parse(row, command.IsValidation), null, null)).ToArray();
        var snapshot = await new EvaluationFileStore(comparison).ReadAsync(ct);
        var cases = new List<FactComparisonCase>();
        if (command.IsJudge)
        {
            var source = FactRunReportJson.ReadFile(sourceReport!);
            FactRunReportJson.ValidateForJudge(source, command.Mode, sha, rows, snapshot.Entries);
            for (var i = 0; i < rows.Length; i++)
            {
                var runtime = source.Rows.Single(r => r.Number == rows[i].Metadata.Number).Runtime;
                rows[i] = rows[i] with { Runtime = runtime };
                var human = snapshot.Entries.SingleOrDefault(h => h.JudgeType == JudgeType.Human && h.Number == rows[i].Metadata.Number);
                if (human is not null) cases.Add(new(rows[i], human, FactComparisonInput.Create(rows[i], runtime, human, command.IsValidation)));
            }
        }
        else
        {
            var materializer = new FactScenarioMaterializer();
            for (var i = 0; i < rows.Length; i++)
            {
                var fixture = materializer.Materialize(rows[i].Scenario);
                var runtime = FactRuntimeSnapshot.Capture(fixture);
                FactRunReportJson.ValidateRuntime(runtime, rows[i].Scenario);
                rows[i] = rows[i] with { Fixture = fixture, Runtime = runtime };
            }
        }
        ct.ThrowIfCancellationRequested();
        // Recheck observable links immediately before creating the unique report.
        foreach (var path in paths) CheckUnlinked(path);
        var reserved = new FileStream(reportPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        return new(command with { Input = input, Comparison = comparison, SourceReport = sourceReport, Report = reportPath },
            Array.AsReadOnly(rows), snapshot, sha, reportPath, reserved, cases.AsReadOnly());
    }

    internal static string SafePath(string path, string extension, bool required)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl)) throw new ArgumentException("Invalid path.");
        var full = Path.GetFullPath(path);
        if (!full.EndsWith(extension, StringComparison.OrdinalIgnoreCase) || Directory.Exists(full)
            || !Directory.Exists(Path.GetDirectoryName(full)) || (required && !File.Exists(full))) throw new ArgumentException("Invalid file identity.");
        if (OperatingSystem.IsWindows() && full.AsSpan(Path.GetPathRoot(full)!.Length).Contains(':')) throw new ArgumentException("Invalid file identity.");
        CheckUnlinked(full);
        return full;
    }
    internal static void CheckUnlinked(string path)
    {
        foreach (var candidate in new[] { path, path + ".lock" })
            for (var current = candidate; current is not null; current = Path.GetDirectoryName(current))
            {
                // LinkTarget also observes dangling links, which Path.Exists can hide.
                var info = new FileInfo(current);
                if (info.LinkTarget is not null || (Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0))
                    throw new ArgumentException("Linked file identities are not supported.");
                if (current == path + ".lock" && Directory.Exists(current)) throw new ArgumentException("Unsafe sidecar.");
            }
    }
}
