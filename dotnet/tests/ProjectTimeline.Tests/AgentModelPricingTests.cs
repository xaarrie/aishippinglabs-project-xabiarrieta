using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks how exact model identifiers, cached usage, and currency affect cost estimates.</summary>
public sealed class AgentModelPricingTests
{
    /// <summary>Checks exact model lookup and distinguishes partially known cost from a complete estimate.</summary>
    [Theory]
    [InlineData("gpt-4o-mini", 40L, "0.000024")]
    [InlineData("gpt-4o-mini-2024-07-18", 0L, "0.000027")]
    [InlineData("gpt-4o-mini", null, null)]
    [InlineData("gpt-4o-mini-unlisted", 0L, null)]
    public async Task Default_USD_prices_exact_models_and_requires_discount_sensitive_cache(string model, long? cached, string? expected)
    {
        using var session = AgentCostSession.Start();
        using var client = new UsageTrackingChatClient(new Chat(model, cached), "gpt-4o-mini");
        await client.GetResponseAsync([]);
        var totals = session.GetSnapshot().Totals;
        Assert.Equal(expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), totals.EstimatedTotalCost);
        Assert.Equal(120, totals.TotalTokenCount);
        Assert.Equal(5, totals.ReasoningTokenCount);
        if (cached is null)
            Assert.Equal(0.000012m, totals.KnownEstimatedCost);

        Assert.Equal(expected is null ? 1 : 0, totals.UnknownCostCallCount);
    }

    /// <summary>Verifies that explicit prices replace defaults and non-USD sessions do not convert USD prices.</summary>
    [Theory]
    [InlineData("empty", "USD", null)]
    [InlineData("default", "EUR", null)]
    [InlineData("override", "EUR", "0.0003")]
    [InlineData("override", "USD", "0.0003")]
    public async Task Explicit_catalog_is_authoritative_and_currency_never_implies_FX(string kind, string currency, string? expected)
    {
        Dictionary<string, AgentTokenPricing>? prices = kind == "default" ? null : new();
        if (kind == "override")
            prices!.Add("gpt-4o-mini", new(2m, 5m));

        using var session = AgentCostSession.Start(prices, currency: currency);
        prices?.Clear(); // The caller cannot mutate the session's private copy.
        using var client = new UsageTrackingChatClient(new Chat("gpt-4o-mini", 0));
        await client.GetResponseAsync([]);
        Assert.Equal(currency, session.Currency);
        Assert.Equal(expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), session.GetSnapshot().Totals.EstimatedTotalCost);
    }

    /// <summary>Pins the published sources, verification date, exact keys, and read-only catalog contract.</summary>
    [Fact]
    public void Catalog_is_immutable_dated_and_has_only_documented_exact_keys()
    {
        Assert.Equal(new DateOnly(2026, 11, 22), AgentModelPricing.VerifiedOn);
        Assert.Equal(new[] { "gpt-4o-mini", "gpt-4o-mini-2024-07-18", "gpt-5.6-luna", "text-embedding-3-small" }, AgentModelPricing.Usd.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("https://developers.openai.com/api/docs/models/gpt-5.6-luna", AgentModelPricing.ChatSource);
        Assert.Equal("https://developers.openai.com/api/docs/models/text-embedding-3-small", AgentModelPricing.EmbeddingSource);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, AgentTokenPricing>)AgentModelPricing.Usd).Clear());
        Assert.Null(AgentModelPricing.Usd["text-embedding-3-small"].CachedInputPerMillionTokens);
    }

    /// <summary>Supplies fixed usage with a configurable reported model and cached token count.</summary>
    /// <param name="model">Model reported by the synthetic response.</param>
    /// <param name="cached">Cached input count, or null when the provider omits it.</param>
    private sealed class Chat(string model, long? cached) : IChatClient
    {
        /// <summary>Returns the same token breakdown for each request, apart from the configurable cache count.</summary>
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "synthetic"))
            {
                ModelId = model,
                Usage = new() { InputTokenCount = 100, OutputTokenCount = 20, TotalTokenCount = 120, CachedInputTokenCount = cached, ReasoningTokenCount = 5 }
            });

        /// <summary>Rejects streaming because the fixture supplies a complete usage record.</summary>
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <summary>Supplies no additional services.</summary>
        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        /// <summary>Does nothing because the fake owns no resources.</summary>
        public void Dispose() { }
    }
}
