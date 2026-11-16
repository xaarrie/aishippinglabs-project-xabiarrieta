using System.Text.Json;
using ProjectTimeline.Evaluation;
using ProjectTimeline.FactsEvaluator;
using ProjectTimeline.SearchFactsEvaluator;
using ProjectTimeline.SearchFactsJudge;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class EvaluationProducerSettingsTests
{
    [Theory]
    [InlineData("SearchFactsEvaluator")]
    [InlineData("SearchFactsJudge")]
    [InlineData("FactsEvaluator")]
    public void ProducerSettingsAreDeployedUnderDistinctApplicationNames(string application)
    {
        var filename = $"ProjectTimeline.{application}.appsettings.json";
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, filename)), filename + " must be deployed.");
        Assert.Equal(Path.GetFullPath("C:/Data/formacion/aishippinglabs-project-xabiarrieta/Evaluations/JsonFiles"),
            EvaluationDirectorySettings.Load(AppContext.BaseDirectory, filename).JsonFilesDirectory);
    }

    [Theory]
    [InlineData("search-human")]
    [InlineData("search-llm")]
    [InlineData("extract")]
    [InlineData("validate")]
    [InlineData("judge-extract")]
    [InlineData("judge-validate")]
    public void CanonicalSelectionUsesInjectedSettingsAndPreservesAbsoluteOverridesAndFallback(string mode)
    {
        var settings = Settings();
        Assert.Equal(Path.Combine(settings.JsonFilesDirectory!, "suite.jsonl"), CanonicalPath(mode, "suite.jsonl", settings));
        var explicitPath = Path.Combine(AppContext.BaseDirectory, "explicit.jsonl");
        Assert.Equal(explicitPath, CanonicalPath(mode, explicitPath, settings));
        Assert.Equal(Path.GetFullPath("suite.jsonl"), Path.GetFullPath(CanonicalPath(mode, "suite.jsonl", null)));
        Assert.Equal(Path.GetFullPath("suite.jsonl"), CanonicalPath(mode, "suite.jsonl", Settings(configured: false)));
    }

    [Fact]
    public void SettingsDoNotEnableExportOrRedirectLegacyOrExplicitNoncanonicalPaths()
    {
        var settings = Settings();
        var search = EvaluatorCommand.Parse(SearchArgs(), settings);
        Assert.Null(search.ComparisonOutput);
        Assert.Equal(Path.GetFullPath("source.csv"), search.Input);
        Assert.Equal(Path.GetFullPath("legacy.jsonl"), search.Output);
        Assert.Throws<ArgumentException>(() => EvaluationRunner.ValidateOutput(search.Input!,
            Path.Combine(settings.JsonFilesDirectory!, "legacy.jsonl")));
        var legacy = SearchJudgeCommand.Parse(["--input", "legacy.jsonl", "--output", "new-reports"], settings);
        Assert.Null(legacy.Comparison);
        Assert.Equal(Path.GetFullPath("new-reports"), legacy.Output);
        var facts = FactEvaluatorCommand.Parse(["judge-extract", "--input", "source.csv", "--comparison", "suite.jsonl",
            "--source-report", "source.json", "--report", "new.json"], settings);
        Assert.Equal("source.csv", facts.Input);
        Assert.Equal("source.json", facts.SourceReport);
        Assert.Equal("new.json", facts.Report);
    }

    [Fact]
    public void SettingsDoNotSupplyMandatoryFilenamesOrRelaxComparisonExclusivity()
    {
        var settings = Settings();
        Assert.Throws<ArgumentException>(() => EvaluatorCommand.Parse(["--comparison-output", "suite.jsonl"], settings));
        Assert.Throws<ArgumentException>(() => SearchJudgeCommand.Parse([], settings));
        Assert.Throws<ArgumentException>(() => SearchJudgeCommand.Parse(["--comparison", "suite.jsonl", "--output", "reports"], settings));
        Assert.Throws<ArgumentException>(() => FactEvaluatorCommand.Parse(["extract", "--input", "source.csv"], settings));
        Assert.Throws<ArgumentException>(() => FactEvaluatorCommand.Parse(["judge-extract", "--input", "source.csv",
            "--comparison", "suite.jsonl"], settings));
    }

    [Fact]
    public async Task SearchHelpDoesNotLoadSettingsOrReadCredentials()
    {
        EvaluationDirectorySettings NoSettings() => throw new InvalidOperationException("No settings access permitted.");
        Assert.Equal(0, await ProjectTimeline.SearchFactsEvaluator.Program.ExecuteAsync(["--help"],
            _ => throw new InvalidOperationException("No credentials permitted."), TextWriter.Null, loadSettings: NoSettings));
        Assert.Equal(0, await SearchJudgeConsole.RunAsync(["--help"], TextWriter.Null, TextWriter.Null,
            () => throw new InvalidOperationException("No credentials permitted."), loadSettings: NoSettings));
    }

    [Fact]
    public async Task SearchExportValidatesConfiguredCanonicalSnapshotBeforeCredentials()
    {
        var settings = Settings();
        Directory.CreateDirectory(settings.JsonFilesDirectory!);
        var applicationBase = Path.GetDirectoryName(settings.JsonFilesDirectory!)!;
        var args = SearchArgs("--comparison-output", "suite.jsonl");
        args[1] = Path.Combine(applicationBase, "source.csv");
        args[3] = Path.Combine(applicationBase, "legacy.jsonl");
        await File.WriteAllTextAsync(args[1], "Number,Question,Category,Type\n1,Question,search,normal\n");
        var canonical = Path.Combine(settings.JsonFilesDirectory!, "suite.jsonl");
        await File.WriteAllTextAsync(canonical, "malformed snapshot");
        var credentialReads = 0;
        Assert.Equal(1, await ProjectTimeline.SearchFactsEvaluator.Program.ExecuteAsync(args,
            _ => { credentialReads++; return null; }, TextWriter.Null, loadSettings: () => settings));
        Assert.Equal(0, credentialReads);
        Assert.False(File.Exists(args[3]));
        Assert.Equal("malformed snapshot", await File.ReadAllTextAsync(canonical));
    }

    [Fact]
    public async Task SearchJudgeUsesConfiguredExistingFileWithoutCredentialsForAnEmptyBatch()
    {
        var settings = Settings();
        Directory.CreateDirectory(settings.JsonFilesDirectory!);
        var canonical = Path.Combine(settings.JsonFilesDirectory!, "suite.jsonl");
        await File.WriteAllTextAsync(canonical, "");
        Assert.Equal(0, await SearchJudgeConsole.RunAsync(["--comparison", "suite.jsonl"], TextWriter.Null, TextWriter.Null,
            () => throw new InvalidOperationException("No provider permitted."), loadSettings: () => settings));
        Assert.Empty((await new EvaluationFileStore(canonical).ReadAsync()).Entries);
        Assert.Single(Directory.GetFiles(settings.JsonFilesDirectory!, "*.jsonl"));
    }

    private static string CanonicalPath(string mode, string path, EvaluationDirectorySettings? settings) => mode switch
    {
        "search-human" => EvaluatorCommand.Parse(SearchArgs("--comparison-output", path), settings).ComparisonOutput!,
        "search-llm" => SearchJudgeCommand.Parse(["--comparison", path], settings).Comparison!,
        "extract" or "validate" => FactEvaluatorCommand.Parse([mode, "--input", "source.csv", "--output", path], settings).Comparison,
        _ => FactEvaluatorCommand.Parse([mode, "--input", "source.csv", "--comparison", path, "--source-report", "source.json"], settings).Comparison
    };

    private static string[] SearchArgs(params string[] extra) => ["--input", "source.csv", "--output", "legacy.jsonl",
        "--actor-id", "00000000-0000-0000-0000-000000000001", "--timeline-id", "00000000-0000-0000-0000-000000000002",
        "--expected-project-id", "00000000-0000-0000-0000-000000000003", .. extra];

    private static EvaluationDirectorySettings Settings(bool configured = true)
    {
        var applicationBase = Path.Combine(AppContext.BaseDirectory, "producer-settings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(applicationBase);
        if (configured)
            File.WriteAllText(Path.Combine(applicationBase, "settings.json"),
                JsonSerializer.Serialize(new { Evaluation = new { JsonFilesDirectory = "jsonl" } }));
        return EvaluationDirectorySettings.Load(applicationBase, "settings.json");
    }
}
