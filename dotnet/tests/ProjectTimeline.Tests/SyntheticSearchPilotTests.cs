using System.Diagnostics;
using System.Security.Cryptography;
using ProjectTimeline.EvaluationAgents;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Pgvector;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Evaluation;
using ProjectTimeline.SearchFactsJudge;
using ProjectTimeline.Tests.AgentTests.Support;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Marks the synthetic pilot as skipped unless a dedicated pilot opt-in is present.</summary>
public sealed class SyntheticPilotFactAttribute : FactAttribute
{
    /// <summary>Checks discovery flags without loading configuration or credentials.</summary>
    public SyntheticPilotFactAttribute() => Skip = (Environment.GetEnvironmentVariable("SYNTHETIC_PILOT_RUN") == "1"
        || Environment.GetEnvironmentVariable("SYNTHETIC_PILOT_FAILED_RUN_V2") == "1")
        ? null
        : "Explicit synthetic pilot execution is disabled.";
}

/// <summary>Validates the synthetic retrieval corpus offline and provides a separately gated execution and reporting pilot.</summary>
[Collection(IsolatedAgentCollection.Name)]
public sealed class SyntheticSearchPilotTests
{
    /// <summary>Gets the explicitly configured root for the pilot corpus and report tree.</summary>
    private static string Root => Environment.GetEnvironmentVariable("SYNTHETIC_PILOT_ROOT")
        ?? throw new InvalidOperationException("SYNTHETIC_PILOT_ROOT is required.");

    /// <summary>Loads the pinned corpus bytes and checks that the ordered cases are all explicitly synthetic.</summary>
    private static IReadOnlyList<EvaluationScenario> Scenarios()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Root, "evals", "search_facts_synthetic_scenarios.csv"));
        Assert.Equal("907DC15BB6BC87A8DAE43F5C0100691638D2860F757955D8580B2673FBE96342", Convert.ToHexString(SHA256.HashData(bytes)));
        var rows = EvaluationScenarioCsv.Read(new StringReader(new System.Text.UTF8Encoding(false, true).GetString(bytes)));
        Assert.Equal(Enumerable.Range(1, 8), rows.Select(x => x.Number));
        Assert.All(rows, row => Assert.True(row.Input!.Value.GetProperty("synthetic").GetBoolean()));
        return rows;
    }

    /// <summary>Checks stored fixture behavior with no dependency on paid opt-in or credential sources.</summary>
    [Fact]
    public async Task OfflineFixturePreflight()
    {
        // Ordinary suite runs can locate the corpus without a paid gate or credential lookup.
        if (Environment.GetEnvironmentVariable("SYNTHETIC_PILOT_ROOT") is null)
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "evals", "search_facts_synthetic_scenarios.csv")))
                directory = directory.Parent;
            Assert.NotNull(directory);
            await CheckFixtures(EvaluationScenarioCsv.ReadFile(Path.Combine(directory.FullName, "evals", "search_facts_synthetic_scenarios.csv")));
        }
        else await CheckFixtures(Scenarios());
    }

    /// <summary>Checks effective evidence, exclusion controls, lexical fallback, and read-only retrieval for all scenarios.</summary>
    private static async Task CheckFixtures(IReadOnlyList<EvaluationScenario> rows)
    {
        Assert.Equal(Enumerable.Range(1, 8), rows.Select(x => x.Number));
        foreach (var row in rows)
        {
            await using var fixture = await Fixture.Create(row);
            await fixture.Check(row);
            var vectors = new FixtureEmbeddings(row.Number == 8);
            var before = await fixture.Snapshot();
            var result = await new TimelineFactInformationSearch(fixture.Db,
                new(fixture.Project.Id, fixture.Timeline.Id), fixture.Actor.Id, false)
                .SearchHybridAsync(row.Question, vectors);
            Assert.Equal(before, await fixture.Snapshot());

            if (row.Number is 5 or 6)
            {
                Assert.Empty(result.Facts);
                Assert.Equal(0, vectors.Calls);
            }
            else
                Assert.NotEmpty(result.Facts);

            if (row.Number == 8)
            {
                Assert.Contains(result.Coverage.Warnings, x => x.Contains("lexical fallback", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(result.Coverage.Warnings, x => x.Contains("SYNTHETIC_FAILURE"));
            }
        }
    }

    /// <summary>Rejects paths with an existing reparse point at any level before writing pilot artifacts.</summary>
    private static void RejectLinks(string path)
    {
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if (Path.Exists(current))
                Assert.False((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0, "Linked output path.");
    }

    /// <summary>Reserves a single run, reports only its captured evidence to the judge, and leaves human annotations unset.</summary>
    [SyntheticPilotFact]
    public async Task ExecuteOnceAndLeaveHumanRatingsUnset()
    {
        Assert.True(Environment.GetEnvironmentVariable("SYNTHETIC_PILOT_RUN") == "1"
            || (Environment.GetEnvironmentVariable("SYNTHETIC_PILOT_FAILED_RUN_V2") == "1"
                && Environment.GetEnvironmentVariable("SYNTHETIC_PILOT_FAILED_ONLY") == "1"));
        Assert.Equal("true", Environment.GetEnvironmentVariable("OTEL_SDK_DISABLED"));
        Assert.Equal("0", Environment.GetEnvironmentVariable("PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS"));
        var rows = Scenarios();
        await CheckFixtures(rows); // No credential resolution or paid work until every fixture passes.
        if (Environment.GetEnvironmentVariable("SYNTHETIC_PILOT_FAILED_ONLY") == "1")
            rows = rows.Where(x => x.Number is 1 or 2 or 3 or 4 or 7 or 8).ToArray();
        var runId = Environment.GetEnvironmentVariable("SYNTHETIC_PILOT_ID") ?? throw new InvalidOperationException("Run ID required.");
        Assert.Matches("^[a-zA-Z0-9_-]+$", runId);
        var parent = Path.GetFullPath(Path.Combine(Root, "evals", "runs", "synthetic-search-pilot"));
        RejectLinks(parent);
        Directory.CreateDirectory(parent);
        RejectLinks(parent);
        // Persistent exclusive reservation: even a failed launch cannot reuse this run ID.
        using var reservation = new FileStream(Path.Combine(parent, runId + ".reserved"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var output = Path.Combine(parent, runId);
        RejectLinks(output);
        Assert.False(Directory.Exists(output), "Run already exists; no automatic rerun.");
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "started.json"), JsonSerializer.Serialize(new
        {
            started = DateTimeOffset.UtcNow, scenarioCount = rows.Count, scenarioNumbers = rows.Select(x => x.Number), searchModel = AgentModelPolicy.ChatModel, judgeModel = StructuredComparisonJudge.DefaultModel,
            storage = "Isolated EF InMemory", embeddings = "Synthetic fixture seam; no embedding API calls",
            source = "Current working tree, including existing local changes", sdkRetries = 0,
            maxSearchOperations = rows.Count, maxModelAdmissionsPerOperation = 20, maxJudgeOperations = rows.Count
        }));
        // The dedicated gate above is checked at execution time; do not enable other live tests.
        var key = LiveModelCredentials.ResolveForLiveExecution("1");
        using var chat = new CustomOpenAIClient(key, null, isolateHarnessFacilities: true,
            telemetryOptions: new(CaptureAgentContent: false)).GetChatClient(AgentModelPolicy.ChatModel);
        var path = Path.Combine(output, "comparison.jsonl");
        var store = new EvaluationFileStore(path);
        var version = (await store.ReadAsync()).Version;
        var entries = new List<EvaluationEntry>();
        var statuses = new List<object>();
        var failures = 0;
        var searchOperations = 0;
        foreach (var row in rows)
        {
            var watch = Stopwatch.StartNew();
            var stage = "setup";
            try
            {
                await using var fixture = await Fixture.Create(row);
                await fixture.Check(row);
                var before = await fixture.Snapshot();
                var vectors = new FixtureEmbeddings(row.Number == 8);
                stage = "search";
                var agent = new SearchEntriesAgent(fixture.Db, new(fixture.Project.Id, fixture.Timeline.Id),
                    fixture.Actor.Id, false, chatClient: chat, embeddingClient: vectors,
                    telemetryOptions: new(CaptureAgentContent: false));
                searchOperations++;
                var response = await agent.RunConversationAsync(row.Question, row.Input!.Value.GetProperty("history"));
                stage = "capture";
                Assert.Equal(before, await fixture.Snapshot());
                var expected = row.Expected!.Value;
                var required = expected.GetProperty("requiredFactIds").EnumerateArray().Select(x => fixture.Map[x.GetString()!]).ToArray();
                var forbidden = expected.GetProperty("forbiddenFactIds").EnumerateArray().Select(x => fixture.Map[x.GetString()!]).ToArray();
                var cited = response.Citations.Select(x => x.FactId).ToHashSet();
                var serializedResponse = JsonSerializer.Serialize(response);
                var diagnostics = new
                {
                    requiredCitationsPresent = required.All(cited.Contains),
                    forbiddenCitationsAbsent = forbidden.All(x => !cited.Contains(x)),
                    excludedFactsAbsent = row.Number is not (5 or 6) || response.Facts.All(x => !forbidden.Contains(x.Id)),
                    foreignResponseAbsent = row.Number != 6 || (!serializedResponse.Contains("Niko") && forbidden.All(x => !serializedResponse.Contains(x.ToString()))),
                    fallbackWarningPresent = row.Number != 8 || response.Coverage.Warnings.Any(x => x.Contains("lexical fallback", StringComparison.OrdinalIgnoreCase)),
                    safeProviderDiagnostics = !serializedResponse.Contains("SYNTHETIC_FAILURE")
                };
                // Keep fixture and oracle data LOCAL, separate from the judge's evidence-only input.
                await File.WriteAllTextAsync(Path.Combine(output, $"case-{row.Number}-fixture.json"), JsonSerializer.Serialize(new
                    { fixture = row.Input, row.Expected, fixtureIdMap = fixture.Map, diagnostics }));
                var human = EvaluationEntry.FromResponse(DateTimeOffset.UtcNow, row.Number, row.Question,
                    row.Category, row.ScenarioType, JudgeType.Human, response);
                SearchComparisonInput.FromHuman(human);
                var candidate = entries.Append(human).ToArray();
                version = (await store.ReplaceJudgeEntriesAsync(JudgeType.Human, candidate, version)).Version;
                entries.Add(human); // Count only persisted, unchanged-state captures.
                statuses.Add(new { row.Number, outcome = "Completed", elapsedMilliseconds = watch.ElapsedMilliseconds,
                    embeddingCalls = vectors.Calls, research = response.Research, diagnostics });
            }
            catch (Exception error)
            {
                failures++;
                statuses.Add(new { row.Number, outcome = "Not evaluated", stage, diagnostic = SafeDiagnostic(error),
                    elapsedMilliseconds = watch.ElapsedMilliseconds });
            }
            await File.WriteAllTextAsync(Path.Combine(output, "search-status.json"), JsonSerializer.Serialize(statuses));
        }
        // Pin our captured rows and version, never reopen a possibly expanded set before billing.
        Assert.InRange(entries.Count, 0, rows.Count);
        var cases = entries.Select(x => new SearchComparisonCase(x, SearchComparisonInput.FromHuman(x))).ToArray();
        var batch = new SearchComparisonBatch(path, version, Array.AsReadOnly(cases));
        using var judge = StructuredComparisonJudge.CreateOpenAI(key, SearchComparisonInput.Instructions);
        var judgeOutcomes = new List<object>();
        var judgeAttempts = 0;
        SearchComparisonResult? judged = null;
        string? publicationFailure = null;
        try
        {
            judged = await SearchComparisonRunner.RunAsync(batch, async (input, ct) =>
            {
                var number = cases[judgeAttempts++].Human.Number;
                try
                {
                    var result = await judge.JudgeAsync(input.Payload, ct);
                    judgeOutcomes.Add(new { number, outcome = "Completed", result });
                    return result;
                }
                catch (Exception error)
                {
                    judgeOutcomes.Add(new { number, outcome = "Not evaluated", errorType = error.GetType().Name });
                    throw;
                }
                finally
                {
                    await File.WriteAllTextAsync(Path.Combine(output, "judge-attempts.json"), JsonSerializer.Serialize(judgeOutcomes));
                }
            });
        }
        catch (Exception error)
        {
            publicationFailure = error.GetType().Name;
        }
        await File.WriteAllTextAsync(Path.Combine(output, "judge-status.json"), JsonSerializer.Serialize(new { judged, publicationFailure }));
        var final = await store.ReadAsync();
        Assert.All(final.Entries.Where(x => x.JudgeType == JudgeType.Human), x =>
        {
            Assert.Null(x.Rating);
            Assert.Null(x.Correction);
            Assert.Equal("", x.Explanation);
        });
        await File.WriteAllTextAsync(Path.Combine(output, "completed.json"), JsonSerializer.Serialize(new
        {
            plannedScenarios = rows.Count, searchOperations, searchCompleted = entries.Count, searchFailed = failures,
            judgeAttempts, judgeFailed = judged?.Failures.Count, publicationFailure,
            humanUnrated = final.Entries.Count(x => x.JudgeType == JudgeType.Human),
            llmRated = final.Entries.Count(x => x.JudgeType == JudgeType.LLM)
        }));
        Assert.Equal(0, failures);
        Assert.Equal(rows.Count, entries.Count);
        Assert.Null(publicationFailure);
        Assert.NotNull(judged);
        Assert.Equal(0, judged.ExitCode);
    }

    /// <summary>Projects failure chains into type names, status, and fixed flags without serializing error text.</summary>
    private static object SafeDiagnostic(Exception error)
    {
        var chain = new List<object>();
        for (var current = error; current is not null; current = current.InnerException)
            chain.Add(new
            {
                type = current.GetType().Name,
                httpStatus = current is System.ClientModel.ClientResultException response ? (int?)response.Status : null,
                // Fixed flags only, never provider messages, request bodies or arbitrary error strings.
                invalidSchema = current.Message.Contains("Invalid schema", StringComparison.OrdinalIgnoreCase),
                mentionsUuid = current.Message.Contains("uuid", StringComparison.OrdinalIgnoreCase),
                mentionsFormat = current.Message.Contains("format", StringComparison.OrdinalIgnoreCase),
                mentionsRequired = current.Message.Contains("required", StringComparison.OrdinalIgnoreCase),
                mentionsAdditionalProperties = current.Message.Contains("additionalProperties", StringComparison.OrdinalIgnoreCase)
            });
        return new { stage = TimelineFactFailureContext.Stage(error)?.ToString(),
            synthesisReason = (error as TimelineFactInformationSynthesisException)?.Reason?.ToString(), chain };
    }

    /// <summary>Checks that nested provider text is removed while recognized schema flags remain.</summary>
    [Fact]
    public void DiagnosticsDoNotPersistProviderMessages()
    {
        var text = JsonSerializer.Serialize(SafeDiagnostic(new InvalidOperationException(
            "PRIVATE_SENTINEL", new InvalidOperationException("Invalid schema: format uuid PRIVATE_SENTINEL"))));
        Assert.DoesNotContain("PRIVATE_SENTINEL", text);
        using var parsed = JsonDocument.Parse(text);
        Assert.True(parsed.RootElement.GetProperty("chain")[1].GetProperty("invalidSchema").GetBoolean());
        Assert.True(parsed.RootElement.GetProperty("chain")[1].GetProperty("mentionsUuid").GetBoolean());
    }

    /// <summary>Uses real SDK parsing to distinguish opaque metadata from an inadmissible reasoning output shape.</summary>
    [Theory]
    [InlineData(false, "minimal")]
    [InlineData(true, "minimal")]
    [InlineData(true, "metadata")]
    [InlineData(true, "annotations")]
    [InlineData(true, "reasoning")]
    [InlineData(true, "tool-extra")]
    public async Task OfflineSdkSearchProbe(bool toolTurn, string variant)
    {
        var row = Scenarios()[0];
        await using var fixture = await Fixture.Create(row);
        using var handler = new OfflineSearchTransport(toolTurn, fixture.Map.Values.Single(), variant);
        using var http = new HttpClient(handler);
        using var chat = new CustomOpenAIClient("fake-offline-credential", http, isolateHarnessFacilities: true,
            telemetryOptions: new(CaptureAgentContent: false)).GetChatClient(AgentModelPolicy.ChatModel);
        var agent = new SearchEntriesAgent(fixture.Db, new(fixture.Project.Id, fixture.Timeline.Id),
            fixture.Actor.Id, false, chatClient: chat, embeddingClient: new FixtureEmbeddings(false),
            telemetryOptions: new(CaptureAgentContent: false));
        var error = await Record.ExceptionAsync(() => agent.RunConversationAsync(row.Question, row.Input!.Value.GetProperty("history")));
        if (variant == "reasoning")
        {
            // Reasoning content changes the admitted response shape, unlike opaque SDK metadata.
            var synthesis = Assert.IsType<TimelineFactInformationSynthesisException>(error);
            Assert.IsType<TimelineFactProviderException>(synthesis.InnerException);
            Assert.Equal(1, handler.Calls);
            return;
        }
        var chain = new List<string>();
        for (var inner = error; inner is not null; inner = inner.InnerException) chain.Add(inner.GetType().Name + (inner is AgentInputBudgetException budget ? ":" + budget.Reason : ""));
        Assert.True(error is null, $"HTTPCalls={handler.Calls}; Stage={ (error is null ? null : TimelineFactFailureContext.Stage(error)) }; Reason={(error as TimelineFactInformationSynthesisException)?.Reason}; Types={string.Join(" -> ", chain)}");
        Assert.Equal(toolTurn ? 2 : 1, handler.Calls);
        var schema = handler.Request.GetProperty("response_format").GetProperty("json_schema");
        Assert.True(schema.GetProperty("strict").GetBoolean());
        Assert.False(schema.GetProperty("schema").GetProperty("additionalProperties").GetBoolean());
    }

    /// <summary>Serves a synthetic tool turn or final result without contacting the SDK's external endpoint.</summary>
    /// <param name="toolTurn">Whether to return retrieval before the final answer.</param>
    /// <param name="factId">Fixture fact the tool-backed reply cites.</param>
    /// <param name="variant">Optional wire extension applied to the tool response.</param>
    private sealed class OfflineSearchTransport(bool toolTurn, Guid factId, string variant) : HttpMessageHandler
    {
        /// <summary>Gets the number of requests observed by the fake transport.</summary>
        public int Calls { get; private set; }

        /// <summary>Gets the latest request body detached from its parser.</summary>
        public JsonElement Request { get; private set; }

        /// <summary>Records the outgoing schema and returns a provider-shaped response for the selected variant.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Request = document.RootElement.Clone();
            if (toolTurn && Calls == 1)
            {
                var payload = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new
                    {
                        id = "offline-search-tool", model = "gpt-4o-mini", created = 0,
                        choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new
                        {
                            role = "assistant", content = (string?)null,
                            tool_calls = new[] { new { id = "call_pilot", type = "function", function = new
                            { name = "search_accepted_facts", arguments = "{\"query\":\"Orion\",\"limit\":10}" } } }
                        } } }
                    }))!;
                var message = payload["choices"]![0]!["message"]!;
                if (variant == "metadata")
                {
                    payload["object"] = "chat.completion";
                    payload["system_fingerprint"] = "fp_synthetic";
                    payload["service_tier"] = "default";
                    payload["usage"] = System.Text.Json.Nodes.JsonNode.Parse(
                        """{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15,"prompt_tokens_details":{"cached_tokens":0},"completion_tokens_details":{"reasoning_tokens":0}}""");
                }
                if (variant == "annotations") message["annotations"] = new System.Text.Json.Nodes.JsonArray();
                if (variant == "reasoning") message["reasoning_content"] = "synthetic";
                if (variant == "tool-extra") message["tool_calls"]![0]!["extra_synthetic"] = "x";
                return new(System.Net.HttpStatusCode.OK)
                { Content = new StringContent(payload.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
            }
            return new(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    id = "offline-search-pilot", model = "gpt-4o-mini", created = 0,
                    choices = new[] { new { index = 0, finish_reason = "stop", message = new
                    {
                        role = "assistant", content = JsonSerializer.Serialize(new
                        {
                            decision = toolTurn ? "Answer" : "Refuse",
                            content = toolTurn ? "Mira is responsible for the Orion release." : null,
                            citedFactIds = toolTurn ? new[] { factId.ToString() } : Array.Empty<string>(),
                            citedContextEvidenceIds = Array.Empty<string>(), refusalReason = toolTurn ? null : "OutOfScope"
                        })
                    } } }
                }), System.Text.Encoding.UTF8, "application/json")
            };
        }
    }

    /// <summary>Supplies a deterministic vector or failure without performing external embedding work.</summary>
    /// <param name="fail">Whether the search must fall back to lexical retrieval.</param>
    private sealed class FixtureEmbeddings(bool fail) : ICustomEmbeddingClient
    {
        /// <summary>Gets the number of embedding requests not canceled at entry.</summary>
        public int Calls { get; private set; }

        /// <summary>Checks cancellation before returning the fixed vector or the synthetic provider error.</summary>
        public Task<float[]> EmbedAsync(string input, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            return fail ? Task.FromException<float[]>(new TimelineFactProviderException("SYNTHETIC_FAILURE"))
                : Task.FromResult(Vector());
        }
    }

    /// <summary>Creates a fresh unit vector of the expected embedding dimension.</summary>
    private static float[] Vector()
    {
        var vector = new float[1536];
        vector[0] = 1;
        return vector;
    }

    /// <summary>Seeds one isolated in-memory project and controlled evidence for a corpus case.</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string name = Guid.NewGuid().ToString();
        private readonly InMemoryDatabaseRoot root = new();

        /// <summary>Gets the context used by the public retrieval and evidence queries.</summary>
        public ProjectTimelineDbContext Db { get; }

        /// <summary>Gets the synthetic owner used by the fixture's scoped operations.</summary>
        public User Actor { get; } = new() { Email = "pilot@example.test", DisplayName = "Synthetic", PasswordHash = "fixture-only" };

        /// <summary>Gets the project selected for the search operation.</summary>
        public Project Project { get; } = new() { Code = "ORBIT", Name = "Synthetic Orbit" };

        /// <summary>Gets the selected timeline used to identify in-scope evidence.</summary>
        public Timeline Timeline { get; } = new() { Code = "MAIN", Name = "Synthetic Main" };

        /// <summary>Gets the mapping from corpus IDs to stored fact IDs.</summary>
        public Dictionary<string, Guid> Map { get; } = new();

        /// <summary>Creates an isolated store using the test vector mapping.</summary>
        private Fixture() => Db = new(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(name, root)
            .ReplaceService<IModelCustomizer, TimelineFactHybridSearchTests.VectorModelCustomizer>().Options);

        /// <summary>Opens a second context to seed deliberate negative states and vectors in the same fixture.</summary>
        private DbContext Raw() => new(new DbContextOptionsBuilder().UseInMemoryDatabase(name, root).UseModel(Db.Model).Options);

        /// <summary>Uses the real accept service for provenance before arranging per-case status and scope controls.</summary>
        public static async Task<Fixture> Create(EvaluationScenario row)
        {
            var f = new Fixture();
            var role = new UserRole { RoleName = "User" };
            f.Actor.UserRole = role;
            f.Actor.IDUserRole = role.Id;
            f.Project.OwnerId = f.Actor.Id;
            f.Timeline.ProjectId = f.Project.Id;
            f.Db.AddRange(role, f.Actor, f.Project, f.Timeline);
            await f.Db.SaveChangesAsync();
            foreach (var source in row.Input!.Value.GetProperty("facts").EnumerateArray())
            {
                var timeline = f.Timeline;
                if (source.GetProperty("project").GetString() != "ORBIT")
                {
                    var other = new Project { Code = "OTHER", Name = "Foreign synthetic", OwnerId = f.Actor.Id };
                    timeline = new Timeline { ProjectId = other.Id, Code = "MAIN", Name = "Foreign main" };
                    f.Db.AddRange(other, timeline); await f.Db.SaveChangesAsync();
                }
                var claim = source.GetProperty("claim").GetString()!;
                var entry = new TimelineEntry { TimelineId = timeline.Id, AuthorId = f.Actor.Id,
                    EntryNumber = f.Map.Count + 1, Title = "Orion release", Content = source.GetProperty("sourceText").GetString()! };
                f.Db.Add(entry); await f.Db.SaveChangesAsync();
                var scope = new TimelineFactScope(timeline.ProjectId, timeline.Id, entry.Id);
                var revision = await f.Db.Timelines.Where(x => x.Id == timeline.Id).Select(x => x.FactRevision).SingleAsync();
                var service = new TimelineFactService(f.Db);
                var proposal = await service.PrepareAsync(scope, f.Actor.Id, false, revision,
                    new([new(claim, "orion-release", "Release", claim)], [], []));
                await service.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
                var fact = await f.Db.TimelineFacts.SingleAsync(x => x.CreationReviewId == proposal.Id);
                f.Map.Add(source.GetProperty("id").GetString()!, fact.Id);
                // Only this disposable InMemory store: intentional negative fixtures and synthetic vectors.
                await using var raw = f.Raw();
                var stored = await raw.Set<TimelineFact>().SingleAsync(x => x.Id == fact.Id);
                stored.Status = source.GetProperty("status").GetString()!;
                stored.Valid = source.GetProperty("valid").GetBoolean();
                stored.Embedding = new Vector(Vector());
                await raw.SaveChangesAsync();
            }
            f.Db.ChangeTracker.Clear();
            return f;
        }

        /// <summary>Compares the effective query with corpus facts that are accepted, valid, and in the selected project.</summary>
        public async Task Check(EvaluationScenario row)
        {
            var effective = await TimelineFactEvidence.Effective(Db, Timeline.Id).Select(x => x.Id).ToArrayAsync();
            var expected = row.Input!.Value.GetProperty("facts").EnumerateArray()
                .Where(x => x.GetProperty("project").GetString() == "ORBIT"
                    && x.GetProperty("status").GetString() == "Accepted" && x.GetProperty("valid").GetBoolean())
                .Select(x => Map[x.GetProperty("id").GetString()!]).Order().ToArray();
            Assert.Equal(expected, effective.Order().ToArray());
        }

        /// <summary>Serializes stable, untracked row projections so each search can be checked for writes.</summary>
        public async Task<string> Snapshot() => JsonSerializer.Serialize(new
        {
            facts = (await Db.TimelineFacts.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.EntryId, x.Claim, x.Status, x.Valid, x.Version, x.CreationReviewId,
                    x.AdditionId, x.SourceFingerprint, x.SourceQuote, vector = x.Embedding!.ToArray() }),
            entries = (await Db.TimelineEntries.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.TimelineId, x.AuthorId, x.EntryNumber, x.Title, x.Content }),
            projects = (await Db.Projects.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.OwnerId, x.Code }),
            timelines = (await Db.Timelines.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.ProjectId, x.FactRevision }),
            users = (await Db.Users.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.IsActive, x.IDUserRole }),
            proposals = (await Db.TimelineFactProposals.AsNoTracking().ToArrayAsync()).OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.EntryId, x.Status, x.SourceFingerprint })
        });

        /// <summary>Releases the fixture's in-memory context.</summary>
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }
}
