using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.Tests.AgentTests.Support;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks that opaque SDK metadata remains budgeted without becoming part of the application contract.</summary>
[Collection(IsolatedAgentCollection.Name)]
public sealed class SdkMetadataContractTests
{
    /// <summary>Compares search and reconciliation with and without SDK extensions while checking persisted facts stay unchanged.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Typed_sdk_metadata_does_not_replace_search_or_reconciliation_contract(bool reconciliation, bool metadata)
    {
        await using var f = await FactAgentLiveDatabase.CreateAsync();
        var accepted = await f.AcceptAsync("Alice owns Atlas delivery.");
        const string claim = "Atlas delivery starts on Monday.";
        var entry = await f.EntryAsync(claim);
        await f.GenerateAsync(entry, FactAgentLiveFixtures.Candidate(claim, "atlas-delivery", "Schedule"));
        var draft = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == entry.Id);
        var before = JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync());
        using var handler = new Provider(reconciliation, metadata, accepted.Id);
        using var http = new HttpClient(handler);
        var client = new CustomOpenAIClient("offline-not-a-credential", http, isolateHarnessFacilities: true);
        Exception? error;
        if (reconciliation)
        {
            var candidate = new TimelineFactIsolatedReconciliationAgent.Fact(draft.Id, draft.Claim,
                draft.EntityKey, draft.EntityType, draft.SourceQuote, draft.SourceKind);
            var tools = new TimelineFactIsolatedReconciliationTools(f.Db, new TimelineFactSearch(f.Db, f.Scope(entry), f.Actor.Id, false));
            error = await Record.ExceptionAsync(async () =>
            {
                var result = await new TimelineFactIsolatedReconciliationAgent(client)
                    .ReconcileAsync(candidate, false, tools, CancellationToken.None);
                Assert.Equal("Accepted", result.Status);
                Assert.Null(result.Reason);
                Assert.Empty(result.RelatedIds);
                Assert.Empty(result.Invalidations);
                Assert.Equal(1, tools.Successful);
                Assert.Contains(accepted.Id, tools.Ids);
                await tools.RevalidateAsync(CancellationToken.None);
            });
        }
        else
        {
            using var chat = client.GetChatClient(AgentModelPolicy.ChatModel);
            error = await Record.ExceptionAsync(async () =>
            {
                var result = await new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false,
                    chatClient: chat, telemetryOptions: new(CaptureAgentContent: false))
                    .RunAsync("Who owns Atlas delivery?");
                Assert.Equal("Alice owns Atlas delivery.", result.Content);
                Assert.Equal(accepted.Id, Assert.Single(result.Citations).FactId);
            });
        }

        // Report only the diagnostic shape, then check both the draft and accepted fact snapshots.
        Assert.True(error is null, $"Calls={handler.Calls}; outer={error?.GetType().Name}; inner={error?.InnerException?.GetType().Name}; reason={(error?.InnerException as AgentInputBudgetException)?.Reason}");
        Assert.Equal(2, handler.Calls);
        Assert.Equal(before, JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()));
    }

    /// <summary>Checks budget growth for opaque metadata on both a completion and an individual tool call.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Opaque_sdk_metadata_is_counted(bool standaloneToolCall)
    {
        // Vary the extension payload without changing the visible chat content.
        long Count(int length)
        {
            var metadata = JsonSerializer.Serialize(new string('x', length));
            ChatMessage message;
            if (standaloneToolCall)
            {
                var json = """
                    {"id":"call_fixture","type":"function","function":{"name":"lookup","arguments":"{}"},"sdk_extension":
                    """ + metadata + "}";
                var raw = System.ClientModel.Primitives.ModelReaderWriter.Read<OpenAI.Chat.ChatToolCall>(BinaryData.FromString(json));
                message = new(ChatRole.Assistant,
                    [new FunctionCallContent("call_fixture", "lookup") { RawRepresentation = raw }]);
            }
            else
            {
                var json = """
                    {"id":"offline","model":"gpt-4o-mini","created":0,"choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"fixture","sdk_extension":
                    """ + metadata + "}}]}";
                message = new(ChatRole.Assistant, "fixture")
                {
                    RawRepresentation = System.ClientModel.Primitives.ModelReaderWriter.Read<OpenAI.Chat.ChatCompletion>(BinaryData.FromString(json))
                };
            }
            return new AgentRequestTokenCounter().CountTokens([message], new ChatOptions(), CancellationToken.None);
        }

        Assert.True(Count(4096) - Count(0) >= 4096);
    }

    /// <summary>Checks that continuation uses Luna capacity and an oversized continuation never reaches transport or cost accounting.</summary>
    [Theory]
    [InlineData(30000, true)]
    [InlineData(180000, false)]
    public async Task Search_continuation_uses_Luna_capacity_and_rejects_before_another_accounted_call(int padding, bool allowed)
    {
        await using var f = await FactAgentLiveDatabase.CreateAsync();
        var accepted = await f.AcceptAsync("Alice owns Atlas delivery.");
        var before = JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync());
        using var handler = new Provider(false, true, accepted.Id, padding);
        using var http = new HttpClient(handler);
        using var chat = new CustomOpenAIClient("offline", http, true).GetChatClient(AgentModelPolicy.ChatModel);
        using var session = AgentCostSession.Start();
        var error = await Record.ExceptionAsync(async () =>
        {
            var result = await new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false,
                chatClient: chat, telemetryOptions: new(CaptureAgentContent: false)).RunAsync("Who owns Atlas delivery?");
            Assert.Equal(accepted.Id, Assert.Single(result.Citations).FactId);
        });

        if (allowed)
            Assert.Null(error);
        else
        {
            var failure = Assert.IsType<TimelineFactInformationSynthesisException>(error);
            Assert.Equal(AgentInputBudgetReason.InputLimit, Assert.IsType<AgentInputBudgetException>(failure.InnerException).Reason);
        }
        Assert.Equal(allowed ? 2 : 1, handler.Calls);
        Assert.Equal(handler.Calls, session.GetSnapshot().Totals.CallCount);
        Assert.Equal(before, JsonSerializer.Serialize(await f.Db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()));
    }

    /// <summary>Simulates one tool call and one structured result at the HTTP boundary.</summary>
    /// <param name="reconciliation">Selects the reconciliation response contract instead of search.</param>
    /// <param name="metadata">Controls whether to attach opaque SDK extensions to the tool-call turn.</param>
    /// <param name="factId">Accepted fact the search answer may cite.</param>
    /// <param name="padding">Size of the optional metadata payload used by budget checks.</param>
    private sealed class Provider(bool reconciliation, bool metadata, Guid factId, int padding = 0) : HttpMessageHandler
    {
        /// <summary>Gets the number of requests that reached the scripted provider.</summary>
        public int Calls { get; private set; }

        private JsonNode? input;

        /// <summary>Checks strict outbound options and returns either a tool call or the bound final result.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            Assert.True(body["response_format"]!["json_schema"]!["strict"]!.GetValue<bool>());
            Assert.Equal(AgentModelPolicy.ChatModel, body["model"]!.GetValue<string>());
            Assert.Equal("none", body["reasoning_effort"]!.GetValue<string>());
            Assert.Equal(reconciliation ? 4096 : 1500, body["max_completion_tokens"]!.GetValue<int>());
            if (reconciliation)
            {
                const string rule = "For Accepted, reason must be null and relatedIds must be empty. For Conflict, reason must be a nonblank specific explanation.";
                Assert.Contains(rule, body["messages"]![0]!["content"]!.GetValue<string>());
                Assert.Equal(rule, body["response_format"]!["json_schema"]!["schema"]!["properties"]!["reason"]!["description"]!.GetValue<string>());
                if (input is null)
                    input = JsonNode.Parse(body["messages"]![1]!["content"]!.GetValue<string>());
            }

            JsonObject message;
            if (Calls == 1)
            {
                message = new() { ["role"] = "assistant", ["content"] = null,
                    ["tool_calls"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "call_fixture", ["type"] = "function", ["function"] = new JsonObject
                        { ["name"] = "search_accepted_facts", ["arguments"] = "{\"query\":\"Atlas delivery\",\"limit\":10}" }
                    }) };
                if (metadata)
                {
                    message["annotations"] = new JsonArray();
                    // SDK-owned opaque metadata, not additions to our business/tool contracts.
                    message["sdk_extension"] = new JsonObject { ["version"] = 1 };
                    message["tool_calls"]![0]!["sdk_extension"] = "synthetic";
                    if (padding > 0) message["sdk_padding"] = new string('x', padding);
                }
            }
            else
            {
                Assert.Equal(2, Calls);
                object result = reconciliation ? new
                {
                    inputId = input!["inputId"]!.GetValue<string>(), candidateId = input["candidate"]!["id"]!.GetValue<string>(),
                    state = "Accepted", reason = (string?)null, relatedIds = Array.Empty<string>(), invalidations = Array.Empty<object>()
                } : (object)new
                {
                    decision = "Answer", content = "Alice owns Atlas delivery.", citedFactIds = new[] { factId.ToString() },
                    citedContextEvidenceIds = Array.Empty<string>(), refusalReason = (string?)null
                };
                message = new() { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(result) };
            }
            var envelope = new JsonObject
            {
                ["id"] = "offline", ["model"] = "gpt-4o-mini", ["created"] = 0,
                ["choices"] = new JsonArray(new JsonObject
                { ["index"] = 0, ["finish_reason"] = Calls == 1 ? "tool_calls" : "stop", ["message"] = message })
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(envelope.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }
}
