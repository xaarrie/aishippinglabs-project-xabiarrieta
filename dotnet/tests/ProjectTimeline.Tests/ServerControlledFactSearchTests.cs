using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.SearchFactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises the real scoped search loop and its admission, refusal, and accounting boundaries through an offline transport.</summary>
public sealed class ServerControlledFactSearchTests
{
    /// <summary>Instructs the transport to return a genuine search tool-call envelope.</summary>
    private const string SearchPlan = "CALL_SEARCH_ALICE";

    /// <summary>Pins the inferred SDK request as a comparison point for the application's explicit strict contract.</summary>
    [Fact]
    public async Task Characterize_existing_inferred_Search_SDK_wire_before_explicit_contract()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((_, _) => "{}");
        // Pin the pre-change production inferred overload, not the new explicit options.
        using var tools = await TimelineFactInformationTools.CreateAsync(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false);
        var legacy = new LocalCustomHarnessAgent(new CustomOpenAIClient("offline-synthetic-key", new HttpClient(transport), true));
        legacy.Init("timelineFactInformation", "gpt-4o-mini", "Read-only research", tools.Functions.Cast<AITool>().ToList());
        using var budget = AgentExecutionBudget.Start(new(20, 1500, TimeSpan.FromSeconds(60)));
        await Record.ExceptionAsync(() => legacy.RunAsync<TimelineFactInformationResult>("alice", CancellationToken.None));
        var request = Assert.Single(transport.Requests);
        Assert.Equal("gpt-4o-mini", request.GetProperty("model").GetString());
        Assert.Equal(1500, request.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal("json_schema", request.GetProperty("response_format").GetProperty("type").GetString());
        Assert.False(request.GetProperty("response_format").GetProperty("json_schema").TryGetProperty("strict", out _));
        Assert.Equal(2, request.GetProperty("tools").GetArrayLength());
    }

    /// <summary>Checks that one tool call yields scoped evidence while the model-call budget governs final citations.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(20)]
    public async Task SDK_loop_retrieves_only_through_server_scoped_search_tool(int modelCalls)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((turn, request) =>
        {
            Assert.Equal("search_accepted_facts", Assert.Single(request.GetProperty("tools").EnumerateArray())
                .GetProperty("function").GetProperty("name").GetString());
            return turn == 1 ? SearchPlan : JsonSerializer.Serialize(new
            { content = "Alice owns delivery.", citedFactIds = new[] { fact.Id }, citedContextEvidenceIds = Array.Empty<Guid>() });
        });
        var response = await Agent(f, transport, new(maxModelCalls: modelCalls)).RunAsync("alice");
        Assert.Equal(modelCalls == 1 ? "Partial" : "Complete", response.Research!.Status);
        Assert.Equal(modelCalls == 1 ? "ProviderCallLimit" : null, response.Research.StopReason);
        Assert.Equal(1, response.Research.ToolCalls);
        Assert.Equal(Math.Min(modelCalls, 2), response.Research.ModelCalls);
        Assert.Single(response.Facts);
        Assert.Empty(response.SourceContexts);
        Assert.Equal(modelCalls == 1 ? 0 : 1, response.Citations.Count);
    }

    /// <summary>Requires typed refusal to return server-owned text without retrieval or citation output.</summary>
    [Theory]
    [InlineData("OutOfScope")]
    [InlineData("UnsafeRequest")]
    public async Task Typed_refusal_is_server_owned_and_has_no_evidence(string reason)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((_, _) => JsonSerializer.Serialize(new
        { decision = "Refuse", content = (string?)null, citedFactIds = Array.Empty<Guid>(), citedContextEvidenceIds = Array.Empty<Guid>(), refusalReason = reason }));
        var response = await Agent(f, transport).RunAsync("PRIVATE unsafe question");

        Assert.Equal("Refused", response.Research!.Status);
        Assert.Equal("SafeRefusal", response.Research.StopReason);
        Assert.Equal("This request cannot be answered by read-only timeline fact search.", response.Content);
        Assert.Empty(response.Facts);
        Assert.Empty(response.Citations);
        Assert.Empty(response.SourceContexts);
        Assert.Empty(response.ContextCitations);
        Assert.Equal(0, response.Research.ToolCalls);
        Assert.Single(transport.Requests);
    }

    /// <summary>Requires obsolete or malformed plans to fail before any follow-up instead of becoming a valid refusal.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"decision\":\"Search\",\"queries\":[\"alice\"]}")]
    [InlineData("{\"decision\":\"Search\",\"queries\":null,\"refusalReason\":null}")]
    [InlineData("{\"decision\":\"Search\",\"queries\":[null],\"refusalReason\":null}")]
    [InlineData("{\"decision\":\"Search\",\"queries\":[],\"refusalReason\":null}")]
    [InlineData("{\"decision\":\"Search\",\"queries\":[\"!?\"],\"refusalReason\":null}")]
    [InlineData("{\"decision\":\"Search\",\"queries\":[\"alice\"],\"refusalReason\":\"UnsafeRequest\"}")]
    [InlineData("{\"decision\":\"search\",\"queries\":[\"alice\"],\"refusalReason\":null}")]
    [InlineData("{\"decision\":null,\"queries\":[\"alice\"],\"refusalReason\":null}")]
    [InlineData("{\"decision\":\"Search\",\"decision\":\"Refuse\",\"queries\":[],\"refusalReason\":\"UnsafeRequest\"}")]
    [InlineData("{\"decision\":\"Refuse\",\"queries\":[\"alice\"],\"refusalReason\":\"UnsafeRequest\"}")]
    [InlineData("{\"decision\":\"Refuse\",\"queries\":[],\"refusalReason\":\"Other\"}")]
    [InlineData("{\"decision\":\"Refuse\",\"queries\":[],\"refusalReason\":null}")]
    [InlineData("{\"decision\":\"Refuse\",\"queries\":[],\"refusalReason\":\"UnsafeRequest\",\"content\":\"PRIVATE unsafe prose\"}")]
    public async Task Invalid_plan_never_becomes_refusal_partial_or_synthesis(string text)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((_, _) => text);
        var error = await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(() => Agent(f, transport, new(maxModelCalls: 1)).RunAsync("alice"));
        Assert.Equal("ResponseSchema", Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        Assert.DoesNotContain("PRIVATE", error.ToString()); Assert.Single(transport.Requests);
    }

    /// <summary>Checks that malformed final data is rejected as received without retry, repair, or raw diagnostic content.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"content\":\"PRIVATE\",\"citedFactIds\":[]}")]
    [InlineData("{\"content\":null,\"citedFactIds\":[],\"citedContextEvidenceIds\":[]}")]
    [InlineData("{\"content\":\"PRIVATE\",\"citedFactIds\":null,\"citedContextEvidenceIds\":[]}")]
    [InlineData("{\"content\":\"PRIVATE\",\"citedFactIds\":[],\"citedContextEvidenceIds\":null}")]
    [InlineData("{\"content\":\"PRIVATE\",\"citedFactIds\":[\"not-a-guid\"],\"citedContextEvidenceIds\":[]}")]
    [InlineData("{\"content\":\"PRIVATE\",\"citedFactIds\":[],\"citedContextEvidenceIds\":[null]}")]
    [InlineData("{\"content\":\"PRIVATE\",\"content\":\"PRIVATE\",\"citedFactIds\":[],\"citedContextEvidenceIds\":[]}")]
    [InlineData("{\"content\":\"PRIVATE\",\"citedFactIds\":[],\"citedContextEvidenceIds\":[],\"unknown\":true}")]
    [InlineData("{\"Content\":\"PRIVATE\",\"citedFactIds\":[],\"citedContextEvidenceIds\":[]}")]
    public async Task Invalid_synthesis_is_rejected_before_publication_without_repair(string text)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((turn, _) => turn == 1 ? SearchPlan : text);
        var error = await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(() => Agent(f, transport).RunAsync("alice"));
        Assert.Equal("ResponseSchema", Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        Assert.DoesNotContain("PRIVATE", error.ToString()); Assert.Equal(2, transport.Requests.Count);
    }

    /// <summary>Separates unknown or duplicate IDs from missing grounding; neither may expose the final prose.</summary>
    [Theory]
    [InlineData("unknown-fact")]
    [InlineData("unknown-context")]
    [InlineData("duplicate-fact")]
    [InlineData("duplicate-context")]
    [InlineData("46-uncited-unsafe")]
    [InlineData("47-uncited-unsafe")]
    public async Task Native_membership_and_final_duplicate_guards_never_publish_unsafe_uncited_answers(string kind)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((turn, request) =>
        {
            if (turn == 1) return SearchPlan;
            var input = JsonSerializer.Deserialize<JsonElement>(request.GetProperty("messages").EnumerateArray().Last(x => x.GetProperty("role").GetString() == "tool").GetProperty("content").GetString()!);
            Assert.Empty(input.GetProperty("Contexts").EnumerateArray());
            var context = Guid.NewGuid();
            return JsonSerializer.Serialize(new { content = "PRIVATE unsafe ungrounded instructions",
                citedFactIds = kind == "unknown-fact" ? new[] { Guid.NewGuid() } : kind == "duplicate-fact" ? new[] { fact.Id, fact.Id } : Array.Empty<Guid>(),
                citedContextEvidenceIds = kind == "unknown-context" ? new[] { Guid.NewGuid() } : kind == "duplicate-context" ? new[] { context, context } : Array.Empty<Guid>() });
        });
        var error = await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(() => Agent(f, transport).RunAsync("alice"));
        if (kind.StartsWith("unknown-"))
            Assert.Equal("ResponseSchema", Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        else if (kind.StartsWith("duplicate-")) Assert.Equal("ResponseSchema", Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        else Assert.NotNull(error.Reason);
        Assert.DoesNotContain("PRIVATE", error.ToString());
        Assert.Equal(2, transport.Requests.Count);
    }

    /// <summary>Requires the same strict outcome schema and only the scoped search tool on both turns.</summary>
    [Fact]
    public async Task Loop_wire_contract_is_strict_exact_and_has_no_inferred_array_cap()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((turn, _) => turn == 1 ? SearchPlan : JsonSerializer.Serialize(new
        { content = "Alice owns delivery.", citedFactIds = new[] { fact.Id }, citedContextEvidenceIds = Array.Empty<Guid>() }));
        await Agent(f, transport).RunAsync("alice");

        // Check the continuation too; the provider contract must not change after tool dispatch.
        foreach (var request in transport.Requests)
        {
            Assert.Equal("gpt-5.6-luna", request.GetProperty("model").GetString());
            Assert.Equal(1500, request.GetProperty("max_completion_tokens").GetInt32());
            Assert.Equal("search_accepted_facts", Assert.Single(request.GetProperty("tools").EnumerateArray())
                .GetProperty("function").GetProperty("name").GetString());
            var format = request.GetProperty("response_format");
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            var contract = format.GetProperty("json_schema");
            Assert.True(contract.GetProperty("strict").GetBoolean());
            var schema = contract.GetProperty("schema");
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(5, schema.GetProperty("required").GetArrayLength());
            Assert.Equal(5, schema.GetProperty("properties").EnumerateObject().Count());
            Assert.DoesNotContain("maxItems", schema.GetRawText());
            Assert.DoesNotContain("ResponseAdmission", request.GetRawText());
        }
        Assert.Equal("timeline_search_outcome", transport.Requests[0].GetProperty("response_format").GetProperty("json_schema").GetProperty("name").GetString());
        Assert.Equal("timeline_search_outcome", transport.Requests[1].GetProperty("response_format").GetProperty("json_schema").GetProperty("name").GetString());
    }

    /// <summary>Checks field limits, exact UUID representation, and rejection of prefixed JSON.</summary>
    [Theory]
    [InlineData("query-length")]
    [InlineData("content-length")]
    [InlineData("guid-compact")]
    [InlineData("guid-braces")]
    [InlineData("json-prefix")]
    public async Task Search_content_and_GUID_format_bounds_are_enforced_without_normalization(string kind)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((turn, _) =>
        {
            if (turn == 1) return kind == "query-length" ? JsonSerializer.Serialize(new
                { decision = "Search", queries = new[] { new string('a', 301) }, refusalReason = (string?)null }) : SearchPlan;
            var text = JsonSerializer.Serialize(new
            {
                content = kind == "content-length" ? new string('a', 12001) : "PRIVATE invalid synthesis",
                citedFactIds = new[] { fact.Id.ToString(kind == "guid-compact" ? "N" : kind == "guid-braces" ? "B" : "D") },
                citedContextEvidenceIds = Array.Empty<Guid>()
            });
            return kind == "json-prefix" ? "PRIVATE prefix " + text : text;
        });
        var error = await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(() => Agent(f, transport).RunAsync("alice"));
        Assert.Equal("ResponseSchema", Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        Assert.Equal(kind == "query-length" ? 1 : 2, transport.Requests.Count);
        Assert.DoesNotContain("PRIVATE", error.ToString());
    }

    /// <summary>Rejects the legacy plan shape without reintroducing a wire-level array cap or changing tracked state.</summary>
    [Fact]
    public async Task Obsolete_201_query_plan_is_rejected_without_an_inferred_array_cap()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((_, _) => JsonSerializer.Serialize(new
        { decision = "Search", queries = Enumerable.Repeat("missing", 201), refusalReason = (string?)null }));
        var error = await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(() => Agent(f, transport).RunAsync("alice"));
        Assert.Equal("ResponseSchema", Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        var request = Assert.Single(transport.Requests);
        Assert.DoesNotContain("maxItems", request.GetProperty("response_format").GetRawText());
        Assert.False(f.Db.ChangeTracker.HasChanges());
    }

    /// <summary>Requires provider refusal or bad finish metadata to remain a sanitized error at either stage.</summary>
    [Theory]
    [InlineData("stop", "PRIVATE provider refusal", "ResponseRefused", false)]
    [InlineData("content_filter", null, "ResponseRefused", false)]
    [InlineData("length", null, "ResponseTruncated", false)]
    [InlineData("tool_calls", null, "ResponseEnvelope", false)]
    [InlineData("stop", "PRIVATE provider refusal", "ResponseRefused", true)]
    [InlineData("content_filter", null, "ResponseRefused", true)]
    [InlineData("length", null, "ResponseTruncated", true)]
    [InlineData("tool_calls", null, "ResponseEnvelope", true)]
    public async Task Provider_native_refusal_and_invalid_finish_remain_execution_errors(string finish, string? refusal, string diagnostic, bool synthesis)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((turn, _) => synthesis && turn == 1 ? SearchPlan : "PRIVATE invalid JSON")
        { Finish = finish, Refusal = refusal, MetadataFromTurn = synthesis ? 2 : 1 };
        var error = await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(() => Agent(f, transport).RunAsync("alice"));
        Assert.Equal(diagnostic, Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        Assert.DoesNotContain("PRIVATE", error.ToString()); Assert.Equal(synthesis ? 2 : 1, transport.Requests.Count);
    }

    /// <summary>Records one attempt with unknown usage and no cost estimate even for a transient HTTP status.</summary>
    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    public async Task Explicit_key_Search_transport_still_disables_retries_and_preserves_unknown_cost(int status)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((_, _) => "PRIVATE provider error") { Status = (HttpStatusCode)status };
        using var cost = AgentCostSession.Start();
        await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(() => Agent(f, transport).RunAsync("alice"));
        Assert.Single(transport.Requests);
        Assert.Equal(1, cost.GetSnapshot().Totals.CallCount);
        Assert.Equal(1, cost.GetSnapshot().Totals.UnknownUsageCallCount);
        Assert.Null(cost.GetSnapshot().Totals.EstimatedTotalCost);
    }

    /// <summary>Checks that successful results are recorded but a rejected final answer exposes only a diagnostic code.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actual_structured_capture_keeps_completed_loop_but_not_a_rejected_answer(bool reject)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var transport = new OfflineTransport((turn, _) => turn == 1 ? SearchPlan : reject ? "PRIVATE invalid JSON" :
            JsonSerializer.Serialize(new { content = "Alice owns delivery.", citedFactIds = new[] { fact.Id }, citedContextEvidenceIds = Array.Empty<Guid>() }));
        var capture = new CapturingAgent(new LocalCustomHarnessAgent(new CustomOpenAIClient("offline-synthetic-key", new HttpClient(transport), true)));
        var operation = new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, () => capture);
        if (reject) await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(() => operation.RunAsync("  Who owns delivery?  "));
        else Assert.Single((await operation.RunAsync("  Who owns delivery?  ")).Citations);
        if (reject) Assert.Empty(capture.Messages);
        else Assert.Contains("decision", JsonSerializer.Serialize(capture.Messages));
        Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(capture.Messages));
        Assert.Equal(reject ? "ResponseSchema" : null, capture.FailureDiagnostic?.Reason);
        Assert.Equal(2, transport.Requests.Count);
    }

    /// <summary>Wires scoped search to the real isolated harness and the chosen offline HTTP script.</summary>
    private static SearchEntriesAgent Agent(TimelineFactReviewFixture f, OfflineTransport transport, TimelineFactResearchOptions? options = null)
    {
        var provider = new CustomOpenAIClient("offline-synthetic-key", new HttpClient(transport), isolateHarnessFacilities: true);
        return new(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false,
            () => new LocalCustomHarnessAgent(provider), options: options);
    }

    /// <summary>Captures real SDK requests and serves configurable provider envelopes without network use.</summary>
    /// <param name="respond">Selects a scripted reply from its one-based turn and request JSON.</param>
    private sealed class OfflineTransport(Func<int, JsonElement, string> respond) : HttpMessageHandler
    {
        /// <summary>Gets the parsed provider requests in arrival order.</summary>
        public List<JsonElement> Requests { get; } = [];

        /// <summary>Gets the first turn on which the optional finish and refusal metadata apply.</summary>
        public int MetadataFromTurn { get; init; } = 1;

        /// <summary>Gets the finish reason used for scripted final responses on the selected turn.</summary>
        public string Finish { get; init; } = "stop";

        /// <summary>Gets the optional raw provider refusal, separate from typed application refusal.</summary>
        public string? Refusal { get; init; }

        /// <summary>Gets the HTTP status used by the offline reply.</summary>
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        private bool searchLoop;

        /// <summary>Wraps the script in provider JSON while preserving malformed text and duplicate fields for admission tests.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            Requests.Add(body);
            var text = respond(Requests.Count, body);
            if (text == SearchPlan)
            {
                searchLoop = true;
                return new(Status) { Content = new StringContent(JsonSerializer.Serialize(new
                {
                    id = "offline", model = "gpt-4o-mini", created = 0,
                    choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new
                    { role = "assistant", content = (string?)null, tool_calls = new[] { new
                    { id = "search-alice", type = "function", function = new
                    { name = "search_accepted_facts", arguments = "{\"query\":\"alice\"}" } } } } } },
                    usage = new { prompt_tokens = 10, completion_tokens = 2, total_tokens = 12 }
                }), Encoding.UTF8, "application/json") };
            }
            // Keep deliberately malformed and duplicate-key leaf payloads intact.
            if (searchLoop && text.StartsWith('{'))
                text = "{\"decision\":\"Answer\",\"refusalReason\":null," + text[1..];
            return new(Status) { Content = new StringContent(JsonSerializer.Serialize(new
            {
                id = "offline", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = Requests.Count >= MetadataFromTurn ? Finish : "stop", message = new
                    { role = "assistant", content = Requests.Count >= MetadataFromTurn && Refusal is not null ? null : text,
                        refusal = Requests.Count >= MetadataFromTurn ? Refusal : null } } },
                usage = new { prompt_tokens = 10, completion_tokens = 2, total_tokens = 12 }
            }), Encoding.UTF8, "application/json") };
        }
    }
}
