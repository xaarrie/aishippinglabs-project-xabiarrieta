using System.Text.Json;
using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class EvaluationDirectorySettingsTests
{
    private const string SettingsFile = "ProjectTimeline.EvaluationWeb.appsettings.json";

    [Fact]
    public void SuppliedApplicationBaseControlsSettingsAndRelativeDirectoryResolution()
    {
        var applicationBase = ApplicationBase();
        Assert.NotEqual(Path.GetFullPath(Environment.CurrentDirectory), applicationBase);
        WriteSettings(applicationBase, "../configured-jsonl");

        var settings = EvaluationDirectorySettings.Load(applicationBase, SettingsFile);

        Assert.Equal(Path.GetFullPath("../configured-jsonl", applicationBase), settings.JsonFilesDirectory);
        Assert.Equal(Path.Combine(settings.JsonFilesDirectory!, "suite.jsonl"), settings.ResolveCanonicalPath("suite.jsonl"));
        Assert.False(Directory.Exists(settings.JsonFilesDirectory));
    }

    [Fact]
    public void AbsoluteDirectoryAndExplicitCanonicalPathArePreserved()
    {
        var applicationBase = ApplicationBase();
        var configured = Path.Combine(applicationBase, "jsonl");
        WriteSettings(applicationBase, configured);
        var settings = EvaluationDirectorySettings.Load(applicationBase, SettingsFile);
        var explicitFile = Path.Combine(applicationBase, "elsewhere", "suite.jsonl");

        Assert.Equal(configured, settings.JsonFilesDirectory);
        Assert.Equal(explicitFile, settings.ResolveCanonicalPath(explicitFile));
        Assert.Equal(Path.Combine(configured, "nested", "suite.jsonl"), settings.ResolveCanonicalPath("nested/suite.jsonl"));
    }

    [Fact]
    public void MissingSettingsPreserveExistingWorkingDirectoryRelativeCanonicalPaths()
    {
        var settings = EvaluationDirectorySettings.Load(ApplicationBase(), SettingsFile);

        Assert.Null(settings.JsonFilesDirectory);
        Assert.Equal(Path.GetFullPath("suite.jsonl"), settings.ResolveCanonicalPath("suite.jsonl"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Evaluation\":{}}")]
    [InlineData("{\"Other\":true}")]
    public void MissingKeyMeansNoConfiguredDirectory(string json)
    {
        var applicationBase = ApplicationBase();
        File.WriteAllText(Path.Combine(applicationBase, SettingsFile), json);
        Assert.Null(EvaluationDirectorySettings.Load(applicationBase, SettingsFile).JsonFilesDirectory);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"Evaluation\":null}")]
    [InlineData("{\"Evaluation\":[]}")]
    [InlineData("{\"Evaluation\":{\"JsonFilesDirectory\":null}}")]
    [InlineData("{\"Evaluation\":{\"JsonFilesDirectory\":42}}")]
    [InlineData("{\"Evaluation\":{\"JsonFilesDirectory\":\"\"}}")]
    [InlineData("{\"Evaluation\":{\"JsonFilesDirectory\":\"   \"}}")]
    public void InvalidSettingsFailWithTheFileAndKeyRatherThanFallingBack(string json)
    {
        var applicationBase = ApplicationBase();
        var path = Path.Combine(applicationBase, SettingsFile);
        File.WriteAllText(path, json);
        var error = Assert.Throws<FormatException>(() => EvaluationDirectorySettings.Load(applicationBase, SettingsFile));
        Assert.Contains(path, error.Message);
        Assert.Contains("Evaluation:JsonFilesDirectory", error.Message);
    }

    [Fact]
    public void SettingsDiscoveryRejectsWorkingDirectoryRelativeBasesAndNonLocalFileNames()
    {
        Assert.Throws<ArgumentException>(() => EvaluationDirectorySettings.Load("relative-base", SettingsFile));
        Assert.Throws<ArgumentException>(() => EvaluationDirectorySettings.Load(ApplicationBase(), "../appsettings.json"));
    }

    private static string ApplicationBase()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "evaluation-directory-settings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteSettings(string applicationBase, string directory) =>
        File.WriteAllText(Path.Combine(applicationBase, SettingsFile),
            JsonSerializer.Serialize(new { Evaluation = new { JsonFilesDirectory = directory } }));
}
