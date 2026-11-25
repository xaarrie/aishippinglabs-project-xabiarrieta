using ProjectTimeline.FactsEvaluator;
using ProjectTimeline.SearchFactsJudge;

namespace ProjectTimeline.JudgeTestRunner;

public static class JudgeTestRunnerCommand
{
    public const string Usage = """
        JudgeTestRunner: judge one managed CSV scenario suite.
        extraction|validation|search --test-id <id> [--evaluations-root <directory>]
        Search additionally requires --actor-id <guid> --timeline-id <guid> --expected-project-id <guid>.
        Root defaults to ./Evaluations. Search reuses captured answers, captures missing answers
        using the authorized read-only scope, then judges them.
        Set OPENAI_API_KEY and, for pending searches, ConnectionStrings__ProjectTimeline in the launching environment.
        No secrets belong in arguments. Exit 0 success, 2 failure, 130 cancellation.
        --help is offline. Legacy search-evaluate and search-judge commands are not supported.
        """;

    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            return await RunAsync(args, Console.Out, Console.Error,
                (a, o, e, ct) => FactEvaluatorCommand.ExecuteAsync(a, o, e, ct: ct),
                (a, o, e, ct) => SearchJudgeConsole.RunManagedSuiteAsync(a, o, e, ct), cancellation.Token);
        }
        finally { Console.CancelKeyPress -= handler; }
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error,
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> fact,
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> search, CancellationToken ct = default)
    {
        if (args is ["--help"]) { await output.WriteLineAsync(Usage); return 0; }
        string[] command;
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> call;
        try
        {
            if (args.Length == 0 || args[0] is not ("extraction" or "validation" or "search")) throw new ArgumentException();
            var selection = args[0];
            var options = args[1..];
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < options.Length; i += 2)
            {
                if (options[i] is not ("--test-id" or "--evaluations-root" or "--actor-id" or "--timeline-id" or "--expected-project-id")
                    || (selection != "search" && options[i] is not ("--test-id" or "--evaluations-root"))
                    || i + 1 >= options.Length || string.IsNullOrWhiteSpace(options[i + 1]) || options[i + 1].StartsWith("--", StringComparison.Ordinal)
                    || !values.TryAdd(options[i], options[i + 1])) throw new ArgumentException();
            }
            if (!values.TryGetValue("--test-id", out var id)) throw new ArgumentException();
            var common = new List<string> { "--test-id", id };
            if (values.TryGetValue("--evaluations-root", out var root)) common.AddRange(["--evaluations-root", root]);
            string[] factCommand = [selection == "validation" ? "judge-validate" : "judge-extract", .. common];
            FactEvaluatorCommand.Parse(factCommand);
            if (selection == "search")
            {
                var scope = SearchManagedCommand.Parse(options, null);
                if (scope.ActorId == Guid.Empty || scope.TimelineId == Guid.Empty || scope.ProjectId == Guid.Empty) throw new ArgumentException();
                command = options; call = search;
            }
            else { command = factCommand; call = fact; }
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        { await error.WriteLineAsync("Invalid arguments.\n" + Usage); return 2; }
        try
        {
            ct.ThrowIfCancellationRequested();
            return await call(command, output, error, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return 130; }
        catch (Exception) { await error.WriteLineAsync("Suite execution failed; inspect suite output. No exception details are logged."); return 2; }
    }
}
