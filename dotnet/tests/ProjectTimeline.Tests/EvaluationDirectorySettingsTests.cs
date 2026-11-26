using System.Text.Json;
using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks directory settings discovery and canonical path resolution.</summary>
public sealed class EvaluationDirectorySettingsTests
{
    /// <summary>Names the settings file deployed with the evaluation web application.</summary>
    private const string SettingsFile = "ProjectTimeline.EvaluationWeb.appsettings.json";

    /// <summary>Requires relative settings paths to resolve from the supplied application base without creating directories.</summary>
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

    /// <summary>Preserves both an absolute configured directory and an absolute per-file override.</summary>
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

    /// <summary>Preserves working-directory-relative resolution when the settings file is absent.</summary>
    [Fact]
    public void MissingSettingsPreserveExistingWorkingDirectoryRelativeCanonicalPaths()
    {
        var settings = EvaluationDirectorySettings.Load(ApplicationBase(), SettingsFile);

        Assert.Null(settings.JsonFilesDirectory);
        Assert.Equal(Path.GetFullPath("suite.jsonl"), settings.ResolveCanonicalPath("suite.jsonl"));
    }

    /// <summary>Treats an absent directory key as no configured directory, even when other settings exist.</summary>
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

    /// <summary>Requires malformed or wrongly typed settings to name both the file and the offending key.</summary>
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

    /// <summary>Rejects ambiguous application bases and settings file names outside the base.</summary>
    [Fact]
    public void SettingsDiscoveryRejectsWorkingDirectoryRelativeBasesAndNonLocalFileNames()
    {
        Assert.Throws<ArgumentException>(() => EvaluationDirectorySettings.Load("relative-base", SettingsFile));
        Assert.Throws<ArgumentException>(() => EvaluationDirectorySettings.Load(ApplicationBase(), "../appsettings.json"));
    }

    /// <summary>Creates an isolated application directory below the test output, independent of the working directory.</summary>
    private static string ApplicationBase()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "evaluation-directory-settings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Writes the minimal evaluation settings document for the supplied canonical directory.</summary>
    private static void WriteSettings(string applicationBase, string directory) =>
        File.WriteAllText(Path.Combine(applicationBase, SettingsFile),
            JsonSerializer.Serialize(new { Evaluation = new { JsonFilesDirectory = directory } }));
}
