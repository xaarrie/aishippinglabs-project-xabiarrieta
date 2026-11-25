using System.Collections.Frozen;

namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Dated USD estimates, not live prices or an invoice. Only exact documented model IDs.</summary>
public static class AgentModelPricing
{
    /// <summary>Date recorded for verification of the pricing catalog.</summary>
    public static DateOnly VerifiedOn { get; } = new(2026, 11, 22);

    /// <summary>Provider reference for the Luna chat rates.</summary>
    public const string ChatSource = "https://developers.openai.com/api/docs/models/gpt-5.6-luna";

    /// <summary>Provider reference for the embedding rate.</summary>
    public const string EmbeddingSource = "https://developers.openai.com/api/docs/models/text-embedding-3-small";

    /// <summary>Immutable USD catalog keyed by exact, case-sensitive model identifiers.</summary>
    public static IReadOnlyDictionary<string, AgentTokenPricing> Usd { get; } =
        new Dictionary<string, AgentTokenPricing>(StringComparer.Ordinal)
        {
            [AgentModelPolicy.ChatModel] = new(0.20m, 1.20m, 0.02m, 0.25m, 272_000,
                new(0.40m, 1.80m, 0.04m, 0.50m)),
            ["gpt-4o-mini"] = new(0.15m, 0.60m, 0.075m),
            ["gpt-4o-mini-2024-07-18"] = new(0.15m, 0.60m, 0.075m),
            ["text-embedding-3-small"] = new(0.02m, 0m)
        }.ToFrozenDictionary(StringComparer.Ordinal);
}
