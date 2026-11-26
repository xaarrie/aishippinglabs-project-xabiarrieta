using ProjectTimeline.JudgeTestRunner;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises the runner's offline dispatch, validation, and exit-code contracts with injected child commands.</summary>
public class JudgeTestRunnerTests
{
    /// <summary>Checks that the runner packages the fact command and its companion settings.</summary>
    [Fact]
    public void Fact_workflows_are_hosted_by_the_runner_and_settings_are_deployed()
    {
        Assert.Equal(typeof(JudgeTestRunnerCommand).Assembly, typeof(ProjectTimeline.FactsEvaluator.FactEvaluatorCommand).Assembly);
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "ProjectTimeline.FactsEvaluator.appsettings.json")));
    }

    private static readonly string[] Common = ["--test-id", "run1", "--evaluations-root", "fixtures"];
    private static readonly string[] Scope =
    [
        "--actor-id", "11111111-1111-1111-1111-111111111111",
        "--timeline-id", "22222222-2222-2222-2222-222222222222",
        "--expected-project-id", "33333333-3333-3333-3333-333333333333"
    ];

    /// <summary>Verifies the runner forwards the original writers and cancellation token to the selected child only.</summary>
    [Theory]
    [InlineData("extraction", "judge-extract")]
    [InlineData("validation", "judge-validate")]
    [InlineData("search", "search")]
    public async Task Selection_routes_exactly_one_workflow(string selection, string expected)
    {
        var calls = new List<(string, string[])>();
        var output = new StringWriter();
        var error = new StringWriter();
        using var cts = new CancellationTokenSource();

        // The same probe records both possible routes without invoking a real workflow.
        Task<int> Call(string kind, string[] a, TextWriter o, TextWriter e, CancellationToken ct)
        {
            Assert.Same(output, o);
            Assert.Same(error, e);
            Assert.Equal(cts.Token, ct);
            calls.Add((kind, a));
            o.WriteLine("child");
            return Task.FromResult(0);
        }

        var options = selection == "search" ? Common.Concat(Scope).ToArray() : Common;
        Assert.Equal(0, await JudgeTestRunnerCommand.RunAsync([selection, .. options], output, error,
            (a, o, e, ct) => Call("fact", a, o, e, ct),
            (a, o, e, ct) => Call("search", a, o, e, ct), cts.Token));
        var call = Assert.Single(calls);
        Assert.Equal(selection == "search" ? "search" : "fact", call.Item1);
        Assert.Equal(selection == "search" ? options : new[] { expected }.Concat(Common), call.Item2);
        Assert.Equal("child\n", output.ToString().Replace("\r\n", "\n"));
        Assert.Equal("", error.ToString());
    }

    /// <summary>Checks that invalid selections and options produce usage on stderr before either workflow starts.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task Invalid_arguments_never_call_children(int which)
    {
        var calls = 0;
        Task<int> Call(string[] a, TextWriter o, TextWriter e, CancellationToken ct)
        {
            calls++;
            return Task.FromResult(0);
        }

        string[] args = which switch
        {
            0 => [],
            1 => Common,
            2 => ["unknown", .. Common],
            3 => ["search", .. Common],
            4 => ["extraction", .. Common, .. Scope],
            5 => ["validation", "--test-id", "../bad"],
            _ => ["search", .. Common, .. Scope, "--actor-id", Scope[1]]
        };
        var o = new StringWriter();
        var e = new StringWriter();

        Assert.Equal(2, await JudgeTestRunnerCommand.RunAsync(args, o, e, Call, Call));
        Assert.Equal(0, calls);
        Assert.Equal("", o.ToString());
        Assert.Equal("Invalid arguments.\n" + JudgeTestRunnerCommand.Usage + "\n", e.ToString().Replace("\r\n", "\n"));
    }

    /// <summary>Requires the parent's status to preserve the selected child's reported failure or cancellation.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(130)]
    public async Task Child_failure_is_returned(int code)
    {
        var calls = 0;
        Task<int> Call(string[] a, TextWriter o, TextWriter e, CancellationToken ct)
        {
            calls++;
            return Task.FromResult(code);
        }

        Assert.Equal(code, await JudgeTestRunnerCommand.RunAsync(["extraction", .. Common], new StringWriter(), new StringWriter(), Call, Call));
        Assert.Equal(1, calls);
    }

    /// <summary>Distinguishes pre-cancellation from a child exception, whose details must stay out of stderr.</summary>
    [Fact]
    public async Task Cancellation_and_exceptions_are_handled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Task<int> Never(string[] a, TextWriter o, TextWriter e, CancellationToken ct) => throw new Exception();
        Assert.Equal(130, await JudgeTestRunnerCommand.RunAsync(["validation", .. Common], new StringWriter(), new StringWriter(), Never, Never, cts.Token));
        var error = new StringWriter();
        Assert.Equal(2, await JudgeTestRunnerCommand.RunAsync(["extraction", .. Common], new StringWriter(), error, Never, Never));
        Assert.Equal("Suite execution failed; inspect suite output. No exception details are logged.\n", error.ToString().Replace("\r\n", "\n"));
    }

    /// <summary>Checks that retired command names cannot dispatch a workflow, even with a help option.</summary>
    [Theory]
    [InlineData("search-evaluate", "--help")]
    [InlineData("search-evaluate", "--list-scopes")]
    [InlineData("search-evaluate", "--input")]
    [InlineData("search-judge", "--help")]
    [InlineData("search-judge", "--comparison")]
    [InlineData("search-judge", "--input")]
    public async Task Legacy_commands_are_rejected_before_any_child_call(string command, string option)
    {
        var calls = 0;
        Task<int> Never(string[] a, TextWriter o, TextWriter e, CancellationToken ct)
        {
            calls++;
            return Task.FromResult(0);
        }

        var output = new StringWriter();
        var error = new StringWriter();

        Assert.Equal(2, await JudgeTestRunnerCommand.RunAsync([command, option], output, error, Never, Never));
        Assert.Equal(0, calls);
        Assert.Equal("", output.ToString());
        Assert.Equal("Invalid arguments.\n" + JudgeTestRunnerCommand.Usage + "\n", error.ToString().Replace("\r\n", "\n"));
    }

    /// <summary>Requires standalone help to succeed without invoking a child or writing to stderr.</summary>
    [Fact]
    public async Task Help_is_offline()
    {
        Task<int> Never(string[] a, TextWriter o, TextWriter e, CancellationToken ct) => throw new Exception();
        var output = new StringWriter();
        var error = new StringWriter();

        Assert.Equal(0, await JudgeTestRunnerCommand.RunAsync(["--help"], output, error, Never, Never));
        Assert.Contains("extraction|validation|search", output.ToString());
        Assert.Equal("", error.ToString());
    }
}
