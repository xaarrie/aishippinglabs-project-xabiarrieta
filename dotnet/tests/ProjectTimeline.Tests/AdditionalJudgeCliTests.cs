using System.Reflection;
using ProjectTimeline.JudgeTestRunner;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks additional CLI dispatch without reading provider configuration.</summary>
public sealed class AdditionalJudgeCliTests
{
    [Theory]
    [InlineData("extraction", "judge-extract")]
    [InlineData("validation", "judge-validate")]
    public async Task ExistingFactCommandsKeepTheirDispatch(string suite, string expected)
    {
        var calls = 0;
        Task<int> Fact(string[] args, TextWriter _, TextWriter __, CancellationToken ___)
        {
            calls++;
            Assert.Equal(new[] { expected, "--test-id", "test" }, args);
            return Task.FromResult(9);
        }
        Task<int> Other(string[] _, TextWriter __, TextWriter ___, CancellationToken ____) => throw new InvalidOperationException();
        Assert.Equal(9, await JudgeTestRunnerCommand.RunAsync([suite, "--test-id", "test"], new StringWriter(), new StringWriter(), Fact, Other));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExistingSearchRequiresScopeBeforeDispatch()
    {
        var calls = 0;
        Task<int> Other(string[] _, TextWriter __, TextWriter ___, CancellationToken ____) { calls++; return Task.FromResult(0); }
        var error = new StringWriter();
        Assert.Equal(2, await JudgeTestRunnerCommand.RunAsync(["search", "--test-id", "test"], new StringWriter(), error, Other, Other));
        Assert.Equal(0, calls);
        Assert.StartsWith("Invalid arguments.", error.ToString());
    }

    [Fact]
    public async Task ExistingSearchWithScopeDispatchesUnchanged()
    {
        string[] args = ["search", "--test-id", "test", "--actor-id", "11111111-1111-1111-1111-111111111111", "--timeline-id", "22222222-2222-2222-2222-222222222222", "--expected-project-id", "33333333-3333-3333-3333-333333333333"];
        var calls = 0;
        Task<int> Search(string[] actual, TextWriter _, TextWriter __, CancellationToken ___)
        { calls++; Assert.Equal(args[1..], actual); return Task.FromResult(9); }
        Task<int> Other(string[] _, TextWriter __, TextWriter ___, CancellationToken ____) => throw new InvalidOperationException();
        var output = new StringWriter(); var error = new StringWriter();
        Assert.Equal(9, await JudgeTestRunnerCommand.RunAsync(args, output, error, Other, Search));
        Assert.Equal(1, calls); Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
    }

    [Theory]
    [InlineData("reconciliation")]
    [InlineData("isolated-reconciliation")]
    [InlineData("regeneration")]
    [InlineData("guided-pair")]
    public async Task AdditionalNamesDispatchValidatedCommonOptions(string suite)
    {
        var method = typeof(JudgeTestRunnerCommand).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .SingleOrDefault(m => m.Name == "RunAsync" && m.GetParameters().Length == 7);
        Assert.NotNull(method);
        var calls = 0;
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> old = (_, _, _, _) => throw new InvalidOperationException();
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> additional = (args, _, _, _) =>
        {
            calls++;
            Assert.Equal(new[] { suite, "--test-id", "test" }, args);
            return Task.FromResult(17);
        };
        var task = (Task<int>)method!.Invoke(null, [new[] { suite, "--test-id", "test" }, new StringWriter(), new StringWriter(), old, old, additional, CancellationToken.None])!;
        Assert.Equal(17, await task);
        Assert.Equal(1, calls);
    }
}
