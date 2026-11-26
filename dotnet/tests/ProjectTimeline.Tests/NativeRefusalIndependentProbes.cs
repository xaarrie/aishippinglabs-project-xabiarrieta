using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.SearchFactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Runs the real search path against offline provider envelopes and inspects publication and persistence.</summary>
public sealed partial class NativeRefusalIndependentProbes
{
    /// <summary>Marks synthetic provider or model text that must not escape a rejected response.</summary>
    const string Private = "WIRE_PRIVATE_NATIVE_OR_MODEL_TEXT";

    /// <summary>Connects the real search agent to an offline transport and fresh capture objects.</summary>
    static (SearchEntriesAgent Agent, CapturingAgent Capture, TimelineFactCitationCapture Citations) Create(
        TimelineFactReviewFixture f, Wire wire, TimelineFactResearchOptions? limits = null)
    {
        var capture = new CapturingAgent(new LocalCustomHarnessAgent(
            new CustomOpenAIClient("offline-public-probe", new HttpClient(wire), true)));
        return (new(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, () => capture, options: limits), capture, new());
    }

    /// <summary>Hashes the relevant stored fields so read-only assertions compare durable state independently of tracking.</summary>
    static async Task<string> State(TimelineFactReviewFixture f)
    {
        var data = new
        {
            timelines = await f.Db.Timelines.AsNoTracking().Select(x => new { x.Id, x.FactRevision }).ToArrayAsync(),
            entries = await f.Db.TimelineEntries.AsNoTracking().Select(x => new { x.Id, x.Title, x.Content }).ToArrayAsync(),
            facts = await f.Db.TimelineFacts.AsNoTracking()
                .Select(x => new { x.Id, x.Status, x.Valid, x.Claim, x.SourceQuote, x.SourceFingerprint }).ToArrayAsync(),
            jobs = await f.Db.TimelineFactJobs.AsNoTracking().Select(x => new { x.Id, x.State }).ToArrayAsync()
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));
    }

    /// <summary>Creates provider JSON while keeping finish metadata independent of content and tool calls.</summary>
    static string Envelope(object? finish, string? content, string? refusal = null, object[]? calls = null)
    {
        var message = new Dictionary<string, object?> { { "role", "assistant" }, { "content", content } };
        if (refusal is not null)
            message["refusal"] = refusal;
        if (calls is not null)
            message["tool_calls"] = calls;

        return JsonSerializer.Serialize(new
        {
            id = "public-offline-wire",
            model = "gpt-4o-mini",
            created = 0,
            choices = new[] { new { index = 0, finish_reason = finish, message } },
            usage = new { prompt_tokens = 10, completion_tokens = 2, total_tokens = 12 }
        });
    }

    /// <summary>Builds a function call with a fixed search query and a configurable name or ID.</summary>
    static object Call(string id, string name = "search_accepted_facts") =>
        new { id, type = "function", function = new { name, arguments = "{\"query\":\"alice\"}" } };

    /// <summary>Builds the native tool-call control or a variant that exercises an admission guard.</summary>
    static string Tool(string kind = "valid")
    {
        object[] calls = kind switch
        {
            "duplicate-id" => [Call("batch-id"), Call("batch-id")],
            "two-distinct" => [Call("batch-a"), Call("batch-b")],
            "unknown-name" => [Call("batch-id", "other_search")],
            "empty-id" => [Call(" ")],
            "no-calls" => [],
            "reused-id" => [Call("first-call")],
            _ => [Call(kind == "valid" ? "first-call" : "next-call")]
        };
        return Envelope(kind == "stop-with-call" ? "stop" : "tool_calls", kind == "mixed-text" ? Private : null, calls: calls);
    }

    /// <summary>Serializes a typed answer with caller-selected citations and text.</summary>
    static string Answer(Guid[] facts, Guid[]? contexts = null, string text = "Alice owns delivery.") => JsonSerializer.Serialize(new
    {
        decision = "Answer",
        content = text,
        citedFactIds = facts,
        citedContextEvidenceIds = contexts ?? [],
        refusalReason = (string?)null
    });

    /// <summary>Serializes an application-level refusal, distinct from native provider metadata.</summary>
    static string Refuse(string reason) => JsonSerializer.Serialize(new
    {
        decision = "Refuse",
        content = (string?)null,
        citedFactIds = Array.Empty<Guid>(),
        citedContextEvidenceIds = Array.Empty<Guid>(),
        refusalReason = reason
    });

    /// <summary>Checks the actual continuation request for the accepted fact returned by the search tool.</summary>
    static void Evidence(JsonElement request, Guid expected)
    {
        var message = request.GetProperty("messages").EnumerateArray().Last(x => x.GetProperty("role").GetString() == "tool");
        using var input = JsonDocument.Parse(message.GetProperty("content").GetString()!);
        var ids = input.RootElement.GetProperty("Results").EnumerateArray()
            .SelectMany(x => x.GetProperty("Facts").EnumerateArray())
            .Select(x => x.GetProperty("Id").GetGuid());
        Assert.Contains(expected, ids);
    }

    /// <summary>Checks that rejection neither enters final validation nor leaks raw content through recorded diagnostics.</summary>
    static void NoPublication(CapturingAgent capture, TimelineFactCitationCapture citations, Exception error)
    {
        Assert.False(citations.Snapshot.PublicationAttempted);
        Assert.False(citations.Snapshot.Published);
        Assert.False(citations.Snapshot.FinalValidationAttempted);
        Assert.Empty(capture.Messages);

        Assert.DoesNotContain(Private, error.ToString());
        Assert.DoesNotContain(Private, JsonSerializer.Serialize(citations.Snapshot));
        Assert.DoesNotContain(Private, JsonSerializer.Serialize(capture.FailureDiagnostic));
    }

    /// <summary>Intercepts OpenAI-shaped requests without making a network call.</summary>
    /// <param name="reply">Builds the response from the one-based request number and parsed body.</param>
    sealed class Wire(Func<int, JsonElement, string> reply) : HttpMessageHandler
    {
        /// <summary>Gets the request bodies in arrival order.</summary>
        public List<JsonElement> Requests { get; } = [];

        /// <summary>Gets the optional source to cancel while returning a selected reply.</summary>
        public CancellationTokenSource? Cancellation { get; init; }

        /// <summary>Gets the one-based cancellation turn, or a negative value to disable it.</summary>
        public int CancelAt { get; init; } = -1;

        /// <summary>Checks that the outbound schema exposes search without exposing the internal admission controls.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            Requests.Add(body);

            Assert.DoesNotContain("ResponseAdmission", body.GetRawText());
            Assert.DoesNotContain("ToolCallAdmission", body.GetRawText());
            Assert.Equal("search_accepted_facts", Assert.Single(body.GetProperty("tools").EnumerateArray())
                .GetProperty("function").GetProperty("name").GetString());

            var response = reply(Requests.Count, body);
            if (Requests.Count == CancelAt)
                Cancellation?.Cancel();
            return new(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
