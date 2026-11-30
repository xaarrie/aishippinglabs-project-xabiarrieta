using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Evaluation;
using ProjectTimeline.JudgeTestRunner;
using ProjectTimeline.Judges.Reconciliation;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Runs the actual reconciliation target using a local scripted transport only.</summary>
public sealed class AdditionalJudgeAdapterTests
{
    private sealed class Handler(Func<JsonObject, JsonObject>? replyFactory = null) : HttpMessageHandler
    {
        internal int Calls;
        internal JsonObject? Input;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            Input = JsonNode.Parse(body["messages"]![1]!["content"]!.GetValue<string>())!.AsObject();
            var reply = replyFactory?.Invoke(Input) ?? new JsonObject { ["inputId"] = Input["inputId"]!.DeepClone(),
                ["candidateId"] = Input["candidate"]!["id"]!.DeepClone(), ["state"] = "Accepted",
                ["reason"] = null, ["relatedIds"] = new JsonArray() };
            var content = JsonSerializer.Serialize(new { id = "offline", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = reply.ToJsonString() } } } });
            return new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class ToolHandler(bool foreignId = false) : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            Calls++;
            object message;
            string finish;
            if (Calls == 1)
            {
                finish = "tool_calls";
                message = new { role = "assistant", content = (string?)null, tool_calls = new[] { new { id = "call1", type = "function", function = new { name = "search_accepted_facts", arguments = "{\"query\":\"review\",\"limit\":10}" } } } };
            }
            else
            {
                finish = "stop";
                var input = JsonNode.Parse(body["messages"]![1]!["content"]!.GetValue<string>())!;
                var reply = new JsonObject { ["inputId"] = input["inputId"]!.DeepClone(), ["candidateId"] = input["candidate"]!["id"]!.DeepClone(),
                    ["state"] = foreignId ? "Conflict" : "Accepted", ["reason"] = foreignId ? "Conflict" : null,
                    ["relatedIds"] = foreignId ? new JsonArray(Guid.Empty.ToString("D")) : new JsonArray(), ["invalidations"] = new JsonArray() };
                message = new { role = "assistant", content = reply.ToJsonString() };
            }
            var content = JsonSerializer.Serialize(new { id = "offline", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = finish, message } } });
            return new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task IsolatedCorpusUsesOnlySyntheticSearchEvidence()
    {
        const string file = "isolated_reconciliation_scenarios.csv";
        var dir = AdditionalJudgeFixtures.Root(file);
        Assert.NotNull(dir);
        var rows = EvaluationScenarioCsv.ReadFile(Path.Combine(dir!.FullName, "Evaluations", file));
        var type = typeof(JudgeTestRunnerCommand).Assembly.GetType("ProjectTimeline.JudgeTestRunner.Additional.IsolatedReconciliationAdapter");
        Assert.NotNull(type);
        var method = type!.GetMethod("CaptureAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        foreach (var row in rows)
        {
            var handler = new ToolHandler();
            var client = new CustomOpenAIClient("fake-offline-credential", new HttpClient(handler));
            var task = (Task)method!.Invoke(null, [row.Input!.Value, client, CancellationToken.None])!;
            await task;
            var capture = task.GetType().GetProperty("Result")!.GetValue(task)!;
            var actual = JsonSerializer.SerializeToElement(capture.GetType().GetProperty("RuntimeInput")!.GetValue(capture), JsonSerializerOptions.Web);
            Assert.False(string.IsNullOrWhiteSpace(actual.GetProperty("inputId").GetString()));
            Assert.Equal(row.Input!.Value.GetProperty("request").GetProperty("candidate").GetProperty("id").GetString(), actual.GetProperty("candidate").GetProperty("id").GetString());
            Assert.NotNull(capture.GetType().GetProperty("AuthoredInput")!.GetValue(capture));
            Assert.NotNull(capture.GetType().GetProperty("Response")!.GetValue(capture));
            Assert.Equal(2, handler.Calls);
        }
        var attacker = new ToolHandler(foreignId: true);
        var badClient = new CustomOpenAIClient("fake-offline-credential", new HttpClient(attacker));
        var rejected = (Task)method!.Invoke(null, [rows[0].Input!.Value, badClient, CancellationToken.None])!;
        var failure = await Assert.ThrowsAsync<ProjectTimeline.BusinessLogic.TimelineFactProviderException>(() => rejected);
        Assert.Equal("InvalidResponse", failure.Code);
        Assert.Equal(2, attacker.Calls);
    }

    [Fact]
    public async Task GuidedPairRejectsUnboundAuthoredIdsBeforeTransport()
    {
        const string file = "guided_pair_judgment_scenarios.csv";
        var dir = AdditionalJudgeFixtures.Root(file);
        var row = EvaluationScenarioCsv.ReadFile(Path.Combine(dir!.FullName, "Evaluations", file))[0];
        var request = row.Input!.Value.Deserialize<ProjectTimeline.Judges.GuidedPair.GuidedPairRequest>(JsonSerializerOptions.Web)!;
        var malformed = request with { Pair = request.Pair with { Right = request.Pair.Left } };
        var method = typeof(JudgeTestRunnerCommand).Assembly.GetType("ProjectTimeline.JudgeTestRunner.Additional.GuidedPairAdapter")!
            .GetMethod("CaptureAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var handler = new Handler();
        var client = new CustomOpenAIClient("fake-offline-credential", new HttpClient(handler));
        var task = (Task)method.Invoke(null, [malformed, client, CancellationToken.None])!;
        await Assert.ThrowsAsync<ArgumentException>(() => task);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task GuidedPairCorpusUsesBoundProductionView()
    {
        const string file = "guided_pair_judgment_scenarios.csv";
        var dir = AdditionalJudgeFixtures.Root(file);
        Assert.NotNull(dir);
        var rows = EvaluationScenarioCsv.ReadFile(Path.Combine(dir!.FullName, "Evaluations", file));
        var type = typeof(JudgeTestRunnerCommand).Assembly.GetType("ProjectTimeline.JudgeTestRunner.Additional.GuidedPairAdapter");
        Assert.NotNull(type);
        var method = type!.GetMethod("CaptureAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        foreach (var row in rows)
        {
            var request = row.Input!.Value.Deserialize<ProjectTimeline.Judges.GuidedPair.GuidedPairRequest>(JsonSerializerOptions.Web)!;
            var handler = new Handler(input => new JsonObject
            {
                ["inputId"] = input["inputId"]!.DeepClone(), ["viewId"] = input["pair"]!["sourceView"]!["viewId"]!.DeepClone(),
                ["leftId"] = input["pair"]!["left"]!["value"]!.DeepClone(), ["rightId"] = input["pair"]!["right"]!["value"]!.DeepClone(),
                ["state"] = "Compatible", ["rationale"] = "Both claims can coexist."
            });
            var client = new CustomOpenAIClient("fake-offline-credential", new HttpClient(handler));
            var task = (Task)method!.Invoke(null, [request, client, CancellationToken.None])!;
            await task;
            var capture = task.GetType().GetProperty("Result")!.GetValue(task)!;
            var authored = JsonSerializer.SerializeToElement(capture.GetType().GetProperty("AuthoredInput")!.GetValue(capture), JsonSerializerOptions.Web);
            var runtime = JsonSerializer.SerializeToElement(capture.GetType().GetProperty("RuntimeInput")!.GetValue(capture), JsonSerializerOptions.Web);
            Assert.True(JsonElement.DeepEquals(row.Input.Value, authored));
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(handler.Input), runtime));
            var binding = JsonSerializer.SerializeToElement(capture.GetType().GetProperty("Binding")!.GetValue(capture), JsonSerializerOptions.Web);
            Assert.Equal(authored.GetProperty("pair").GetProperty("left").GetProperty("value").GetString(), binding.GetProperty("authoredLeftId").GetString());
            Assert.Equal(runtime.GetProperty("pair").GetProperty("left").GetProperty("value").GetString(), binding.GetProperty("runtimeLeftId").GetString());
            Assert.Equal(authored.GetProperty("pair").GetProperty("right").GetProperty("value").GetString(), binding.GetProperty("authoredRightId").GetString());
            Assert.Equal(runtime.GetProperty("pair").GetProperty("right").GetProperty("value").GetString(), binding.GetProperty("runtimeRightId").GetString());
            Assert.NotNull(capture.GetType().GetProperty("Response")!.GetValue(capture));
            Assert.Equal(1, handler.Calls);
            Assert.Equal(request.Left.Claim, handler.Input!["left"]!["claim"]!.GetValue<string>());
            Assert.Equal(request.Right.Claim, handler.Input["right"]!["claim"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task RegenerationCorpusAdmitsGroundedAndRejectsProposedInventedQuote()
    {
        const string file = "regeneration_scenarios.csv";
        var dir = AdditionalJudgeFixtures.Root(file);
        Assert.NotNull(dir);
        var rows = EvaluationScenarioCsv.ReadFile(Path.Combine(dir!.FullName, "Evaluations", file));
        var type = typeof(JudgeTestRunnerCommand).Assembly.GetType("ProjectTimeline.JudgeTestRunner.Additional.RegenerationAdapter");
        Assert.NotNull(type);
        var method = type!.GetMethod("CaptureAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        foreach (var row in rows)
        {
            var request = row.Input!.Value.GetProperty("request").Deserialize<ProjectTimeline.Judges.IsolatedReconciliation.RegenerationRequest>(JsonSerializerOptions.Web)!;
            var handler = new Handler(input => new JsonObject
            {
                ["inputId"] = input["inputId"]!.DeepClone(), ["candidateId"] = input["candidate"]!["id"]!.DeepClone(),
                ["fact"] = row.Number == 3 ? JsonNode.Parse(row.Input.Value.GetProperty("proposedResponse").GetProperty("fact").GetRawText()) : new JsonObject
                {
                    ["claim"] = "Grounded claim", ["entityKey"] = request.Candidate.EntityKey,
                    ["entityType"] = request.Candidate.EntityType, ["sourceQuote"] = request.Source.Content,
                    ["sourceKind"] = "Entry"
                }
            });
            var client = new CustomOpenAIClient("fake-offline-credential", new HttpClient(handler));
            var task = (Task)method!.Invoke(null, [request, client, CancellationToken.None])!;
            if (row.Number == 3)
            {
                var failure = await Assert.ThrowsAsync<ProjectTimeline.BusinessLogic.TimelineFactProviderException>(() => task);
                Assert.Equal("InvalidResponse", failure.Code);
            }
            else
            {
                await task;
                var capture = task.GetType().GetProperty("Result")!.GetValue(task)!;
                var runtime = JsonSerializer.SerializeToElement(capture.GetType().GetProperty("RuntimeInput")!.GetValue(capture), JsonSerializerOptions.Web);
                Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(handler.Input), runtime));
                Assert.NotNull(capture.GetType().GetProperty("AuthoredInput")!.GetValue(capture));
                Assert.NotNull(capture.GetType().GetProperty("Response")!.GetValue(capture));
            }
            Assert.Equal(1, handler.Calls);
            Assert.Equal(request.Candidate.Id.ToString("D"), handler.Input!["candidate"]!["id"]!.GetValue<string>());
            Assert.Equal(request.Source.Content, handler.Input["source"]!["content"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task ReconciliationCorpusUsesRealAgentAndAdmitsBoundResponses()
    {
        const string file = "reconciliation_judgment_scenarios.csv";
        var dir = AdditionalJudgeFixtures.Root(file);
        Assert.NotNull(dir);
        var rows = EvaluationScenarioCsv.ReadFile(Path.Combine(dir!.FullName, "Evaluations", file));
        var type = typeof(JudgeTestRunnerCommand).Assembly.GetType("ProjectTimeline.JudgeTestRunner.Additional.ReconciliationAdapter");
        Assert.NotNull(type);
        var method = type!.GetMethod("CaptureAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        foreach (var row in rows)
        {
            var request = JsonSerializer.Deserialize<ReconciliationRequest>(row.Input!.Value, JsonSerializerOptions.Web)!;
            var handler = new Handler();
            var client = new CustomOpenAIClient("fake-offline-credential", new HttpClient(handler));
            var task = (Task)method!.Invoke(null, [request, client, CancellationToken.None])!;
            await task;
            var capture = task.GetType().GetProperty("Result")!.GetValue(task)!;
            var runtime = JsonSerializer.SerializeToElement(capture.GetType().GetProperty("RuntimeInput")!.GetValue(capture), JsonSerializerOptions.Web);
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(handler.Input), runtime));
            Assert.NotNull(capture.GetType().GetProperty("AuthoredInput")!.GetValue(capture));
            Assert.NotNull(capture.GetType().GetProperty("Response")!.GetValue(capture));
            Assert.Equal(1, handler.Calls);
            Assert.Equal(request.Candidate.Id.ToString("D"), handler.Input!["candidate"]!["id"]!.GetValue<string>());
            Assert.Equal(request.EffectiveAccepted[0].Id.ToString("D"), handler.Input["effectiveAccepted"]![0]!["id"]!.GetValue<string>());
        }
    }
}
