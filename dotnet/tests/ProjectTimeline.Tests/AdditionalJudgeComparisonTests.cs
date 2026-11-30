using System.Text.Json;
using System.Text.Json.Nodes;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.Evaluation;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.JudgeTestRunner.Additional;
using ProjectTimeline.Judges.Comparison;
using ProjectTimeline.Judges.GuidedPair;
using ProjectTimeline.Judges.IsolatedReconciliation;
using ProjectTimeline.Judges.Reconciliation;
using Microsoft.Extensions.AI;
using System.Net;
using System.Text;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class AdditionalJudgeComparisonTests
{
    private static JsonObject Payload(string suite)
    {
        var id = "00000000-0000-4000-8000-000000000111";
        var fact = new JsonObject { ["id"] = id, ["claim"] = "claim", ["entityKey"] = "e", ["entityType"] = "t", ["sourceQuote"] = "quote", ["sourceKind"] = "Entry" };
        JsonObject request;
        JsonObject response;
        if (suite == "guided-pair")
        {
            var claim = new JsonObject { ["claim"] = "claim", ["entityKey"] = "e", ["entityType"] = "t", ["sourceQuote"] = "quote", ["sourceKind"] = "Entry" };
            request = JsonNode.Parse("{\"inputId\":\"one\",\"pair\":{\"sourceView\":{\"anchorId\":\"00000000-0000-4000-8000-000000000001\",\"viewId\":\"00000000-0000-4000-8000-000000000002\",\"version\":1},\"left\":{\"sessionId\":\"00000000-0000-4000-8000-000000000003\",\"value\":\"00000000-0000-4000-8000-000000000004\"},\"right\":{\"sessionId\":\"00000000-0000-4000-8000-000000000003\",\"value\":\"00000000-0000-4000-8000-000000000005\"}}}")!.AsObject();
            request["left"] = claim; request["right"] = claim.DeepClone();
            response = new() { ["state"] = "Compatible", ["rationale"] = "supported" };
        }
        else if (suite == "reconciliation")
        {
            fact.Remove("sourceKind");
            request = new() { ["inputId"] = "one", ["candidate"] = fact, ["effectiveAccepted"] = new JsonArray() };
            response = new() { ["state"] = "Accepted", ["reason"] = null, ["relatedIds"] = new JsonArray() };
        }
        else
        {
            request = new() { ["inputId"] = "one", ["candidate"] = fact };
            if (suite == "isolated-reconciliation")
            {
                request["clarification"] = false;
                response = new() { ["state"] = "Accepted", ["reason"] = null, ["relatedIds"] = new JsonArray(), ["invalidations"] = new JsonArray() };
            }
            else
            {
                request["explanation"] = "explanation"; request["source"] = new JsonObject { ["title"] = "title", ["content"] = "quote" };
                response = new() { ["claim"] = "claim", ["entityKey"] = "e", ["entityType"] = "t", ["sourceQuote"] = "quote", ["sourceKind"] = "Entry" };
            }
        }
        return new() { ["AdditionalSuite"] = suite, ["Question"] = "Q", ["Authored"] = request.DeepClone(), ["Runtime"] = request, ["Expected"] = new JsonObject { ["state"] = "Accepted" }, ["Response"] = response, ["EmittedFacts"] = new JsonArray(), ["Binding"] = suite == "guided-pair" ? new JsonObject { ["authoredLeftId"] = "00000000-0000-4000-8000-000000000004", ["runtimeLeftId"] = "00000000-0000-4000-8000-000000000004", ["authoredRightId"] = "00000000-0000-4000-8000-000000000005", ["runtimeRightId"] = "00000000-0000-4000-8000-000000000005" } : null };
    }
    private static JsonElement Element(JsonObject value) => JsonSerializer.SerializeToElement(value);

    [Theory]
    [InlineData("reconciliation")]
    [InlineData("isolated-reconciliation")]
    [InlineData("regeneration")]
    [InlineData("guided-pair")]
    public void AcceptsAdditionalSuites(string suite) => Assert.NotNull(StructuredComparisonJudge.Project(Element(Payload(suite))));

    [Theory]
    [InlineData("reconciliation")]
    [InlineData("isolated-reconciliation")]
    [InlineData("regeneration")]
    [InlineData("guided-pair")]
    public void RejectsMismatchedEvidence(string suite)
    {
        var payload = Payload(suite);
        if (suite == "guided-pair") payload["Binding"]!["runtimeLeftId"] = Guid.NewGuid().ToString();
        else payload["Runtime"]!["candidate"]!["claim"] = "different";
        Assert.Equal("InvalidInput", Assert.Throws<ComparisonJudgeException>(() => StructuredComparisonJudge.Project(Element(payload))).ReasonCode);
    }

    [Fact]
    public void RejectsUnemittedIsolatedReference()
    {
        var payload = Payload("isolated-reconciliation");
        payload["Response"]!["state"] = "Conflict";
        payload["Response"]!["reason"] = "conflict";
        payload["Response"]!["relatedIds"] = new JsonArray(Guid.NewGuid().ToString());
        Assert.Equal("InvalidInput", Assert.Throws<ComparisonJudgeException>(() => StructuredComparisonJudge.Project(Element(payload))).ReasonCode);
    }

    [Fact]
    public void IsolatedReferencesMustBeEmittedAndClarificationsMayInvalidate()
    {
        var payload = Payload("isolated-reconciliation");
        var id = Guid.NewGuid().ToString();
        payload["EmittedFacts"] = new JsonArray(new JsonObject { ["id"] = id, ["claim"] = "evidence" });
        payload["Response"]!["state"] = "Conflict";
        payload["Response"]!["reason"] = "contradiction";
        payload["Response"]!["relatedIds"] = new JsonArray(id);
        Assert.NotNull(StructuredComparisonJudge.Project(Element(payload)));
        payload["Response"]!["state"] = "Accepted";
        payload["Response"]!["reason"] = null;
        payload["Response"]!["relatedIds"] = new JsonArray();
        payload["Response"]!["invalidations"] = new JsonArray(new JsonObject { ["factId"] = id, ["reason"] = "correction" });
        Assert.Equal("InvalidInput", Assert.Throws<ComparisonJudgeException>(() => StructuredComparisonJudge.Project(Element(payload))).ReasonCode);
        payload["Authored"]!["clarification"] = true;
        payload["Runtime"]!["clarification"] = true;
        Assert.NotNull(StructuredComparisonJudge.Project(Element(payload)));
    }

    [Fact]
    public void RegenerationChecksQuoteAgainstClaimedSource()
    {
        var payload = Payload("regeneration");
        payload["Runtime"]!["explanation"] = "clarification evidence";
        payload["Authored"]!["explanation"] = "clarification evidence";
        payload["Response"]!["sourceKind"] = "Clarification";
        payload["Response"]!["sourceQuote"] = "clarification evidence";
        Assert.NotNull(StructuredComparisonJudge.Project(Element(payload)));
        payload["Response"]!["sourceQuote"] = "quote";
        Assert.Equal("InvalidInput", Assert.Throws<ComparisonJudgeException>(() => StructuredComparisonJudge.Project(Element(payload))).ReasonCode);
    }

    private sealed class OfflineHandler(string suite) : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            object message;
            string finish;
            if (suite == "isolated-reconciliation" && Calls == 1)
            {
                finish = "tool_calls";
                message = new { role = "assistant", content = (string?)null, tool_calls = new[] { new { id = "call1", type = "function", function = new { name = "search_accepted_facts", arguments = "{\"query\":\"review\",\"limit\":1}" } } } };
            }
            else
            {
                finish = "stop";
                var input = JsonNode.Parse(body["messages"]![1]!["content"]!.GetValue<string>())!;
                JsonObject result;
                if (suite == "guided-pair") result = new() { ["inputId"] = input["inputId"]!.DeepClone(), ["viewId"] = input["pair"]!["sourceView"]!["viewId"]!.DeepClone(), ["leftId"] = input["pair"]!["left"]!["value"]!.DeepClone(), ["rightId"] = input["pair"]!["right"]!["value"]!.DeepClone(), ["state"] = "Compatible", ["rationale"] = "Both can coexist." };
                else if (suite == "regeneration") result = new() { ["inputId"] = input["inputId"]!.DeepClone(), ["candidateId"] = input["candidate"]!["id"]!.DeepClone(), ["fact"] = new JsonObject { ["claim"] = "Grounded", ["entityKey"] = input["candidate"]!["entityKey"]!.DeepClone(), ["entityType"] = input["candidate"]!["entityType"]!.DeepClone(), ["sourceQuote"] = input["source"]!["content"]!.DeepClone(), ["sourceKind"] = "Entry" } };
                else
                {
                    result = new() { ["inputId"] = input["inputId"]!.DeepClone(), ["candidateId"] = input["candidate"]!["id"]!.DeepClone(), ["state"] = "Accepted", ["reason"] = null, ["relatedIds"] = new JsonArray() };
                    if (suite == "isolated-reconciliation") result["invalidations"] = new JsonArray();
                }
                message = new { role = "assistant", content = result.ToJsonString() };
            }
            var reply = JsonSerializer.Serialize(new { id = "offline", model = "gpt-4o-mini", created = 0, choices = new[] { new { index = 0, finish_reason = finish, message } } });
            return new(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class ComparisonChat : IChatClient
    {
        internal int Calls;
        internal string? Message;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++; Message = messages.Last().Text;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "{\"Rating\":\"Good\",\"Explanation\":\"Evidence reviewed.\"}")) { FinishReason = ChatFinishReason.Stop });
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Theory]
    [InlineData("reconciliation", "reconciliation_judgment_scenarios.csv")]
    [InlineData("isolated-reconciliation", "isolated_reconciliation_scenarios.csv")]
    [InlineData("regeneration", "regeneration_scenarios.csv")]
    [InlineData("guided-pair", "guided_pair_judgment_scenarios.csv")]
    public async Task CapturesCorpusAndCallsComparisonOffline(string suite, string file)
    {
        var root = AdditionalJudgeFixtures.Root(file);
        Assert.NotNull(root);
        foreach (var row in EvaluationScenarioCsv.ReadFile(Path.Combine(root!.FullName, "Evaluations", file)))
        {
            var input = row.Input!.Value;
            var handler = new OfflineHandler(suite);
            var client = new CustomOpenAIClient("fake-offline-credential", new HttpClient(handler));
            ComparisonRequest comparison;
            switch (suite)
            {
                case "reconciliation":
                    comparison = AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, await ReconciliationAdapter.CaptureAsync(input.Deserialize<ReconciliationRequest>(JsonSerializerOptions.Web)!, client, default)); break;
                case "isolated-reconciliation":
                    var fixture = JsonNode.Parse(input.GetRawText())!;
                    fixture["searchFixture"]!["returnedFacts"]!.AsArray().Add(new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["claim"] = "not emitted" });
                    var isolated = await IsolatedReconciliationAdapter.CaptureAsync(JsonSerializer.SerializeToElement(fixture), client, default);
                    Assert.Single(isolated.EmittedFacts);
                    comparison = AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, isolated); break;
                case "regeneration":
                    var regenCapture = await RegenerationAdapter.CaptureAsync(input.GetProperty("request").Deserialize<RegenerationRequest>(JsonSerializerOptions.Web)!, client, default);
                    if (row.Number == 3)
                    {
                        var overload = typeof(AdditionalComparisonInput).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                            .SingleOrDefault(m => m.Name == "Create" && m.GetParameters().Length == 4);
                        Assert.NotNull(overload);
                        comparison = (ComparisonRequest)overload!.Invoke(null, [row.Question, row.Expected!.Value, regenCapture, input])!;
                        var actual = JsonSerializer.SerializeToElement(comparison, comparison.GetType());
                        Assert.True(actual.TryGetProperty("ProposedResponse", out var proposed));
                        Assert.Equal("Reloading starts generation.", proposed.GetProperty("Fact").GetProperty("SourceQuote").GetString());
                        Assert.NotEqual(proposed.GetProperty("Fact").GetProperty("SourceQuote").GetString(), actual.GetProperty("Response").GetProperty("SourceQuote").GetString());
                    }
                    else comparison = AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, regenCapture);
                    break;
                default:
                    comparison = AdditionalComparisonInput.Create(row.Question, row.Expected!.Value, await GuidedPairAdapter.CaptureAsync(input.Deserialize<GuidedPairRequest>(JsonSerializerOptions.Web)!, client, default)); break;
            }
            var chat = new ComparisonChat();
            using var judge = new StructuredComparisonJudge(chat, "Judge captured evidence.");
            Assert.Equal(EvaluationRating.Good, (await judge.JudgeTypedAsync(comparison)).Rating);
            Assert.Equal(1, chat.Calls);
            ComparisonRequest mismatched = comparison switch
            {
                ReconciliationComparisonRequest r => r with { Runtime = r.Runtime with { Candidate = r.Runtime.Candidate with { Id = Guid.NewGuid() } } },
                IsolatedComparisonRequest r => r with { Runtime = r.Runtime with { Candidate = r.Runtime.Candidate with { Id = Guid.NewGuid() } } },
                RegenerationComparisonRequest r => r with { Response = r.Response with { SourceQuote = "invented quote" } },
                GuidedPairComparisonRequest r => r with { Binding = r.Binding with { RuntimeLeftId = Guid.NewGuid() } },
                _ => throw new InvalidOperationException()
            };
            Assert.Equal("InvalidInput", (await Assert.ThrowsAsync<ComparisonJudgeException>(() => judge.JudgeTypedAsync(mismatched))).ReasonCode);
            Assert.Equal(1, chat.Calls);
            Assert.Contains(row.Question, chat.Message!);
            Assert.DoesNotContain("not emitted", chat.Message!);
            Assert.Equal(suite == "isolated-reconciliation" ? 2 : 1, handler.Calls);
        }
    }

    [Fact]
    public void UnknownSuiteEnvelopeIsRejected()
    {
        var payload = Payload("regeneration"); payload["AdditionalSuite"] = "unknown";
        Assert.Equal("InvalidInput", Assert.Throws<ComparisonJudgeException>(() => StructuredComparisonJudge.Project(Element(payload))).ReasonCode);
    }
}
