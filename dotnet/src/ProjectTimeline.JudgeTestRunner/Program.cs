using ProjectTimeline.FactsEvaluator;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.JudgeTestRunner.Additional;
using ProjectTimeline.SearchFactsJudge;

namespace ProjectTimeline.JudgeTestRunner;

/// <summary>Validates managed-suite arguments and dispatches to the selected judge.</summary>
public static class JudgeTestRunnerCommand
{
    /// <summary>Offline help for the managed-suite CLI.</summary>
    public const string Usage = """
        JudgeTestRunner: judge one managed CSV scenario suite.
        extraction|validation|search|reconciliation|isolated-reconciliation|regeneration|guided-pair --test-id <id> [--evaluations-root <directory>] [--config-file <path>]
        Search additionally requires --actor-id <guid> --timeline-id <guid> --expected-project-id <guid>.
        Root defaults to ./Evaluations. Search reuses captured answers, captures missing answers
        using the authorized read-only scope, then judges them.
        Use environment variables OPENAI_API_KEY and ConnectionStrings__ProjectTimeline, or an explicit JSON config file; environment takes precedence.
        Optional Logfire__Endpoint and Logfire__Token enable tracing; both are required. Logfire__ServiceName is optional.
        Development captures agent content by default; Logfire__CaptureAgentContent=false disables it. Other environments never enable content through this option.
        Logfire read keys are not used. No secrets belong in arguments. Exit 0 success, 2 failure, 130 cancellation.
        --help is offline. Legacy search-evaluate and search-judge commands are not supported.
        """;

    /// <summary>Connects console cancellation and streams to the CLI dispatcher.</summary>
    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        // Let the active suite handle cancellation instead of terminating immediately.
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            return await RunConfiguredAsync(
                args, Console.Out, Console.Error,
                (a, o, e, lookup, policy, ct) => FactEvaluatorCommand.ExecuteAsync(a, o, e, readEnvironment: lookup, ct: ct, telemetryOptions: policy),
                (a, o, e, lookup, policy, ct) => SearchJudgeConsole.RunManagedSuiteAsync(a, o, e, ct, lookup, policy),
                (a, o, e, lookup, policy, ct) => AdditionalSuiteCommand.DispatchAsync(a, o, e, ct, lookup, policy),
                ct: cancellation.Token);
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    /// <summary>Dispatches with an explicit configuration lookup.</summary>
    public static Task<int> RunConfiguredAsync(string[] args, TextWriter output, TextWriter error,
        Func<string[], TextWriter, TextWriter, Func<string, string?>, CancellationToken, Task<int>> fact,
        Func<string[], TextWriter, TextWriter, Func<string, string?>, CancellationToken, Task<int>> search,
        Func<string[], TextWriter, TextWriter, Func<string, string?>, CancellationToken, Task<int>> additional,
        Func<string, string?>? environment = null, CancellationToken ct = default, Func<HttpMessageHandler>? telemetryTransport = null)
        => RunCoreAsync(args, output, error,
            (a, o, e, lookup, policy, token) => fact(a, o, e, lookup, token),
            (a, o, e, lookup, policy, token) => search(a, o, e, lookup, token),
            (a, o, e, lookup, policy, token) => additional(a, o, e, lookup, token),
            environment ?? Environment.GetEnvironmentVariable, ct, telemetryTransport);

    /// <summary>Dispatches with an explicit immutable content policy; existing delegate signatures remain supported.</summary>
    public static Task<int> RunConfiguredAsync(string[] args, TextWriter output, TextWriter error,
        Func<string[], TextWriter, TextWriter, Func<string, string?>, AgentTelemetryOptions, CancellationToken, Task<int>> fact,
        Func<string[], TextWriter, TextWriter, Func<string, string?>, AgentTelemetryOptions, CancellationToken, Task<int>> search,
        Func<string[], TextWriter, TextWriter, Func<string, string?>, AgentTelemetryOptions, CancellationToken, Task<int>> additional,
        Func<string, string?>? environment = null, CancellationToken ct = default, Func<HttpMessageHandler>? telemetryTransport = null)
        => RunCoreAsync(args, output, error, fact, search, additional, environment ?? Environment.GetEnvironmentVariable, ct, telemetryTransport);

    /// <summary>Handles offline help, validates options, and invokes the selected runner.</summary>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> fact,
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> search,
        CancellationToken ct = default) =>
        await RunAsync(args, output, error, fact, search, (a, o, e, c) => AdditionalSuiteCommand.DispatchAsync(a, o, e, c), ct);

    /// <summary>Dispatches additional suites through an injectable runner.</summary>
    public static async Task<int> RunAsync(
        string[] args, TextWriter output, TextWriter error,
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> fact,
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> search,
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> additional,
        CancellationToken ct = default) =>
        await RunCoreAsync(args, output, error,
            (a, o, e, _, _, c) => fact(a, o, e, c), (a, o, e, _, _, c) => search(a, o, e, c),
            (a, o, e, _, _, c) => additional(a, o, e, c), Environment.GetEnvironmentVariable, ct);

    private static async Task<int> RunCoreAsync(string[] args, TextWriter output, TextWriter error,
        Func<string[], TextWriter, TextWriter, Func<string, string?>, AgentTelemetryOptions, CancellationToken, Task<int>> fact,
        Func<string[], TextWriter, TextWriter, Func<string, string?>, AgentTelemetryOptions, CancellationToken, Task<int>> search,
        Func<string[], TextWriter, TextWriter, Func<string, string?>, AgentTelemetryOptions, CancellationToken, Task<int>> additional,
        Func<string, string?> environment, CancellationToken ct, Func<HttpMessageHandler>? telemetryTransport = null)
    {
        if (args is ["--help"])
        {
            await output.WriteLineAsync(Usage);
            return 0;
        }

        string[] command;
        Func<string[], TextWriter, TextWriter, Func<string, string?>, AgentTelemetryOptions, CancellationToken, Task<int>> call;
        string? configFile = null;
        try
        {
            if (args.Length == 0 || args[0] is not ("extraction" or "validation" or "search" or "reconciliation" or "isolated-reconciliation" or "regeneration" or "guided-pair")) throw new ArgumentException();
            var selection = args[0];
            var options = args[1..];
            var values = new Dictionary<string, string>(StringComparer.Ordinal);

            // Accept only unique option/value pairs permitted for this command.
            for (var i = 0; i < options.Length; i += 2)
            {
                if (options[i] is not ("--test-id" or "--evaluations-root" or "--config-file" or "--actor-id" or "--timeline-id" or "--expected-project-id")
                    || (selection != "search" && options[i] is not ("--test-id" or "--evaluations-root" or "--config-file"))
                    || i + 1 >= options.Length
                    || string.IsNullOrWhiteSpace(options[i + 1])
                    || options[i + 1].StartsWith("--", StringComparison.Ordinal)
                    || !values.TryAdd(options[i], options[i + 1]))
                    throw new ArgumentException();
            }

            values.TryGetValue("--config-file", out configFile);
            var runnerOptions = options.Chunk(2).Where(pair => pair[0] != "--config-file").SelectMany(pair => pair).ToArray();
            if (!values.TryGetValue("--test-id", out var id)) throw new ArgumentException();
            var common = new List<string> { "--test-id", id };
            if (values.TryGetValue("--evaluations-root", out var root)) common.AddRange(["--evaluations-root", root]);
            string[] factCommand = [selection == "validation" ? "judge-validate" : "judge-extract", .. common];

            // Reuse the fact parser to validate the common arguments even for search.
            FactEvaluatorCommand.Parse(factCommand);
            if (selection == "search")
            {
                var scope = SearchManagedCommand.Parse(runnerOptions, null);
                if (scope.ActorId == Guid.Empty || scope.TimelineId == Guid.Empty || scope.ProjectId == Guid.Empty) throw new ArgumentException();
                command = runnerOptions;
                call = search;
            }
            else if (selection is "extraction" or "validation")
            {
                command = factCommand;
                call = fact;
            }
            else
            {
                command = [selection, .. common];
                call = additional;
            }
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            await error.WriteLineAsync("Invalid arguments.\n" + Usage);
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            Func<string, string?> lookup = environment;
            if (configFile is not null)
            {
                try { lookup = RunnerConfiguration.Load(configFile, environment); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or NotSupportedException or System.Security.SecurityException)
                {
                    await error.WriteLineAsync("Invalid configuration file.");
                    return 2;
                }
            }
            using var telemetry = RunnerTelemetry.Start(lookup, telemetryTransport);
            using var root = RunnerTelemetry.Run();
            using var suite = RunnerTelemetry.Suite(args[0]);
            try
            {
                var result = await call(command, output, error, lookup, telemetry.Policy, ct);
                suite?.SetTag("judge.outcome", result == 0 ? "success" : "failure");
                root?.SetTag("judge.outcome", result == 0 ? "success" : "failure");
                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                suite?.SetTag("judge.outcome", "cancelled"); root?.SetTag("judge.outcome", "cancelled");
                throw;
            }
            catch
            {
                suite?.SetTag("judge.outcome", "failure"); root?.SetTag("judge.outcome", "failure");
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return 130;
        }
        catch (Exception)
        {
            await error.WriteLineAsync("Suite execution failed; inspect suite output. No exception details are logged.");
            return 2;
        }
    }
}
