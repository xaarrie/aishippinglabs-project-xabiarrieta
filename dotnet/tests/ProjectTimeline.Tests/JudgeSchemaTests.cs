using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Judges.GuidedPair;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks generated judge schemas against the provider contract and contrasts them with the generic SDK path.</summary>
public sealed class JudgeSchemaTests
{
    /// <summary>Models a response with one constrained field.</summary>
    /// <param name="Value">Required string with a minimum length.</param>
    private sealed record Original([property: System.ComponentModel.DataAnnotations.MinLength(1)] string Value);

    /// <summary>Adds a field so the test can distinguish schema generation from a hard-coded schema.</summary>
    /// <param name="Value">The original constrained string.</param>
    /// <param name="Extra">The additional required string.</param>
    private sealed record Changed([property: System.ComponentModel.DataAnnotations.MinLength(1)] string Value, string Extra);

    /// <summary>Checks that a new CLR field appears as a required JSON property without relaxing strict object validation.</summary>
    [Fact]
    public void Framework_schema_changes_when_the_response_class_changes()
    {
        var helper = typeof(ProjectTimeline.AgentFramework.LocalCustomAgent).Assembly.GetType("ProjectTimeline.AgentFramework.StrictResponseSchema");
        Assert.NotNull(helper);
        var method = helper!.GetMethod("For")!;

        // Invoke the same generic helper for both response shapes.
        JsonElement Schema(Type t) => (JsonElement)method.MakeGenericMethod(t).Invoke(null, null)!;

        var original = Schema(typeof(Original));
        var changed = Schema(typeof(Changed));
        Assert.Equal(1, original.GetProperty("properties").GetProperty("value").GetProperty("minLength").GetInt32());
        Assert.False(original.GetProperty("properties").TryGetProperty("extra", out _));
        Assert.Equal("string", changed.GetProperty("properties").GetProperty("extra").GetProperty("type").GetString());
        Assert.Contains(changed.GetProperty("required").EnumerateArray(), x => x.GetString() == "extra");
        Assert.False(changed.GetProperty("additionalProperties").GetBoolean());
    }

    /// <summary>Pins each judge's schema to its established wire shape without depending on JSON formatting.</summary>
    [Fact]
    public void All_six_response_schemas_preserve_the_previous_provider_contract()
    {
        var schemas = new (JsonElement Actual, string Expected)[]
        {
            (ProjectTimeline.AgentFramework.StrictResponseSchema.For<GuidedPairResponse>(), """
             {"type":"object","additionalProperties":false,"required":["inputId","viewId","leftId","rightId","state","rationale"],"properties":{"inputId":{"type":"string"},"viewId":{"type":"string"},"leftId":{"type":"string"},"rightId":{"type":"string"},"state":{"type":"string","enum":["Compatible","Conflict","Unresolved"]},"rationale":{"type":"string","minLength":1}}}
             """),
            (ProjectTimeline.AgentFramework.StrictResponseSchema.For<ProjectTimeline.Judges.Reconciliation.ReconciliationResponse>(), """
             {"type":"object","additionalProperties":false,"required":["inputId","candidateId","state","reason","relatedIds"],"properties":{"inputId":{"type":"string"},"candidateId":{"type":"string"},"state":{"type":"string","enum":["Accepted","Conflict"]},"reason":{"anyOf":[{"type":"string","minLength":1,"maxLength":4000},{"type":"null"}]},"relatedIds":{"type":"array","maxItems":200,"items":{"type":"string"}}}}
             """),
            (ProjectTimeline.AgentFramework.StrictResponseSchema.For<ProjectTimeline.Judges.IsolatedReconciliation.RegenerationResponse>(), """
             {"type":"object","additionalProperties":false,"required":["inputId","candidateId","fact"],"properties":{"inputId":{"type":"string"},"candidateId":{"type":"string"},"fact":{"type":"object","additionalProperties":false,"required":["claim","entityKey","entityType","sourceQuote","sourceKind"],"properties":{"claim":{"type":"string"},"entityKey":{"type":"string"},"entityType":{"type":"string"},"sourceQuote":{"type":"string"},"sourceKind":{"type":"string","enum":["Entry","Clarification"]}}}}}
             """),
            (ProjectTimeline.AgentFramework.StrictResponseSchema.For<ProjectTimeline.Judges.IsolatedReconciliation.IsolatedResponse>(), """
             {"type":"object","additionalProperties":false,"required":["inputId","candidateId","state","reason","relatedIds","invalidations"],"properties":{"inputId":{"type":"string"},"candidateId":{"type":"string"},"state":{"type":"string","enum":["Accepted","Conflict"]},"reason":{"description":"For Accepted, reason must be null and relatedIds must be empty. For Conflict, reason must be a nonblank specific explanation.","anyOf":[{"type":"string","minLength":1,"maxLength":4000},{"type":"null"}]},"relatedIds":{"type":"array","maxItems":200,"items":{"type":"string"}},"invalidations":{"type":"array","maxItems":200,"items":{"type":"object","additionalProperties":false,"required":["factId","reason"],"properties":{"factId":{"type":"string"},"reason":{"type":"string"}}}}}}
             """),
            (ProjectTimeline.AgentFramework.StrictResponseSchema.For<ProjectTimeline.Judges.Comparison.ComparisonResponse>(), """
             {"type":"object","additionalProperties":false,"required":["Rating","Explanation"],"properties":{"Rating":{"type":"string","enum":["Good","Bad"]},"Explanation":{"type":"string","minLength":1,"maxLength":2000,"description":"Brief evidence-grounded rationale, not private deliberation."}}}
             """),
            (ProjectTimeline.AgentFramework.StrictResponseSchema.For<ProjectTimeline.Judges.SearchResponse.SearchResponseResult>(), """
             {"type":"object","additionalProperties":false,"required":["reasoning","label"],"properties":{"reasoning":{"type":"string","minLength":1,"maxLength":2000,"description":"Brief rationale grounded in the captured answer and evidence; not a chain of thought."},"label":{"type":"string","enum":["good","bad"]}}}
             """)
        };

        foreach (var (actual, expected) in schemas)
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(expected),
                System.Text.Json.Nodes.JsonNode.Parse(actual.GetRawText())), $"Expected {expected}; actual {actual}");
    }

    /// <summary>Captures the emitted schema request and supplies a successful offline completion.</summary>
    private sealed class Capture : HttpMessageHandler
    {
        public JsonElement Request;

        /// <summary>Keeps a copy of the outbound JSON after the parser is disposed.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Request = document.RootElement.Clone();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""
                {"id":"offline","model":"gpt-4o-mini","created":0,"choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"{\"inputId\":\"i\",\"viewId\":\"v\",\"leftId\":\"l\",\"rightId\":\"r\",\"state\":\"Compatible\",\"rationale\":\"ok\"}"}}]}
                """, Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Demonstrates that the generic SDK emits a schema wrapper without the guided path's strict flag.</summary>
    [Fact]
    public async Task Native_generic_sdk_does_not_emit_strict_guided_contract()
    {
        using var handler = new Capture();
        using var http = new HttpClient(handler);
        var client = new CustomOpenAIClient("fake-offline-credential", http);
        var agent = client.CreateAgent("gpt-4o-mini", "offline", "Judge.", []);
        await agent.RunAsync<GuidedPairResponse>("offline");
        Assert.True(handler.Request.TryGetProperty("response_format", out var responseFormat), handler.Request.GetRawText());
        Assert.True(responseFormat.TryGetProperty("json_schema", out var format), handler.Request.GetRawText());
        Assert.False(format.TryGetProperty("strict", out _), handler.Request.GetRawText());
    }
}
