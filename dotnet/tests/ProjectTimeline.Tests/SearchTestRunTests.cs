using System.Diagnostics;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.SearchFactsEvaluator;
using ProjectTimeline.SearchFactsJudge;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks managed search capture, judgment, replay prevention, and CLI preflight using offline seams.</summary>
public sealed class SearchTestRunTests
{
    /// <summary>Keeps a private copy of the evaluation corpus outside the worktree.</summary>
    private sealed class Fixture : IDisposable
    {
        /// <summary>Gets the temporary directory used for source copies and generated outputs.</summary>
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "search-test-run-" + Guid.NewGuid().ToString("N"));

        /// <summary>Locates the checked-in corpus and copies only its managed-run files.</summary>
        public Fixture()
        {
            Directory.CreateDirectory(Root);
            var current = new DirectoryInfo(Directory.GetCurrentDirectory());
            while (current != null && !File.Exists(Path.Combine(current.FullName, "Evaluations", "search_facts_evaluation_scenarios.csv")))
                current = current.Parent;
            Assert.NotNull(current);
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(current!.FullName, "Evaluations", file), Path.Combine(Root, file));
        }

        /// <summary>Removes all scratch artifacts when the test releases its fixture.</summary>
        public void Dispose() => Directory.Delete(Root, true);
    }

    /// <summary>Cancellation leaves the started attempt isolated and prevents paid replay.</summary>
    [Fact]
    public async Task Cancellation_retains_isolated_started_capture_without_replay()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "cancel-isolation", "search");
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        Task<TimelineFactInformationResponse> Capture(EvaluationScenario _, CancellationToken token)
        {
            calls++;
            cancellation.Cancel();
            throw new OperationCanceledException(token);
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SearchManagedRunner.RunAsync(run, JudgeType.Human,
            Capture, (_, _) => throw new Exception("No judge"), cancellation.Token));
        Assert.Null(await run.ReadLogSectionAsync<System.Text.Json.JsonElement?>("search-target-1"));
        var inspected = await run.InspectScenarioAsync(1);
        Assert.Equal("Started", inspected.ReadLogSection<System.Text.Json.JsonElement>("search-target-1").GetProperty("Status").GetString());
        Assert.Empty(inspected.Snapshot.Entries);
        var resumed = await SearchManagedRunner.RunAsync(run, JudgeType.Human, Capture, (_, _) => throw new Exception("No judge"));
        Assert.Equal(2, resumed.ExitCode);
        Assert.Equal("PreviousAttemptRequiresNewTestId", Assert.Single(resumed.Failures).Code);
        Assert.Equal(1, calls);
    }

    /// <summary>Rejects mismatched child ownership before consulting credentials or calling providers.</summary>
    [Fact]
    public async Task Preflight_rejects_incomplete_child_phase_ownership_without_mutation()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "bad-ownership", "search");
        var scope = new SearchManagedScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await run.WriteLogSectionAsync("search-scope", scope);
        var child = await run.OpenScenarioAsync(1, ["search-target-1"]);
        var before = (await child.ReadLogSnapshotAsync()).ToJsonString();
        var reads = 0;
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await SearchJudgeConsole.RunAsync(["--test-id", "bad-ownership", "--evaluations-root", fixture.Root,
            "--actor-id", scope.ActorId.ToString(), "--timeline-id", scope.TimelineId.ToString(), "--expected-project-id", scope.ProjectId.ToString()],
            output, error, () => { reads++; return null; });
        Assert.Equal(2, exit);
        Assert.Equal(0, reads);
        Assert.Equal("", output.ToString());
        Assert.Equal("Input/output or execution failed; inspect any reserved reports. No exception details are logged." + Environment.NewLine, error.ToString());
        Assert.Equal(before, (await child.ReadLogSnapshotAsync()).ToJsonString());
        Assert.Empty((await run.InspectScenarioAsync(1)).Snapshot.Entries);
    }

    /// <summary>Rejects divergent aggregate and child capture provenance before any provider call.</summary>
    [Fact]
    public async Task Preflight_rejects_divergent_aggregate_and_child_before_calls()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "divergent", "search");
        var child = await run.OpenScenarioAsync(1, ["search-target-1", "search-Human-1-capture", "search-LLM-1-capture", "search-LLM-1-judge"]);
        await child.WriteLogSectionAsync("search-target-1", new { Status = "Completed", Response = Answer(1) });
        await run.WriteLogSectionAsync("search-target-1", new { Status = "Completed", Response = Answer(2) });
        var before = await File.ReadAllBytesAsync(child.LogPath);
        var aggregateBefore = await File.ReadAllBytesAsync(run.LogPath);
        var humanBefore = await File.ReadAllBytesAsync(child.HumanPath);
        var llmBefore = await File.ReadAllBytesAsync(child.LlmPath);
        var calls = 0;
        await Assert.ThrowsAsync<EvaluationConcurrencyException>(() => SearchManagedRunner.RunAsync(run, JudgeType.LLM,
            (_, _) => { calls++; return Task.FromResult(Answer(1)); },
            (_, _) => { calls++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded")); }));
        Assert.Equal(0, calls);
        Assert.Equal(before, await File.ReadAllBytesAsync(child.LogPath));
        Assert.Equal(aggregateBefore, await File.ReadAllBytesAsync(run.LogPath));
        Assert.Equal(humanBefore, await File.ReadAllBytesAsync(child.HumanPath));
        Assert.Equal(llmBefore, await File.ReadAllBytesAsync(child.LlmPath));
    }

    /// <summary>Runs all local work before a held aggregate prevents consolidation, then resumes without replay.</summary>
    [Fact]
    public async Task Held_aggregate_preserves_both_cases_and_resume_does_not_replay()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n2,What changed?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "held-aggregate", "search");
        FileStream? held = null;
        var calls = 0;
        try
        {
            var first = await SearchManagedRunner.RunAsync(run, JudgeType.Human, (row, _) =>
            {
                calls++;
                if (row.Number == 2) held = new FileStream(run.HumanPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return Task.FromResult(Answer(row.Number));
            }, (_, _) => throw new Exception("No judge"));
            Assert.Equal(2, first.ExitCode);
            Assert.Equal(2, calls);
            Assert.Contains(first.Failures, f => f.Code == "ConsolidationFailed");
            Assert.Equal("", await File.ReadAllTextAsync(run.HumanPath));
            Assert.NotNull((await run.ReadLogSnapshotAsync())["Pending"]);
        }
        finally { held?.Dispose(); }
        Assert.Single((await run.ReadAsync()).Entries);
        Assert.Single((await run.InspectScenarioAsync(1)).Snapshot.Entries);
        Assert.Single((await run.InspectScenarioAsync(2)).Snapshot.Entries);
        var second = await SearchManagedRunner.RunAsync(run, JudgeType.Human,
            (_, _) => throw new Exception("No replay"), (_, _) => throw new Exception("No judge"));
        Assert.Equal(0, second.ExitCode);
        Assert.Equal(2, (await run.ReadAsync()).Entries.Count);
        Assert.Null((await run.InspectScenarioAsync(1)).PhaseKeys);
        Assert.Null((await run.InspectScenarioAsync(2)).PhaseKeys);
        Assert.Equal(2, calls);
    }

    /// <summary>Rejects a later invalid saved Human response before any earlier paid work.</summary>
    [Fact]
    public async Task Preflight_validates_all_saved_human_payloads_before_calls()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n2,What changed?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "invalid-human", "search");
        await run.PublishCaseAsync(EvaluationEntry.FromText(DateTimeOffset.UtcNow, 2, "What changed?", "search", "normal", JudgeType.Human, "legacy text"));
        var before = (await run.ReadLogSnapshotAsync()).ToJsonString();
        var calls = 0;
        await Assert.ThrowsAsync<ComparisonJudgeException>(() => SearchManagedRunner.RunAsync(run, JudgeType.LLM,
            (_, _) => { calls++; return Task.FromResult(Answer(1)); },
            (_, _) => { calls++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded")); }));
        Assert.Equal(0, calls);
        Assert.Equal(before, (await run.ReadLogSnapshotAsync()).ToJsonString());
        Assert.Single((await run.InspectScenarioAsync(2)).Snapshot.Entries);
        Assert.Empty((await run.InspectScenarioAsync(1)).Snapshot.Entries);
    }

    /// <summary>Rejects a cleared aggregate phase that conflicts with the child's original baseline.</summary>
    [Fact]
    public async Task Preflight_rejects_cleared_aggregate_phase_before_calls()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "cleared-phase", "search");
        await run.WriteLogSectionAsync("search-target-1", new { Status = "Completed", Response = Answer(1) });
        var child = await run.OpenScenarioAsync(1, ["search-target-1", "search-Human-1-capture", "search-LLM-1-capture", "search-LLM-1-judge"]);
        await run.WriteLogSectionAsync<object?>("search-target-1", null);
        var before = await File.ReadAllBytesAsync(child.LogPath);
        var aggregateBefore = await File.ReadAllBytesAsync(run.LogPath);
        var humanBefore = await File.ReadAllBytesAsync(child.HumanPath);
        var llmBefore = await File.ReadAllBytesAsync(child.LlmPath);
        var calls = 0;
        await Assert.ThrowsAsync<EvaluationConcurrencyException>(() => SearchManagedRunner.RunAsync(run, JudgeType.LLM,
            (_, _) => { calls++; return Task.FromResult(Answer(1)); },
            (_, _) => { calls++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded")); }));
        Assert.Equal(0, calls);
        Assert.Equal(before, await File.ReadAllBytesAsync(child.LogPath));
        Assert.Equal(aggregateBefore, await File.ReadAllBytesAsync(run.LogPath));
        Assert.Equal(humanBefore, await File.ReadAllBytesAsync(child.HumanPath));
        Assert.Equal(llmBefore, await File.ReadAllBytesAsync(child.LlmPath));
    }

    /// <summary>Rejects mismatched published role context before any other case is attempted.</summary>
    [Fact]
    public async Task Preflight_rejects_mismatched_role_context_before_calls()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n2,What changed?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "bad-pair", "search");
        await run.PublishCaseAsync(EvaluationEntry.FromResponse(DateTimeOffset.UtcNow, 2, "What changed?", "search", "normal", JudgeType.Human, Answer(2)));
        var response = System.Text.Json.JsonSerializer.SerializeToElement(Answer(2));
        await run.PublishCaseAsync(new EvaluationEntry(DateTimeOffset.UtcNow, 2, "What changed?", "OTHER", "normal",
            EvaluationRating.Good, null, "Grounded", JudgeType.LLM, response));
        var beforeLog = await File.ReadAllBytesAsync(run.LogPath);
        var beforeHuman = await File.ReadAllBytesAsync(run.HumanPath);
        var beforeLlm = await File.ReadAllBytesAsync(run.LlmPath);
        var calls = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => SearchManagedRunner.RunAsync(run, JudgeType.LLM,
            (_, _) => { calls++; return Task.FromResult(Answer(1)); },
            (_, _) => { calls++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded")); }));
        Assert.Equal(0, calls);
        Assert.Equal(beforeLog, await File.ReadAllBytesAsync(run.LogPath));
        Assert.Equal(beforeHuman, await File.ReadAllBytesAsync(run.HumanPath));
        Assert.Equal(beforeLlm, await File.ReadAllBytesAsync(run.LlmPath));
    }

    /// <summary>A saved judgment cannot be paired with a different durable capture.</summary>
    [Fact]
    public async Task Preflight_rejects_llm_response_diverging_from_capture()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "bad-llm-capture", "search");
        await run.WriteLogSectionAsync("search-target-1", new { Status = "Completed", Response = Answer(1) });
        var entry = new EvaluationEntry(DateTimeOffset.UtcNow, 1, "Who owns this?", "search", "normal", EvaluationRating.Good,
            null, "Grounded", JudgeType.LLM, System.Text.Json.JsonSerializer.SerializeToElement(Answer(2)));
        await run.PublishCaseAsync(entry);
        var beforeLog = await File.ReadAllBytesAsync(run.LogPath);
        var beforeLlm = await File.ReadAllBytesAsync(run.LlmPath);
        var calls = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => SearchManagedRunner.RunAsync(run, JudgeType.Human,
            (_, _) => { calls++; return Task.FromResult(Answer(1)); },
            (_, _) => { calls++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded")); }));
        Assert.Equal(0, calls);
        Assert.Equal(beforeLog, await File.ReadAllBytesAsync(run.LogPath));
        Assert.Equal(beforeLlm, await File.ReadAllBytesAsync(run.LlmPath));
        Assert.Null((await run.InspectScenarioAsync(1)).PhaseKeys);
    }

    /// <summary>Path swaps remain fatal during local writes and deferred consolidation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scenario_path_guard_stops_execution_without_deleting_owned_data(bool duringConsolidation)
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n2,What changed?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "path-guard", "search");
        var childPath = Path.Combine(run.DirectoryPath, ".scenarios", "1", "search");
        var target = Path.Combine(fixture.Root, "detached-child");
        var calls = new List<int>();
        byte[]? savedLog = null;
        byte[]? savedHuman = null;
        var linked = false;
        try
        {
            var error = await Assert.ThrowsAsync<IOException>(() => SearchManagedRunner.RunAsync(run, JudgeType.Human,
                async (row, _) =>
                {
                    calls.Add(row.Number);
                    if (row.Number == (duringConsolidation ? 2 : 1))
                    {
                        Directory.Move(childPath, target);
                        savedLog = await File.ReadAllBytesAsync(Path.Combine(target, "run.log.json"));
                        savedHuman = await File.ReadAllBytesAsync(Path.Combine(target, "human.jsonl"));
                        if (OperatingSystem.IsWindows())
                        {
                            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{childPath}\" \"{target}\"")
                                { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
                            var stdout = await process.StandardOutput.ReadToEndAsync();
                            var stderr = await process.StandardError.ReadToEndAsync();
                            await process.WaitForExitAsync();
                            Assert.True(process.ExitCode == 0, stdout + stderr);
                        }
                        else Directory.CreateSymbolicLink(childPath, target);
                        linked = true;
                    }
                    return Answer(row.Number);
                }, (_, _) => throw new Exception("No judge")));
            Assert.True(EvaluationTestRun.IsPathGuardFailure(error));
            Assert.Equal(duringConsolidation ? new[] { 1, 2 } : new[] { 1 }, calls);
            Assert.Equal(savedLog, await File.ReadAllBytesAsync(Path.Combine(target, "run.log.json")));
            Assert.Equal(savedHuman, await File.ReadAllBytesAsync(Path.Combine(target, "human.jsonl")));
            Assert.True(File.Exists(Path.Combine(run.DirectoryPath, ".scenarios", "1.owner.json")));
            Assert.Empty((await run.ReadAsync()).Entries);
            if (duringConsolidation)
                Assert.Single((await run.InspectScenarioAsync(2)).Snapshot.Entries);
        }
        finally
        {
            if (linked) Directory.Delete(childPath);
        }
    }

    /// <summary>A case-local persistence failure does not block the next case or authorize replay.</summary>
    [Fact]
    public async Task Case_log_failure_continues_and_retains_started_attempt()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n2,What changed?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "case-io", "search");
        FileStream? held = null;
        var calls = new List<int>();
        try
        {
            var result = await SearchManagedRunner.RunAsync(run, JudgeType.Human, (row, _) =>
            {
                calls.Add(row.Number);
                if (row.Number == 1)
                    held = new FileStream(Directory.GetFiles(Path.Combine(run.DirectoryPath, ".scenarios", "1", "search", ".run-state"),
                            "*.json", SearchOption.AllDirectories).Order().First(),
                        FileMode.Open, FileAccess.Read, FileShare.None);
                return Task.FromResult(Answer(row.Number));
            }, (_, _) => throw new Exception("No judge"));
            Assert.Equal(2, result.ExitCode);
            Assert.Equal(new[] { 1, 2 }, calls);
            Assert.Contains(result.Failures, f => f.Number == 1 && f.Code == "CaseStorageFailed");
        }
        finally { held?.Dispose(); }
        Assert.Equal("Started", (await run.InspectScenarioAsync(1)).ReadLogSection<System.Text.Json.JsonElement>("search-target-1").GetProperty("Status").GetString());
        Assert.Equal(2, Assert.Single((await run.ReadAsync()).Entries).Number);
        var retry = await SearchManagedRunner.RunAsync(run, JudgeType.Human,
            (_, _) => throw new Exception("No replay"), (_, _) => throw new Exception("No judge"));
        Assert.Equal(2, retry.ExitCode);
        Assert.Equal("PreviousAttemptRequiresNewTestId", Assert.Single(retry.Failures).Code);
        Assert.Equal(new[] { 1, 2 }, calls);
    }

    /// <summary>Integrity failures are fatal and never become provider diagnostics or later calls.</summary>
    [Fact]
    public async Task Capture_integrity_failure_is_fatal_without_following_calls()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n2,What changed?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "integrity", "search");
        var calls = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => SearchManagedRunner.RunAsync(run, JudgeType.Human,
            (_, _) => { calls++; throw new InvalidDataException("PRIVATE"); }, (_, _) => throw new Exception("No judge")));
        Assert.Equal(1, calls);
        var state = await run.InspectScenarioAsync(1);
        var phase = state.ReadLogSection<System.Text.Json.JsonElement>("search-target-1");
        Assert.Equal("Started", phase.GetProperty("Status").GetString());
        Assert.False(phase.TryGetProperty("FailureDiagnostic", out _));
        Assert.Empty(state.Snapshot.Entries);
        Assert.Null((await run.InspectScenarioAsync(2)).PhaseKeys);
    }

    /// <summary>Reports a safe filesystem failure code without exposing the configured path.</summary>
    [Fact]
    public async Task Managed_filesystem_failure_reports_safe_diagnostics_without_private_path()
    {
        using var fixture = new Fixture();
        var root = Path.Combine(fixture.Root, "PRIVATE_PATH_MUST_NOT_LEAK");
        await File.WriteAllTextAsync(root, "not a directory");
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var activity = new Activity("publication-diagnostic-test").Start();
        var code = await SearchJudgeConsole.RunManagedSuiteAsync([
            "--evaluations-root", root, "--test-id", "diagnostics",
            "--actor-id", Guid.NewGuid().ToString(), "--timeline-id", Guid.NewGuid().ToString(),
            "--expected-project-id", Guid.NewGuid().ToString()], output, error);
        Assert.Equal(2, code);
        Assert.Equal("", output.ToString());
        var filesystemError = await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            EvaluationTestRun.OpenAsync(root, "diagnostics", "search"));
        Assert.Equal($"Execution failed: reason=IO; nativeCode={filesystemError.HResult & 0xffff}; operation=Unknown. Prior results preserved; no automatic retry.{Environment.NewLine}", error.ToString());
        Assert.DoesNotContain("PRIVATE_PATH_MUST_NOT_LEAK", error.ToString());
        var diagnostic = Assert.Single(activity.Events, x => x.Name == "search.execution.failure");
        Assert.Equal("IO", diagnostic.Tags.Single(x => x.Key == "failure.category").Value);
        Assert.Equal("Unknown", diagnostic.Tags.Single(x => x.Key == "failure.phase").Value);
        Assert.DoesNotContain("PRIVATE_PATH_MUST_NOT_LEAK", string.Join(";", diagnostic.Tags));
        Assert.Equal("not a directory", await File.ReadAllTextAsync(root));
        Assert.Single(Directory.GetFiles(fixture.Root, "PRIVATE_PATH_MUST_NOT_LEAK"));
    }

    [Fact]
    public async Task Managed_access_failure_keeps_generic_console_and_structured_category()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var activity = new Activity("managed-access-test").Start();
        var failure = new UnauthorizedAccessException("PRIVATE_MESSAGE");
        failure.Data["Operation"] = "PRIVATE_OPERATION";
        var exit = await SearchJudgeConsole.RunManagedSuiteAsync([
            "--evaluations-root", fixture.Root, "--test-id", "access-diagnostic",
            "--actor-id", Guid.NewGuid().ToString(), "--timeline-id", Guid.NewGuid().ToString(),
            "--expected-project-id", Guid.NewGuid().ToString()], output, error,
            environment: _ => throw failure);
        Assert.Equal(2, exit);
        Assert.Equal("", output.ToString());
        Assert.Equal("Input/output or execution failed; inspect any reserved reports. No exception details are logged." + Environment.NewLine, error.ToString());
        var diagnostic = SearchExecutionFailureDiagnostic.Read(Assert.Single(activity.Events));
        Assert.NotNull(diagnostic);
        Assert.Equal("AccessDenied", diagnostic.Category);
        Assert.Equal("Unknown", diagnostic.Phase);
        Assert.Equal("Unknown", diagnostic.Operation);
        Assert.Equal(failure.HResult & 0xffff, diagnostic.NativeCode);
        Assert.DoesNotContain("PRIVATE", System.Text.Json.JsonSerializer.Serialize(diagnostic));
    }

    /// <summary>Stores only normalized provider codes while keeping failed attempts non-replayable.</summary>
    [Theory]
    [InlineData("BudgetExceeded", "BudgetExceeded")]
    [InlineData("Timeout", "Timeout")]
    [InlineData("RateLimited", "RateLimited")]
    [InlineData("InvalidResponse", "InvalidResponse")]
    [InlineData("Unavailable", "Unavailable")]
    [InlineData("PRIVATE_SENTINEL", "Unavailable")]
    [InlineData("generic", "CaptureFailed")]
    public async Task Capture_failure_preserves_safe_provider_code(string code, string expected)
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "safe-failure", "search");
        var calls = 0;
        Task<TimelineFactInformationResponse> Capture(EvaluationScenario row, CancellationToken ct)
        {
            calls++;
            Exception failure = code == "generic" ? new IOException("PRIVATE_SENTINEL")
                : new TimelineFactProviderException(code, "PRIVATE_SENTINEL");
            failure.Data["Code"] = "PRIVATE_SENTINEL";
            failure.Data["DiagnosticCode"] = "PRIVATE_SENTINEL";
            failure.Data["PrivatePath"] = "PRIVATE_SENTINEL";
            throw failure;
        }
        var result = await SearchManagedRunner.RunAsync(run, JudgeType.LLM, Capture,
            (_, _) => throw new Exception("Judge must not run"));
        Assert.Equal(2, result.ExitCode);
        Assert.Equal(0, result.Published);
        Assert.Equal("CaptureFailed", Assert.Single(result.Failures).Code);
        var phase = await run.ReadLogSectionAsync<System.Text.Json.JsonElement>("search-target-1");
        Assert.Equal(expected, phase.GetProperty("FailureCode").GetString());
        var diagnostic = phase.GetProperty("FailureDiagnostic");
        Assert.Equal(code == "generic" ? "Other" : "StructuredResponse",
            diagnostic.GetProperty("Category").GetString());
        Assert.False(diagnostic.TryGetProperty("ExecutionStage", out _));
        Assert.DoesNotContain("PRIVATE_SENTINEL", (await run.ReadLogSnapshotAsync()).ToJsonString());
        var before = await run.ReadAsync();
        Assert.Empty(before.Entries);
        var reopened = await EvaluationTestRun.OpenAsync(fixture.Root, "safe-failure", "search");
        var replay = await SearchManagedRunner.RunAsync(reopened, JudgeType.LLM, Capture,
            (_, _) => throw new Exception("Judge must not run"));
        Assert.Equal(2, replay.ExitCode);
        Assert.Equal(0, replay.Published);
        Assert.Equal("PreviousAttemptRequiresNewTestId", Assert.Single(replay.Failures).Code);
        Assert.Equal(1, calls);
        Assert.Equal(before.Version, (await reopened.ReadAsync()).Version);
    }

    /// <summary>Persists only attributed stages and safe nested causes, without replaying either role.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Capture_failure_records_attributed_stage_and_sanitized_cause(bool attributed)
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "stage-failure", "search");
        var calls = 0;
        var error = new Exception("PRIVATE_SENTINEL", new System.Text.Json.JsonException("PRIVATE_SENTINEL"));
        error.Data["ExecutionStage"] = "PRIVATE_SENTINEL";
        if (attributed)
            TimelineFactFailureContext.Record(error, TimelineFactExecutionStage.ResultParsing);
        Task<TimelineFactInformationResponse> Capture(EvaluationScenario _, CancellationToken ct)
        {
            calls++;
            throw error;
        }
        var result = await SearchManagedRunner.RunAsync(run, JudgeType.Human, Capture,
            (_, _) => throw new Exception("Judge must not run"));
        Assert.Equal(2, result.ExitCode);
        Assert.Equal(0, result.Published);
        Assert.Equal("CaptureFailed", Assert.Single(result.Failures).Code);
        var phase = await run.ReadLogSectionAsync<System.Text.Json.JsonElement>("search-target-1");
        var diagnostic = phase.GetProperty("FailureDiagnostic");
        Assert.Equal("JsonSchemaParse", diagnostic.GetProperty("Category").GetString());
        Assert.Equal("JsonException", diagnostic.GetProperty("ExceptionType").GetString());
        Assert.Equal(2, diagnostic.GetProperty("CausalChain").GetArrayLength());
        if (attributed)
            Assert.Equal("ResultParsing", diagnostic.GetProperty("ExecutionStage").GetString());
        else
            Assert.False(diagnostic.TryGetProperty("ExecutionStage", out _));
        Assert.DoesNotContain("PRIVATE_SENTINEL", (await run.ReadLogSnapshotAsync()).ToJsonString());
        var before = await run.ReadAsync();
        Assert.Empty(before.Entries);
        var replay = await SearchManagedRunner.RunAsync(run, JudgeType.LLM, Capture,
            (_, _) => throw new Exception("Judge must not run"));
        Assert.Equal("PreviousAttemptRequiresNewTestId", Assert.Single(replay.Failures).Code);
        Assert.Equal(2, replay.ExitCode);
        Assert.Equal(0, replay.Published);
        Assert.Equal(1, calls);
        Assert.Equal(before.Version, (await run.ReadAsync()).Version);
    }

    /// <summary>Old failed records remain readable and never authorize another capture.</summary>
    [Fact]
    public async Task Legacy_capture_failure_without_diagnostic_is_not_replayed()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "legacy-failure", "search");
        await run.WriteLogSectionAsync("search-target-1", new { Status = "Failed" });
        var before = await run.ReadAsync();
        var phaseBefore = await run.ReadLogSectionAsync<System.Text.Json.JsonElement>("search-target-1");
        foreach (var role in new[] { JudgeType.Human, JudgeType.LLM })
        {
            var result = await SearchManagedRunner.RunAsync(run, role,
                (_, _) => throw new Exception("Capture must not run"),
                (_, _) => throw new Exception("Judge must not run"));
            Assert.Equal(2, result.ExitCode);
            Assert.Equal(0, result.Published);
            Assert.Equal("PreviousAttemptRequiresNewTestId", Assert.Single(result.Failures).Code);
        }
        Assert.Empty((await run.ReadAsync()).Entries);
        Assert.Equal(before.Version, (await run.ReadAsync()).Version);
        Assert.Equal(phaseBefore.GetRawText(),
            (await run.ReadLogSectionAsync<System.Text.Json.JsonElement>("search-target-1")).GetRawText());
    }

    /// <summary>Caller cancellation remains an interrupted attempt, not a persisted diagnostic failure.</summary>
    [Fact]
    public async Task Cancellation_does_not_persist_capture_failure_diagnostic()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "cancel-failure", "search");
        var before = await run.ReadAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SearchManagedRunner.RunAsync(run, JudgeType.LLM,
            (_, ct) => { cancellation.Cancel(); ct.ThrowIfCancellationRequested(); return Task.FromResult(Answer(1)); },
            (_, _) => throw new Exception("Judge must not run"), cancellation.Token));
        var phase = (await run.InspectScenarioAsync(1)).ReadLogSection<System.Text.Json.JsonElement>("search-target-1");
        Assert.Equal("Started", phase.GetProperty("Status").GetString());
        Assert.False(phase.TryGetProperty("FailureDiagnostic", out _));
        Assert.Empty((await run.ReadAsync()).Entries);
        Assert.Equal(before.Version, (await run.ReadAsync()).Version);
        var replay = await SearchManagedRunner.RunAsync(run, JudgeType.Human,
            (_, _) => throw new Exception("Capture must not run"),
            (_, _) => throw new Exception("Judge must not run"));
        Assert.Equal(2, replay.ExitCode);
        Assert.Equal("PreviousAttemptRequiresNewTestId", Assert.Single(replay.Failures).Code);
    }

    private static readonly TimelineFactInformationCoverage Coverage = new(1, 0, 0, 1, false, []);

    [Theory]
    [InlineData(false, "HumanPublication")]
    [InlineData(true, "LlmPublication")]
    public async Task Publication_failure_keeps_completed_work_and_reports_exact_phase(bool llm, string phase)
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "publication-failure", "search");
        var captures = 0;
        var judgments = 0;
        using var activity = new Activity("publication-phase-test").Start();
        var diagnostics = new List<SearchExecutionFailureDiagnostic>();
        var injected = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = x => x.Name == "ProjectTimeline.Judges.Runner",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = stopped =>
            {
                if (stopped.TraceId != activity.TraceId) return;
                // The phase stops after completed work is persisted, immediately before publication.
                if (stopped.GetTagItem("judge.phase") as string == (llm ? "judge" : "capture"))
                {
                    injected++;
                    Block(Path.Combine(run.DirectoryPath, ".scenarios", "1", "search", llm ? "llm.jsonl" : "human.jsonl"));
                }
                SearchExecutionFailureDiagnostic.Observe(stopped, diagnostics.Add);
            }
        };
        ActivitySource.AddActivityListener(listener);
        void Block(string path) { File.Delete(path); Directory.CreateDirectory(path); }
        var result = await SearchManagedRunner.RunAsync(run, JudgeType.LLM,
            (_, _) => { captures++; return Task.FromResult(Answer(1)); },
            (_, _) => { judgments++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded")); });
        Assert.Equal(1, injected);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains(result.Failures, failure => failure.Code == "CaseStorageFailed");
        SearchExecutionFailureDiagnostic.Observe(activity, diagnostics.Add);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(phase, diagnostic.Phase);
        var blockedPath = Path.Combine(run.DirectoryPath, ".scenarios", "1", "search", llm ? "llm.jsonl" : "human.jsonl");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => File.ReadAllBytesAsync(blockedPath));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.Equal(error.HResult & 0xffff, diagnostic.NativeCode);
        Assert.Equal(1, captures);
        Assert.Equal(llm ? 1 : 0, judgments);
        var childDirectory = Path.Combine(run.DirectoryPath, ".scenarios", "1", "search");
        Assert.True(Directory.Exists(Path.Combine(childDirectory, llm ? "llm.jsonl" : "human.jsonl")));
        // Remove the test's synthetic obstruction before requesting a validated logical snapshot.
        Directory.Delete(blockedPath);
        await File.WriteAllTextAsync(blockedPath, "");
        var log = (await run.InspectScenarioAsync(1)).Log;
        Assert.Equal("Completed", log["search-target-1"]!["Status"]!.GetValue<string>());
        if (llm)
            Assert.Equal("Completed", log["search-LLM-1-judge"]!["Status"]!.GetValue<string>());
        Assert.False(log.ContainsKey("Pending"));
        Assert.Empty((await run.ReadAsync()).Entries);
    }


    /// <summary>Creates a recognizable answer for the scenario number without retrieved evidence.</summary>
    private static TimelineFactInformationResponse Answer(int number) => new($"Answer {number}", [], [], Coverage);

    /// <summary>Checks that each completed case is visible before the next capture and that rerunning does no additional work.</summary>
    [Theory]
    [InlineData(JudgeType.Human)]
    [InlineData(JudgeType.LLM)]
    public async Task All_fifty_are_published_incrementally_and_completed_work_is_not_replayed(JudgeType role)
    {
        using var fixture = new Fixture();
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "test50", "search");
        var definitions = EvaluationScenarioCsv.ReadFile(run.CsvPath);
        Assert.Equal(50, definitions.Count);
        var captures = 0;
        var judgments = 0;

        // Check durability from the next callback, not just from the end of the run.
        async Task<TimelineFactInformationResponse> Capture(EvaluationScenario scenario, CancellationToken ct)
        {
            Assert.Empty((await run.ReadAsync(ct)).Entries);
            foreach (var previous in definitions.Take(captures))
                Assert.Contains((await run.InspectScenarioAsync(previous.Number, ct)).Snapshot.Entries, e => e.JudgeType == role);
            captures++;
            return Answer(scenario.Number);
        }
        Task<ComparisonJudgment> Judge(SearchComparisonInput input, CancellationToken ct)
        {
            judgments++;
            return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded"));
        }
        var first = await SearchManagedRunner.RunAsync(run, role, Capture, Judge);
        Assert.Equal(0, first.ExitCode);
        Assert.Equal(50, captures);
        Assert.Equal(role == JudgeType.LLM ? 50 : 0, judgments);
        var entries = (await run.ReadAsync()).Entries;
        var selected = entries.Where(e => e.JudgeType == role).ToArray();
        Assert.Equal(definitions.Select(d => d.Number).Order(), selected.Select(e => e.Number).Order());
        Assert.Equal(50, entries.Count(e => e.JudgeType == JudgeType.Human));
        Assert.All(selected, e =>
        {
            Assert.Equal(role, e.JudgeType);
            Assert.Equal(role == JudgeType.Human ? null : EvaluationRating.Good, e.Rating);
            Assert.Equal($"Answer {e.Number}", e.Response.GetProperty("Content").GetString());
        });
        var second = await SearchManagedRunner.RunAsync(run, role, Capture, Judge);
        Assert.Equal(0, second.ExitCode);
        Assert.Equal(50, captures);
        Assert.Equal(role == JudgeType.LLM ? 50 : 0, judgments);
        Assert.Equal(entries.Select(EvaluationJsonl.Serialize), (await run.ReadAsync()).Entries.Select(EvaluationJsonl.Serialize));
        Assert.Equal(new[] { "comparison.jsonl", "comparison.jsonl.lock", "human.jsonl", "llm.jsonl", "run.log.json", "worker.lock" },
            Directory.GetFiles(run.DirectoryPath).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    /// <summary>Pins the managed default root and verifies explicit model and timeout flags are forwarded by parsing.</summary>
    [Fact]
    public void Managed_default_root_and_explicit_model_limits()
    {
        Assert.Equal(Path.GetFullPath("Evaluations"), SearchManagedCommand.Parse([], null).Root);
        var command = SearchManagedCommand.Parse(["--evaluations-root", "custom", "--model", "explicit-model", "--timeout-seconds", "17"], null);
        Assert.Equal(Path.GetFullPath("custom"), command.Root);
        Assert.Equal("explicit-model", command.Model);
        Assert.Equal(17, command.TimeoutSeconds);
    }

    /// <summary>Checks that the LLM-first run also publishes a human row that can later be annotated without another capture.</summary>
    [Fact]
    public async Task Llm_first_then_Human_reuses_answers_and_keeps_annotations()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "llm-first", "search");
        var captures = 0;
        var judgments = 0;
        var first = await SearchManagedRunner.RunAsync(run, JudgeType.LLM,
            (_, _) => { captures++; return Task.FromResult(Answer(1)); },
            (_, _) => { judgments++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded")); });
        Assert.Equal(0, first.ExitCode);
        var snapshot = await run.ReadAsync();
        Assert.Equal(2, snapshot.Entries.Count);
        var rated = await new EvaluationFileStore(run.ComparisonPath).EditAnnotationAsync(
            new HumanRatingEdit(1, EvaluationRating.Bad, "Keep human judgment"), snapshot.Version);
        var second = await SearchManagedRunner.RunAsync(run, JudgeType.Human,
            (_, _) => throw new Exception("Must not search again"),
            (_, _) => throw new Exception("Must not judge again"));
        Assert.Equal(0, second.ExitCode);
        Assert.Equal(0, second.Published);
        Assert.Equal(1, captures);
        Assert.Equal(1, judgments);
        Assert.Equal(rated.Version, (await run.ReadAsync()).Version);
    }

    /// <summary>Legacy Human rows are reused and their annotations survive isolated LLM consolidation.</summary>
    [Fact]
    public async Task Legacy_human_annotation_survives_llm_resume_without_capture()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "legacy-human", "search");
        await run.PublishCaseAsync(EvaluationEntry.FromResponse(DateTimeOffset.UtcNow, 1, "Who owns this?", "search", "normal", JudgeType.Human, Answer(1)));
        var version = (await run.ReadAsync()).Version;
        await new EvaluationFileStore(run.ComparisonPath).EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Bad, "Keep label"), version);
        var judgments = 0;
        var result = await SearchManagedRunner.RunAsync(run, JudgeType.LLM,
            (_, _) => throw new Exception("No capture"),
            (_, _) => { judgments++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded")); });
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, judgments);
        var entries = (await run.ReadAsync()).Entries;
        Assert.Equal(2, entries.Count);
        var human = Assert.Single(entries, e => e.JudgeType == JudgeType.Human);
        Assert.Equal(EvaluationRating.Bad, human.Rating);
        Assert.Equal("Keep label", human.Explanation);
        Assert.Equal(EvaluationRating.Good, Assert.Single(entries, e => e.JudgeType == JudgeType.LLM).Rating);
        Assert.Null((await run.InspectScenarioAsync(1)).PhaseKeys);
    }

    /// <summary>Requires a failed shared capture to stay terminal when reopened with either other role.</summary>
    [Theory]
    [InlineData(JudgeType.Human, JudgeType.LLM)]
    [InlineData(JudgeType.LLM, JudgeType.Human)]
    public async Task Failed_capture_is_not_replayed_by_the_other_role(JudgeType first, JudgeType second)
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "shared-target", "search");
        var calls = 0;
        Task<TimelineFactInformationResponse> Capture(EvaluationScenario row, CancellationToken _) =>
            ++calls == 1 ? throw new IOException("Injected") : Task.FromResult(Answer(row.Number));
        Task<ComparisonJudgment> Judge(SearchComparisonInput _, CancellationToken __) =>
            Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded"));
        Assert.Equal(2, (await SearchManagedRunner.RunAsync(run, first, Capture, Judge)).ExitCode);
        Assert.Equal(2, (await SearchManagedRunner.RunAsync(run, second, Capture, Judge)).ExitCode);
        Assert.Equal(1, calls);
        Assert.Empty((await run.ReadAsync()).Entries);
    }

    /// <summary>Rejects a scope change before credentials or backend access even when the answer is already stored.</summary>
    [Fact]
    public async Task Test_scope_cannot_change_even_when_all_responses_exist()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var args = new[] { "--test-id", "scope", "--evaluations-root", fixture.Root, "--judge", "human",
            "--actor-id", Guid.NewGuid().ToString(), "--timeline-id", Guid.NewGuid().ToString(),
            "--expected-project-id", Guid.NewGuid().ToString() };
        var backend = new Backend();
        Assert.Equal(0, await SearchJudgeConsole.RunAsync(args, TextWriter.Null, TextWriter.Null, () => "offline",
            environment: _ => "Host=localhost;Database=fixture;Username=fixture", backendFactory: (_, _) => backend));
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "scope", "search");
        var before = (await run.ReadAsync()).Version;
        args[^1] = Guid.NewGuid().ToString();
        var keyReads = 0;
        Assert.Equal(2, await SearchJudgeConsole.RunAsync(args, TextWriter.Null, TextWriter.Null,
            () => { keyReads++; return null; }, backendFactory: (_, _) => throw new Exception("No backend")));
        Assert.Equal(0, keyReads);
        Assert.Equal(1, backend.Calls);
        Assert.Equal(before, (await run.ReadAsync()).Version);
    }

    /// <summary>Prevents attributing an older unbound capture to a newly proposed scope.</summary>
    [Theory]
    [InlineData("search-Human-1-capture")]
    [InlineData("search-target-1")]
    public async Task Unscoped_durable_capture_cannot_acquire_a_new_scope(string phaseKey)
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "unbound", "search");
        await run.WriteLogSectionAsync(phaseKey, new { Status = "Completed", Response = Answer(1) });
        var scope = new SearchManagedScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidDataException>(() => SearchManagedRunner.RunAsync(run, JudgeType.Human,
            (_, _) => throw new Exception("No capture"), (_, _) => throw new Exception("No judge"), scope: scope));
        Assert.Null(await run.ReadLogSectionAsync<SearchManagedScope>("search-scope"));
        Assert.Empty((await run.ReadAsync()).Entries);
    }

    /// <summary>Publishes an already completed case without credentials even when a separate case remains failed.</summary>
    [Fact]
    public async Task Ineligible_failed_case_does_not_require_key_or_block_durable_publication()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n2,What changed?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "durable", "search");
        var scope = new SearchManagedScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await run.WriteLogSectionAsync("search-scope", scope);
        await run.WriteLogSectionAsync("search-target-1", new { Status = "Failed" });
        await run.WriteLogSectionAsync("search-target-2", new { Status = "Completed", Response = Answer(2) });
        await run.WriteLogSectionAsync("search-LLM-2-judge", new { Status = "Completed", Rating = EvaluationRating.Good, Explanation = "Grounded" });
        var reads = 0;
        var exit = await SearchJudgeConsole.RunAsync(["--test-id", "durable", "--evaluations-root", fixture.Root,
            "--actor-id", scope.ActorId.ToString(), "--timeline-id", scope.TimelineId.ToString(), "--expected-project-id", scope.ProjectId.ToString()],
            TextWriter.Null, TextWriter.Null, () => { reads++; return null; },
            backendFactory: (_, _) => throw new Exception("No backend"));
        Assert.Equal(2, exit);
        Assert.Equal(0, reads);
        var entries = (await run.ReadAsync()).Entries;
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Equal(2, entry.Number));
    }

    /// <summary>Pins the root described in help to the managed default.</summary>
    [Fact]
    public void Managed_help_matches_default_root()
    {
        Assert.Contains("The root defaults to ./Evaluations.", SearchJudgeCommand.Usage);
    }

    /// <summary>Requires the worker lease before checking credentials, with no reads when another worker has it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Credential_preflight_is_serialized_with_worker_execution(bool anotherWorker)
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "lease-preflight", "search");
        var scope = new SearchManagedScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await run.WriteLogSectionAsync("search-scope", scope);
        await run.WriteLogSectionAsync("search-target-1", new { Status = "Completed", Response = Answer(1) });
        var lockPath = Path.Combine(run.DirectoryPath, "worker.lock");
        using var other = anotherWorker ? new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None) : null;
        var keyReads = 0;
        var leaseHeld = false;
        var exit = await SearchJudgeConsole.RunAsync(["--test-id", "lease-preflight", "--evaluations-root", fixture.Root,
            "--actor-id", scope.ActorId.ToString(), "--timeline-id", scope.TimelineId.ToString(), "--expected-project-id", scope.ProjectId.ToString()],
            TextWriter.Null, TextWriter.Null, () =>
            {
                keyReads++;
                try { using var probe = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { leaseHeld = true; }
                return null;
            }, backendFactory: (_, _) => throw new Exception("No backend"));
        Assert.Equal(2, exit);
        Assert.Equal(anotherWorker ? 0 : 1, keyReads);
        if (!anotherWorker) Assert.True(leaseHeld);
        Assert.Null(await run.ReadLogSectionAsync<System.Text.Json.JsonElement?>("search-LLM-1-judge"));
        Assert.Empty((await run.ReadAsync()).Entries);
    }

    /// <summary>Prevents the legacy command from touching a managed comparison file or reading credentials for it.</summary>
    [Fact]
    public async Task Legacy_judge_rejects_managed_destination_before_key_access()
    {
        using var fixture = new Fixture();
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "legacy-destination", "search");
        await run.PublishCaseAsync(EvaluationEntry.FromResponse(DateTimeOffset.UtcNow, 1, "Who?", "s", "n", JudgeType.Human, Answer(1)));
        var version = (await run.ReadAsync()).Version;
        var keys = 0;
        Assert.Equal(2, await SearchJudgeConsole.RunAsync(["--comparison", run.ComparisonPath], TextWriter.Null, TextWriter.Null,
            () => { keys++; return null; }));
        Assert.Equal(0, keys);
        Assert.Equal(version, (await run.ReadAsync()).Version);
    }

    /// <summary>Supplies an authorized scope and counts offline scenario runs without opening a database.</summary>
    private sealed class Backend : IEvaluationBackend
    {
        public int Calls;

        /// <summary>Rejects discovery because managed execution receives an explicit scope.</summary>
        public Task<IReadOnlyList<ScopeCandidate>> ListScopesAsync(CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Echoes the requested IDs into an authorized synthetic scope.</summary>
        public Task<EvaluationScope> InspectAsync(EvaluatorCommand command, CancellationToken ct) =>
            Task.FromResult(new EvaluationScope(command.ActorId, command.TimelineId, command.ExpectedProjectId, "Admin", Coverage));

        /// <summary>Creates an independent session that reports invocations back to the backend.</summary>
        public IScenarioSession CreateSession(EvaluatorCommand command) => new Session(this);
    }

    /// <summary>Produces the single-case scripted answer without model messages or costs.</summary>
    /// <param name="backend">Owner of the aggregate invocation counter.</param>
    private sealed class Session(Backend backend) : IScenarioSession
    {
        /// <summary>Gets the empty transcript because the answer bypasses provider chat.</summary>
        public IReadOnlyList<CapturedMessage> Messages => [];

        /// <summary>Gets no cost because no provider request occurs.</summary>
        public AgentCostSnapshot? Cost => null;

        /// <summary>Records execution and returns the first scenario's synthetic answer.</summary>
        public Task<TimelineFactInformationResponse> RunAsync(string question, CancellationToken ct)
        {
            backend.Calls++;
            return Task.FromResult(Answer(1));
        }

        /// <summary>Completes immediately because the session owns no external resources.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Drives the interactive ID prompt and confirms both injected stages publish their rows.</summary>
    [Fact]
    public async Task Managed_cli_prompts_for_test_id_and_executes_with_injected_backend_and_judge()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var backend = new Backend();
        var judges = 0;
        using var output = new StringWriter();
        using var error = new StringWriter();
        var args = new[] { "--evaluations-root", fixture.Root, "--actor-id", Guid.NewGuid().ToString(),
            "--timeline-id", Guid.NewGuid().ToString(), "--expected-project-id", Guid.NewGuid().ToString() };
        var exit = await SearchJudgeConsole.RunAsync(args, output, error, () => "offline-key",
            input: new StringReader("prompted-id\n"),
            environment: _ => "Host=localhost;Database=fixture;Username=fixture",
            backendFactory: (_, _) => backend,
            managedJudge: (_, _) => { judges++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded")); });
        Assert.Equal(0, exit);
        Assert.Contains("test", output.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", error.ToString());
        Assert.Equal(1, backend.Calls);
        Assert.Equal(1, judges);
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "prompted-id", "search");
        Assert.Equal(2, (await run.ReadAsync()).Entries.Count);
    }

    /// <summary>Checks human mode skips judging and an offline reopen retains the saved human rating.</summary>
    [Fact]
    public async Task Human_mode_never_judges_and_reopening_preserves_web_annotation()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var backend = new Backend();
        var args = new[] { "--test-id", "human-run", "--evaluations-root", fixture.Root, "--judge", "human",
            "--actor-id", Guid.NewGuid().ToString(), "--timeline-id", Guid.NewGuid().ToString(),
            "--expected-project-id", Guid.NewGuid().ToString() };
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(0, await SearchJudgeConsole.RunAsync(args, output, error, () => "offline-key",
            environment: _ => "Host=localhost;Database=fixture;Username=fixture", backendFactory: (_, _) => backend,
            managedJudge: (_, _) => throw new Exception("Human mode must not judge")));
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "human-run", "search");
        var before = await run.ReadAsync();
        Assert.Null(Assert.Single(before.Entries).Rating);
        await new EvaluationFileStore(run.ComparisonPath).EditAnnotationAsync(
            new HumanRatingEdit(1, EvaluationRating.Bad, "Human label"), before.Version);
        Assert.Equal(0, await SearchJudgeConsole.RunAsync(args, output, error, () => throw new Exception("No replay"),
            environment: _ => throw new Exception("No backend"), backendFactory: (_, _) => throw new Exception("No backend")));
        var preserved = Assert.Single((await run.ReadAsync()).Entries);
        Assert.Equal(EvaluationRating.Bad, preserved.Rating);
        Assert.Equal("Human label", preserved.Explanation);
        Assert.Equal(1, backend.Calls);
    }

    /// <summary>Requires the missing connection setting to be named before a backend or capture is created.</summary>
    [Fact]
    public async Task Missing_backend_configuration_is_actionable_and_never_attempts_a_scenario()
    {
        using var fixture = new Fixture();
        var args = new[] { "--test-id", "missing-config", "--evaluations-root", fixture.Root,
            "--actor-id", Guid.NewGuid().ToString(), "--timeline-id", Guid.NewGuid().ToString(),
            "--expected-project-id", Guid.NewGuid().ToString() };
        using var output = new StringWriter(); using var error = new StringWriter();
        var exit = await SearchJudgeConsole.RunAsync(args, output, error, () => "offline-key",
            environment: _ => null, backendFactory: (_, _) => throw new Exception("Must not create backend"));
        Assert.Equal(2, exit);
        Assert.Contains("ConnectionStrings__ProjectTimeline", error.ToString());
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "missing-config", "search");
        Assert.Empty((await run.ReadAsync()).Entries);
        Assert.Null(await run.ReadLogSectionAsync<System.Text.Json.JsonElement?>("search-LLM-1-capture"));
    }

    /// <summary>Pins offline help and legacy flag parsing without enabling execution.</summary>
    [Fact]
    public async Task Help_and_explicit_legacy_parsing_remain_offline()
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(0, await SearchJudgeConsole.RunAsync(["--help"], output, error, () => throw new Exception()));
        Assert.Contains("--test-id", output.ToString());
        Assert.Contains("New runs: run.log.json is a manifest; state records are under .run-state/.", output.ToString());
        Assert.Contains("ReadLogSnapshotAsync reads logical state; legacy v1 keeps its mutable run.log.json.", output.ToString());
        Assert.Contains("--comparison", output.ToString());
        Assert.NotNull(SearchJudgeCommand.Parse(["--comparison", "suite.jsonl"]).Comparison);
        Assert.Equal("source.jsonl", Path.GetFileName(SearchJudgeCommand.Parse(["--input", "source.jsonl", "--output", "new-report"]).Input));
        Assert.Equal(2, await SearchJudgeConsole.RunAsync(["--input", "source.jsonl", "--output", "new-report"],
            new StringWriter(), error, () => null));
        Assert.Contains("OPENAI_API_KEY", error.ToString());
        Assert.True(EvaluatorCommand.Parse(["--list-scopes"]).ListScopes);
        Assert.True(EvaluatorCommand.Parse(["--input", "input.csv", "--output", "output.jsonl",
            "--actor-id", Guid.NewGuid().ToString(), "--timeline-id", Guid.NewGuid().ToString(),
            "--expected-project-id", Guid.NewGuid().ToString(), "--preflight"]).Preflight);
    }

    /// <summary>Aborts an empty interactive response without running credential preflight or selecting a legacy mode.</summary>
    [Fact]
    public async Task No_arguments_prompt_for_test_id_before_configuration_or_legacy_modes()
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var exit = await SearchJudgeConsole.RunAsync([], output, error, () => throw new Exception(), input: new StringReader("\n"));
        Assert.NotEqual(0, exit);
        Assert.Contains("test", output.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Requires a new run ID for an unrated LLM row instead of overwriting it or charging for replay.</summary>
    [Fact]
    public async Task Existing_unrated_llm_is_reported_as_a_gap_without_replacement_or_paid_replay()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, EvaluationTestRun.CorpusFiles["search"]),
            "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "unrated", "search");
        var entry = EvaluationEntry.FromText(DateTimeOffset.UtcNow, 1, "Who owns this?", "search", "normal",
            JudgeType.LLM, "Existing answer");
        await run.PublishCaseAsync(entry);
        var result = await SearchManagedRunner.RunAsync(run, JudgeType.LLM,
            (_, _) => throw new Exception("Capture must not run"),
            (_, _) => throw new Exception("Judge must not run"));
        Assert.Equal(2, result.ExitCode);
        Assert.Equal("UnratedLlmRequiresNewTestId", Assert.Single(result.Failures).Code);
        Assert.Null(Assert.Single((await run.ReadAsync()).Entries).Rating);
    }

    /// <summary>Shows that a resumed run preserves successful labels and does not replay a recorded judge failure.</summary>
    [Fact]
    public async Task Failed_judgment_does_not_replay_paid_work_and_preserves_completed_labels()
    {
        using var fixture = new Fixture();
        var run = await EvaluationTestRun.OpenAsync(fixture.Root, "resume", "search");
        var captures = 0;
        var judgments = 0;
        Task<TimelineFactInformationResponse> Capture(EvaluationScenario scenario, CancellationToken ct)
        {
            captures++;
            return Task.FromResult(Answer(scenario.Number));
        }
        Task<ComparisonJudgment> Judge(SearchComparisonInput input, CancellationToken ct)
        {
            if (++judgments == 1) throw new ComparisonJudgeException("ResponseSchema");
            return Task.FromResult(new ComparisonJudgment(EvaluationRating.Bad, "Supported rationale"));
        }
        var first = await SearchManagedRunner.RunAsync(run, JudgeType.LLM, Capture, Judge);
        Assert.Equal(2, first.ExitCode);
        Assert.Equal(50, captures);
        Assert.Equal(50, judgments);
        Assert.Equal(49, (await run.ReadAsync()).Entries.Count(e => e.JudgeType == JudgeType.LLM));
        Assert.Equal(50, (await run.ReadAsync()).Entries.Count(e => e.JudgeType == JudgeType.Human));
        var second = await SearchManagedRunner.RunAsync(run, JudgeType.LLM, Capture, Judge);
        Assert.Equal(2, second.ExitCode);
        Assert.Equal(50, captures);
        Assert.Equal(50, judgments);
        Assert.Equal(49, (await run.ReadAsync()).Entries.Count(e => e.JudgeType == JudgeType.LLM));
        Assert.Equal(50, (await run.ReadAsync()).Entries.Count(e => e.JudgeType == JudgeType.Human));
    }
}
