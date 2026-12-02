using System.Net;
using System.Text;
using System.Text.Json;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.FactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks managed fact evaluation runs, including recovery, provenance, and legacy-mode boundaries.</summary>
public sealed class FactTestRunTests
{
    /// <summary>Checks that each managed mode accepts an explicit run identifier and evaluations root.</summary>
    [Theory]
    [InlineData("extract", FactRunMode.Extract)]
    [InlineData("validate", FactRunMode.Validate)]
    [InlineData("judge-extract", FactRunMode.JudgeExtract)]
    [InlineData("judge-validate", FactRunMode.JudgeValidate)]
    public void Managed_modes_accept_explicit_test_id_and_evaluations_root(string mode, FactRunMode expected)
    {
        var options = FactEvaluatorCommand.Parse([mode, "--test-id", "offline-run", "--evaluations-root", "evaluations"]);
        Assert.Equal(expected, options.Mode);
        Assert.Equal(60, options.TimeoutSeconds);
    }

    /// <summary>Rejects explicit legacy paths mixed with managed run settings.</summary>
    [Theory]
    [InlineData("extract")]
    [InlineData("validate")]
    [InlineData("judge-extract")]
    [InlineData("judge-validate")]
    public void Managed_modes_reject_mixed_legacy_paths(string mode)
    {
        Assert.Throws<ArgumentException>(() => FactEvaluatorCommand.Parse(
            [mode, "--test-id", "offline-run", "--input", "legacy.csv", "--output", "legacy.jsonl"]));
    }

    /// <summary>Checks that a judge-first run publishes targets that the human path can reuse without losing annotations.</summary>
    [Fact]
    public async Task Judge_first_publishes_targets_and_later_human_reuses_them_and_annotations()
    {
        using var corpus = new Corpus();
        var targets = 0;
        var judgments = 0;
        using var target = new HttpClient(new Handler(() => { targets++; return FactTestRun.Extraction; }));
        using var judge = new HttpClient(new Handler(() => { judgments++; return "{\"Rating\":\"Good\",\"Explanation\":\"Supported.\"}"; }));

        // Both commands share the same managed run; separate transports reveal any repeated work.
        async Task<int> Invoke(string mode) => await FactEvaluatorCommand.ExecuteAsync(
            [mode, "--test-id", "run1", "--evaluations-root", corpus.Root], TextWriter.Null, TextWriter.Null,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target),
            (_, model, seconds) => StructuredComparisonJudge.CreateOpenAI("offline", FactComparisonInput.Instructions, model, TimeSpan.FromSeconds(seconds), judge));
        Assert.Equal(0, await Invoke("judge-extract"));
        Assert.Equal(2, targets); Assert.Equal(2, judgments);
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "run1", "extraction");
        var snapshot = await run.ReadAsync();
        Assert.Equal(4, snapshot.Entries.Count);
        Assert.All(snapshot.Entries.Where(e => e.JudgeType == JudgeType.Human), e => Assert.Null(e.Rating));
        await new EvaluationFileStore(run.ComparisonPath).EditAnnotationAsync(new HumanRatingEdit(7, EvaluationRating.Bad, "human note"), snapshot.Version);
        Assert.Equal(0, await Invoke("extract"));
        Assert.Equal(0, await Invoke("judge-extract"));
        Assert.Equal(2, targets); Assert.Equal(2, judgments);
        var saved = (await run.ReadAsync()).Entries;
        Assert.Equal(EvaluationRating.Bad, saved.Single(e => e.Number == 7 && e.JudgeType == JudgeType.Human).Rating);
        Assert.Equal(4, saved.Count);
        Assert.Empty(Directory.GetFiles(run.DirectoryPath, "*.report.json"));
    }

    /// <summary>Rejects mismatched later-case ownership before any provider is invoked.</summary>
    [Fact]
    public async Task Wrong_later_case_ownership_is_rejected_before_provider_calls()
    {
        using var corpus = new Corpus();
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "ownership", "extraction");
        await run.OpenScenarioAsync(42, ["wrong-42"]);
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        using var output = new StringWriter(); using var error = new StringWriter();
        var result = await FactEvaluatorCommand.ExecuteAsync(["extract", "--test-id", "ownership", "--evaluations-root", corpus.Root],
            output, error, _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target));
        Assert.Equal(2, result); Assert.Equal(0, calls);
        Assert.Equal("", output.ToString()); Assert.NotEqual("", error.ToString());
        Assert.Empty((await run.ReadAsync()).Entries);
        Assert.Null(await run.ReadLogSectionAsync<JsonElement?>("fact-target-7"));
    }

    /// <summary>Fatal judge guards escape without executing or consolidating later cases.</summary>
    [Theory]
    [InlineData("authorization")]
    [InlineData("concurrency")]
    [InlineData("path")]
    public async Task Fatal_judge_guard_propagates_without_following_calls_or_consolidation(string kind)
    {
        using var corpus = new Corpus(); var targets = 0; var judges = 0;
        using var target = new HttpClient(new Handler(() => { targets++; return FactTestRun.Extraction; }));
        Exception failure = kind switch
        {
            "authorization" => new UnauthorizedAccessException("synthetic"),
            "concurrency" => new EvaluationConcurrencyException("synthetic"),
            _ => new IOException("synthetic")
        };
        if (kind == "path") failure.Data["EvaluationPathGuard"] = true;
        using var output = new StringWriter(); using var error = new StringWriter();
        var thrown = await Record.ExceptionAsync(() => FactManagedRunner.RunAsync(
            FactEvaluatorCommand.Parse(["judge-extract", "--test-id", "fatal", "--evaluations-root", corpus.Root]),
            "fatal", output, error, _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target),
            null, CancellationToken.None, judgeCall: (_, _) => { judges++; throw failure; }));
        Assert.Same(failure, thrown); Assert.Equal(1, targets); Assert.Equal(1, judges);
        Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "fatal", "extraction");
        Assert.Empty((await run.ReadAsync()).Entries);
        var inspection = await run.InspectScenarioAsync(7);
        Assert.Single(inspection.Snapshot.Entries);
        Assert.Equal("Started", inspection.ReadLogSection<JsonElement>("fact-judge-7").GetProperty("State").GetString());
        Assert.Null((await run.InspectScenarioAsync(42)).PhaseKeys);
    }

    /// <summary>Preserves a human annotation applied after the child was opened.</summary>
    [Fact]
    public async Task Active_child_accepts_later_human_annotation_without_replay()
    {
        using var corpus = new Corpus(); var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        async Task<int> Invoke() => await FactEvaluatorCommand.ExecuteAsync(["extract", "--test-id", "annotation-child", "--evaluations-root", corpus.Root],
            TextWriter.Null, TextWriter.Null, _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target));
        Assert.Equal(0, await Invoke()); Assert.Equal(2, calls);
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "annotation-child", "extraction");
        await run.OpenScenarioAsync(42, ["fact-target-42", "fact-judge-42"]);
        var snapshot = await run.ReadAsync();
        await new EvaluationFileStore(run.ComparisonPath).EditAnnotationAsync(new HumanRatingEdit(42, EvaluationRating.Bad, "human note"), snapshot.Version);
        Assert.Equal(0, await Invoke()); Assert.Equal(2, calls);
        var saved = (await run.ReadAsync()).Entries.Single(e => e.Number == 42 && e.JudgeType == JudgeType.Human);
        Assert.Equal(EvaluationRating.Bad, saved.Rating); Assert.Equal("human note", saved.Explanation);
        Assert.Null((await run.InspectScenarioAsync(42)).PhaseKeys);
    }

    /// <summary>Rejects conflicting individually valid evidence before any new provider call.</summary>
    [Fact]
    public async Task Conflicting_child_evidence_is_rejected_before_provider_calls()
    {
        using var corpus = new Corpus();
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        async Task<int> Invoke(string id, TextWriter output, TextWriter error) => await FactEvaluatorCommand.ExecuteAsync(
            ["extract", "--test-id", id, "--evaluations-root", corpus.Root], output, error,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target));
        Assert.Equal(0, await Invoke("source-a", TextWriter.Null, TextWriter.Null));
        Assert.Equal(0, await Invoke("source-b", TextWriter.Null, TextWriter.Null));
        var a = await EvaluationTestRun.OpenAsync(corpus.Root, "source-a", "extraction");
        var b = await EvaluationTestRun.OpenAsync(corpus.Root, "source-b", "extraction");
        var key = EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, 42);
        var reportA = await a.ReadLogSectionAsync<JsonElement>(key);
        var reportB = await b.ReadLogSectionAsync<JsonElement>(key);
        Assert.False(JsonElement.DeepEquals(reportA, reportB));
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "conflict", "extraction");
        var child = await run.OpenScenarioAsync(42, ["fact-target-42", "fact-judge-42"]);
        await child.PublishCaseWithEvidenceAsync((await a.ReadAsync()).Entries.Single(e => e.Number == 42), reportA);
        await run.PublishCaseWithEvidenceAsync((await b.ReadAsync()).Entries.Single(e => e.Number == 42), reportB);
        var before = (await run.ReadAsync()).Version;
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(2, await Invoke("conflict", output, error));
        Assert.Equal(4, calls); Assert.Equal("", output.ToString()); Assert.NotEqual("", error.ToString());
        Assert.Equal(before, (await run.ReadAsync()).Version);
        Assert.True(JsonElement.DeepEquals(reportA, (await run.InspectScenarioAsync(42)).ReadLogSection<JsonElement>(key)));

        var readyRun = await EvaluationTestRun.OpenAsync(corpus.Root, "ready-conflict", "extraction");
        var readyChild = await readyRun.OpenScenarioAsync(42, ["fact-target-42", "fact-judge-42"]);
        await readyChild.PublishCaseWithEvidenceAsync((await a.ReadAsync()).Entries.Single(e => e.Number == 42), reportA);
        await readyChild.WriteLogSectionAsync("fact-target-42", await b.ReadLogSectionAsync<JsonElement>("fact-target-42"));
        output.GetStringBuilder().Clear(); error.GetStringBuilder().Clear();
        Assert.Equal(2, await Invoke("ready-conflict", output, error));
        Assert.Equal(4, calls); Assert.Equal("", output.ToString()); Assert.NotEqual("", error.ToString());
        Assert.Empty((await readyRun.ReadAsync()).Entries);
        Assert.True(JsonElement.DeepEquals(reportA, (await readyRun.InspectScenarioAsync(42)).ReadLogSection<JsonElement>(key)));
    }

    /// <summary>Rejects corrupt recoverable evidence in a later case before calling any provider.</summary>
    [Fact]
    public async Task Corrupt_later_ready_phase_is_rejected_before_provider_calls()
    {
        using var corpus = new Corpus();
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "corrupt-ready", "extraction");
        var child = await run.OpenScenarioAsync(42, ["fact-target-42", "fact-judge-42"]);
        await child.WriteLogSectionAsync("fact-target-42", new { State = "Ready", Entry = "invalid", Report = JsonSerializer.SerializeToElement(new { }) });
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(2, await FactEvaluatorCommand.ExecuteAsync(["extract", "--test-id", "corrupt-ready", "--evaluations-root", corpus.Root],
            output, error, _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target)));
        Assert.Equal(0, calls); Assert.Equal("", output.ToString()); Assert.NotEqual("", error.ToString());
        Assert.Empty((await run.ReadAsync()).Entries);
        Assert.Null(await run.ReadLogSectionAsync<JsonElement?>("fact-target-7"));
    }

    /// <summary>Rejects a path substituted after preflight instead of treating it as case I/O.</summary>
    [Fact]
    public async Task Post_preflight_path_guard_remains_fatal()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var corpus = new Corpus();
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "path-guard", "extraction");
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        using var output = new StringWriter(); using var error = new StringWriter();
        var child = Path.Combine(run.DirectoryPath, ".scenarios", "7", "extraction");
        var moved = child + "-target";
        try
        {
            var ex = await Assert.ThrowsAsync<IOException>(() => FactManagedRunner.RunAsync(
                FactEvaluatorCommand.Parse(["extract", "--test-id", "path-guard", "--evaluations-root", corpus.Root]),
                "path-guard", output, error, _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target), null,
                CancellationToken.None, beforeTargetPublication: () =>
                {
                    Directory.Move(child, moved);
                    using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{child}\" \"{moved}\"")
                    { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
                    var stdout = process.StandardOutput.ReadToEnd(); var stderr = process.StandardError.ReadToEnd();
                    process.WaitForExit(); Assert.True(process.ExitCode == 0, stdout + stderr);
                }));
            Assert.True(EvaluationTestRun.IsPathGuardFailure(ex)); Assert.Equal(1, calls);
            Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
            Assert.True(File.Exists(Path.Combine(moved, "run.log.json")));
            Assert.Empty((await run.ReadAsync()).Entries);
        }
        finally { if (Directory.Exists(child)) Directory.Delete(child); }
    }

    /// <summary>Continues when a later reserved child becomes inaccessible after preflight.</summary>
    [Fact]
    public async Task Held_later_child_open_does_not_replay_reservation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var corpus = new Corpus();
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "open-held", "extraction");
        var child = await run.OpenScenarioAsync(42, ["fact-target-42", "fact-judge-42"]);
        await child.WriteLogSectionAsync("fact-target-42", new { State = "Started" });
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        using var output = new StringWriter(); using var error = new StringWriter();
        FileStream? held = null;
        try
        {
            Assert.Equal(2, await FactManagedRunner.RunAsync(FactEvaluatorCommand.Parse(["extract", "--test-id", "open-held", "--evaluations-root", corpus.Root]),
                "open-held", output, error, _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target), null,
                CancellationToken.None, beforeTargetPublication: () => held ??= new FileStream(child.LogPath, FileMode.Open, FileAccess.Read, FileShare.None)));
            Assert.Equal(1, calls);
            Assert.Equal($"Published=1; TechnicalGaps=2; Log={run.LogPath}.{Environment.NewLine}", output.ToString());
            Assert.Equal($"Technical gap: Number=42, Code=CaseStorageFailure.{Environment.NewLine}Technical gap: Number=42, Code=ConsolidationFailure.{Environment.NewLine}", error.ToString());
            Assert.Single((await run.ReadAsync()).Entries);
        }
        finally { held?.Dispose(); }
        output.GetStringBuilder().Clear(); error.GetStringBuilder().Clear();
        Assert.Equal(2, await FactEvaluatorCommand.ExecuteAsync(["extract", "--test-id", "open-held", "--evaluations-root", corpus.Root], output, error,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target)));
        Assert.Equal(1, calls); Assert.Single((await run.ReadAsync()).Entries);
        Assert.Contains("PreviousAttemptRequiresNewTestId", error.ToString());
    }

    /// <summary>Continues after a local publication I/O failure and recovers its durable response.</summary>
    [Fact]
    public async Task Held_child_publication_allows_following_case_and_recovers_without_replay()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var corpus = new Corpus();
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "child-held", "extraction");
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        using var output = new StringWriter(); using var error = new StringWriter();
        FileStream? held = null;
        try
        {
            var exit = await FactManagedRunner.RunAsync(FactEvaluatorCommand.Parse(["extract", "--test-id", "child-held", "--evaluations-root", corpus.Root]),
                "child-held", output, error, _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target), null,
                CancellationToken.None, beforeTargetPublication: () => held ??= new FileStream(Path.Combine(run.DirectoryPath, ".scenarios", "7", "extraction", "human.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            Assert.Equal(2, exit); Assert.Equal(2, calls);
            Assert.Contains("Code=CaseStorageFailure", error.ToString());
            Assert.Single((await run.InspectScenarioAsync(7)).Snapshot.Entries);
            Assert.Contains((await run.ReadAsync()).Entries, e => e.Number == 42);
        }
        finally { held?.Dispose(); }
        Assert.Equal(0, await FactEvaluatorCommand.ExecuteAsync(["extract", "--test-id", "child-held", "--evaluations-root", corpus.Root], TextWriter.Null, TextWriter.Null,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target)));
        Assert.Equal(2, calls); Assert.Equal(2, (await run.ReadAsync()).Entries.Count);
    }

    /// <summary>Retains all local responses when aggregate replacement is denied, then recovers without replay.</summary>
    [Fact]
    public async Task Held_aggregate_does_not_prevent_later_cases_and_resume_does_not_replay()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var corpus = new Corpus();
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "held", "extraction");
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        using var output = new StringWriter(); using var error = new StringWriter();
        FileStream? held = null;
        try
        {
            var exit = await FactManagedRunner.RunAsync(FactEvaluatorCommand.Parse(["extract", "--test-id", "held", "--evaluations-root", corpus.Root]),
                "held", output, error, _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target), null,
                CancellationToken.None, beforeTargetPublication: () => held ??= new FileStream(run.HumanPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            Assert.Equal(2, exit); Assert.Equal(2, calls);
            Assert.Equal($"Published=2; TechnicalGaps=2; Log={run.LogPath}.{Environment.NewLine}", output.ToString());
            Assert.Equal($"Technical gap: Number=7, Code=ConsolidationFailure.{Environment.NewLine}Technical gap: Number=42, Code=ConsolidationFailure.{Environment.NewLine}", error.ToString());
            Assert.Equal("", await File.ReadAllTextAsync(run.HumanPath));
            Assert.NotNull((await run.ReadLogSnapshotAsync())["Pending"]);
            Assert.Single((await run.InspectScenarioAsync(7)).Snapshot.Entries);
            Assert.Single((await run.InspectScenarioAsync(42)).Snapshot.Entries);
        }
        finally { held?.Dispose(); }
        output.GetStringBuilder().Clear(); error.GetStringBuilder().Clear();
        Assert.Equal(0, await FactEvaluatorCommand.ExecuteAsync(["extract", "--test-id", "held", "--evaluations-root", corpus.Root], output, error,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target)));
        Assert.Equal(2, calls); Assert.Equal("", error.ToString());
        Assert.Equal(2, (await run.ReadAsync()).Entries.Count);
        Assert.Null((await run.InspectScenarioAsync(7)).PhaseKeys);
        Assert.Null((await run.InspectScenarioAsync(42)).PhaseKeys);
    }

    /// <summary>Checks that recovery publishes a durable target response without repeating its call.</summary>
    [Fact]
    public async Task Durable_target_ready_phase_recovers_without_repeating_the_call()
    {
        using var corpus = new Corpus();
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        async Task<int> Invoke(string id) => await FactEvaluatorCommand.ExecuteAsync(
            ["extract", "--test-id", id, "--evaluations-root", corpus.Root], TextWriter.Null, TextWriter.Null,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target),
            loadSettings: () => throw new InvalidOperationException("Managed mode does not read legacy settings."));
        Assert.Equal(0, await Invoke("source")); Assert.Equal(2, calls);
        var source = await EvaluationTestRun.OpenAsync(corpus.Root, "source", "extraction");

        // Seed one durable response in a fresh run to simulate an interruption before publication.
        var phase = await source.ReadLogSectionAsync<JsonElement>("fact-target-7");
        var recovered = await EvaluationTestRun.OpenAsync(corpus.Root, "recover", "extraction");
        await recovered.WriteLogSectionAsync("fact-target-7", phase);
        Assert.Equal(0, await Invoke("recover")); Assert.Equal(3, calls);
        Assert.Equal(2, (await recovered.ReadAsync()).Entries.Count);
        var evidence = await recovered.ReadLogSectionAsync<JsonElement>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, 7));
        Assert.Equal(JsonValueKind.Object, evidence.ValueKind);
        Assert.Equal("Extract", evidence.GetProperty("Mode").GetString());
        Assert.Equal("Answer", evidence.GetProperty("Rows")[0].GetProperty("Status").GetString());
    }

    /// <summary>Checks that cancellation after durable readiness does not discard the answer needed at resume.</summary>
    [Fact]
    public async Task Cancellation_after_durable_ready_keeps_the_answer_for_resume()
    {
        using var corpus = new Corpus();
        var args = new[] { "extract", "--test-id", "cancel-ready", "--evaluations-root", corpus.Root };
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FactManagedRunner.RunAsync(
            FactEvaluatorCommand.Parse(args), "cancel-ready", TextWriter.Null, TextWriter.Null,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target),
            null, cancellation.Token, beforeTargetPublication: cancellation.Cancel));
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "cancel-ready", "extraction");
        Assert.Equal("Ready", (await run.InspectScenarioAsync(7)).ReadLogSection<JsonElement>("fact-target-7").GetProperty("State").GetString());
        Assert.Equal(1, calls);
        Assert.Equal(0, await FactEvaluatorCommand.ExecuteAsync(args, TextWriter.Null, TextWriter.Null,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target)));
        Assert.Equal(2, calls);
        Assert.Equal(2, (await run.ReadAsync()).Entries.Count);
    }

    /// <summary>Checks that missing credentials do not mark a target attempt as spent.</summary>
    [Fact]
    public async Task Missing_key_does_not_consume_target_attempts()
    {
        using var corpus = new Corpus();
        var args = new[] { "extract", "--test-id", "key-recovery", "--evaluations-root", corpus.Root };
        Assert.Equal(2, await FactEvaluatorCommand.ExecuteAsync(args, TextWriter.Null, TextWriter.Null,
            _ => null, (_, _) => throw new Exception("Must not create provider")));
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "key-recovery", "extraction");
        Assert.Null(await run.ReadLogSectionAsync<JsonElement?>("fact-target-7"));
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; return FactTestRun.Extraction; }));
        Assert.Equal(0, await FactEvaluatorCommand.ExecuteAsync(args, TextWriter.Null, TextWriter.Null,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target)));
        Assert.Equal(2, calls);
        Assert.Equal(2, (await run.ReadAsync()).Entries.Count);
    }

    /// <summary>Rejects a legacy command writing to a managed destination before it reserves a report.</summary>
    [Fact]
    public async Task Legacy_target_rejects_managed_destination_without_reserving_report()
    {
        using var corpus = new Corpus();
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "legacy", "extraction");
        var report = Path.Combine(run.DirectoryPath, "must-not-exist.json");
        var reads = 0;
        Assert.Equal(2, await FactEvaluatorCommand.ExecuteAsync(["extract", "--input", run.CsvPath,
            "--output", run.ComparisonPath, "--report", report], TextWriter.Null, TextWriter.Null,
            _ => { reads++; return null; }));
        Assert.Equal(0, reads);
        Assert.False(File.Exists(report));
        Assert.Empty((await run.ReadAsync()).Entries);
    }

    /// <summary>Rejects a dangling worker lock without materializing the file it refers to.</summary>
    [Fact]
    public async Task Dangling_worker_lock_is_rejected_without_creating_its_target()
    {
        using var corpus = new Corpus();
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "linked", "extraction");
        var target = Path.Combine(corpus.Root, "unexpected-target");
        try { File.CreateSymbolicLink(Path.Combine(run.DirectoryPath, "worker.lock"), target); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException) { return; }
        var reads = 0;
        Assert.Equal(2, await FactEvaluatorCommand.ExecuteAsync(["extract", "--test-id", "linked", "--evaluations-root", corpus.Root],
            TextWriter.Null, TextWriter.Null, _ => { reads++; return "offline"; }));
        Assert.Equal(0, reads); Assert.False(File.Exists(target));
    }

    /// <summary>Checks that missing bound evidence stops execution before the provider is used.</summary>
    [Fact]
    public async Task Missing_evidence_fails_closed_before_provider()
    {
        using var corpus = new Corpus();
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "missing", "extraction");
        var scenario = EvaluationScenarioCsv.ReadFile(run.CsvPath)[0];
        await run.PublishCaseAsync(new EvaluationEntry(DateTimeOffset.UtcNow, scenario.Number, scenario.Question,
            scenario.Category, scenario.ScenarioType, null, null, "", JudgeType.Human,
            JsonSerializer.Deserialize<JsonElement>(FactTestRun.Extraction), scenario.Input));
        var calls = 0;
        var exit = await FactEvaluatorCommand.ExecuteAsync(["judge-extract", "--test-id", "missing", "--evaluations-root", corpus.Root],
            TextWriter.Null, TextWriter.Null, _ => { calls++; return "offline"; });
        Assert.Equal(2, exit); Assert.Equal(0, calls);
        Assert.Single((await run.ReadAsync()).Entries);
    }

    /// <summary>Verifies that help for each mode works without environment or provider access.</summary>
    [Theory]
    [InlineData("extract")]
    [InlineData("validate")]
    [InlineData("judge-extract")]
    [InlineData("judge-validate")]
    public async Task Help_is_offline_for_every_mode(string mode)
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(0, await FactEvaluatorCommand.ExecuteAsync([mode, "--help"], output, error,
            _ => throw new InvalidOperationException("Environment read"), loadSettings: () => throw new InvalidOperationException("Settings read")));
        Assert.Contains("--test-id", output.ToString()); Assert.Contains("--input", output.ToString()); Assert.Equal("", error.ToString());
    }

    /// <summary>Records an empty verifier case without model execution or a fabricated evaluation rating.</summary>
    [Fact]
    public async Task Empty_verifier_records_no_model_without_inventing_a_rating()
    {
        using var corpus = new Corpus(validation: true, empty: true);
        var requests = 0;
        using var target = new HttpClient(new Handler(() => { requests++; throw new InvalidOperationException("Unexpected call"); }));
        async Task<int> Invoke(string mode) => await FactEvaluatorCommand.ExecuteAsync(
            [mode, "--test-id", "empty", "--evaluations-root", corpus.Root], TextWriter.Null, TextWriter.Null,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target),
            (_, _, _) => throw new InvalidOperationException("Unexpected judge"));
        Assert.Equal(0, await Invoke("validate")); Assert.Equal(0, await Invoke("judge-validate")); Assert.Equal(0, requests);
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "empty", "verification");
        Assert.Empty((await run.ReadAsync()).Entries);
        Assert.Contains("NoModel", (await run.ReadLogSnapshotAsync()).ToJsonString());
    }

    /// <summary>Checks that validation judging uses the saved provenance and frozen scenario data.</summary>
    [Fact]
    public async Task Verification_judge_reuses_cited_provenance_and_frozen_csv()
    {
        using var corpus = new Corpus(validation: true);
        var targets = 0; var judges = 0;
        using var target = new HttpClient(new RequestHandler(async request =>
        {
            targets++;
            using var envelope = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            using var payload = JsonDocument.Parse(envelope.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!);
            var id = payload.RootElement.GetProperty("sourceSpans").EnumerateArray().Single(s => s.GetProperty("source").GetString() == "Content").GetProperty("id").GetString();
            return JsonSerializer.Serialize(new { assessments = new[] { new { candidateIndex = 0, supported = true, supportScore = 1.0,
                issues = Array.Empty<string>(), evidenceIds = new[] { id } } }, questions = Array.Empty<object>() });
        }));
        using var judge = new HttpClient(new RequestHandler(async request =>
        {
            judges++;
            using var envelope = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            using var payload = JsonDocument.Parse(envelope.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!);
            Assert.Single(payload.RootElement.GetProperty("Runtime").GetProperty("CitedSpans").EnumerateArray());
            return "{\"Rating\":\"Good\",\"Explanation\":\"Supported.\"}";
        }));
        using var commandOutput = new StringWriter(); using var commandError = new StringWriter();
        async Task<int> Invoke(string mode) => await FactEvaluatorCommand.ExecuteAsync(
            [mode, "--test-id", "verify", "--evaluations-root", corpus.Root], commandOutput, commandError,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target),
            (_, model, seconds) => StructuredComparisonJudge.CreateOpenAI("offline", FactComparisonInput.Instructions, model, TimeSpan.FromSeconds(seconds), judge));
        var validationExit = await Invoke("validate");
        Assert.True(validationExit == 0, $"Exit {validationExit}; stdout: {commandOutput}; stderr: {commandError}"); Assert.Equal(2, targets);
        await File.WriteAllTextAsync(Path.Combine(corpus.Root, EvaluationTestRun.CorpusFiles["verification"]), "changed after snapshot");
        Assert.Equal(0, await Invoke("judge-validate")); Assert.Equal(2, judges); Assert.Equal(2, targets);
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "verify", "verification");
        var snapshot = await run.ReadAsync(); Assert.Equal(4, snapshot.Entries.Count);
        await new EvaluationFileStore(run.ComparisonPath).EditAnnotationAsync(new LlmCorrectionEdit(7, EvaluationRating.Bad, "corrected"), snapshot.Version);
        Assert.Equal(0, await Invoke("judge-validate")); Assert.Equal(2, judges);
        Assert.Equal(EvaluationRating.Bad, (await run.ReadAsync()).Entries.Single(e => e.Number == 7 && e.JudgeType == JudgeType.LLM).Correction);
    }

    /// <summary>Checks that a failed target stays a coverage gap rather than being replayed or scored as Bad.</summary>
    [Fact]
    public async Task Failed_target_remains_a_gap_and_is_not_replayed_or_scored_bad()
    {
        using var corpus = new Corpus();
        var targets = 0; var judgments = 0;
        using var target = new HttpClient(new Handler(() => ++targets == 1 ? "not-json" : FactTestRun.Extraction));
        using var judge = new HttpClient(new Handler(() => { judgments++; return "{\"Rating\":\"Good\",\"Explanation\":\"Supported.\"}"; }));
        using var output = new StringWriter(); using var error = new StringWriter();
        async Task<int> Invoke() => await FactEvaluatorCommand.ExecuteAsync(
            ["judge-extract", "--test-id", "partial", "--evaluations-root", corpus.Root], output, error,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target),
            (_, model, seconds) => StructuredComparisonJudge.CreateOpenAI("offline", FactComparisonInput.Instructions, model, TimeSpan.FromSeconds(seconds), judge));
        Assert.Equal(2, await Invoke());
        Assert.Equal(2, targets); Assert.Equal(1, judgments);
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "partial", "extraction");
        Assert.Equal(2, (await run.ReadAsync()).Entries.Count);
        Assert.Contains("InvalidResponse", error.ToString());
        Assert.Equal(2, await Invoke());
        Assert.Equal(2, targets); Assert.Equal(1, judgments);
        Assert.Contains("PreviousAttemptRequiresNewTestId", error.ToString());
        Assert.DoesNotContain((await run.ReadAsync()).Entries, e => e.Rating == EvaluationRating.Bad);
        Assert.Contains("not-json", (await run.ReadLogSnapshotAsync()).ToJsonString());
    }

    /// <summary>Checks that a judge failure retains the original response and is not retried on reopen.</summary>
    [Fact]
    public async Task Failed_judge_preserves_target_and_never_replays_failure()
    {
        using var corpus = new Corpus();
        var targets = 0; var judges = 0;
        using var target = new HttpClient(new Handler(() => { targets++; return FactTestRun.Extraction; }));
        using var judge = new HttpClient(new Handler(() => ++judges == 1 ? "not-json" : "{\"Rating\":\"Good\",\"Explanation\":\"Supported.\"}"));
        async Task<int> Invoke() => await FactEvaluatorCommand.ExecuteAsync(
            ["judge-extract", "--test-id", "judge-gap", "--evaluations-root", corpus.Root], TextWriter.Null, TextWriter.Null,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target),
            (_, model, seconds) => StructuredComparisonJudge.CreateOpenAI("offline", FactComparisonInput.Instructions, model, TimeSpan.FromSeconds(seconds), judge));
        Assert.Equal(2, await Invoke()); Assert.Equal(2, targets); Assert.Equal(2, judges);
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "judge-gap", "extraction");
        var entries = (await run.ReadAsync()).Entries;
        Assert.Equal(2, entries.Count(e => e.JudgeType == JudgeType.Human));
        Assert.Single(entries, e => e.JudgeType == JudgeType.LLM);
        Assert.DoesNotContain(entries, e => e.Rating == EvaluationRating.Bad);
        Assert.Contains("ResponseSchema", (await run.ReadLogSnapshotAsync()).ToJsonString());
        Assert.Equal(2, await Invoke()); Assert.Equal(2, targets); Assert.Equal(2, judges);
    }

    /// <summary>Checks the offline command paths for prompts and legacy arguments.</summary>
    [Fact]
    public async Task Prompt_and_legacy_paths_remain_offline_compatible()
    {
        using var corpus = new Corpus();
        using var target = new HttpClient(new Handler(() => FactTestRun.Extraction));
        using var output = new StringWriter(); using var error = new StringWriter();
        var managed = await FactEvaluatorCommand.ExecuteAsync(["extract", "--evaluations-root", corpus.Root], output, error,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target), input: new StringReader("prompted\n"));
        Assert.Equal(0, managed); Assert.StartsWith("Test ID: ", output.ToString()); Assert.Equal("", error.ToString());
        Assert.Equal(2, (await (await EvaluationTestRun.OpenAsync(corpus.Root, "prompted", "extraction")).ReadAsync()).Entries.Count);
        var legacy = Path.Combine(corpus.Root, "legacy.jsonl");
        var report = Path.Combine(corpus.Root, "legacy-report.json");
        Assert.Equal(0, await FactEvaluatorCommand.ExecuteAsync(["extract", "--input", Path.Combine(corpus.Root, EvaluationTestRun.CorpusFiles["extraction"]),
            "--output", legacy, "--report", report], TextWriter.Null, TextWriter.Null, _ => "offline",
            (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target)));
        Assert.Equal(2, (await new EvaluationFileStore(legacy).ReadAsync()).Entries.Count);
        Assert.True(FactRunReportJson.ReadFile(report).Published);
        using var judge = new HttpClient(new Handler(() => "{\"Rating\":\"Good\",\"Explanation\":\"Supported.\"}"));
        Assert.Equal(0, await FactEvaluatorCommand.ExecuteAsync(["judge-extract", "--input", Path.Combine(corpus.Root, EvaluationTestRun.CorpusFiles["extraction"]),
            "--comparison", legacy, "--source-report", report, "--model", "offline-model", "--timeout-seconds", "5"], TextWriter.Null, TextWriter.Null,
            _ => "offline", judgeFactory: (_, model, seconds) =>
            {
                Assert.Equal("offline-model", model); Assert.Equal(5, seconds);
                return StructuredComparisonJudge.CreateOpenAI("offline", FactComparisonInput.Instructions, model, TimeSpan.FromSeconds(seconds), judge);
            }));
        Assert.Equal(4, (await new EvaluationFileStore(legacy).ReadAsync()).Entries.Count);
    }

    /// <summary>Checks that the run records cancellation and does not replay a started target when resumed.</summary>
    [Fact]
    public async Task Cancellation_is_durable_and_does_not_replay_started_target()
    {
        using var corpus = new Corpus(); using var cancellation = new CancellationTokenSource();
        var calls = 0;
        using var target = new HttpClient(new Handler(() => { calls++; cancellation.Cancel(); return FactTestRun.Extraction; }));
        async Task<int> Invoke(CancellationToken token) => await FactEvaluatorCommand.ExecuteAsync(
            ["extract", "--test-id", "cancelled", "--evaluations-root", corpus.Root], TextWriter.Null, TextWriter.Null,
            _ => "offline", (_, model) => FactEvaluationAgents.CreateOpenAI("offline", model, target), ct: token);
        Assert.Equal(130, await Invoke(cancellation.Token)); Assert.Equal(1, calls);
        var run = await EvaluationTestRun.OpenAsync(corpus.Root, "cancelled", "extraction");
        Assert.Empty((await run.ReadAsync()).Entries);
        Assert.Equal("Cancelled", (await run.InspectScenarioAsync(7)).ReadLogSection<JsonElement>("fact-target-7").GetProperty("State").GetString());
        // The second scenario is still missing and may run; the cancelled one is never replayed.
        Assert.Equal(2, await Invoke(CancellationToken.None)); Assert.Equal(2, calls);
        Assert.Single((await run.ReadAsync()).Entries);
    }

    /// <summary>Pins the number of scenario records the parser reads for each canonical corpus.</summary>
    [Fact]
    public void Canonical_corpora_have_expected_parser_counts()
    {
        var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourceFile())!, "..", "..", "..", "Evaluations"));
        var extraction = EvaluationScenarioCsv.ReadFile(Path.Combine(source, "extraction_evaluation_scenarios.csv")).Count;
        var verification = EvaluationScenarioCsv.ReadFile(Path.Combine(source, "fact_validation_evaluation_scenarios.csv")).Count;
        Assert.True(extraction == 30 && verification == 53, $"Canonical parser counts: extraction={extraction}, verification={verification}.");
    }

    /// <summary>Gets the source file path from the compiler for locating nearby corpus fixtures.</summary>
    private static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    /// <summary>Supplies an offline response without depending on the request body.</summary>
    /// <param name="response">Callback returning the scripted response body.</param>
    private sealed class Handler(Func<string> response) : HttpMessageHandler
    {
        /// <summary>Returns the callback's body as an HTTP response.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(FactTestRun.Completion(response()), Encoding.UTF8, "application/json") });
    }

    /// <summary>Lets the fixture inspect a real request before supplying offline response content.</summary>
    /// <param name="response">Callback that inspects the request and returns the response body.</param>
    private sealed class RequestHandler(Func<HttpRequestMessage, Task<string>> response) : HttpMessageHandler
    {
        /// <summary>Passes the HTTP request to the asynchronous response callback.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            new(HttpStatusCode.OK) { Content = new StringContent(FactTestRun.Completion(await response(request)), Encoding.UTF8, "application/json") };
    }

    /// <summary>Owns the scratch directory and synthetic inputs for a managed fact run.</summary>
    private sealed class Corpus : IDisposable
    {
        /// <summary>Gets the unique temporary root that keeps each run isolated.</summary>
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "fact-managed-" + Guid.NewGuid().ToString("N"));

        /// <summary>Writes an extraction or validation corpus with the requested fixture content.</summary>
        public Corpus(bool validation = false, bool empty = false)
        {
            Directory.CreateDirectory(Root);
            object[] candidates = validation && !empty ? [new { claim = "Content", entityKey = "item", entityType = "Thing", sourceQuote = "Content", sourceKind = "Entry" }] : [];
            object[] expectedCandidates = validation && !empty ? [new { candidateIndex = 0, supported = true, expectedIssues = Array.Empty<string>() }] : [];
            var input = JsonSerializer.Serialize(new { source = new { title = "Title", content = "Content" }, candidates });
            var expected = JsonSerializer.Serialize(new { version = 1, requiredAnchors = new[] { "Content" }, forbiddenAnchors = Array.Empty<string>(),
                preservedSemantics = Array.Empty<string>(), questions = Array.Empty<object>(), candidates = expectedCandidates, disposition = validation ? "Approved" : null, allowAdditionalGroundedClaims = true });
            static string Cell(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
            var csv = "Number,Question,Category,Type,Input,Expected\n" + string.Join("\n", new[] { 7, 42 }.Select(n => $"{n},Question {n},Category,Type,{Cell(input)},{Cell(expected)}")) + "\n";
            foreach (var name in EvaluationTestRun.CorpusFiles.Values) File.WriteAllText(Path.Combine(Root, name), csv, new UTF8Encoding(false));
        }

        /// <summary>Removes the scratch corpus and artifacts owned by this fixture.</summary>
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
