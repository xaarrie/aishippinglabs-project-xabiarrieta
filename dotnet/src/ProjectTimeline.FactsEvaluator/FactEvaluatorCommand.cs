using System.Globalization;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;

namespace ProjectTimeline.FactsEvaluator;

public sealed record FactCommandOptions(FactRunMode Mode, string Input, string Comparison,
    string? SourceReport, string? Report, string Model, int TimeoutSeconds)
{
    public bool IsJudge => Mode is FactRunMode.JudgeExtract or FactRunMode.JudgeValidate;
    public bool IsValidation => Mode is FactRunMode.Validate or FactRunMode.JudgeValidate;
}

public static class FactEvaluatorCommand
{
    public const string Usage = """
        FactsEvaluator (launch-process OPENAI_API_KEY only; no database; application-local evaluation directory settings)
          extract       --input <CSV> --output <comparison.jsonl> [--report <new.json>]
          validate      --input <CSV> --output <comparison.jsonl> [--report <new.json>]
          judge-extract --input <CSV> --comparison <existing.jsonl> --source-report <target.json> [--report <new.json>]
          judge-validate --input <CSV> --comparison <existing.jsonl> --source-report <target.json> [--report <new.json>]
        Shared: --model <id> (default gpt-5.6-luna), --timeout-seconds <1..600> (default 60).
        --help or <mode> --help is fully offline. Reports are always new; parent directories must exist.
        Exit: 0 completed, 2 invalid/technical/publication failure, 130 caller cancellation.
        Complete attempt batches may publish successful rows while technical failures leave gaps (exit 2).
        """;

    public static FactCommandOptions Parse(string[] args, EvaluationDirectorySettings? settings = null)
    {
        if (args.Length == 0) throw new ArgumentException("Mode required.");
        var mode = Mode(args[0]);
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i] is not ("--input" or "--output" or "--comparison" or "--source-report"
                or "--report" or "--model" or "--timeout-seconds") || string.IsNullOrWhiteSpace(args[i + 1])
                || args[i + 1].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(args[i], args[i + 1])) throw new ArgumentException("Invalid option.");
        }
        var judge = mode is FactRunMode.JudgeExtract or FactRunMode.JudgeValidate;
        if (!options.TryGetValue("--input", out var input) || !options.TryGetValue(judge ? "--comparison" : "--output", out var comparison)
            || (judge && (!options.ContainsKey("--source-report") || options.ContainsKey("--output")))
            || (!judge && (options.ContainsKey("--comparison") || options.ContainsKey("--source-report")))) throw new ArgumentException("Invalid mode options.");
        var seconds = 60;
        if (options.TryGetValue("--timeout-seconds", out var raw)
            && (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds is < 1 or > 600)) throw new ArgumentException("Invalid timeout.");
        var model = options.GetValueOrDefault("--model", ProjectTimeline.BusinessLogic.Agents.Framework.AgentModelPolicy.ChatModel);
        if (model.Any(char.IsControl) || model != model.Trim()) throw new ArgumentException("Invalid model.");
        return new(mode, input, settings?.ResolveCanonicalPath(comparison) ?? comparison,
            options.GetValueOrDefault("--source-report"), options.GetValueOrDefault("--report"), model, seconds);
    }
    private static FactRunMode Mode(string mode) => mode switch
    {
        "extract" => FactRunMode.Extract, "validate" => FactRunMode.Validate,
        "judge-extract" => FactRunMode.JudgeExtract, "judge-validate" => FactRunMode.JudgeValidate,
        _ => throw new ArgumentException("Unknown mode.")
    };

    public static async Task<int> ExecuteAsync(string[] args, TextWriter output, TextWriter error,
        Func<string, string?>? readEnvironment = null,
        Func<string, string, FactEvaluationAgents>? factFactory = null,
        Func<string, string, int, StructuredComparisonJudge>? judgeFactory = null,
        CancellationToken ct = default, Func<EvaluationDirectorySettings>? loadSettings = null)
    {
        try
        {
            if (args is ["--help"] || (args.Length == 2 && args[1] == "--help" && Enum.IsDefined(Mode(args[0]))))
            { await output.WriteLineAsync(Usage); return 0; }
            var command = Parse(args, loadSettings?.Invoke());
            using var suite = await FactSuitePreparation.PrepareAsync(command, ct);
            await output.WriteLineAsync("Report: " + suite.ReportPath);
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
                            ? StructuredComparisonJudge.CreateOpenAI(Key(), FactComparisonInput.Instructions, command.Model, TimeSpan.FromSeconds(command.TimeoutSeconds))
                            : judgeFactory(Key(), command.Model, command.TimeoutSeconds);
                        return judge.JudgeAsync(input.Payload, token);
                    }, ct);
                }
                finally { judge?.Dispose(); }
            }
            else result = await FactEvaluationRunner.RunAsync(suite,
                () => factFactory is null ? FactEvaluationAgents.CreateOpenAI(Key(), command.Model) : factFactory(Key(), command.Model), ct);
            foreach (var row in result.Report.Rows.Where(r => r.Failure is not null))
                await error.WriteLineAsync($"Technical gap: Number={row.Number}, Code={row.Failure!.Code}, DiagnosticCode={row.Failure.DiagnosticCode ?? "None"}.");
            await output.WriteLineAsync($"Status={result.Report.Status}; CanonicalPublished={result.Published}; Answers={result.Report.Rows.Count(r => r.Status == FactRowStatus.Answer)}.");
            if (result.Report.Status == FactRunStatus.Failed) await error.WriteLineAsync("Execution/publication failed; no automatic retry. Inspect the reserved report.");
            return result.ExitCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return 130; }
        catch (FactReportFinalizationException)
        { await error.WriteLineAsync("Canonical publication committed, but report finalization failed. The report cannot authorize judging; inspect artifacts before explicitly rerunning."); }
        catch (ArgumentException) { await error.WriteLineAsync("Invalid arguments or unsafe file identities. " + Usage); }
        catch (FormatException) { await error.WriteLineAsync("Invalid CSV, comparison snapshot, or unbound source report. No provider was created."); }
        catch (Exception) { await error.WriteLineAsync("Input/output or execution failed. Inspect any reserved report; exception/provider details are not logged."); }
        return 2;
    }
}
