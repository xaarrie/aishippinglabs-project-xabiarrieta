using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ChatCompletion = OpenAI.Chat.ChatCompletion;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using ProjectTimeline.Judges.IsolatedReconciliation;
using ProjectTimeline.Judges.Reconciliation;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises typed judge results and admission checks without a model or database.</summary>
public sealed class TypedReconciliationTests
{
    /// <summary>Stable ID for the fact being reconciled.</summary>
    private static readonly Guid CandidateId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Stable ID that the fixture can expose through accepted-fact search.</summary>
    private static readonly Guid EmittedId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Original fact used by the isolated judge and its regeneration path.</summary>
    private static readonly IsolatedFact Candidate = new(CandidateId, "Original claim", "entity", "type", "Original quote", "Entry");

    /// <summary>Feeds a scripted reply through the structured callback and generic result boundary.</summary>
    private sealed class ProbeAgent(Func<JsonNode, JsonObject> reply) : ICustomAgent
    {
        /// <summary>Generic result type requested by the judge.</summary>
        public Type? ResultType { get; private set; }

        /// <summary>Parsed input captured from the latest structured run.</summary>
        public JsonNode? Input { get; private set; }

        /// <summary>Optional admission callback for the native response fixture.</summary>
        public Action<ChatResponse>? LeafAdmission { get; set; }

        /// <summary>Accepts event subscriptions but never emits tool calls from this scripted fixture.</summary>
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }

        /// <summary>Accepts setup without configuring an external agent.</summary>
        public void Init(string agentName, string model, string instructions, List<AITool> tools) { }

        /// <summary>Rejects untyped dispatch.</summary>
        public Task<AgentResponse> RunAsync(string message) => throw new NotSupportedException();

        /// <summary>Rejects typed dispatch that omits structured response options.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => throw new NotSupportedException();

        /// <summary>Captures the request and validates a scripted native reply before constructing the typed response.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
        {
            ResultType = typeof(T);
            Input = JsonNode.Parse(message)!;
            var text = reply(Input).ToJsonString();
            var native = JsonSerializer.Serialize(new
            {
                id = "offline", model = "offline", created = 0,
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = text } } }
            });
            // Preserve the raw completion so the admission callback sees the same response shape as the client path.
            var raw = System.ClientModel.Primitives.ModelReaderWriter.Read<ChatCompletion>(BinaryData.FromString(native))!;
            var messageResponse = new ChatMessage(ChatRole.Assistant, text);
            var chatResponse = new ChatResponse(messageResponse) { RawRepresentation = raw };
            LeafAdmission?.Invoke(chatResponse);
            options.ValidateResponse(chatResponse);
            var serializer = new JsonSerializerOptions(options.SerializerOptions);
            serializer.MakeReadOnly(populateMissingResolver: true);
            return Task.FromResult(new AgentResponse<T>(new AgentResponse(messageResponse), serializer));
        }
    }

    /// <summary>Builds a regeneration reply bound to the request IDs and grounded in the correction text.</summary>
    private static JsonObject Regenerated(JsonNode input) => new()
    {
        ["inputId"] = input["inputId"]!.DeepClone(),
        ["candidateId"] = input["candidate"]!["id"]!.DeepClone(),
        ["fact"] = new JsonObject
        {
            ["claim"] = "Updated claim",
            ["entityKey"] = "entity",
            ["entityType"] = "type",
            ["sourceQuote"] = "Correction",
            ["sourceKind"] = "Clarification"
        }
    };

    /// <summary>Builds an accepted decision that proposes invalidating the emitted fact.</summary>
    private static JsonObject Decision(JsonNode input) => new()
    {
        ["inputId"] = input["inputId"]!.DeepClone(),
        ["candidateId"] = input["candidate"]!["id"]!.DeepClone(),
        ["state"] = "Accepted", ["reason"] = null, ["relatedIds"] = new JsonArray(),
        ["invalidations"] = new JsonArray(new JsonObject { ["factId"] = EmittedId.ToString("D"), ["reason"] = "Superseded" })
    };

    /// <summary>Creates the error expected when judge admission rejects a reply.</summary>
    private static Exception Invalid() => new InvalidOperationException("invalid judge response");

    /// <summary>Builds a request with both the original quote and its correction.</summary>
    private static RegenerationRequest Regeneration() => new("nonce", Candidate, "Correction", new("title", "Original quote"));

    /// <summary>Supplies a named search tool stub that echoes its query.</summary>
    private static AIFunction Search() => AIFunctionFactory.Create((Func<string, string>)(query => query),
        new AIFunctionFactoryOptions { Name = "search_accepted_facts" });

    /// <summary>Checks typed frame dispatch, nonce propagation, and rejection of identifiers outside the supplied facts.</summary>
    [Fact]
    public async Task Frame_reconciliation_dispatches_typed_response_and_rejects_unknown_ids()
    {
        var unknown = false;
        var agent = new ProbeAgent(input => new JsonObject
        {
            ["inputId"] = input["inputId"]!.DeepClone(), ["candidateId"] = input["candidate"]!["id"]!.DeepClone(),
            ["state"] = "Conflict", ["reason"] = "Contradiction",
            ["relatedIds"] = new JsonArray((unknown ? Guid.Empty : EmittedId).ToString("D"))
        });
        var judge = new ReconciliationJudge(null!, null!, Invalid, () => agent);
        var request = new ReconciliationRequest("nonce", new(CandidateId, "claim", "entity", "type", "quote"),
            [new(EmittedId, "other", "entity", "type", "quote")]);
        var result = await judge.RunAsync(request, "model", new ChatOptions(), (_, _, _) => { }, () => { }, default);
        Assert.Equal(typeof(ReconciliationResponse), agent.ResultType);
        Assert.Equal("nonce", agent.Input!["inputId"]!.GetValue<string>());
        Assert.Equal([EmittedId.ToString("D")], result.RelatedIds);

        // Change only the reply ID to isolate the membership check.
        unknown = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => judge.RunAsync(request, "model", new ChatOptions(),
            (_, _, _) => { }, () => { }, default));
    }

    /// <summary>Checks typed regeneration and rejection of an ungrounded quote, wrong nonce, or extra field.</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("quote")]
    [InlineData("nonce")]
    [InlineData("extra")]
    public async Task Regeneration_dispatches_typed_result_and_requires_grounded_bound_shape(string variant)
    {
        var agent = new ProbeAgent(input =>
        {
            var result = Regenerated(input);
            if (variant == "quote") result["fact"]!["sourceQuote"] = "invented";
            if (variant == "nonce") result["inputId"] = "other";
            if (variant == "extra") result["fact"]!["extra"] = true;
            return result;
        });
        var judge = new IsolatedReconciliationJudge(() => agent, Invalid);
        if (variant == "valid")
        {
            var response = await judge.RegenerateAsync(Regeneration(), "model", new ChatOptions(), () => { }, default);
            Assert.Equal("Correction", response.Fact.SourceQuote);
            Assert.Equal(CandidateId.ToString("D"), response.CandidateId);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => judge.RegenerateAsync(Regeneration(), "model", new ChatOptions(), () => { }, default));
        }
        Assert.Equal(typeof(RegenerationResponse), agent.ResultType);
        Assert.Equal("Correction", agent.Input!["explanation"]!.GetValue<string>());
    }

    /// <summary>Checks typed isolated decisions and rejects invalidation outside the permitted accepted-search workflow.</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("foreign")]
    [InlineData("draft")]
    [InlineData("conflict")]
    [InlineData("no-search")]
    public async Task Isolated_reconciliation_dispatches_typed_result_and_checks_search_and_invalidations(string variant)
    {
        var agent = new ProbeAgent(input =>
        {
            var result = Decision(input);
            if (variant == "foreign") result["invalidations"]![0]!["factId"] = Guid.Empty.ToString("D");
            if (variant == "conflict") { result["state"] = "Conflict"; result["reason"] = "Contradiction"; }
            return result;
        });
        var judge = new IsolatedReconciliationJudge(() => agent, Invalid);
        var successes = 0;
        // Count the search-success checks even when the first one rejects the reply.
        void RequireSuccess()
        {
            successes++;
            if (variant == "no-search") throw Invalid();
        }
        Task<IsolatedResponse> Run() => judge.RunAsync(new("nonce", Candidate, variant != "draft"), "model", new ChatOptions(),
            Search(), () => new HashSet<Guid> { EmittedId }, RequireSuccess,
            (_, admission) => agent.LeafAdmission = admission, () => { }, default);
        if (variant == "valid")
        {
            var response = await Run();
            Assert.Equal("Accepted", response.State);
            Assert.Equal(EmittedId.ToString("D"), Assert.Single(response.Invalidations).FactId);
            Assert.Equal(2, successes);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Run);
            Assert.Equal(1, successes);
        }
        Assert.Equal(typeof(IsolatedResponse), agent.ResultType);
    }
}
