using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Xunit;
using static ProjectTimeline.Tests.TimelineFactGuidedEffectiveStateTests;

namespace ProjectTimeline.Tests;

/// <summary>Tests pair-judgment ownership, typed responses, and native request and reply validation.</summary>
public sealed class TimelineFactGuidedPairJudgmentAgentTests
{
    /// <summary>Combines literal whitespace, combining characters, and escaped content to expose rewriting.</summary>
    private const string Literal = "  A\r\ne\u0301 / é / 🧭 \"quoted\"  ";

    /// <summary>Protects the judge assembly from business-layer dependencies and untyped JSON contract members.</summary>
    [Fact]
    public void Guided_pair_judge_is_owned_by_a_dedicated_neutral_assembly()
    {
        var assembly = System.Reflection.Assembly.Load("ProjectTimeline.Judges");
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => reference.Name == "ProjectTimeline.BusinessLogic");
        Assert.Contains(assembly.GetTypes(), type => type.IsClass
            && type.Namespace == "ProjectTimeline.Judges.GuidedPair"
            && type.Name.Contains("Judge", StringComparison.Ordinal));
        foreach (var name in new[] { "GuidedPairRequest", "GuidedPairResponse" })
        {
            var contract = Assert.Single(assembly.GetTypes(), type => type.Name == name);
            Assert.DoesNotContain(contract.GetProperties(), property => property.PropertyType == typeof(JsonElement)
                || typeof(JsonNode).IsAssignableFrom(property.PropertyType));
        }
    }

    /// <summary>Builds a prospective pair from structural data, not from an authentic native source or installed state.</summary>
    private static TimelineFactGuidedEffectiveState Data(string claim = Literal)
    {
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor());
        var response = TimelineFactGuidedResponse.Issue(initial, 7,
            new() { Additions = [Addition(claim) with { SourceQuote = Literal }, Addition("opposing claim")] },
            initial.Anchor.Baseline.CandidateIds, [Evidence(0), Evidence(1)], []);
        return initial.Prepare(initial.Anchor, initial.Identity, [response],
            response.Outputs.Select(x => x.Id).Reverse(), []).Next;
    }

    /// <summary>Captures native request bodies and replays the response selected by the test.</summary>
    /// <param name="reply">Builds the fake HTTP reply from the captured request body.</param>
    private sealed class Handler(Func<JsonObject, HttpResponseMessage> reply) : HttpMessageHandler
    {
        internal int Calls;
        internal JsonObject? Body;

        /// <summary>Honors cancellation before counting the attempt and passing its parsed JSON to the reply builder.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            Body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            return reply(Body);
        }
    }

    /// <summary>Decodes the pair data from the request's user message.</summary>
    private static JsonObject Input(JsonObject body) => JsonNode.Parse(body["messages"]![1]!["content"]!.GetValue<string>())!.AsObject();

    /// <summary>Builds a judgment with the exact request identities and rationale for the selected state.</summary>
    private static JsonObject Reply(JsonObject body, string state = "Conflict")
    {
        var input = Input(body);
        return new JsonObject
        {
            ["inputId"] = input["inputId"]!.DeepClone(), ["viewId"] = input["pair"]!["sourceView"]!["viewId"]!.DeepClone(),
            ["leftId"] = input["pair"]!["left"]!["value"]!.DeepClone(), ["rightId"] = input["pair"]!["right"]!["value"]!.DeepClone(),
            ["state"] = state, ["rationale"] = state switch
            {
                "Compatible" => "The claims describe independent conditions and can coexist.",
                "Unresolved" => "The subject's time scope is semantically ambiguous between the two claims.",
                _ => "Same subject and conditions; the assertions cannot both hold."
            }
        };
    }

    /// <summary>Builds a native completion with configurable finish, refusal, and choice-count metadata.</summary>
    private static HttpResponseMessage Completion(string text, string finish = "stop", string? refusal = null, bool duplicate = false)
    {
        var choice = new { index = 0, finish_reason = finish, message = new { role = "assistant", content = text, refusal } };
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
        {
            id = "offline", model = "gpt-4o-mini", created = 0, choices = duplicate ? new[] { choice, choice } : [choice]
        }), Encoding.UTF8, "application/json") };
    }

    /// <summary>Creates the judge with a scripted local HTTP handler.</summary>
    private static TimelineFactGuidedPairJudgmentAgent Producer(Handler handler) => new(
        new CustomOpenAIClient("fake-offline-credential", new HttpClient(handler)), "gpt-4o-mini");

    /// <summary>Records the response type at the structured execution boundary while forwarding the call.</summary>
    /// <param name="inner">The real agent whose execution the probe forwards.</param>
    private sealed class TypedRunProbe(ICustomAgent inner) : ICustomAgent
    {
        internal Type? ResultType;
        public event EventHandler<ProjectTimeline.BusinessLogic.Agents.Models.FunctionCallEventArgs>? FunctionCalled
        {
            add => inner.FunctionCalled += value;
            remove => inner.FunctionCalled -= value;
        }

        /// <summary>Forwards runtime initialization without changing the model, instructions, or tools.</summary>
        public void Init(string name, string model, string instructions, List<Microsoft.Extensions.AI.AITool> tools) =>
            inner.Init(name, model, instructions, tools);

        /// <summary>Passes through the untyped overload without recording a structured response type.</summary>
        public Task<Microsoft.Agents.AI.AgentResponse> RunAsync(string message) => inner.RunAsync(message);

        /// <summary>Passes through the simple typed overload without recording structured execution options.</summary>
        public Task<Microsoft.Agents.AI.AgentResponse<T>> RunAsync<T>(string message) where T : class => inner.RunAsync<T>(message);

        /// <summary>Records the exact response type used by the structured overload before forwarding.</summary>
        public Task<Microsoft.Agents.AI.AgentResponse<T>> RunAsync<T>(string message, StructuredAgentRunOptions options,
            CancellationToken ct) where T : class
        {
            ResultType = typeof(T);
            return inner.RunAsync<T>(message, options, ct);
        }
    }

    /// <summary>Verifies the response type at the actual agent dispatch boundary.</summary>
    [Fact]
    public async Task Guided_pair_execution_uses_the_typed_response_at_the_runtime_boundary()
    {
        var view = Data();
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()));
        var client = new CustomOpenAIClient("fake-offline-credential", new HttpClient(handler));
        var probe = new TypedRunProbe(new LocalCustomAgent(client));
        var judge = new TimelineFactGuidedPairJudgmentAgent(client, "gpt-4o-mini", () => probe);

        var result = await judge.JudgeAsync(view, Assert.Single(new TimelineFactGuidedSemanticWorklist(view).Pairs()), default);

        Assert.Equal("ProjectTimeline.Judges.GuidedPair.GuidedPairResponse", probe.ResultType?.FullName);
        Assert.Equal("Conflict", result.State);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Checks that each judgment state binds exact evidence and uses one strict native request.</summary>
    [Theory]
    [InlineData("Compatible")]
    [InlineData("Conflict")]
    [InlineData("Unresolved")]
    public async Task Explicit_states_bind_exact_literal_snapshot_and_one_strict_native_request(string state)
    {
        var view = Data();
        var pair = Assert.Single(new TimelineFactGuidedSemanticWorklist(view).Pairs());
        var handler = new Handler(body => Completion(Reply(body, state).ToJsonString()));
        var result = await Producer(handler).JudgeAsync(view, pair, default);
        Assert.Equal(state, result.State);
        Assert.Equal(pair, result.Pair);
        Assert.False(string.IsNullOrWhiteSpace(result.Rationale));
        Assert.Equal(1, handler.Calls);
        var body = handler.Body!;
        var input = Input(body);
        Assert.Equal(Literal, input["left"]!["claim"]!.GetValue<string>());
        Assert.Equal(Literal, input["left"]!["sourceQuote"]!.GetValue<string>());
        Assert.Equal(input.ToJsonString(), JsonSerializer.SerializeToNode(result.Input, JsonSerializerOptions.Web)!.ToJsonString());
        Assert.Equal("gpt-4o-mini", body["model"]!.GetValue<string>());
        Assert.Equal(12000, body["max_completion_tokens"]!.GetValue<int>());
        var schema = body["response_format"]!["json_schema"]!;
        Assert.True(schema["strict"]!.GetValue<bool>());
        Assert.Equal("guided_pair_judgment", schema["name"]!.GetValue<string>());
        Assert.Equal(6, schema["schema"]!["required"]!.AsArray().Count);
        Assert.False(schema["schema"]!["additionalProperties"]!.GetValue<bool>());
        Assert.Contains("timelineFactGuidedPairJudgment", body["messages"]![0]!.ToJsonString());
        Assert.Empty(typeof(TimelineFactGuidedPairJudgmentAgent.Judgment).GetConstructors());
    }

    /// <summary>Rejects structurally invalid pair inputs before the transport is called.</summary>
    [Theory]
    [InlineData("sibling")]
    [InlineData("unknown")]
    [InlineData("inactive")]
    [InlineData("self")]
    [InlineData("reversed")]
    public async Task Invalid_structural_pairs_fail_before_provider(string attack)
    {
        var view = Data();
        var pair = Assert.Single(new TimelineFactGuidedSemanticWorklist(view).Pairs());
        switch (attack)
        {
            case "sibling": view = view.Prepare(view.Anchor, view.Identity, [], view.ActiveOutputIds, []).Next; break;
            case "unknown": pair = pair with { Left = new(pair.Left.SessionId, Guid.NewGuid()) }; break;
            case "inactive": view = view.Prepare(view.Anchor, view.Identity, [], [pair.Right], []).Next;
                pair = pair with { SourceView = view.Identity }; break;
            case "self": pair = pair with { Right = pair.Left }; break;
            case "reversed": pair = pair with { Left = pair.Right, Right = pair.Left }; break;
        }
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()));
        await Assert.ThrowsAsync<ArgumentException>(() => Producer(handler).JudgeAsync(view, pair, default));
        Assert.Equal(0, handler.Calls);
    }

    /// <summary>Rejects invalid responses without substituting a default judgment.</summary>
    [Theory]
    [InlineData("malformed")]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("missing")]
    [InlineData("blank")]
    [InlineData("null-state")]
    [InlineData("numeric-state")]
    [InlineData("lowercase-state")]
    [InlineData("null-rationale")]
    [InlineData("empty-object")]
    [InlineData("wrong-input")]
    [InlineData("wrong-view")]
    [InlineData("wrong-left")]
    [InlineData("wrong-right")]
    [InlineData("unsupported")]
    [InlineData("duplicate-property")]
    [InlineData("duplicate-envelope")]
    [InlineData("length")]
    [InlineData("refusal")]
    [InlineData("extra")]
    public async Task Invalid_replies_are_failures_never_default_judgments(string attack)
    {
        var view = Data();
        var handler = new Handler(body =>
        {
            var reply = Reply(body);
            if (attack == "missing") reply.Remove("state");
            if (attack == "blank") reply["rationale"] = "  ";
            if (attack == "null-state") reply["state"] = null;
            if (attack == "numeric-state") reply["state"] = 0;
            if (attack == "lowercase-state") reply["state"] = "compatible";
            if (attack == "null-rationale") reply["rationale"] = null;
            if (attack.StartsWith("wrong-", StringComparison.Ordinal))
                reply[attack[6..] + "Id"] = Guid.NewGuid().ToString();
            if (attack == "unsupported") reply["state"] = "Resolved";
            if (attack == "extra") reply["questions"] = new JsonArray();
            var text = attack switch
            {
                "malformed" => "{", "null" => "null", "empty" => "", "empty-object" => "{}",
                "duplicate-property" => reply.ToJsonString().Insert(1, "\"state\":\"Compatible\","),
                _ => reply.ToJsonString()
            };
            return Completion(text, attack == "length" ? "length" : "stop",
                attack == "refusal" ? "refused" : null, attack == "duplicate-envelope");
        });
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => Producer(handler).JudgeAsync(view,
            Assert.Single(new TimelineFactGuidedSemanticWorklist(view).Pairs()), default));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Checks that a retryable provider status results in only one HTTP attempt.</summary>
    [Fact]
    public async Task Retryable_provider_failure_is_one_actual_HTTP_attempt()
    {
        var view = Data();
        var handler = new Handler(_ => new(HttpStatusCode.TooManyRequests));
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => Producer(handler).JudgeAsync(view,
            Assert.Single(new TimelineFactGuidedSemanticWorklist(view).Pairs()), default));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Checks that cancellation blocks judgment before dispatch or after the reply is produced.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_before_or_after_reply_prevents_judgment(bool after)
    {
        var view = Data();
        using var cancel = new CancellationTokenSource();
        var handler = new Handler(body => { cancel.Cancel(); return Completion(Reply(body).ToJsonString()); });
        if (!after) cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Producer(handler).JudgeAsync(view,
            Assert.Single(new TimelineFactGuidedSemanticWorklist(view).Pairs()), cancel.Token));
        Assert.Equal(after ? 1 : 0, handler.Calls);
    }

    /// <summary>Requires unique request nonces and verifies that prior results retain only their own frozen data.</summary>
    [Fact]
    public async Task Repeated_execution_issues_distinct_nonces_and_results_retain_only_frozen_data()
    {
        var view = Data();
        var pair = Assert.Single(new TimelineFactGuidedSemanticWorklist(view).Pairs());
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()));
        var producer = Producer(handler);
        var first = await producer.JudgeAsync(view, pair, default);
        var second = await producer.JudgeAsync(view, pair, default);
        Assert.NotEqual(first.Input.InputId, second.Input.InputId);
        Assert.Equal(2, handler.Calls);
        var fields = first.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.All(fields, field => Assert.True(field.FieldType == typeof(ProjectTimeline.Judges.GuidedPair.GuidedPairRequest)
            || field.FieldType == typeof(TimelineFactGuidedSemanticPair) || field.FieldType == typeof(string)));
        Assert.Equal(first.Pair, second.Pair);
    }

    /// <summary>Rejects excessive pair input during admission without dispatching HTTP.</summary>
    [Fact]
    public async Task Oversized_input_fails_admission_without_HTTP()
    {
        var view = Data(new string('x', 30000));
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()));
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => Producer(handler).JudgeAsync(view,
            Assert.Single(new TimelineFactGuidedSemanticWorklist(view).Pairs()), default));
        Assert.Equal(0, handler.Calls);
    }
}
