using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks Luna cost estimates against request-level tiers and provider-reported usage.</summary>
public sealed class LunaPricingTests
{
    /// <summary>Checks the tariff on each side of the threshold without counting cache writes as additional input.</summary>
    [Theory]
    [InlineData(272000, 1000, 2000, "0.05552")]
    [InlineData(272001, 1000, 2000, "0.1104404")]
    public void Rates_apply_per_request_and_cache_writes_are_not_double_counted(long input, long cached, long writes, string expected)
    {
        using var session = AgentCostSession.Start();
        session.BeginCall(AgentModelPolicy.ChatModel);
        session.CompleteCall(AgentModelPolicy.ChatModel, Response(input, cached, writes));

        var totals = session.GetSnapshot().Totals;
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), totals.EstimatedTotalCost);
        Assert.True(totals.IsEstimatedCostComplete);
        Assert.Equal(input + 1000, totals.TotalTokenCount);
    }

    /// <summary>Requires the long-context threshold to apply within a call rather than to the accumulated session total.</summary>
    [Fact]
    public void Two_short_requests_do_not_become_a_long_request_when_aggregated()
    {
        using var session = AgentCostSession.Start();
        for (var i = 0; i < 2; i++)
        {
            session.BeginCall(AgentModelPolicy.ChatModel);
            session.CompleteCall(AgentModelPolicy.ChatModel, Response(200000, 0, 0));
        }
        Assert.Equal(0.0824m, session.GetSnapshot().Totals.EstimatedTotalCost);
    }

    /// <summary>Separates incomplete standard pricing from incomplete usage when the tier or cache counts are invalid for estimation.</summary>
    [Theory]
    [InlineData(100, 80, 40, "default")]
    [InlineData(100, 0, -1, "default")]
    [InlineData(100, 0, 0, "priority")]
    public void Invalid_cache_subsets_or_nonstandard_service_tier_do_not_claim_complete_standard_cost(long input, long cached, long writes, string tier)
    {
        using var session = AgentCostSession.Start();
        session.BeginCall(AgentModelPolicy.ChatModel);
        session.CompleteCall(AgentModelPolicy.ChatModel, Response(input, cached, writes, tier));
        Assert.False(session.GetSnapshot().Totals.IsEstimatedCostComplete);
        Assert.Null(session.GetSnapshot().Totals.EstimatedTotalCost);
        if (writes < 0 || cached + writes > input) Assert.False(session.GetSnapshot().Totals.IsUsageComplete);
    }

    /// <summary>Checks that invalid write figures mark usage incomplete even under caller-supplied or missing tariffs.</summary>
    [Theory]
    [InlineData("default", 40)]
    [InlineData("empty", 40)]
    [InlineData("flat", 40)]
    [InlineData("long-only", 40)]
    [InlineData("empty", -1)]
    [InlineData("flat", -1)]
    public void Invalid_reported_write_usage_is_incomplete_independently_of_tariffs(string catalog, long writes)
    {
        IReadOnlyDictionary<string, AgentTokenPricing>? prices = catalog switch
        {
            "default" => null,
            "empty" => new Dictionary<string, AgentTokenPricing>(),
            "flat" => new Dictionary<string, AgentTokenPricing> { [AgentModelPolicy.ChatModel] = new(1, 2) },
            _ => new Dictionary<string, AgentTokenPricing> { [AgentModelPolicy.ChatModel] = new(1, 2,
                longContextThresholdTokens: 50, longContextPricing: new(2, 3, 1, 4)) }
        };
        using var session = AgentCostSession.Start(prices);
        session.BeginCall(AgentModelPolicy.ChatModel);
        session.CompleteCall(AgentModelPolicy.ChatModel, Response(100, 80, writes));
        var totals = session.GetSnapshot().Totals;
        Assert.False(totals.IsUsageComplete);
        Assert.Equal(100, totals.InputTokenCount);
        Assert.Equal(1000, totals.OutputTokenCount);
        if (catalog == "empty") Assert.Null(totals.EstimatedTotalCost);
        if (catalog == "flat") Assert.Equal(0.0021m, totals.EstimatedTotalCost); // Caller tariff remains authoritative.
    }

    /// <summary>Combines normalized usage with raw provider metadata for the service tier and cache writes.</summary>
    private static ChatResponse Response(long input, long cached, long writes, string tier = "default")
    {
        var raw = System.ClientModel.Primitives.ModelReaderWriter.Read<OpenAI.Chat.ChatCompletion>(BinaryData.FromString(JsonSerializer.Serialize(new
        {
            id = "offline",
            model = AgentModelPolicy.ChatModel,
            created = 0,
            service_tier = tier,
            choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = "synthetic" } } },
            usage = new
            {
                prompt_tokens = input,
                completion_tokens = 1000,
                total_tokens = input + 1000,
                prompt_tokens_details = new { cached_tokens = cached, cache_write_tokens = writes }
            }
        })));
        return new(new ChatMessage(ChatRole.Assistant, "synthetic"))
        {
            ModelId = AgentModelPolicy.ChatModel,
            RawRepresentation = raw,
            Usage = new()
            {
                InputTokenCount = input,
                OutputTokenCount = 1000,
                TotalTokenCount = input + 1000,
                CachedInputTokenCount = cached,
                ReasoningTokenCount = 100
            }
        };
    }
}
