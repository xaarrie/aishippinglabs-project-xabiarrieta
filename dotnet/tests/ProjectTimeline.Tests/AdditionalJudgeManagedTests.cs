using System.Reflection;
using ProjectTimeline.JudgeTestRunner;
using ProjectTimeline.JudgeTestRunner.Additional;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Judges.Comparison;
using ProjectTimeline.Judges.Reconciliation;
using ProjectTimeline.Judges.IsolatedReconciliation;
using ProjectTimeline.Judges.GuidedPair;
using System.Text.Json;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Offline checks for managed-suite preflight before paid work or publication.</summary>
public sealed class AdditionalJudgeManagedTests
{
    [Theory]
    [InlineData("reconciliation", false)]
    [InlineData("isolated-reconciliation", false)]
    [InlineData("regeneration", false)]
    [InlineData("guided-pair", false)]
    [InlineData("reconciliation", true)]
    public async Task CapturesAndJudgesOnceAndResumes(string suite, bool failJudge)
    {
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles[suite]);
        Assert.NotNull(repo);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var targetCalls = 0;
            var judgeCalls = 0;
            async Task<ComparisonRequest> Target(EvaluationScenario row, CancellationToken ct)
            {
                targetCalls++;
                var type = typeof(AdditionalJudgeComparisonTests).GetNestedType("OfflineHandler", BindingFlags.NonPublic)!;
                var handler = (HttpMessageHandler)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, [suite], null)!;
                var client = new CustomOpenAIClient("fake-offline-credential", new HttpClient(handler));
                var input = row.Input!.Value;
                return suite switch
                {
                    "reconciliation" => AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, await ReconciliationAdapter.CaptureAsync(input.Deserialize<ReconciliationRequest>(JsonSerializerOptions.Web)!, client, ct)),
                    "isolated-reconciliation" => AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, await IsolatedReconciliationAdapter.CaptureAsync(input, client, ct)),
                    "regeneration" => AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, await RegenerationAdapter.CaptureAsync(input.GetProperty("request").Deserialize<RegenerationRequest>(JsonSerializerOptions.Web)!, client, ct), input),
                    _ => AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, await GuidedPairAdapter.CaptureAsync(input.Deserialize<GuidedPairRequest>(JsonSerializerOptions.Web)!, client, ct))
                };
            }
            Task<ComparisonJudgment> Judge(ComparisonRequest request, CancellationToken ct)
            {
                judgeCalls++;
                Assert.True(ComparisonJudge.IsValidAdditional(request));
                if (failJudge) throw new InvalidOperationException("synthetic judge failure");
                return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Reviewed evidence."));
            }
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(failJudge ? 2 : 0, await AdditionalManagedRunner.RunAsync(root, "test", suite, output, error, Target, Judge));
            Assert.Equal(3, targetCalls);
            Assert.Equal(3, judgeCalls);
            var run = await EvaluationTestRun.OpenAsync(root, "test", suite);
            var entries = (await run.ReadAsync()).Entries;
            Assert.Equal(failJudge ? 3 : 6, entries.Count);
            if (failJudge)
            {
                Assert.All(entries, entry => { Assert.Equal(JudgeType.Human, entry.JudgeType); Assert.Null(entry.Rating); });
                Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", suite, new StringWriter(), new StringWriter(), Target, Judge));
                Assert.Equal(3, targetCalls);
                Assert.Equal(3, judgeCalls);
                return;
            }
            foreach (var human in entries.Where(e => e.JudgeType == JudgeType.Human))
            {
                Assert.Null(human.Rating);
                var llm = entries.Single(e => e.Number == human.Number && e.JudgeType == JudgeType.LLM);
                Assert.True(JsonElement.DeepEquals(human.Response, llm.Response));
                Assert.NotNull(await run.ReadLogSectionAsync<JsonElement?>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, human.Number)));
            }
            Assert.Equal(0, await AdditionalManagedRunner.RunAsync(root, "test", suite, new StringWriter(), new StringWriter(), Target, Judge));
            Assert.Equal(3, targetCalls);
            Assert.Equal(3, judgeCalls);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("authorization", false)]
    [InlineData("concurrency", false)]
    [InlineData("path", false)]
    [InlineData("authorization", true)]
    [InlineData("concurrency", true)]
    [InlineData("path", true)]
    public async Task FatalProviderGuardPropagatesWithoutFollowingCallsOrConsolidation(string kind, bool judgeFailure)
    {
        const string suite = "reconciliation";
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles[suite]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values) File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            Exception failure = kind switch { "authorization" => new UnauthorizedAccessException("synthetic"),
                "concurrency" => new EvaluationConcurrencyException("synthetic"), _ => new IOException("synthetic") };
            if (kind == "path") failure.Data["EvaluationPathGuard"] = true;
            var targets = 0; var judges = 0;
            async Task<ComparisonRequest> Target(EvaluationScenario row, CancellationToken ct)
            {
                targets++;
                if (!judgeFailure) throw failure;
                var type = typeof(AdditionalJudgeComparisonTests).GetNestedType("OfflineHandler", BindingFlags.NonPublic)!;
                var handler = (HttpMessageHandler)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, [suite], null)!;
                using var http = new HttpClient(handler);
                var client = new CustomOpenAIClient("fake-offline-credential", http);
                return AdditionalComparisonInput.Create(row.Question, row.Expected!.Value,
                    await ReconciliationAdapter.CaptureAsync(row.Input!.Value.Deserialize<ReconciliationRequest>(JsonSerializerOptions.Web)!, client, ct));
            }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) { judges++; throw failure; }
            using var output = new StringWriter(); using var error = new StringWriter();
            var thrown = await Record.ExceptionAsync(() => AdditionalManagedRunner.RunAsync(root, "fatal", suite, output, error, Target, Judge));
            Assert.Same(failure, thrown); Assert.Equal(1, targets); Assert.Equal(judgeFailure ? 1 : 0, judges);
            Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
            var run = await EvaluationTestRun.OpenAsync(root, "fatal", suite);
            Assert.Empty((await run.ReadAsync()).Entries);
            var rows = EvaluationScenarioCsv.ReadFile(run.CsvPath);
            var inspected = await run.InspectScenarioAsync(rows[0].Number);
            Assert.Equal(judgeFailure ? 1 : 0, inspected.Snapshot.Entries.Count);
            var key = $"additional-{(judgeFailure ? "judge" : "target")}-{rows[0].Number}";
            Assert.Equal("Started", inspected.ReadLogSection<JsonElement>(key).GetProperty("State").GetString());
            Assert.Null((await run.InspectScenarioAsync(rows[1].Number)).PhaseKeys);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CancellationKeepsReservationLocalAndDoesNotReplayIt()
    {
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles["reconciliation"]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            using var cancel = new CancellationTokenSource();
            var calls = 0;
            Task<ComparisonRequest> Target(EvaluationScenario _, CancellationToken token)
            {
                calls++;
                cancel.Cancel();
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException();
            }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) => throw new InvalidOperationException("Unexpected judge");
            using var output = new StringWriter();
            using var error = new StringWriter();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", output, error, Target, Judge, cancel.Token));
            Assert.Equal(1, calls);
            Assert.Equal("", output.ToString());
            Assert.Equal("", error.ToString());
            var run = await EvaluationTestRun.OpenAsync(root, "test", "reconciliation");
            Assert.Empty((await run.ReadAsync()).Entries);
            var rows = EvaluationScenarioCsv.ReadFile(run.CsvPath);
            var key = $"additional-target-{rows[0].Number}";
            Assert.Null(await run.ReadLogSectionAsync<JsonElement?>(key));
            var inspected = await run.InspectScenarioAsync(rows[0].Number);
            Assert.Equal("Started", inspected.ReadLogSection<JsonElement>(key).GetProperty("State").GetString());
            Task<ComparisonRequest> Fail(EvaluationScenario _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            output.GetStringBuilder().Clear(); error.GetStringBuilder().Clear();
            Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", output, error, Fail, Judge));
            Assert.Equal(3, calls);
            Assert.Empty((await run.ReadAsync()).Entries);
            Assert.Contains("TechnicalGaps=3", output.ToString());
            Assert.Equal(2, error.ToString().Split("Code=TargetFailure.", StringSplitOptions.None).Length - 1);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RejectsWrongLaterCaseOwnershipBeforeAnyProviderCall()
    {
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles["reconciliation"]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var run = await EvaluationTestRun.OpenAsync(root, "test", "reconciliation");
            var rows = EvaluationScenarioCsv.ReadFile(run.CsvPath);
            await run.OpenScenarioAsync(rows[1].Number, [$"wrong-{rows[1].Number}"]);
            var calls = 0;
            Task<ComparisonRequest> Target(EvaluationScenario _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            using var output = new StringWriter(); using var error = new StringWriter();
            await Assert.ThrowsAsync<InvalidDataException>(() => AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", output, error, Target, Judge));
            Assert.Equal(0, calls);
            Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
            Assert.Empty((await run.ReadAsync()).Entries);
            Assert.Null(await run.ReadLogSectionAsync<JsonElement?>($"additional-target-{rows[0].Number}"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RejectsCorruptLaterReadyBeforeAnyProviderCall()
    {
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles["reconciliation"]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var run = await EvaluationTestRun.OpenAsync(root, "test", "reconciliation");
            var rows = EvaluationScenarioCsv.ReadFile(run.CsvPath);
            var n = rows[1].Number;
            var child = await run.OpenScenarioAsync(n, [$"additional-target-{n}", $"additional-judge-{n}"]);
            await child.WriteLogSectionAsync($"additional-target-{n}", new { State = "Ready", Entry = "invalid", Evidence = JsonSerializer.SerializeToElement(new { }) });
            var calls = 0;
            Task<ComparisonRequest> Target(EvaluationScenario _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            using var output = new StringWriter(); using var error = new StringWriter();
            await Assert.ThrowsAnyAsync<Exception>(() => AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", output, error, Target, Judge));
            Assert.Equal(0, calls); Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
            Assert.Empty((await run.ReadAsync()).Entries);
            Assert.Null(await run.ReadLogSectionAsync<JsonElement?>($"additional-target-{rows[0].Number}"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ActiveChildDoesNotHideInvalidAggregateEvidence()
    {
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles["reconciliation"]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var run = await EvaluationTestRun.OpenAsync(root, "test", "reconciliation");
            var rows = EvaluationScenarioCsv.ReadFile(run.CsvPath);
            var row = rows[1];
            await run.OpenScenarioAsync(row.Number, [$"additional-target-{row.Number}", $"additional-judge-{row.Number}"]);
            await run.PublishCaseAsync(new EvaluationEntry(DateTimeOffset.UtcNow, row.Number, row.Question, row.Category, row.ScenarioType,
                null, null, "", JudgeType.Human, JsonSerializer.SerializeToElement(new { }), row.Input));
            var before = (await run.ReadAsync()).Version;
            var calls = 0;
            Task<ComparisonRequest> Target(EvaluationScenario _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            using var output = new StringWriter(); using var error = new StringWriter();
            await Assert.ThrowsAsync<InvalidDataException>(() => AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", output, error, Target, Judge));
            Assert.Equal(0, calls); Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
            Assert.Equal(before, (await run.ReadAsync()).Version);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ConflictingValidChildJudgmentFailsBeforeProviderCalls()
    {
        const string suite = "reconciliation";
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles[suite]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values) File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var calls = 0;
            async Task<ComparisonRequest> Target(EvaluationScenario row, CancellationToken ct)
            {
                calls++;
                var type = typeof(AdditionalJudgeComparisonTests).GetNestedType("OfflineHandler", BindingFlags.NonPublic)!;
                var handler = (HttpMessageHandler)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, [suite], null)!;
                using var http = new HttpClient(handler);
                var client = new CustomOpenAIClient("fake-offline-credential", http);
                return AdditionalComparisonInput.Create(row.Question, row.Expected!.Value,
                    await ReconciliationAdapter.CaptureAsync(row.Input!.Value.Deserialize<ReconciliationRequest>(JsonSerializerOptions.Web)!, client, ct));
            }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) { calls++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Reviewed evidence.")); }
            Assert.Equal(0, await AdditionalManagedRunner.RunAsync(root, "source", suite, TextWriter.Null, TextWriter.Null, Target, Judge));
            Assert.Equal(6, calls);
            var source = await EvaluationTestRun.OpenAsync(root, "source", suite);
            var row = EvaluationScenarioCsv.ReadFile(source.CsvPath)[1];
            var entries = (await source.ReadAsync()).Entries;
            var human = entries.Single(e => e.Number == row.Number && e.JudgeType == JudgeType.Human);
            var llm = entries.Single(e => e.Number == row.Number && e.JudgeType == JudgeType.LLM);
            var evidence = await source.ReadLogSectionAsync<JsonElement>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, row.Number));
            var run = await EvaluationTestRun.OpenAsync(root, "conflict", suite);
            var child = await run.OpenScenarioAsync(row.Number, [$"additional-target-{row.Number}", $"additional-judge-{row.Number}"]);
            await child.PublishCaseWithEvidenceAsync(human, evidence); await child.PublishCaseAsync(llm);
            await run.PublishCaseWithEvidenceAsync(human, evidence);
            await run.PublishCaseAsync(new EvaluationEntry(llm.Date, llm.Number, llm.Question, llm.Category, llm.ScenarioType,
                EvaluationRating.Bad, null, llm.Explanation, JudgeType.LLM, llm.Response, llm.Input));
            var before = (await run.ReadAsync()).Version;
            using var output = new StringWriter(); using var error = new StringWriter();
            await Assert.ThrowsAsync<InvalidDataException>(() => AdditionalManagedRunner.RunAsync(root, "conflict", suite, output, error, Target, Judge));
            Assert.Equal(6, calls); Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
            Assert.Equal(before, (await run.ReadAsync()).Version);
            Assert.Equal(EvaluationRating.Good, (await run.InspectScenarioAsync(row.Number)).Snapshot.Entries.Single(e => e.JudgeType == JudgeType.LLM).Rating);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task LaterHeldChildOpenDoesNotStopFollowingCaseOrReplay()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string suite = "reconciliation";
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles[suite]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values) File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var run = await EvaluationTestRun.OpenAsync(root, "test", suite);
            var rows = EvaluationScenarioCsv.ReadFile(run.CsvPath);
            var n = rows[1].Number;
            var child = await run.OpenScenarioAsync(n, [$"additional-target-{n}", $"additional-judge-{n}"]);
            await child.WriteLogSectionAsync($"additional-target-{n}", new { State = "Started" });
            var calls = 0; FileStream? held = null;
            Task<ComparisonRequest> Target(EvaluationScenario row, CancellationToken _)
            {
                calls++;
                if (row.Number == rows[0].Number) held = new FileStream(child.LogPath, FileMode.Open, FileAccess.Read, FileShare.None);
                throw new InvalidOperationException();
            }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) => throw new InvalidOperationException();
            using var output = new StringWriter(); using var error = new StringWriter();
            try
            {
                Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", suite, output, error, Target, Judge));
                Assert.Equal(2, calls);
                Assert.Equal($"Published=0; TechnicalGaps=4; Log={run.LogPath}.{Environment.NewLine}", output.ToString());
                Assert.Equal($"Technical gap: Number={rows[0].Number}, Code=TargetFailure.{Environment.NewLine}Technical gap: Number={n}, Code=CaseStorageFailure.{Environment.NewLine}Technical gap: Number={rows[2].Number}, Code=TargetFailure.{Environment.NewLine}Technical gap: Number={n}, Code=ConsolidationFailure.{Environment.NewLine}", error.ToString());
                Assert.Empty((await run.ReadAsync()).Entries);
            }
            finally { held?.Dispose(); }
            output.GetStringBuilder().Clear(); error.GetStringBuilder().Clear();
            Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", suite, output, error, Target, Judge));
            Assert.Equal(2, calls); Assert.Equal("", error.ToString());
            Assert.Equal($"Published=0; TechnicalGaps=3; Log={run.LogPath}.{Environment.NewLine}", output.ToString());
            Assert.Empty((await run.ReadAsync()).Entries);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PostPreflightPathGuardRemainsFatal()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string suite = "reconciliation";
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles[suite]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values) File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var run = await EvaluationTestRun.OpenAsync(root, "test", suite);
            var first = EvaluationScenarioCsv.ReadFile(run.CsvPath)[0].Number;
            var path = Path.Combine(run.DirectoryPath, ".scenarios", first.ToString(), suite); var moved = path + "-target";
            var calls = 0;
            Task<ComparisonRequest> Target(EvaluationScenario _, CancellationToken __)
            {
                calls++; Directory.Move(path, moved);
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{moved}\"")
                    { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
                var stdout = process.StandardOutput.ReadToEnd(); var stderr = process.StandardError.ReadToEnd();
                process.WaitForExit(); Assert.True(process.ExitCode == 0, stdout + stderr);
                throw new InvalidOperationException();
            }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) => throw new InvalidOperationException();
            using var output = new StringWriter(); using var error = new StringWriter();
            try
            {
                var ex = await Assert.ThrowsAsync<IOException>(() => AdditionalManagedRunner.RunAsync(root, "test", suite, output, error, Target, Judge));
                Assert.True(EvaluationTestRun.IsPathGuardFailure(ex)); Assert.Equal(1, calls);
                Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
                Assert.True(File.Exists(Path.Combine(moved, "run.log.json"))); Assert.Empty((await run.ReadAsync()).Entries);
            }
            finally { if (Directory.Exists(path)) Directory.Delete(path); }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task HeldChildPublicationContinuesAndRecoversWithoutReplay()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string suite = "reconciliation";
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles[suite]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var run = await EvaluationTestRun.OpenAsync(root, "test", suite);
            var rows = EvaluationScenarioCsv.ReadFile(run.CsvPath);
            var calls = 0; var judges = 0; FileStream? held = null;
            async Task<ComparisonRequest> Target(EvaluationScenario row, CancellationToken ct)
            {
                calls++;
                var type = typeof(AdditionalJudgeComparisonTests).GetNestedType("OfflineHandler", BindingFlags.NonPublic)!;
                var handler = (HttpMessageHandler)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, [suite], null)!;
                using var http = new HttpClient(handler);
                var client = new CustomOpenAIClient("fake-offline-credential", http);
                var result = AdditionalComparisonInput.Create(row.Question, row.Expected!.Value,
                    await ReconciliationAdapter.CaptureAsync(row.Input!.Value.Deserialize<ReconciliationRequest>(JsonSerializerOptions.Web)!, client, ct));
                if (row.Number == rows[0].Number)
                    held = new FileStream(Path.Combine(run.DirectoryPath, ".scenarios", row.Number.ToString(), suite, "human.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return result;
            }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) { judges++; return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Reviewed evidence.")); }
            using var output = new StringWriter(); using var error = new StringWriter();
            try
            {
                Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", suite, output, error, Target, Judge));
                Assert.Equal(3, calls); Assert.Equal(2, judges);
                Assert.Contains($"Number={rows[0].Number}, Code=CaseStorageFailure.", error.ToString());
                Assert.Single((await run.InspectScenarioAsync(rows[0].Number)).Snapshot.Entries);
                Assert.Equal(4, (await run.ReadAsync()).Entries.Count);
            }
            finally { held?.Dispose(); }
            output.GetStringBuilder().Clear(); error.GetStringBuilder().Clear();
            Assert.Equal(0, await AdditionalManagedRunner.RunAsync(root, "test", suite, output, error, Target, Judge));
            Assert.Equal(3, calls); Assert.Equal(3, judges); Assert.Equal("", error.ToString());
            Assert.Equal(6, (await run.ReadAsync()).Entries.Count);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task HeldAggregateRetainsFailuresAndResumesWithoutReplay()
    {
        if (!OperatingSystem.IsWindows()) return;
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles["reconciliation"]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var run = await EvaluationTestRun.OpenAsync(root, "test", "reconciliation");
            var rows = EvaluationScenarioCsv.ReadFile(run.CsvPath);
            var calls = 0; FileStream? held = null;
            Task<ComparisonRequest> Target(EvaluationScenario _, CancellationToken __)
            {
                calls++;
                if (calls == rows.Count) held = new FileStream(run.LogPath, FileMode.Open, FileAccess.Read, FileShare.None);
                throw new InvalidOperationException();
            }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) => throw new InvalidOperationException();
            using var output = new StringWriter(); using var error = new StringWriter();
            try
            {
                Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", output, error, Target, Judge));
                Assert.Equal(3, calls);
                Assert.Equal($"Published=0; TechnicalGaps=6; Log={run.LogPath}.{Environment.NewLine}", output.ToString());
                Assert.Equal(string.Concat(rows.Select(r => $"Technical gap: Number={r.Number}, Code=TargetFailure.{Environment.NewLine}")) +
                    string.Concat(rows.Select(r => $"Technical gap: Number={r.Number}, Code=ConsolidationFailure.{Environment.NewLine}")), error.ToString());
            }
            finally { held?.Dispose(); }
            Assert.Empty((await run.ReadAsync()).Entries);
            foreach (var row in rows) Assert.Equal("Failed", (await run.InspectScenarioAsync(row.Number)).ReadLogSection<JsonElement>($"additional-target-{row.Number}").GetProperty("State").GetString());
            output.GetStringBuilder().Clear(); error.GetStringBuilder().Clear();
            Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", output, error, Target, Judge));
            Assert.Equal(3, calls); Assert.Equal("", error.ToString());
            Assert.Equal($"Published=0; TechnicalGaps=3; Log={run.LogPath}.{Environment.NewLine}", output.ToString());
            foreach (var row in rows) Assert.Null((await run.InspectScenarioAsync(row.Number)).PhaseKeys);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task FailedAttemptsAreNotRepeated()
    {
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles["reconciliation"]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var file in EvaluationTestRun.CorpusFiles.Values)
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            var calls = 0;
            Task<ComparisonRequest> Target(EvaluationScenario _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) => throw new InvalidOperationException();
            Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", new StringWriter(), new StringWriter(), Target, Judge));
            Assert.Equal(3, calls);
            Assert.Equal(2, await AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", new StringWriter(), new StringWriter(), Target, Judge));
            Assert.Equal(3, calls);
            var run = await EvaluationTestRun.OpenAsync(root, "test", "reconciliation");
            Assert.Empty((await run.ReadAsync()).Entries);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AbsentFrozenSuiteDoesNotCallProvidersOrMutateRun()
    {
        var repo = AdditionalJudgeFixtures.Root(EvaluationTestRun.CorpusFiles["search"]);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var suite in new[] { "search", "extraction", "verification" })
            {
                var file = EvaluationTestRun.CorpusFiles[suite];
                File.Copy(Path.Combine(repo!.FullName, "Evaluations", file), Path.Combine(root, file));
            }
            await EvaluationTestRun.OpenAsync(root, "test", "search");
            var runPath = Path.Combine(root, "test");
            var before = Directory.GetFiles(runPath, "*", SearchOption.AllDirectories).ToDictionary(x => x, File.ReadAllBytes);
            var calls = 0;
            Task<ComparisonRequest> Target(EvaluationScenario _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            Task<ComparisonJudgment> Judge(ComparisonRequest _, CancellationToken __) { calls++; throw new InvalidOperationException(); }
            await Assert.ThrowsAsync<InvalidDataException>(() => AdditionalManagedRunner.RunAsync(root, "test", "reconciliation", new StringWriter(), new StringWriter(), Target, Judge));
            Assert.Equal(0, calls);
            var after = Directory.GetFiles(runPath, "*", SearchOption.AllDirectories).ToDictionary(x => x, File.ReadAllBytes);
            Assert.Equal(before.Keys.Order(), after.Keys.Order());
            foreach (var item in before) Assert.Equal(item.Value, after[item.Key]);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task MissingCredentialsRejectBeforeCreatingSnapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var type = typeof(JudgeTestRunnerCommand).Assembly.GetType("ProjectTimeline.JudgeTestRunner.Additional.AdditionalSuiteCommand");
            Assert.NotNull(type);
            var method = type!.GetMethod("RunAsync", BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(method);
            var output = new StringWriter();
            var error = new StringWriter();
            Func<string, string?> environment = _ => null;
            var result = (Task<int>)method!.Invoke(null, ["reconciliation", "test", root, output, error, environment, CancellationToken.None])!;
            Assert.Equal(2, await result);
            Assert.Empty(Directory.GetFileSystemEntries(root));
            Assert.Equal("", output.ToString());
            Assert.Contains("Missing", error.ToString());
        }
        finally { Directory.Delete(root, true); }
    }
}
