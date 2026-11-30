using System.Reflection;
using System.Text.Json;
using ProjectTimeline.Evaluation;
using ProjectTimeline.JudgeTestRunner;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Verifies that the additional corpus inputs map without dropping their authored identities.</summary>
public sealed class AdditionalJudgeMappingTests
{
    [Fact]
    public void FixtureRootUsesExplicitRootWithoutGitDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(path, "Evaluations"));
        try
        {
            File.WriteAllText(Path.Combine(path, "Evaluations", "fixture.csv"), "fixture");
            var helper = typeof(AdditionalJudgeMappingTests).Assembly.GetType("ProjectTimeline.Tests.AdditionalJudgeFixtures");
            Assert.NotNull(helper);
            var method = helper!.GetMethod("Root", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(method);
            Assert.Equal(Path.GetFullPath(path), ((DirectoryInfo)method!.Invoke(null, ["fixture.csv", path])!).FullName);
        }
        finally { Directory.Delete(path, true); }
    }

    [Theory]
    [InlineData("reconciliation", "reconciliation_judgment_scenarios.csv", "ReconciliationRequest")]
    [InlineData("isolated-reconciliation", "isolated_reconciliation_scenarios.csv", "IsolatedRequest")]
    [InlineData("regeneration", "regeneration_scenarios.csv", "RegenerationRequest")]
    [InlineData("guided-pair", "guided_pair_judgment_scenarios.csv", "GuidedPairRequest")]
    public void CorpusRowsMapToProductionRequests(string suite, string file, string type)
    {
        var directory = AdditionalJudgeFixtures.Root(file);
        Assert.NotNull(directory);
        var rows = EvaluationScenarioCsv.ReadFile(Path.Combine(directory!.FullName, "Evaluations", file));
        Assert.Equal(3, rows.Count);
        var adapter = typeof(JudgeTestRunnerCommand).Assembly.GetType("ProjectTimeline.JudgeTestRunner.Additional.AdditionalScenarioMapper");
        Assert.NotNull(adapter);
        var method = adapter!.GetMethod("Map", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        foreach (var row in rows)
        {
            var mapped = method!.Invoke(null, [suite, row.Input!.Value]);
            Assert.NotNull(mapped);
            Assert.Equal(type, mapped!.GetType().Name);
            var expected = row.Input.Value;
            if (suite is "regeneration" or "isolated-reconciliation") expected = expected.GetProperty("request");
            var actual = JsonSerializer.SerializeToElement(mapped, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.True(JsonElement.DeepEquals(expected, actual));
        }
    }
}

/// <summary>Locates synthetic corpus data without requiring repository metadata.</summary>
internal static class AdditionalJudgeFixtures
{
    internal static DirectoryInfo Root(string file, string? explicitRoot = null)
    {
        var configured = explicitRoot ?? Environment.GetEnvironmentVariable("SYNTHETIC_PILOT_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var root = new DirectoryInfo(Path.GetFullPath(configured));
            if (!File.Exists(Path.Combine(root.FullName, "Evaluations", file)))
                throw new FileNotFoundException("Synthetic evaluation corpus is missing from the configured root.", file);
            return root;
        }
        for (var root = new DirectoryInfo(AppContext.BaseDirectory); root is not null; root = root.Parent)
            if (File.Exists(Path.Combine(root.FullName, "Evaluations", file))) return root;
        throw new FileNotFoundException("Synthetic evaluation corpus was not found.", file);
    }
}
