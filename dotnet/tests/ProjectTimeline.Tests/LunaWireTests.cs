using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks the Luna HTTP payload and SDK usage mapping using a synthetic provider response.</summary>
public sealed class LunaWireTests
{
    /// <summary>Verifies Luna sends strict JSON and the output cap with no temperature field and reasoning effort set to none.</summary>
    [Fact]
    public async Task Luna_preserves_strict_schema_and_uses_bounded_nonreasoning_output()
    {
        using var handler = new Capture();
        using var http = new HttpClient(handler);
        var provider = new CustomOpenAIClient("offline", http, true);
        var agent = new LocalCustomHarnessAgent(provider);
        agent.Init("offline", AgentModelPolicy.ChatModel, "Return a value.", []);
        var options = CustomOpenAIClient.StrictJsonSchemaOptions(JsonSerializer.SerializeToElement(new
        {
            type = "object",
            additionalProperties = false,
            properties = new { value = new { type = "string" } },
            required = new[] { "value" }
        }), "fixture");
        options.MaxOutputTokens = 700;
        options.Temperature = 0;

        var response = await agent.RunAsync<Dictionary<string, string>>("synthetic", new StructuredAgentRunOptions
        {
            ChatOptions = options,
            SerializerOptions = new JsonSerializerOptions(),
            ValidateResponse = response => Assert.Equal("{\"value\":\"synthetic\"}", response.Text),
            InvalidResult = () => new InvalidOperationException("Invalid offline fixture response.")
        }, CancellationToken.None);
        Assert.Equal("synthetic", response.Result!["value"]);
        Assert.Equal(AgentModelPolicy.ChatModel, handler.Request.GetProperty("model").GetString());
        Assert.Equal(700, handler.Request.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal("none", handler.Request.GetProperty("reasoning_effort").GetString());
        Assert.False(handler.Request.TryGetProperty("temperature", out _));
        Assert.True(handler.Request.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean());
    }

    /// <summary>Checks the cost session receives token counts and estimates only supported model, cache, and tier combinations.</summary>
    [Theory]
    [InlineData(30, "default", AgentModelPolicy.ChatModel, "0.0000299")]
    [InlineData(null, "default", AgentModelPolicy.ChatModel, "0.0000284")]
    [InlineData(90, "default", AgentModelPolicy.ChatModel, null)]
    [InlineData(30, "priority", AgentModelPolicy.ChatModel, null)]
    [InlineData(30, "default", "unpriced-model", null)]
    public async Task Actual_sdk_usage_reaches_cost_accounting(int? writes, string tier, string responseModel, string? expected)
    {
        using var handler = new Capture(writes, tier, responseModel);
        using var http = new HttpClient(handler);
        using var chat = new CustomOpenAIClient("offline", http, true).GetChatClient(AgentModelPolicy.ChatModel);
        using var session = AgentCostSession.Start();
        session.BeginCall(AgentModelPolicy.ChatModel);
        var response = await chat.GetResponseAsync([new(ChatRole.User, "synthetic")], new ChatOptions { MaxOutputTokens = 700 });
        session.CompleteCall(AgentModelPolicy.ChatModel, response);
        var totals = session.GetSnapshot().Totals;
        Assert.Equal(100, totals.InputTokenCount);
        Assert.Equal(10, totals.OutputTokenCount);
        Assert.Equal(20, totals.CachedInputTokenCount);
        Assert.Equal(expected is null ? (decimal?)null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), totals.EstimatedTotalCost);
        Assert.Equal(expected is not null, totals.IsEstimatedCostComplete);
        if (writes == 90) Assert.False(totals.IsUsageComplete);
    }

    /// <summary>Checks that choosing the older model bypasses Luna-only request normalization.</summary>
    [Fact]
    public async Task Explicit_old_model_keeps_its_original_temperature_and_no_reasoning_override()
    {
        using var handler = new Capture(responseModel: "gpt-4o-mini");
        using var http = new HttpClient(handler);
        using var chat = new CustomOpenAIClient("offline", http, true).GetChatClient("gpt-4o-mini");
        await chat.GetResponseAsync([new(ChatRole.User, "synthetic")], new ChatOptions { MaxOutputTokens = 700, Temperature = 0 });
        Assert.Equal("gpt-4o-mini", handler.Request.GetProperty("model").GetString());
        Assert.Equal(0, handler.Request.GetProperty("temperature").GetDouble());
        Assert.False(handler.Request.TryGetProperty("reasoning_effort", out _));
        Assert.Equal(700, handler.Request.GetProperty("max_completion_tokens").GetInt32());
    }

    /// <summary>Records outbound JSON and returns configurable synthetic usage through the HTTP layer.</summary>
    /// <param name="writes">Reported cache-write count, or null to omit the field.</param>
    /// <param name="tier">Service tier reported in the response.</param>
    /// <param name="responseModel">Model reported in the response.</param>
    private sealed class Capture(int? writes = 0, string tier = "default", string responseModel = AgentModelPolicy.ChatModel) : HttpMessageHandler
    {
        /// <summary>Gets the most recent outbound request body, detached from its parser.</summary>
        public JsonElement Request { get; private set; }

        /// <summary>Returns an offline completion whose wire metadata can be read by the real SDK.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Request = doc.RootElement.Clone();
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
            {
                id = "offline",
                model = responseModel,
                created = 0,
                service_tier = tier,
                usage = new
                {
                    prompt_tokens = 100,
                    completion_tokens = 10,
                    total_tokens = 110,
                    prompt_tokens_details = new { cached_tokens = 20, cache_write_tokens = writes }
                },
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = "{\"value\":\"synthetic\"}" } } }
            }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }), Encoding.UTF8, "application/json") };
        }
    }
}
