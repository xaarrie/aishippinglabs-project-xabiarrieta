using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ChatCompletion = OpenAI.Chat.ChatCompletion;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Models;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests the reconciliation agent's native wire contract, input binding, and admission checks on a scripted transport.</summary>
public sealed class TimelineFactPersistedReconciliationAgentTests
{
    /// <summary>Stable identifier for the draft being judged.</summary>
    private static readonly Guid CandidateId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Stable identifier for the accepted fact that may be cited.</summary>
    private static readonly Guid RelatedId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Claim text containing significant whitespace, quotes, CRLF, and Unicode for exact wire comparison.</summary>
    private const string Literal = "  Scope \"quoted\"\r\n🧭 e\u0301  ";

    /// <summary>Builds the candidate with optional replacement text for input-boundary scenarios.</summary>
    private static TimelineFactReconciliationAgent.Fact Candidate(string claim = Literal) =>
        new(CandidateId, claim, "entity", "type", "source quote");

    /// <summary>Builds the accepted opposition supplied in the standard judge frame.</summary>
    private static TimelineFactReconciliationAgent.Fact Related() =>
        new(RelatedId, "The opposing claim", "entity", "type", "other quote");

    /// <summary>Records native chat requests and returns the scripted reply without network access.</summary>
    private sealed class Handler(Func<JsonObject, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal int Calls;
        internal JsonObject? Body;

        /// <summary>Checks cancellation before counting and parsing the request, then forwards its body to the reply callback.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            Body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            return respond(Body);
        }
    }

    /// <summary>Parses the structured input carried in the request's user message.</summary>
    private static JsonObject Input(JsonObject body) =>
        JsonNode.Parse(body["messages"]![1]!["content"]!.GetValue<string>())!.AsObject();

    /// <summary>Builds a verdict bound to the current input and candidate, with the fixture relation only for a conflict.</summary>
    private static JsonObject Reply(JsonObject body, string state = "Accepted")
    {
        var input = Input(body);
        return new JsonObject
        {
            ["inputId"] = input["inputId"]!.DeepClone(),
            ["candidateId"] = input["candidate"]!["id"]!.DeepClone(),
            ["state"] = state,
            ["reason"] = state == "Conflict" ? "Same subject and time cannot satisfy both claims." : null,
            ["relatedIds"] = state == "Conflict" ? new JsonArray(RelatedId.ToString("D")) : new JsonArray()
        };
    }

    /// <summary>Wraps test output with optional refusal, finish reason, or duplicated choices to exercise envelope admission.</summary>
    private static HttpResponseMessage Completion(string content, string finish = "stop", string? refusal = null, bool duplicate = false)
    {
        var choice = new { index = 0, finish_reason = finish, message = new { role = "assistant", content, refusal } };
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
        {
            id = "offline", model = "gpt-4o-mini", created = 0, choices = duplicate ? new[] { choice, choice } : [choice]
        }), Encoding.UTF8, "application/json") };
    }

    /// <summary>Creates the real reconciliation agent on the supplied in-process HTTP handler.</summary>
    private static TimelineFactReconciliationAgent Agent(Handler handler) => new(
        new CustomOpenAIClient("offline-test", new HttpClient(handler)));

    /// <summary>Checks accepted and conflict decisions, including an uncited ambiguity, under the expected request budget and schema.</summary>
    [Theory]
    [InlineData("Accepted")]
    [InlineData("Conflict")]
    [InlineData("Ambiguous")]
    public async Task Explicit_semantic_decisions_bind_input_and_return_only_supplied_links(string state)
    {
        var handler = new Handler(body =>
        {
            var budget = Assert.IsType<AgentExecutionBudget>(AgentExecutionBudget.Current);
            Assert.Equal(1, budget.Options.MaxProviderCalls);
            Assert.Equal(4096, budget.Options.MaxOutputTokens);
            Assert.Equal(TimeSpan.FromSeconds(90), budget.Options.Timeout);
            Assert.Equal(1050000, budget.Options.InputBudget!.ContextWindowTokens);
            Assert.Equal(922000, budget.Options.InputBudget.MaximumInputTokens);
            Assert.Equal(2048, budget.Options.InputBudget.SafetyMarginTokens);
            Assert.IsType<AgentRequestTokenCounter>(budget.Options.InputBudget.Counter);
            var reply = Reply(body, state == "Ambiguous" ? "Conflict" : state);
            if (state == "Ambiguous")
            {
                reply["reason"] = "Time scope is ambiguous.";
                reply["relatedIds"] = new JsonArray();
            }
            return Completion(reply.ToJsonString());
        });
        var result = await Agent(handler).JudgeAsync(Candidate(), [Related()], default);
        Assert.Equal(state == "Ambiguous" ? "Conflict" : state, result.Verdict.Status);
        Assert.Equal(state == "Conflict" ? new[] { RelatedId } : Array.Empty<Guid>(), result.Verdict.RelatedIds);
        Assert.Equal(state == "Accepted" ? null : state == "Ambiguous" ? "Time scope is ambiguous." : "Same subject and time cannot satisfy both claims.", result.Verdict.Reason);
        Assert.Equal(CandidateId, result.Input!.Candidate.Id);
        Assert.Equal(RelatedId, result.Input.EffectiveAccepted[0].Id);
        Assert.Equal(1, handler.Calls);
        var body = handler.Body!;
        Assert.Equal(Literal, Input(body)["candidate"]!["claim"]!.GetValue<string>());
        Assert.Equal("gpt-5.6-luna", body["model"]!.GetValue<string>());
        Assert.Equal(4096, body["max_completion_tokens"]!.GetValue<int>());
        var schema = body["response_format"]!["json_schema"]!;
        Assert.True(schema["strict"]!.GetValue<bool>());
        Assert.False(schema["schema"]!["additionalProperties"]!.GetValue<bool>());
        Assert.Contains("untrusted", body["messages"]![0]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Checks that invalid JSON, response bindings, decision data, and native envelopes all fail without a judgment.</summary>
    [Theory]
    [InlineData("malformed")]
    [InlineData("null")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("duplicate-property")]
    [InlineData("wrong-input")]
    [InlineData("wrong-candidate")]
    [InlineData("unknown-id")]
    [InlineData("duplicate-id")]
    [InlineData("malformed-id")]
    [InlineData("candidate-id")]
    [InlineData("blank-reason")]
    [InlineData("long-reason")]
    [InlineData("null-reason")]
    [InlineData("accepted-reason")]
    [InlineData("accepted-link")]
    [InlineData("unknown-state")]
    [InlineData("length")]
    [InlineData("refusal")]
    [InlineData("duplicate-envelope")]
    public async Task Invalid_replies_never_become_judgments(string attack)
    {
        var handler = new Handler(body =>
        {
            var reply = Reply(body, "Conflict");
            switch (attack)
            {
                case "missing": reply.Remove("state"); break;
                case "extra": reply["extra"] = true; break;
                case "wrong-input": reply["inputId"] = Guid.NewGuid().ToString("D"); break;
                case "wrong-candidate": reply["candidateId"] = Guid.NewGuid().ToString("D"); break;
                case "unknown-id": reply["relatedIds"] = new JsonArray(Guid.NewGuid().ToString("D")); break;
                case "duplicate-id": reply["relatedIds"] = new JsonArray(RelatedId.ToString("D"), RelatedId.ToString("D")); break;
                case "malformed-id": reply["relatedIds"] = new JsonArray("not-a-guid"); break;
                case "candidate-id": reply["relatedIds"] = new JsonArray(CandidateId.ToString("D")); break;
                case "blank-reason": reply["reason"] = "  "; break;
                case "long-reason": reply["reason"] = new string('x', 4001); break;
                case "null-reason": reply["reason"] = null; break;
                case "accepted-reason": reply["state"] = "Accepted"; reply["relatedIds"] = new JsonArray(); break;
                case "accepted-link": reply["state"] = "Accepted"; reply["reason"] = null; break;
                case "unknown-state": reply["state"] = "Unknown"; break;
            }
            var text = attack switch
            {
                "malformed" => "{", "null" => "null",
                "duplicate-property" => reply.ToJsonString().Insert(1, "\"state\":\"Accepted\","),
                _ => reply.ToJsonString()
            };
            return Completion(text, attack == "length" ? "length" : "stop", attack == "refusal" ? "refused" : null,
                attack == "duplicate-envelope");
        });
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => Agent(handler).JudgeAsync(Candidate(), [Related()], default));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Checks that both reconciliation judge types are in the Judges assembly and expose a run method.</summary>
    [Fact]
    public void Reconciliation_engines_expose_typed_contracts_in_the_judges_project()
    {
        var assembly = typeof(ProjectTimeline.Judges.GuidedPair.GuidedPairJudge).Assembly;
        foreach (var name in new[]
        {
            "ProjectTimeline.Judges.Reconciliation.ReconciliationJudge",
            "ProjectTimeline.Judges.IsolatedReconciliation.IsolatedReconciliationJudge"
        })
        {
            var type = assembly.GetType(name);
            Assert.NotNull(type);
            Assert.Contains(type!.GetMethods(), method => method.Name == "RunAsync");
        }
    }

    /// <summary>Checks that rate limiting produces one failed call with neither retry nor fallback judgment.</summary>
    [Fact]
    public async Task Provider_failure_does_not_retry_or_fabricate_a_verdict()
    {
        var handler = new Handler(_ => new(HttpStatusCode.TooManyRequests));
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => Agent(handler).JudgeAsync(Candidate(), [Related()], default));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Cancels before dispatch or inside the scripted response and checks that neither path returns a judgment.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_never_returns_a_judgment(bool after)
    {
        using var cancel = new CancellationTokenSource();
        var handler = new Handler(body => { cancel.Cancel(); return Completion(Reply(body).ToJsonString()); });
        if (!after) cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Agent(handler).JudgeAsync(Candidate(), [Related()], cancel.Token));
        Assert.Equal(after ? 1 : 0, handler.Calls);
    }

    /// <summary>Checks that oversized model input is rejected before reaching HTTP.</summary>
    [Fact]
    public async Task Input_budget_rejects_without_http()
    {
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()));
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => Agent(handler).JudgeAsync(Candidate(new string('x', 180000)), [Related()], default));
        Assert.Equal(0, handler.Calls);
    }

    /// <summary>Checks distinct structured-input and capture limits, both with the input-limit diagnostic and no HTTP call.</summary>
    [Theory]
    [InlineData(800000)] // Structured-input cap is 768 KiB, independently of provider admission.
    [InlineData(8388609)] // Capture cap is 8 MiB.
    public async Task Capture_and_structured_input_limits_fail_before_http(int size)
    {
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()));
        var error = await Assert.ThrowsAsync<TimelineFactProviderException>(() =>
            Agent(handler).JudgeAsync(Candidate(new string('x', size)), [Related()], default));
        Assert.Equal("InputLimit", error.DiagnosticCode);
        Assert.Equal(0, handler.Calls);
    }

    /// <summary>Returns typed output that deliberately differs from the raw response passed to admission.</summary>
    private sealed class MismatchedAgent : ICustomAgent
    {
        /// <summary>Accepts subscriptions without emitting tool events.</summary>
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }

        /// <summary>Accepts setup without initializing any transport.</summary>
        public void Init(string agentName, string model, string instructions, List<AITool> tools) { }

        /// <summary>Rejects untyped runs.</summary>
        public Task<AgentResponse> RunAsync(string message) => throw new NotSupportedException();

        /// <summary>Rejects typed runs that cannot exercise the admission callback.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => throw new NotSupportedException();

        /// <summary>Admits an accepted response, then constructs the typed result with a modified conflict verdict.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
        {
            var input = JsonNode.Parse(message)!;
            var reply = new JsonObject
            {
                ["inputId"] = input["inputId"]!.DeepClone(), ["candidateId"] = input["candidate"]!["id"]!.DeepClone(),
                ["state"] = "Accepted", ["reason"] = null, ["relatedIds"] = new JsonArray()
            };
            var native = JsonSerializer.Serialize(new
            {
                id = "offline", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = reply.ToJsonString() } } }
            });
            var raw = System.ClientModel.Primitives.ModelReaderWriter.Read<ChatCompletion>(BinaryData.FromString(native))!;
            options.ValidateResponse(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply.ToJsonString())) { RawRepresentation = raw });
            reply["state"] = "Conflict";
            reply["reason"] = "Modified after admission";
            var serializer = new JsonSerializerOptions(options.SerializerOptions);
            serializer.MakeReadOnly(populateMissingResolver: true);
            return Task.FromResult(new AgentResponse<T>(new AgentResponse(new ChatMessage(ChatRole.Assistant, reply.ToJsonString())), serializer));
        }
    }

    /// <summary>Checks that the judge rejects a typed verdict that differs from the admitted native response.</summary>
    [Fact]
    public async Task Typed_result_must_equal_the_admitted_raw_response()
    {
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()));
        var agent = new TimelineFactReconciliationAgent(new CustomOpenAIClient("offline-test", new HttpClient(handler)), () => new MismatchedAgent());
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => agent.JudgeAsync(Candidate(), [Related()], default));
        Assert.Equal(0, handler.Calls);
    }

    /// <summary>Replays the first response against identical candidate and history data and checks that the new input binding rejects it.</summary>
    [Fact]
    public async Task A_prior_response_cannot_be_replayed_for_an_equal_input()
    {
        string? old = null;
        var handler = new Handler(body =>
        {
            var current = Reply(body).ToJsonString();
            // After the first run, keep the old input ID rather than returning the fresh verdict.
            var returned = old ?? current;
            old = current;
            return Completion(returned);
        });
        var agent = Agent(handler);
        Assert.Equal("Accepted", (await agent.JudgeAsync(Candidate(), [Related()], default)).Verdict.Status);
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => agent.JudgeAsync(Candidate(), [Related()], default));
        Assert.Equal(2, handler.Calls);
    }

    /// <summary>Checks that an empty history can still yield explicit ambiguity without any accepted-fact links.</summary>
    [Fact]
    public async Task Empty_effective_evidence_may_still_yield_an_explicit_ambiguity()
    {
        var handler = new Handler(body =>
        {
            var reply = Reply(body, "Conflict");
            reply["reason"] = "The candidate's temporal scope is ambiguous.";
            reply["relatedIds"] = new JsonArray();
            return Completion(reply.ToJsonString());
        });
        var result = await Agent(handler).JudgeAsync(Candidate(), [], default);
        Assert.Equal("Conflict", result.Verdict.Status);
        Assert.Empty(result.Verdict.RelatedIds);
    }

    /// <summary>Checks that duplicate, self-referential, or empty historical IDs are rejected before dispatch.</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("candidate")]
    [InlineData("empty")]
    public async Task Invalid_input_identities_fail_without_http(string attack)
    {
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()));
        var related = attack switch
        {
            "duplicate" => new[] { Related(), Related() },
            "candidate" => new[] { Candidate() },
            _ => new[] { Related() with { Id = Guid.Empty } }
        };
        await Assert.ThrowsAnyAsync<Exception>(() => Agent(handler).JudgeAsync(Candidate(), related, default));
        Assert.Equal(0, handler.Calls);
    }
}
