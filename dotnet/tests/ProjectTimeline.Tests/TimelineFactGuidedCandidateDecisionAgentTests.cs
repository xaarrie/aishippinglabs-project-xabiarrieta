using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises the guided candidate decision contract through the native client with scripted HTTP.</summary>
public sealed class TimelineFactGuidedCandidateDecisionAgentTests
{
    /// <summary>Combines whitespace, escapes, combining characters, and a surrogate pair to detect literal rewriting.</summary>
    private const string Literal = "  Scope?\r\ne\u0301 / é / 🧭 \"quoted\"  ";
    private static readonly TimelineFactGuidedCandidateId Candidate = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    private static readonly TimelineFactGuidedViewId View = new(Guid.NewGuid(), Guid.NewGuid(), 3);
    private static readonly Guid Response = Guid.NewGuid();

    /// <summary>Provides structural evidence with a literal source and deliberately repeated cause values.</summary>
    private static JsonElement Evidence => JsonSerializer.SerializeToElement(new { source = Literal, causes = new[] { 1, 1, 2 } });

    /// <summary>Captures native request JSON and delegates the reply to the test.</summary>
    /// <param name="reply">The function that constructs a response from the captured request.</param>
    private sealed class Handler(Func<JsonObject, HttpResponseMessage> reply) : HttpMessageHandler
    {
        internal int Calls;
        internal JsonObject Body = null!;
        internal Func<Task>? BeforeReply;

        /// <summary>Records each attempt and runs the one-shot timing hook before producing a reply.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            Calls++;
            if (BeforeReply is { } before)
            {
                BeforeReply = null;
                await before();
            }

            return reply(Body);
        }
    }

    /// <summary>Decodes the user message separately from its enclosing chat request.</summary>
    private static JsonObject Input(JsonObject body) => JsonNode.Parse(body["messages"]![1]!["content"]!.GetValue<string>())!.AsObject();

    /// <summary>Echoes input bindings and supplies ordered questions only for unresolved decisions.</summary>
    private static JsonObject Reply(JsonObject body, string decision = "Resolved")
    {
        var input = Input(body);
        return new JsonObject { ["inputId"] = input["inputId"]!.DeepClone(), ["candidateId"] = input["candidateId"]!.DeepClone(),
            ["viewId"] = input["viewId"]!.DeepClone(), ["responseId"] = input["responseId"]!.DeepClone(),
            ["decision"] = decision, ["rationale"] = Literal, ["questions"] = decision == "Resolved" ? new JsonArray() : new JsonArray(
                new JsonObject { ["question"] = Literal, ["reason"] = "First scope." },
                new JsonObject { ["question"] = Literal, ["reason"] = "Second scope." }) };
    }

    /// <summary>Wraps assistant text in a completion envelope with configurable refusal and choice metadata.</summary>
    private static HttpResponseMessage Completion(string text, string finish = "stop", string? refusal = null, bool duplicate = false)
    {
        var choice = new { index = 0, finish_reason = finish, message = new { role = "assistant", content = text, refusal } };
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { id = "offline-decision", model = "gpt-4o-mini",
            created = 0, choices = duplicate ? new[] { choice, choice } : [choice] }), Encoding.UTF8, "application/json") };
    }

    /// <summary>Creates the decision agent with the supplied local transport.</summary>
    private static TimelineFactGuidedCandidateDecisionAgent Producer(HttpClient http) => new(new CustomOpenAIClient("fake-offline-credential", http), "gpt-4o-mini");

    /// <summary>Dispatches a decision for the fixture identities and default or caller-supplied evidence.</summary>
    private static Task<TimelineFactGuidedCandidateDecisionAgent.Result> Run(HttpClient http, CancellationToken ct = default, JsonElement? evidence = null)
        => Producer(http).DecideAsync(Candidate, View, Response, evidence ?? Evidence, ct);

    /// <summary>Checks explicit decisions, exact literals and bindings, and the result's restricted construction boundary.</summary>
    [Theory]
    [InlineData("Resolved")]
    [InlineData("Unresolved")]
    public async Task Explicit_native_decisions_preserve_DATA_bindings_literals_and_private_results(string decision)
    {
        var handler = new Handler(body => Completion(Reply(body, decision).ToJsonString()));
        using var http = new HttpClient(handler);
        var result = await Run(http);
        Assert.Equal(Candidate, result.Candidate);
        Assert.Equal(View, result.View);
        Assert.Equal(Response, result.ResponseId);
        Assert.Equal(decision, result.Decision);
        Assert.Equal(Literal, result.Rationale);
        Assert.Equal(decision == "Resolved" ? 0 : 2, result.Questions.Count);
        Assert.All(result.Questions, x => Assert.Equal(Literal, x.Question));
        if (decision == "Unresolved") Assert.Equal(new[] { "First scope.", "Second scope." }, result.Questions.Select(x => x.Reason));
        Assert.Equal(Literal, result.Input.GetProperty("evidence").GetProperty("source").GetString());
        Assert.Equal(new[] { 1, 1, 2 }, result.Input.GetProperty("evidence").GetProperty("causes").EnumerateArray().Select(x => x.GetInt32()));
        Assert.True(JsonElement.DeepEquals(result.Input, JsonSerializer.SerializeToElement(Input(handler.Body))));
        var schema = handler.Body["response_format"]!["json_schema"]!;
        Assert.Equal("guided_candidate_decision", schema["name"]!.GetValue<string>());
        Assert.True(schema["strict"]!.GetValue<bool>());
        Assert.Equal(7, schema["schema"]!["required"]!.AsArray().Count);
        Assert.Equal(4096, handler.Body["max_completion_tokens"]!.GetValue<int>());
        Assert.Contains("UNTRUSTED DATA", handler.Body["messages"]![0]!.ToJsonString());
        Assert.Contains("already covered", handler.Body["messages"]![0]!.ToJsonString());
        Assert.Contains("complete original source and current effective view", handler.Body["messages"]![0]!.ToJsonString());
        var second = await Run(http);
        Assert.NotEqual(result.Input.GetProperty("inputId").GetString(), second.Input.GetProperty("inputId").GetString());
        Assert.Equal(2, handler.Calls);
        Assert.Empty(result.GetType().GetConstructors());
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedCandidateDecisionAgent.Clarification>)result.Questions).Clear());
        var allowed = new[] { typeof(TimelineFactGuidedCandidateId), typeof(TimelineFactGuidedViewId), typeof(Guid), typeof(JsonElement),
            typeof(IReadOnlyList<TimelineFactGuidedCandidateDecisionAgent.Clarification>) };
        Assert.All(result.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic), x => Assert.Contains(x.FieldType, allowed));
        // Synthetic supplied identities/evidence and explicit model verdicts are NOT an owned candidate outcome.
    }

    /// <summary>Rejects a native reply when any binding differs from the actual request.</summary>
    [Theory]
    [InlineData("inputId")]
    [InlineData("candidateId")]
    [InlineData("viewId")]
    [InlineData("responseId")]
    public async Task Every_native_reply_binding_must_match_the_actual_input(string field)
    {
        var handler = new Handler(body => { var reply = Reply(body); reply[field] = Guid.NewGuid().ToString(); return Completion(reply.ToJsonString()); });
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => Run(http));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Distinguishes technical or invalid responses from a valid decision to ask questions.</summary>
    [Theory]
    [InlineData("malformed")]
    [InlineData("null")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("case")]
    [InlineData("duplicate")]
    [InlineData("unsupported")]
    [InlineData("numeric-state")]
    [InlineData("null-state")]
    [InlineData("question-missing")]
    [InlineData("question-case")]
    [InlineData("blank-rationale")]
    [InlineData("null-rationale")]
    [InlineData("questions-null")]
    [InlineData("resolved-questions")]
    [InlineData("unresolved-empty")]
    [InlineData("question-blank")]
    [InlineData("reason-blank")]
    [InlineData("question-type")]
    [InlineData("question-extra")]
    [InlineData("question-duplicate")]
    [InlineData("length")]
    [InlineData("refusal")]
    [InlineData("duplicate-envelope")]
    [InlineData("bytes")]
    [InlineData("depth")]
    public async Task Malformed_or_technical_outputs_never_become_semantic_questions(string attack)
    {
        var handler = new Handler(body =>
        {
            var reply = Reply(body, attack.StartsWith("question", StringComparison.Ordinal) || attack == "reason-blank" || attack == "unresolved-empty" ? "Unresolved" : "Resolved");
            if (attack == "missing") reply.Remove("questions");
            if (attack == "extra") reply["sourceComplete"] = true;
            if (attack == "case") { reply["Decision"] = reply["decision"]!.DeepClone(); reply.Remove("decision"); }
            if (attack == "unsupported") reply["decision"] = "resolved";
            if (attack == "numeric-state") reply["decision"] = 0;
            if (attack == "null-state") reply["decision"] = null;
            if (attack == "question-missing") reply["questions"]![0]!.AsObject().Remove("reason");
            if (attack == "question-case") { reply["questions"]![0]!["Reason"] = "Wrong case."; reply["questions"]![0]!.AsObject().Remove("reason"); }
            if (attack == "blank-rationale") reply["rationale"] = "  ";
            if (attack == "null-rationale") reply["rationale"] = null;
            if (attack == "questions-null") reply["questions"] = null;
            if (attack == "resolved-questions") reply["questions"] = Reply(body, "Unresolved")["questions"]!.DeepClone();
            if (attack == "unresolved-empty") reply["questions"] = new JsonArray();
            if (attack == "question-blank") reply["questions"]![0]!["question"] = " ";
            if (attack == "reason-blank") reply["questions"]![0]!["reason"] = " ";
            if (attack == "question-type") reply["questions"]![0]!["reason"] = 7;
            if (attack == "question-extra") reply["questions"]![0]!["approved"] = true;
            if (attack == "bytes") reply["rationale"] = new string('x', 512 * 1024);
            if (attack == "depth") reply["questions"] = JsonNode.Parse(new string('[', 20) + "0" + new string(']', 20));
            var text = attack switch { "malformed" => "{", "null" => "null", "duplicate" => reply.ToJsonString().Insert(1, "\"decision\":\"Resolved\","),
                "question-duplicate" => reply.ToJsonString().Replace("\"question\":", "\"question\":\"duplicate\",\"question\":", StringComparison.Ordinal), _ => reply.ToJsonString() };
            return Completion(text, attack == "length" ? "length" : "stop", attack == "refusal" ? "refused" : null, attack == "duplicate-envelope");
        });
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => Run(http));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Enforces byte and native token limits before the first transport call.</summary>
    [Theory]
    [InlineData(800000)]
    [InlineData(40000)]
    public async Task Byte_and_native_token_admission_reject_before_HTTP(int length)
    {
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => Run(http, evidence: JsonSerializer.SerializeToElement(new { source = new string('x', length) })));
        Assert.Equal(0, handler.Calls);
    }

    /// <summary>Checks that a retryable status still results in exactly one transport attempt.</summary>
    [Fact]
    public async Task Retryable_HTTP_failure_has_one_actual_attempt()
    {
        var handler = new Handler(_ => new(HttpStatusCode.TooManyRequests));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => Run(http));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Checks cancellation both before dispatch and while the scripted transport is suspended.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_before_dispatch_or_across_suspended_HTTP_cannot_mint_result(bool after)
    {
        using var cancel = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()))
            { BeforeReply = async () => { entered.TrySetResult(); await release.Task; } };
        using var http = new HttpClient(handler);
        if (!after) cancel.Cancel();
        var pending = Run(http, cancel.Token);
        if (after) Assert.False(pending.IsCompleted);
        try
        {
            if (after)
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False(pending.IsCompleted);
                cancel.Cancel();
            }
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        Assert.Equal(after ? 1 : 0, handler.Calls);
    }

    /// <summary>Rejects missing identity bindings and empty evidence before entering the transport.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_binding_or_empty_evidence_fails_without_dispatch(bool binding)
    {
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(() => Producer(http).DecideAsync(binding ? default : Candidate, View, Response,
            binding ? Evidence : JsonSerializer.SerializeToElement(new { })));
        Assert.Equal(0, handler.Calls);
    }

    /// <summary>Checks that the native call owns a snapshot independent of the disposed input document.</summary>
    [Fact]
    public async Task Input_snapshot_survives_caller_document_disposal_during_native_await()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(body => Completion(Reply(body).ToJsonString()))
            { BeforeReply = async () => { entered.TrySetResult(); await release.Task; } };
        using var http = new HttpClient(handler);
        using var document = JsonDocument.Parse(Evidence.GetRawText());
        var pending = Run(http, evidence: document.RootElement);
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); document.Dispose(); }
        finally { release.TrySetResult(); }
        var result = await pending;
        Assert.Equal(Literal, result.Input.GetProperty("evidence").GetProperty("source").GetString());
        Assert.Equal(1, handler.Calls);
    }
}
