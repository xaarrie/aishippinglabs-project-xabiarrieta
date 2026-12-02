using System.Diagnostics;
using System.Text.Json;
using ProjectTimeline.SearchFactsJudge;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class SearchExecutionFailureDiagnosticTests
{
    [Theory]
    [InlineData(false, "HumanPublication", "AtomicReplace", "IO")]
    [InlineData(true, "LlmPublication", "FlushTemporary", "AccessDenied")]
    [InlineData(true, "PRIVATE", "PRIVATE", "AccessDenied")]
    public void Reports_only_allowlisted_fields_without_mutating_the_exception(bool access, string phase, string operation, string category)
    {
        Exception error = access ? new UnauthorizedAccessException("PRIVATE") : new IOException("PRIVATE");
        error.Data["Operation"] = operation;
        error.Data["TargetFile"] = "PRIVATE";
        error.Data["NativeCode"] = "PRIVATE";
        using var activity = new Activity("synthetic").Start();
        SearchExecutionFailureDiagnostic.Report(error, phase);
        var result = SearchExecutionFailureDiagnostic.Read(Assert.Single(activity.Events));
        Assert.NotNull(result);
        Assert.Equal(category, result.Category);
        Assert.Equal(phase == "PRIVATE" ? "Unknown" : phase, result.Phase);
        Assert.Equal(operation == "PRIVATE" ? "Unknown" : operation, result.Operation);
        Assert.Equal(error.HResult & 0xffff, result.NativeCode);
        Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(result));
        Assert.Equal(3, error.Data.Count);
        Assert.Equal(operation, error.Data["Operation"]);
        Assert.Equal("PRIVATE", error.Message);
    }

    [Theory]
    [InlineData("human.jsonl", "Human")]
    [InlineData("llm.jsonl", "Llm")]
    [InlineData("run.log.json", "RunLog")]
    [InlineData("PRIVATE/human.jsonl", "Unknown")]
    [InlineData("PRIVATE\\human.jsonl", "Unknown")]
    [InlineData("HUMAN.JSONL", "Unknown")]
    [InlineData(null, "Unknown")]
    public void Target_is_closed_and_never_derived_from_private_paths(string? file, string expected)
    {
        var error = new IOException("PRIVATE");
        error.Data["TargetFile"] = file;
        using var activity = new Activity("synthetic").Start();
        SearchExecutionFailureDiagnostic.Report(error);
        var result = SearchExecutionFailureDiagnostic.Read(Assert.Single(activity.Events));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result));
        Assert.True(json.RootElement.TryGetProperty("Target", out var target));
        Assert.Equal(expected, target.GetString());
        Assert.DoesNotContain("PRIVATE", json.RootElement.GetRawText());
        Assert.Equal(file, error.Data["TargetFile"]);
        Assert.Equal("PRIVATE", error.Message);
    }

    [Fact]
    public void Unknown_exception_and_failing_observer_remain_safe()
    {
        using var activity = new Activity("synthetic").Start();
        SearchExecutionFailureDiagnostic.Report(new Exception("PRIVATE"));
        var diagnostic = SearchExecutionFailureDiagnostic.Read(Assert.Single(activity.Events));
        Assert.NotNull(diagnostic);
        Assert.Equal("Other", diagnostic.Category);
        Assert.Null(diagnostic.NativeCode);
        var calls = 0;
        SearchExecutionFailureDiagnostic.Observe(activity, _ => { calls++; throw new IOException("PRIVATE"); });
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Cancellation_is_not_a_publication_failure()
    {
        using var activity = new Activity("synthetic").Start();
        SearchExecutionFailureDiagnostic.Report(new OperationCanceledException("PRIVATE"), "HumanPublication");
        Assert.Empty(activity.Events);
    }

    [Theory]
    [InlineData("failure.phase", "PRIVATE")]
    [InlineData("failure.category", "PRIVATE")]
    [InlineData("failure.operation", "PRIVATE")]
    [InlineData("failure.native_code", -1)]
    [InlineData("failure.native_code", 65536)]
    [InlineData("failure.native_code", "5")]
    [InlineData("message", "PRIVATE")]
    [InlineData("failure.target", "PRIVATE")]
    [InlineData("failure.target", 5)]
    public void Parser_rejects_untrusted_event_fields(string key, object value)
    {
        var tags = new ActivityTagsCollection { ["failure.category"] = "IO", ["failure.phase"] = "Unknown",
            ["failure.operation"] = "Unknown", ["failure.native_code"] = 5 };
        tags[key] = value;
        Assert.Null(SearchExecutionFailureDiagnostic.Read(new(SearchExecutionFailureDiagnostic.EventName, tags: tags)));
    }

    [Fact]
    public void Legacy_event_without_target_remains_readable()
    {
        var tags = new ActivityTagsCollection { ["failure.category"] = "IO", ["failure.phase"] = "Unknown",
            ["failure.operation"] = "Unknown", ["failure.native_code"] = 5 };
        var result = SearchExecutionFailureDiagnostic.Read(new(SearchExecutionFailureDiagnostic.EventName, tags: tags));
        Assert.NotNull(result);
        Assert.Equal("Unknown", result.Target);
        Assert.Equal("IO", result.Category);
        Assert.Equal(5, result.NativeCode);
    }

    [Fact]
    public void Stopped_case_and_suite_are_observed_before_dispatch_returns()
    {
        using var source = new ActivitySource("synthetic-publication-source");
        SearchExecutionFailureDiagnostic? captured = null;
        using var listener = new ActivityListener
        {
            ShouldListenTo = x => ReferenceEquals(x, source),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => SearchExecutionFailureDiagnostic.Observe(activity, value => captured ??= value)
        };
        ActivitySource.AddActivityListener(listener);
        using (source.StartActivity("suite"))
        {
            using (source.StartActivity("case"))
                SearchExecutionFailureDiagnostic.Report(new IOException("PRIVATE"), "LlmPublication");
            Assert.NotNull(captured);
            SearchExecutionFailureDiagnostic.Report(new IOException("PRIVATE"));
        }
        Assert.Equal("LlmPublication", captured!.Phase);
        Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(new { failureDiagnostic = captured }));
    }
}
