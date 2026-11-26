using System.Text.Json;
using ProjectTimeline.Evaluation;
using ProjectTimeline.FactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks the fact evaluator command's offline help, path resolution, and validation order.</summary>
public sealed class FactEvaluatorCommandTests
{
    /// <summary>Checks successful help and empty standard error without consulting environment or settings.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("extract")]
    [InlineData("validate")]
    [InlineData("judge-extract")]
    [InlineData("judge-validate")]
    public async Task Help_is_offline_and_does_not_read_environment(string mode)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var args = mode.Length == 0 ? new[] { "--help" } : new[] { mode, "--help" };
        var result = await FactEvaluatorCommand.ExecuteAsync(args, output, error,
            _ => throw new InvalidOperationException("Environment must not be accessed."),
            loadSettings: () => throw new InvalidOperationException("Settings must not be accessed."));
        Assert.Equal(0, result);
        Assert.Contains("--input", output.ToString());
        Assert.Equal("", error.ToString());
    }

    /// <summary>Verifies that an empty run publishes its default report beside the configured snapshot without a model call.</summary>
    [Fact]
    public async Task ConfiguredCanonicalDirectoryKeepsDefaultReportsAdjacentWithoutCallingAModel()
    {
        var run = new FactTestRun(validation: true, empty: true);
        var root = Path.Combine(run.DirectoryPath, "jsonl");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(run.DirectoryPath, "settings.json"),
            JsonSerializer.Serialize(new { Evaluation = new { JsonFilesDirectory = root } }));
        var settings = EvaluationDirectorySettings.Load(run.DirectoryPath, "settings.json");
        var csvBefore = await File.ReadAllBytesAsync(run.Csv);
        using var http = run.Http(_ => throw new InvalidOperationException("No HTTP permitted."));
        Assert.Equal(0, await FactEvaluatorCommand.ExecuteAsync(["validate", "--input", run.Csv, "--output", "suite.jsonl"],
            TextWriter.Null, TextWriter.Null, _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, http),
            loadSettings: () => settings));
        Assert.Equal(0, run.Calls);
        Assert.Empty((await new EvaluationFileStore(Path.Combine(root, "suite.jsonl")).ReadAsync()).Entries);
        var report = Assert.Single(Directory.GetFiles(root, "*.report.json"));
        Assert.True(FactRunReportJson.ReadFile(report).Published);
        Assert.Empty(Directory.GetFiles(run.DirectoryPath, "*.report.json"));
        Assert.False(File.Exists(run.Comparison));
        Assert.Equal(csvBefore, await File.ReadAllBytesAsync(run.Csv));
    }

    /// <summary>Rejects malformed options and invalid paths or files before reading credentials, with redacted diagnostics.</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("combination")]
    [InlineData("timeout-zero")]
    [InlineData("timeout-over")]
    [InlineData("timeout-fraction")]
    [InlineData("model")]
    [InlineData("csv")]
    [InlineData("utf16")]
    [InlineData("comparison")]
    [InlineData("collision")]
    [InlineData("lock-collision")]
    [InlineData("sidecar")]
    [InlineData("parent")]
    public async Task Invalid_options_or_preparation_never_accesses_credentials(string mutation)
    {
        var run = new FactTestRun();
        var args = new List<string> { "extract", "--input", run.Csv, "--output", run.Comparison, "--report", run.Report };

        // Change one part of an otherwise valid run so the observed failure belongs to this case.
        switch (mutation)
        {
            case "duplicate": args.AddRange(["--input", run.Csv]); break;
            case "unknown": args.AddRange(["--wat", "value"]); break;
            case "combination": args.AddRange(["--comparison", run.Comparison]); break;
            case "timeout-zero": args.AddRange(["--timeout-seconds", "0"]); break;
            case "timeout-over": args.AddRange(["--timeout-seconds", "601"]); break;
            case "timeout-fraction": args.AddRange(["--timeout-seconds", "1.5"]); break;
            case "model": args.AddRange(["--model", " "]); break;
            case "csv": await File.AppendAllTextAsync(run.Csv, "invalid,row\n"); break;
            case "utf16": await File.WriteAllTextAsync(run.Csv, await File.ReadAllTextAsync(run.Csv), System.Text.Encoding.Unicode); break;
            case "comparison": await File.WriteAllTextAsync(run.Comparison, "private malformed snapshot"); break;
            case "collision": args[6] = run.Comparison; break;
            case "lock-collision": args[6] = run.Comparison + ".lock"; break;
            case "sidecar": Directory.CreateDirectory(run.Comparison + ".lock"); break;
            case "parent": args[6] = Path.Combine(run.DirectoryPath, "missing", "report.json"); break;
        }
        var reads = 0;
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, await FactEvaluatorCommand.ExecuteAsync(args.ToArray(), output, error, _ => { reads++; return "private-key"; },
            (_, _) => throw new InvalidOperationException("No real provider permitted.")));
        Assert.Equal(0, reads);
        Assert.DoesNotContain("private", error.ToString());
        Assert.DoesNotContain(run.DirectoryPath, error.ToString());
    }
}
