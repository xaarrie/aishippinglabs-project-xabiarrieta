using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationAgents;
using System.Text;
using ProjectTimeline.SearchFactsEvaluator;
using ProjectTimeline.SearchFactsJudge;
using Xunit;
using Evaluator = ProjectTimeline.SearchFactsEvaluator.Program;

namespace ProjectTimeline.Tests;

/// <summary>Checks offline capture, export, and judging across the legacy and canonical search evaluation paths.</summary>
public sealed class SearchComparisonIntegrationTests
{
    private static readonly TimelineFactInformationCoverage Coverage = new(1, 0, 0, 1, false, []);
    private static readonly EvaluationScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Admin", Coverage);

    /// <summary>Creates a distinct artifact directory for one comparison test.</summary>
    private static string DirectoryPath()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "search-comparison-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Builds opt-in evaluator arguments for separate legacy and canonical destinations.</summary>
    private static string[] Args(string csv, string legacy, string canonical) => ["--input", csv, "--output", legacy,
        "--actor-id", Scope.ActorId.ToString(), "--timeline-id", Scope.TimelineId.ToString(),
        "--expected-project-id", Scope.ProjectId.ToString(), "--comparison-output", canonical];

    /// <summary>Supplies inert configuration placeholders so tests do not read the process environment.</summary>
    private static string? EnvironmentValue(string name) => name == "OPENAI_API_KEY" ? "offline-placeholder"
        : "Host=localhost;Database=synthetic;Username=synthetic";

    /// <summary>Authorizes the fixture scope and supplies a scripted answer without provider or database calls.</summary>
    private sealed class Backend : IEvaluationBackend
    {
        public int Calls;
        public Func<int, CancellationToken, Task<TimelineFactInformationResponse>> Answer = (_, _) =>
            Task.FromResult(new TimelineFactInformationResponse("ONE_CAPTURED_ANSWER", [], [], Coverage));

        /// <summary>Rejects discovery because tests explicitly name the scope.</summary>
        public Task<IReadOnlyList<ScopeCandidate>> ListScopesAsync(CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Returns the approved fixture scope independently of environment settings.</summary>
        public Task<EvaluationScope> InspectAsync(EvaluatorCommand command, CancellationToken ct) => Task.FromResult(Scope);

        /// <summary>Creates a separate scenario session backed by the shared answer script.</summary>
        public IScenarioSession CreateSession(EvaluatorCommand command) => new Session(this);
    }

    /// <summary>Adapts the backend's numbered response script to the scenario session contract.</summary>
    /// <param name="backend">Owner of the script and total invocation count.</param>
    private sealed class Session(Backend backend) : IScenarioSession
    {
        /// <summary>Gets an empty transcript because responses are fabricated directly.</summary>
        public IReadOnlyList<CapturedMessage> Messages => [];

        /// <summary>Gets no cost because the script does not use a model.</summary>
        public AgentCostSnapshot? Cost => null;

        /// <summary>Advances the shared invocation count and forwards cancellation to the response script.</summary>
        public Task<TimelineFactInformationResponse> RunAsync(string question, CancellationToken ct) => backend.Answer(++backend.Calls, ct);

        /// <summary>Completes immediately because the session owns no external resources.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Creates a recognizable prior row to distinguish replacement from preservation.</summary>
    private static EvaluationEntry Entry(int number, JudgeType role) => EvaluationEntry.FromText(
        DateTimeOffset.UtcNow, number, "Old question", "old", "old", role, "OLD_RESPONSE",
        EvaluationRating.Bad, explanation: "OLD_ANNOTATION");

    /// <summary>Requires both outputs to share one capture while retaining the canonical case number and legacy ordinal separately.</summary>
    [Theory]
    [InlineData("42,First question,search,normal\n7,Second question,search,edge", 42, 7)]
    [InlineData("7,Second question,search,edge\n42,First question,search,normal", 7, 42)]
    public async Task Opt_in_exports_same_answers_with_declared_numbers_not_legacy_ordinals(string rows, int first, int second)
    {
        var directory = DirectoryPath();
        var csv = Path.Combine(directory, "input.csv");
        var legacy = Path.Combine(directory, "legacy.jsonl");
        var canonical = Path.Combine(directory, "suite.jsonl");
        await File.WriteAllTextAsync(csv, "Number,Question,Category,Type\n" + rows);
        var store = new EvaluationFileStore(canonical);
        var old = await store.ReadAsync();
        await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [Entry(42, JudgeType.LLM)], old.Version);
        var backend = new Backend();
        using var output = new StringWriter();
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        Assert.Equal(0, await Evaluator.ExecuteAsync(Args(csv, legacy, canonical), EnvironmentValue, output, (_, _) => backend));
        Assert.Equal(2, backend.Calls);
        var snapshot = await store.ReadAsync();
        var humans = snapshot.Entries.Where(e => e.JudgeType == JudgeType.Human).ToArray();
        Assert.Equal(new[] { first, second }.Order(), humans.Select(e => e.Number).Order());
        Assert.All(humans, e =>
        {
            Assert.Null(e.Rating); Assert.Null(e.Correction); Assert.Equal("", e.Explanation);
            Assert.Equal(JsonValueKind.Null, e.Input?.ValueKind ?? JsonValueKind.Null); // No legacy context.
            Assert.InRange(e.Date, before, DateTimeOffset.UtcNow);
            Assert.Equal("ONE_CAPTURED_ANSWER", e.Response.GetProperty("Content").GetString());
        });
        Assert.Equal("OLD_ANNOTATION", Assert.Single(snapshot.Entries, e => e.JudgeType == JudgeType.LLM).Explanation);
        var legacyRows = (await File.ReadAllLinesAsync(legacy)).Select(line => JsonSerializer.Deserialize<ScenarioOutcome>(line, EvaluationRunner.Json)!).ToArray();
        Assert.Equal(new[] { 1, 2 }, legacyRows.Select(e => e.Scenario.Ordinal));
        Assert.All(legacyRows, e => Assert.Equal("ONE_CAPTURED_ANSWER", e.Response!.Content));
        Assert.Equal("Completed", JsonDocument.Parse(await File.ReadAllTextAsync(EvaluationRunner.ManifestPath(legacy))).RootElement.GetProperty("status").GetString());
        Assert.Equal(1, await Evaluator.ExecuteAsync(Args(csv, legacy, canonical), _ => throw new Exception(), output));
        Assert.Equal(2, backend.Calls);
    }

    /// <summary>Checks native context and case metadata reach the canonical row while the answers and existing judge row stay intact.</summary>
    [Theory]
    [MemberData(nameof(SearchComparisonInputTests.Contexts), MemberType = typeof(SearchComparisonInputTests))]
    public async Task Opt_in_captures_original_native_input_by_declared_number_without_changing_answers(string? json)
    {
        var directory = DirectoryPath();
        var csv = Path.Combine(directory, "input.csv");
        var legacy = Path.Combine(directory, "legacy.jsonl");
        var canonical = Path.Combine(directory, "suite.jsonl");
        static string Cell(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var text = "Number,Question,Category,Type,Input,Expected,Owner\n" +
            "42,First question,search,normal," + (json is null ? "" : Cell(json)) + "," + Cell("\"NOT_TARGET_INPUT\"") + ",team\n" +
            "7,Second question,search,edge," + Cell("{\"original\":7}") + ",null,other";
        await File.WriteAllTextAsync(csv, text);
        var oldLlm = EvaluationEntry.FromText(DateTimeOffset.UtcNow, 42, "Old question", "old", "old",
            JudgeType.LLM, "OLD_RESPONSE", EvaluationRating.Bad, EvaluationRating.Good, "OLD_ANNOTATION",
            JsonSerializer.SerializeToElement(new { OldContext = true }));
        await File.WriteAllTextAsync(canonical, EvaluationJsonl.SerializeFile([oldLlm]));
        var backend = new Backend();
        using var output = new StringWriter();
        var exitCode = await Evaluator.ExecuteAsync(Args(csv, legacy, canonical), EnvironmentValue, output, (_, _) => backend);
        Assert.True(exitCode == 0, $"Expected exit 0, got {exitCode}. Synthetic evaluator output: {output}");
        Assert.Equal(2, backend.Calls);
        Assert.Equal(text, await File.ReadAllTextAsync(csv));
        var entries = (await new EvaluationFileStore(canonical).ReadAsync()).Entries;
        var definitions = EvaluationScenarioCsv.Read(new StringReader(text));
        foreach (var definition in definitions)
        {
            var human = Assert.Single(entries, e => e.Number == definition.Number && e.JudgeType == JudgeType.Human);
            Assert.Equal(JsonSerializer.Serialize(definition.Input), JsonSerializer.Serialize(human.Input));
            Assert.Equal(definition.Input?.ValueKind ?? JsonValueKind.Null, human.Input?.ValueKind ?? JsonValueKind.Null);
            Assert.Equal((definition.Question, definition.Category, definition.ScenarioType),
                (human.Question, human.Category, human.ScenarioType));
            Assert.Equal("ONE_CAPTURED_ANSWER", human.Response.GetProperty("Content").GetString());
            Assert.Null(human.Rating);
            Assert.Null(human.Correction);
            Assert.Equal("", human.Explanation);
        }
        Assert.Equal(EvaluationJsonl.Serialize(oldLlm), EvaluationJsonl.Serialize(Assert.Single(entries, e => e.JudgeType == JudgeType.LLM)));
        var legacyRows = (await File.ReadAllLinesAsync(legacy))
            .Select(line => JsonSerializer.Deserialize<ScenarioOutcome>(line, EvaluationRunner.Json)!).ToArray();
        Assert.Equal(new[] { 1, 2 }, legacyRows.Select(e => e.Scenario.Ordinal));
        Assert.All(legacyRows, row => Assert.Equal("ONE_CAPTURED_ANSWER", row.Response!.Content));
    }

    /// <summary>Checks legacy whole-row quotation is accepted and missing source context stays null through judgment.</summary>
    [Fact]
    public async Task Whole_row_quoted_legacy_export_and_judge_leave_missing_input_null()
    {
        var directory = DirectoryPath();
        var csv = Path.Combine(directory, "input.csv");
        var legacy = Path.Combine(directory, "legacy.jsonl");
        var canonical = Path.Combine(directory, "suite.jsonl");
        await File.WriteAllTextAsync(csv, "\"Number,Question,Category,Type\"\n\"42,First question,search,normal\"");
        var backend = new Backend();
        using var output = new StringWriter();
        Assert.Equal(0, await Evaluator.ExecuteAsync(Args(csv, legacy, canonical), EnvironmentValue, output, (_, _) => backend));
        var result = await SearchComparisonRunner.RunAsync(canonical, (input, _) =>
        {
            Assert.Equal(JsonValueKind.Null, input.Payload.GetProperty("Input").ValueKind);
            return Task.FromResult(new ComparisonJudgment(EvaluationRating.Good, "Grounded"));
        });
        Assert.Equal((1, 1, 0), (backend.Calls, result.Published, result.Failures.Count));
        var entries = (await new EvaluationFileStore(canonical).ReadAsync()).Entries;
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal("null", e.Input?.GetRawText() ?? "null"));
    }

    /// <summary>Requires invalid definitions, colliding paths, and corrupt output to fail before external setup.</summary>
    [Theory]
    [InlineData("number,question,category,type\n42,First question,s,n\n42,Second question,s,n", "valid")]
    [InlineData("number,question,category,type\n,First question,s,n", "valid")]
    [InlineData("question,category,type\nFirst question,s,n", "valid")]
    [InlineData("number,question,category,type\n42,First question,s,n", "legacy")]
    [InlineData("number,question,category,type\n42,First question,s,n", "input")]
    [InlineData("number,question,category,type\n42,First question,s,n", "lock-input")]
    [InlineData("number,question,category,type\n42,First question,s,n", "invalid-snapshot")]
    public async Task Invalid_definition_collision_or_snapshot_fails_before_environment_and_backend(string text, string mode)
    {
        var directory = DirectoryPath();
        var csv = Path.Combine(directory, mode == "lock-input" ? "suite.jsonl.lock" : "input.csv");
        var legacy = Path.Combine(directory, "legacy.jsonl");
        var canonical = mode == "legacy" ? legacy : mode == "input" ? csv : Path.Combine(directory, "suite.jsonl");
        await File.WriteAllTextAsync(csv, text);
        if (mode == "invalid-snapshot") await File.WriteAllTextAsync(canonical, "not canonical JSONL");
        var environments = 0;
        var backends = 0;
        using var output = new StringWriter();
        Assert.Equal(1, await Evaluator.ExecuteAsync(Args(csv, legacy, canonical), _ => { environments++; return null; }, output,
            (_, _) => { backends++; return new Backend(); }));
        Assert.Equal(0, environments); Assert.Equal(0, backends);
        Assert.False(File.Exists(legacy));
        Assert.Equal(text, await File.ReadAllTextAsync(csv));
    }

    /// <summary>Compares both parser views of the checked-in corpus without rewriting its bytes.</summary>
    [Fact]
    public void Common_input_accepts_the_unchanged_legacy_fifty_row_csv_and_cross_checks_metadata()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "evals", "search_facts_evaluation_scenarios.csv"))) root = root.Parent;
        Assert.NotNull(root);
        var path = Path.Combine(root.FullName, "evals", "search_facts_evaluation_scenarios.csv");
        var bytes = File.ReadAllBytes(path);
        var parsed = SearchComparisonExporter.ParseInput(bytes, path);
        Assert.Equal(50, parsed.Definitions.Count);
        Assert.Equal(parsed.Definitions.Select(e => e.Question), parsed.Input.Scenarios.Select(e => e.Question));
        Assert.Equal(Enumerable.Range(1, 50), parsed.Input.Scenarios.Select(e => e.Ordinal));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    /// <summary>Rejects inconsistent case identity before locking or reading the destination snapshot.</summary>
    [Fact]
    public async Task Metadata_mismatch_is_rejected_before_snapshot_read()
    {
        var directory = DirectoryPath();
        var parsed = SearchComparisonExporter.ParseInput(Encoding.UTF8.GetBytes("number,question,category,type\n42,First question,s,n"), Path.Combine(directory, "input.csv"));
        var mismatched = parsed.Definitions.Select(e => e with { Number = 7 }).ToArray();
        await Assert.ThrowsAsync<FormatException>(() => SearchComparisonExporter.PrepareAsync(Path.Combine(directory, "suite.jsonl"),
            parsed.Input, mismatched, Path.Combine(directory, "legacy.jsonl")));
        Assert.False(File.Exists(Path.Combine(directory, "suite.jsonl.lock")));
    }

    /// <summary>Distinguishes whole-batch aborts from individual failed cases while preserving existing LLM rows.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("interrupt")]
    [InlineData("version")]
    [InlineData("failure-gap")]
    [InlineData("reset")]
    public async Task Export_publication_preserves_previous_batch_on_abort_or_conflict_and_omits_failures(string mode)
    {
        var directory = DirectoryPath();
        var csv = Path.Combine(directory, "input.csv");
        var legacy = Path.Combine(directory, "legacy.jsonl");
        var canonical = Path.Combine(directory, "suite.jsonl");
        await File.WriteAllTextAsync(csv, "number,question,category,type\n42,First question,search,normal\n7,Second question,search,edge");
        await File.WriteAllTextAsync(canonical, EvaluationJsonl.SerializeFile([Entry(42, JudgeType.Human), Entry(42, JudgeType.LLM)]));
        var original = await File.ReadAllTextAsync(canonical);
        using var cancellation = new CancellationTokenSource();
        var backend = new Backend();
        string? external = null;
        backend.Answer = async (call, ct) =>
        {
            if (call == 2 && mode == "cancel") { cancellation.Cancel(); ct.ThrowIfCancellationRequested(); }
            if (call == 1 && mode == "interrupt") throw new UnauthorizedAccessException("PRIVATE");
            if (call == 1 && mode == "failure-gap") throw new InvalidOperationException("PRIVATE");
            // Simulate an intervening annotation edit with the real versioned store.
            if (call == 1 && mode == "version")
            {
                var store = new EvaluationFileStore(canonical);
                var snapshot = await store.ReadAsync(ct);
                await store.EditAnnotationAsync(new HumanRatingEdit(42, EvaluationRating.Good, "External annotation"), snapshot.Version, ct);
                external = await File.ReadAllTextAsync(canonical, ct);
            }
            return new("ONE_CAPTURED_ANSWER", [], [], Coverage);
        };
        using var output = new StringWriter();
        var exit = await Evaluator.ExecuteAsync(Args(csv, legacy, canonical), EnvironmentValue, output, (_, _) => backend, cancellation.Token);
        Assert.Equal(mode == "cancel" ? 130 : mode == "reset" ? 0 : 2, exit);
        if (mode is "cancel" or "interrupt" or "version")
            Assert.Equal(external ?? original, await File.ReadAllTextAsync(canonical));
        else
        {
            var entries = (await new EvaluationFileStore(canonical).ReadAsync()).Entries;
            var humans = entries.Where(e => e.JudgeType == JudgeType.Human).ToArray();
            Assert.Equal(mode == "failure-gap" ? new[] { 7 } : new[] { 7, 42 }, humans.Select(e => e.Number).Order());
            Assert.All(humans, e => { Assert.Null(e.Rating); Assert.Null(e.Correction); Assert.Equal("", e.Explanation); });
            Assert.Equal(EvaluationJsonl.Serialize(EntryWithOriginalDate(original, JudgeType.LLM)),
                EvaluationJsonl.Serialize(Assert.Single(entries, e => e.JudgeType == JudgeType.LLM)));
        }
        var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(EvaluationRunner.ManifestPath(legacy))).RootElement;
        Assert.Equal(mode is "cancel" or "interrupt" ? "Interrupted" : "Completed", manifest.GetProperty("status").GetString());
        Assert.DoesNotContain("PRIVATE", await File.ReadAllTextAsync(legacy));
        if (mode == "version") { Assert.Equal(2, backend.Calls); Assert.Contains("VersionConflict", output.ToString()); }
        if (mode == "cancel") Assert.Equal(1, manifest.GetProperty("cancelled").GetInt32());
    }

    /// <summary>Recovers the exact previous row for a comparison that includes its timestamp.</summary>
    private static EvaluationEntry EntryWithOriginalDate(string file, JudgeType role) =>
        EvaluationJsonl.DeserializeFile(file).Single(e => e.JudgeType == role);

    /// <summary>Marks evaluation metadata that must not enter a model request or sanitized diagnostic.</summary>
    private const string Sentinel = "ANNOTATION_MUST_NOT_LEAK";

    /// <summary>Builds an answer containing legitimate evidence alongside deliberately misplaced annotations.</summary>
    private static EvaluationEntry Human(int number, EvaluationRating? rating = null, bool camel = false)
    {
        var response = JsonSerializer.SerializeToElement(new
        {
            Content = "SAME_CAPTURED_ANSWER", Rating = Sentinel, Correction = Sentinel, Explanation = Sentinel,
            JudgeType = Sentinel, Category = Sentinel, ScenarioType = Sentinel,
            Facts = new[] { new { Claim = "SOURCE_CLAIM", ClarificationEvidence = "LEGITIMATE_CLARIFICATION", Rating = Sentinel,
                EntityKey = new { Explanation = Sentinel }, ExpectedAnswer = Sentinel } },
            Coverage = new { AcceptedValidFacts = 1, Warnings = new object[] { "Evidence bounded", new { Rating = Sentinel } }, Explanation = Sentinel },
            SourceContexts = new[] { new { Text = "SOURCE_CONTEXT", Annotation = Sentinel } },
            Research = new { Status = "Partial", Limits = new { MaxModelCalls = 1, Rating = Sentinel }, Explanation = Sentinel },
            UnknownEvidence = new { Rating = Sentinel }
        }, camel ? new JsonSerializerOptions(JsonSerializerDefaults.Web) : null);
        return new(DateTimeOffset.UtcNow, number, "What was captured?", Sentinel, Sentinel, rating, null, Sentinel, JudgeType.Human, response);
    }

    /// <summary>Judges human rows regardless of existing rating and verifies the new LLM rows preserve the complete responses.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Judge_uses_all_unrated_humans_without_annotation_leak_and_preserves_exact_response(bool camel)
    {
        var path = Path.Combine(DirectoryPath(), "suite.jsonl");
        var humans = new[] { Human(42, camel: camel), Human(7, EvaluationRating.Bad, camel) };
        await File.WriteAllTextAsync(path, EvaluationJsonl.SerializeFile([..humans, Entry(99, JudgeType.LLM)]));
        var calls = 0;
        var result = await SearchComparisonRunner.RunAsync(path, (input, _) =>
        {
            calls++;
            var json = input.Payload.GetRawText();
            Assert.DoesNotContain(Sentinel, json);
            foreach (var forbidden in new[] { "Rating", "Correction", "Explanation", "JudgeType", "Category", "ScenarioType", "Annotation", "ExpectedAnswer" })
                Assert.DoesNotContain(forbidden, json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("LEGITIMATE_CLARIFICATION", json); Assert.Contains("SOURCE_CONTEXT", json);
            return Task.FromResult(new ComparisonJudgment(calls == 1 ? EvaluationRating.Good : EvaluationRating.Bad, "Model rationale"));
        });
        Assert.Equal((2, 2, 2, 0), (calls, result.Attempted, result.Published, result.Failures.Count));
        var snapshot = await new EvaluationFileStore(path).ReadAsync();
        foreach (var human in humans)
        {
            var preserved = snapshot.Entries.Single(e => e.Number == human.Number && e.JudgeType == JudgeType.Human);
            Assert.Equal(EvaluationJsonl.Serialize(human), EvaluationJsonl.Serialize(preserved));
            var llm = snapshot.Entries.Single(e => e.Number == human.Number && e.JudgeType == JudgeType.LLM);
            Assert.Equal(human.Response.GetRawText(), llm.Response.GetRawText());
            Assert.Equal((human.Question, human.Category, human.ScenarioType), (llm.Question, llm.Category, llm.ScenarioType));
            Assert.Null(llm.Correction); Assert.Equal("Model rationale", llm.Explanation);
        }
        Assert.DoesNotContain(snapshot.Entries, e => e.Number == 99);
    }

    /// <summary>Reports failed cases as sanitized gaps, removing stale LLM judgments without rewriting the human row.</summary>
    [Theory]
    [InlineData("ResponseSchema")]
    [InlineData("ResponseRefused")]
    [InlineData("ResponseTruncated")]
    [InlineData("Timeout")]
    [InlineData("private-provider-error")]
    [InlineData("invalid-typed-result")]
    public async Task Failed_judge_rows_are_separate_sanitized_gaps_and_clear_old_llm_entries(string code)
    {
        var path = Path.Combine(DirectoryPath(), "suite.jsonl");
        var human = Human(42);
        await File.WriteAllTextAsync(path, EvaluationJsonl.SerializeFile([human, Entry(42, JudgeType.LLM)]));
        var result = await SearchComparisonRunner.RunAsync(path, (_, _) => code switch
        {
            "private-provider-error" => throw new InvalidOperationException(Sentinel),
            "invalid-typed-result" => Task.FromResult(new ComparisonJudgment((EvaluationRating)99, "")),
            _ => throw new ComparisonJudgeException(code)
        });
        Assert.Equal(0, result.Published); Assert.Equal(2, result.ExitCode);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(42, failure.Number);
        Assert.Equal(code == "private-provider-error" ? "ProviderFailure" : code == "invalid-typed-result" ? "ResponseSchema" : code, failure.ReasonCode);
        var remaining = Assert.Single((await new EvaluationFileStore(path).ReadAsync()).Entries);
        Assert.Equal(EvaluationJsonl.Serialize(human), EvaluationJsonl.Serialize(remaining));
        Assert.DoesNotContain(Sentinel, JsonSerializer.Serialize(result.Failures));
    }

    /// <summary>Requires cancellation or a concurrent edit to prevent publishing any replacement judgments.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Judge_cancellation_or_stale_version_aborts_whole_batch_without_retry(bool stale)
    {
        var path = Path.Combine(DirectoryPath(), "suite.jsonl");
        await File.WriteAllTextAsync(path, EvaluationJsonl.SerializeFile([Human(42), Human(7), Entry(42, JudgeType.LLM)]));
        var original = await File.ReadAllTextAsync(path);
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var attempt = SearchComparisonRunner.RunAsync(path, async (_, ct) =>
        {
            calls++;
            if (calls == 2)
            {
                if (stale)
                {
                    var store = new EvaluationFileStore(path);
                    var snapshot = await store.ReadAsync(ct);
                    await store.EditAnnotationAsync(new HumanRatingEdit(42, EvaluationRating.Good, "External edit"), snapshot.Version, ct);
                    original = await File.ReadAllTextAsync(path, ct);
                }
                else cancellation.Cancel();
            }
            return new ComparisonJudgment(EvaluationRating.Good, "Grounded");
        }, cancellation.Token);
        if (stale) await Assert.ThrowsAsync<EvaluationConcurrencyException>(() => attempt);
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt);
        Assert.Equal(2, calls); Assert.Equal(original, await File.ReadAllTextAsync(path));
    }

    /// <summary>Validates all persisted human answers before credentials are read or judgment can start.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"Content\":null}")]
    [InlineData("{\"Content\":\" \"}")]
    [InlineData("{\"Content\":\"one\",\"content\":\"two\"}")]
    public async Task Invalid_human_response_is_rejected_before_key_access(string response)
    {
        var path = Path.Combine(DirectoryPath(), "suite.jsonl");
        using var document = JsonDocument.Parse(response);
        var invalid = new EvaluationEntry(DateTimeOffset.UtcNow, 7, "Question", "search", "normal", null, null, "", JudgeType.Human, document.RootElement);
        await File.WriteAllTextAsync(path, EvaluationJsonl.SerializeFile([Human(42), invalid]));
        var original = await File.ReadAllTextAsync(path);
        var keys = 0;
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(2, await SearchJudgeConsole.RunAsync(["--comparison", path], output, error, () => { keys++; return null; }));
        Assert.Equal(0, keys); Assert.Equal(original, await File.ReadAllTextAsync(path));
    }

    /// <summary>Compares legacy and observed runs for the same persisted payload and one execution each.</summary>
    [Fact]
    public async Task Legacy_without_opt_in_and_observed_run_have_equivalent_payloads_and_single_execution()
    {
        var directory = DirectoryPath();
        var csv = Path.Combine(directory, "input.csv");
        var bytes = Encoding.UTF8.GetBytes("number,question,category,type,extra\n42,First question,search,normal,kept exactly");
        await File.WriteAllBytesAsync(csv, bytes);
        var input = ScenarioInput.Parse(bytes, csv);
        var response = new TimelineFactInformationResponse("SAME_INSTANCE", [], [], Coverage);
        var backend = new Backend { Answer = (_, _) => Task.FromResult(response) };
        var originalPath = Path.Combine(directory, "original.jsonl");
        var observedPath = Path.Combine(directory, "observed.jsonl");
        // A five-argument default-literal call remains source-compatible with the original overload.
        var original = await EvaluationRunner.RunAsync(input, Scope, originalPath, () => backend.CreateSession(null!), default);
        ScenarioOutcome? observed = null;
        var manifest = await EvaluationRunner.RunAsync(input, Scope, observedPath, () => backend.CreateSession(null!),
            CancellationToken.None, row => { Assert.Same(response, row.Response); observed = row; });
        Assert.Equal(2, backend.Calls); Assert.NotNull(observed);
        var first = JsonSerializer.Deserialize<ScenarioOutcome>(Assert.Single(await File.ReadAllLinesAsync(originalPath)), EvaluationRunner.Json)!;
        var second = JsonSerializer.Deserialize<ScenarioOutcome>(Assert.Single(await File.ReadAllLinesAsync(observedPath)), EvaluationRunner.Json)!;
        Assert.Equal(JsonSerializer.Serialize(first.Scenario), JsonSerializer.Serialize(second.Scenario));
        Assert.Equal(JsonSerializer.Serialize(first.Response), JsonSerializer.Serialize(second.Response));
        Assert.Equal(first.Messages, second.Messages); Assert.Equal(first.Cost, second.Cost); Assert.Equal(first.Error, second.Error);
        Assert.Equal((original.Status, original.Persisted, original.Returned, original.Failed, original.Cancelled),
            (manifest.Status, manifest.Persisted, manifest.Returned, manifest.Failed, manifest.Cancelled));
        // Missing Number remains valid on the legacy path, which does not create a comparison sidecar.
        await File.WriteAllTextAsync(csv, "question,type\nFirst question,normal");
        using var output = new StringWriter();
        var canonical = Path.Combine(directory, "unused.jsonl");
        var arguments = Args(csv, Path.Combine(directory, "legacy-cli.jsonl"), canonical)[..^2];
        Assert.Equal(0, await Evaluator.ExecuteAsync(arguments, EnvironmentValue, output, (_, _) => backend));
        Assert.False(File.Exists(canonical)); Assert.False(File.Exists(canonical + ".lock"));
    }

    /// <summary>Checks that a failed verdict cannot block a later case or remain as an old LLM row.</summary>
    [Fact]
    public async Task Whole_judge_attempt_continues_after_failure_and_publishes_only_successes()
    {
        var path = Path.Combine(DirectoryPath(), "suite.jsonl");
        await File.WriteAllTextAsync(path, EvaluationJsonl.SerializeFile([Human(42), Human(7), Entry(42, JudgeType.LLM)]));
        var calls = 0;
        var result = await SearchComparisonRunner.RunAsync(path, (_, _) => ++calls == 1
            ? throw new ComparisonJudgeException("ResponseRefused")
            : Task.FromResult(new ComparisonJudgment(EvaluationRating.Bad, "A material unsupported claim.")));
        Assert.Equal((2, 2, 1), (calls, result.Attempted, result.Published));
        Assert.Equal(new SearchComparisonFailure(42, "ResponseRefused"), Assert.Single(result.Failures));
        var llm = Assert.Single((await new EvaluationFileStore(path).ReadAsync()).Entries, e => e.JudgeType == JudgeType.LLM);
        Assert.Equal(7, llm.Number); Assert.Equal(EvaluationRating.Bad, llm.Rating);
        Assert.Equal("A material unsupported claim.", llm.Explanation);
    }

    /// <summary>Checks missing credentials produce a typed failure and count summary without leaving a verdict.</summary>
    [Fact]
    public async Task Cli_reports_typed_failure_gaps_separately_without_a_key_or_provider_call()
    {
        var path = Path.Combine(DirectoryPath(), "suite.jsonl");
        await File.WriteAllTextAsync(path, EvaluationJsonl.SerializeFile([Human(42), Entry(42, JudgeType.LLM)]));
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(2, await SearchJudgeConsole.RunAsync(["--comparison", path], output, error, () => null));
        Assert.Contains("Number=42, reasonCode=ProviderFailure", error.ToString());
        Assert.Contains("attempted=1, published=0, failed=1", output.ToString());
        Assert.Equal(JudgeType.Human, Assert.Single((await new EvaluationFileStore(path).ReadAsync()).Entries).JudgeType);
    }

    /// <summary>Requires both commands to describe comparison flags without consulting configuration.</summary>
    [Fact]
    public async Task Help_is_available_without_environment_access()
    {
        using var output = new StringWriter();
        Assert.Equal(0, await Evaluator.ExecuteAsync(["--help"], _ => throw new Exception(), output));
        Assert.Equal(0, await SearchJudgeConsole.RunAsync(["--help"], output, output, () => throw new Exception()));
        Assert.Contains("--comparison-output", output.ToString()); Assert.Contains("--comparison", output.ToString());
    }

    /// <summary>Checks canonical mode accepts a model override but rejects legacy dataset and report options.</summary>
    [Fact]
    public void Canonical_judge_mode_is_explicit_and_exclusive()
    {
        var command = SearchJudgeCommand.Parse(["--comparison", "suite.jsonl", "--model", "chosen-model"]);
        Assert.Equal("chosen-model", command.Model);
        foreach (var flag in new[] { "--input", "--labels", "--output", "--expected-sha256" })
            Assert.Throws<ArgumentException>(() => SearchJudgeCommand.Parse(["--comparison", "suite.jsonl", flag, "other"]));
    }
}
