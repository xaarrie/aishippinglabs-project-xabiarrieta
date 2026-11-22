using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.SearchFactsEvaluator;
using ProjectTimeline.SearchFactsJudge;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class SearchTestRunTests
{
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "search-test-run-" + Guid.NewGuid().ToString("N"));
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
        public void Dispose() => Directory.Delete(Root, true);
    }

    private static readonly TimelineFactInformationCoverage Coverage = new(1, 0, 0, 1, false, []);
    private static TimelineFactInformationResponse Answer(int number) => new($"Answer {number}", [], [], Coverage);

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
        async Task<TimelineFactInformationResponse> Capture(EvaluationScenario scenario, CancellationToken ct)
        {
            Assert.Equal(captures, (await run.ReadAsync(ct)).Entries.Count(e => e.JudgeType == role));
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

    [Fact]
    public void Managed_default_root_and_explicit_model_limits()
    {
        Assert.Equal(Path.GetFullPath("Evaluations"), SearchManagedCommand.Parse([], null).Root);
        var command = SearchManagedCommand.Parse(["--evaluations-root", "custom", "--model", "explicit-model", "--timeout-seconds", "17"], null);
        Assert.Equal(Path.GetFullPath("custom"), command.Root);
        Assert.Equal("explicit-model", command.Model);
        Assert.Equal(17, command.TimeoutSeconds);
    }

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

    [Fact]
    public void Managed_help_matches_default_root()
    {
        Assert.Contains("The root defaults to ./Evaluations.", SearchJudgeCommand.Usage);
    }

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

    private sealed class Backend : IEvaluationBackend
    {
        public int Calls;
        public Task<IReadOnlyList<ScopeCandidate>> ListScopesAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<EvaluationScope> InspectAsync(EvaluatorCommand command, CancellationToken ct) =>
            Task.FromResult(new EvaluationScope(command.ActorId, command.TimelineId, command.ExpectedProjectId, "Admin", Coverage));
        public IScenarioSession CreateSession(EvaluatorCommand command) => new Session(this);
    }
    private sealed class Session(Backend backend) : IScenarioSession
    {
        public IReadOnlyList<CapturedMessage> Messages => [];
        public AgentCostSnapshot? Cost => null;
        public Task<TimelineFactInformationResponse> RunAsync(string question, CancellationToken ct)
        { backend.Calls++; return Task.FromResult(Answer(1)); }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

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

    [Fact]
    public async Task Help_and_explicit_legacy_parsing_remain_offline()
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(0, await SearchJudgeConsole.RunAsync(["--help"], output, error, () => throw new Exception()));
        Assert.Contains("--test-id", output.ToString());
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

    [Fact]
    public async Task No_arguments_prompt_for_test_id_before_configuration_or_legacy_modes()
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var exit = await SearchJudgeConsole.RunAsync([], output, error, () => throw new Exception(), input: new StringReader("\n"));
        Assert.NotEqual(0, exit);
        Assert.Contains("test", output.ToString(), StringComparison.OrdinalIgnoreCase);
    }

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
