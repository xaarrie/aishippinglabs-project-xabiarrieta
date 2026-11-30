using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks optional corpus snapshot compatibility with historical managed runs.</summary>
public sealed class AdditionalJudgeSnapshotTests
{
    private static readonly string[] Required = ["search_facts_evaluation_scenarios.csv", "extraction_evaluation_scenarios.csv", "fact_validation_evaluation_scenarios.csv"];
    private static readonly (string Suite, string File)[] Additional =
    [
        ("reconciliation", "reconciliation_judgment_scenarios.csv"),
        ("isolated-reconciliation", "isolated_reconciliation_scenarios.csv"),
        ("regeneration", "regeneration_scenarios.csv"),
        ("guided-pair", "guided_pair_judgment_scenarios.csv")
    ];

    [Fact]
    public async Task NewRunSnapshotsAllPresentSupportedCorpora()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in Required.Concat(Additional.Select(x => x.File)))
                await File.WriteAllTextAsync(Path.Combine(root, name), name);
            await EvaluationTestRun.OpenAsync(root, "run", "search");
            foreach (var (suite, file) in Additional)
            {
                var run = await EvaluationTestRun.OpenAsync(root, "run", suite);
                Assert.Equal(file, await File.ReadAllTextAsync(run.CsvPath));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RemovedOptionalHashCannotSilentlyExcludeFrozenCorpus()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in Required.Concat(Additional.Select(x => x.File)))
                await File.WriteAllTextAsync(Path.Combine(root, name), name);
            var run = await EvaluationTestRun.OpenAsync(root, "run", "search");
            var log = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(run.LogPath))!;
            log["Corpora"]!.AsObject().Remove(Additional[0].File);
            await File.WriteAllTextAsync(run.LogPath, log.ToJsonString());
            var before = await File.ReadAllBytesAsync(run.ComparisonPath);
            await Assert.ThrowsAsync<InvalidDataException>(() => EvaluationTestRun.OpenAsync(root, "run", "search"));
            Assert.Equal(before, await File.ReadAllBytesAsync(run.ComparisonPath));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task HistoricalSnapshotOpensButAbsentSuiteIsRejectedWithoutMutation()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in Required) await File.WriteAllTextAsync(Path.Combine(root, name), name);
            await EvaluationTestRun.OpenAsync(root, "run", "search");
            foreach (var (_, file) in Additional) await File.WriteAllTextAsync(Path.Combine(root, file), file);
            await EvaluationTestRun.OpenAsync(root, "run", "search");
            var path = Path.Combine(root, "run");
            var before = Directory.GetFiles(path, "*", SearchOption.AllDirectories).ToDictionary(x => x, File.ReadAllBytes);
            foreach (var (suite, _) in Additional)
                await Assert.ThrowsAsync<InvalidDataException>(() => EvaluationTestRun.OpenAsync(root, "run", suite));
            var after = Directory.GetFiles(path, "*", SearchOption.AllDirectories).ToDictionary(x => x, File.ReadAllBytes);
            Assert.Equal(before.Keys.Order(), after.Keys.Order());
            foreach (var item in before) Assert.Equal(item.Value, after[item.Key]);
        }
        finally { Directory.Delete(root, true); }
    }
}
