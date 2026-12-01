using ProjectTimeline.BusinessLogic.Agents.Framework;
using System.Globalization;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Parsed options for a managed or explicit-path fact evaluation.</summary>
/// <param name="Mode">Target or judge operation for extraction or verification.</param>
/// <param name="Input">Legacy scenario CSV path, empty in managed mode.</param>
/// <param name="Comparison">Legacy comparison JSONL path, empty in managed mode.</param>
/// <param name="SourceReport">Existing legacy target report used to authorize judging.</param>
/// <param name="Report">Optional path for the new legacy report.</param>
/// <param name="Model">Requested model identifier.</param>
/// <param name="TimeoutSeconds">Timeout for an individual model attempt.</param>
public sealed record FactCommandOptions(
    FactRunMode Mode,
    string Input,
    string Comparison,
    string? SourceReport,
    string? Report,
    string Model,
    int TimeoutSeconds)
{
    /// <summary>Gets whether the runner should use the managed directory layout.</summary>
    public bool Managed { get; init; }

    /// <summary>Gets the managed run identifier, when supplied on the command line.</summary>
    public string? TestId { get; init; }

    /// <summary>Gets the root directory for managed runs.</summary>
    public string EvaluationsRoot { get; init; } = "Evaluations";

    /// <summary>Gets whether the command should judge target responses.</summary>
    public bool IsJudge => Mode is FactRunMode.JudgeExtract or FactRunMode.JudgeValidate;

    /// <summary>Gets whether the target operation is fact verification rather than extraction.</summary>
    public bool IsValidation => Mode is FactRunMode.Validate or FactRunMode.JudgeValidate;
}

/// <summary>Parses and dispatches fact evaluation commands for managed and legacy suites.</summary>
public static class FactEvaluatorCommand
{
    /// <summary>Offline help for both fact evaluation workflows.</summary>
    public const string Usage = """
        FactsEvaluator (launch-process OPENAI_API_KEY only; no database; application-local evaluation directory settings)
          extract|validate|judge-extract|judge-validate [--test-id <id>] [--evaluations-root <directory>]
        Managed mode prompts for a test ID when omitted; default root is ./Evaluations.
        The first invocation freezes all CSVs; role files and comparison update incrementally.
        Judge modes capture missing target responses first. Failed/interrupted attempts are not replayed.
        Legacy explicit paths:
          extract       --input <CSV> --output <comparison.jsonl> [--report <new.json>]
          validate      --input <CSV> --output <comparison.jsonl> [--report <new.json>]
          judge-extract --input <CSV> --comparison <existing.jsonl> --source-report <target.json> [--report <new.json>]
          judge-validate --input <CSV> --comparison <existing.jsonl> --source-report <target.json> [--report <new.json>]
        Shared: --model <id> (default gpt-5.6-luna), --timeout-seconds <1..600> (default 60).
        --help or <mode> --help is fully offline. Legacy reports are always new; parent directories must exist.
        Exit: 0 completed, 2 invalid/technical/publication failure, 130 caller cancellation.
        Complete attempt batches may publish successful rows while technical failures leave gaps (exit 2).
        """;

    /// <summary>Validates CLI options without creating a provider or preparing a suite.</summary>
    public static FactCommandOptions Parse(string[] args, EvaluationDirectorySettings? settings = null)
    {
        if (args.Length == 0) throw new ArgumentException("Mode required.");
        var mode = Mode(args[0]);
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i] is not ("--input" or "--output" or "--comparison" or "--source-report"
                or "--report" or "--model" or "--timeout-seconds" or "--test-id" or "--evaluations-root")
                || string.IsNullOrWhiteSpace(args[i + 1])
                || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException("Invalid option.");
        }

        // Supplying any explicit path selects the separate legacy workflow.
        var judge = mode is FactRunMode.JudgeExtract or FactRunMode.JudgeValidate;
        var legacy = options.Keys.Any(k => k is "--input" or "--output" or "--comparison" or "--source-report" or "--report");
        if (legacy && (options.ContainsKey("--test-id") || options.ContainsKey("--evaluations-root"))) throw new ArgumentException("Invalid mode options.");
        options.TryGetValue("--input", out var input);
        options.TryGetValue(judge ? "--comparison" : "--output", out var comparison);
        if (legacy && (input is null || comparison is null
            || (judge && (!options.ContainsKey("--source-report") || options.ContainsKey("--output")))
            || (!judge && (options.ContainsKey("--comparison") || options.ContainsKey("--source-report"))))) throw new ArgumentException("Invalid mode options.");

        var seconds = 60;
        if (options.TryGetValue("--timeout-seconds", out var raw)
            && (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds is < 1 or > 600)) throw new ArgumentException("Invalid timeout.");
        var model = options.GetValueOrDefault("--model", ProjectTimeline.BusinessLogic.Agents.Framework.AgentModelPolicy.ChatModel);
        if (model.Any(char.IsControl) || model != model.Trim()) throw new ArgumentException("Invalid model.");
        var id = options.GetValueOrDefault("--test-id");
        if (id is not null) EvaluationTestRun.ValidateId(id);
        return new(mode, input ?? "", legacy ? settings?.ResolveCanonicalPath(comparison!) ?? comparison! : "",
            options.GetValueOrDefault("--source-report"), options.GetValueOrDefault("--report"), model, seconds)
        {
            Managed = !legacy,
            TestId = id,
            EvaluationsRoot = options.GetValueOrDefault("--evaluations-root", "Evaluations")
        };
    }

    /// <summary>Translates the exact CLI mode spelling to the corresponding run mode.</summary>
    private static FactRunMode Mode(string mode) => mode switch
    {
        "extract" => FactRunMode.Extract,
        "validate" => FactRunMode.Validate,
        "judge-extract" => FactRunMode.JudgeExtract,
        "judge-validate" => FactRunMode.JudgeValidate,
        _ => throw new ArgumentException("Unknown mode.")
    };

    /// <summary>Runs the requested workflow and writes sanitized CLI diagnostics.</summary>
    public static async Task<int> ExecuteAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        Func<string, string?>? readEnvironment = null,
        Func<string, string, FactEvaluationAgents>? factFactory = null,
        Func<string, string, int, StructuredComparisonJudge>? judgeFactory = null,
        CancellationToken ct = default,
        Func<EvaluationDirectorySettings>? loadSettings = null,
        TextReader? input = null, AgentTelemetryOptions? telemetryOptions = null)
    {
        try
        {
            if (args is ["--help"] || (args.Length == 2 && args[1] == "--help" && Enum.IsDefined(Mode(args[0]))))
            {
                await output.WriteLineAsync(Usage);
                return 0;
            }

            var command = Parse(args);
            if (!command.Managed && loadSettings is not null) command = Parse(args, loadSettings());
            if (command.Managed)
            {
                var id = command.TestId;
                if (id is null)
                {
                    await output.WriteAsync("Test ID: ");
                    id = await (input ?? Console.In).ReadLineAsync(ct);
                    if (id is null) throw new ArgumentException("Test ID required.");
                }
                return await FactManagedRunner.RunAsync(command, id, output, error, readEnvironment, factFactory, judgeFactory, ct, telemetryOptions: telemetryOptions);
            }

            // Validate inputs and reserve the report before constructing a provider.
            using var suite = await FactSuitePreparation.PrepareAsync(command, ct);
            await output.WriteLineAsync("Report: " + suite.ReportPath);

            // Look up the key only when a runner actually needs a model client.
            string Key()
            {
                var key = (readEnvironment ?? Environment.GetEnvironmentVariable)("OPENAI_API_KEY");
                if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Missing launch-process key.");
                return key;
            }

            FactRunResult result;
            if (command.IsJudge)
            {
                StructuredComparisonJudge? judge = null;
                try
                {
                    result = await FactComparisonRunner.RunAsync(suite, (input, token) =>
                    {
                        judge ??= judgeFactory is null
                            ? StructuredComparisonJudge.CreateOpenAI(Key(), FactComparisonInput.Instructions, command.Model, TimeSpan.FromSeconds(command.TimeoutSeconds), telemetryOptions: telemetryOptions)
                            : judgeFactory(Key(), command.Model, command.TimeoutSeconds);
                        return judge.JudgeAsync(input.Payload, token);
                    }, ct);
                }
                finally
                {
                    judge?.Dispose();
                }
            }
            else
                result = await FactEvaluationRunner.RunAsync(suite,
                    () => factFactory is null ? FactEvaluationAgents.CreateOpenAI(Key(), command.Model, telemetryOptions: telemetryOptions) : factFactory(Key(), command.Model), ct);

            foreach (var row in result.Report.Rows.Where(r => r.Failure is not null))
                await error.WriteLineAsync($"Technical gap: Number={row.Number}, Code={row.Failure!.Code}, DiagnosticCode={row.Failure.DiagnosticCode ?? "None"}.");
            await output.WriteLineAsync($"Status={result.Report.Status}; CanonicalPublished={result.Published}; Answers={result.Report.Rows.Count(r => r.Status == FactRowStatus.Answer)}.");
            if (result.Report.Status == FactRunStatus.Failed) await error.WriteLineAsync("Execution/publication failed; no automatic retry. Inspect the reserved report.");
            return result.ExitCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return 130;
        }
        catch (FactReportFinalizationException)
        {
            await error.WriteLineAsync("Canonical publication committed, but report finalization failed. The report cannot authorize judging; inspect artifacts before explicitly rerunning.");
        }
        catch (ArgumentException)
        {
            await error.WriteLineAsync("Invalid arguments or unsafe file identities. " + Usage);
        }
        catch (FormatException)
        {
            await error.WriteLineAsync("Invalid CSV, comparison snapshot, or unbound source report. No provider was created.");
        }
        catch (Exception)
        {
            await error.WriteLineAsync("Input/output or execution failed. Inspect any reserved report; exception/provider details are not logged.");
        }

        return 2;
    }
}
