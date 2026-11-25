namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Externally supplied prices per million tokens, all in the owning session's currency.</summary>
public sealed record AgentTokenPricing
{
    /// <summary>Rate for input tokens at the standard input price.</summary>
    public decimal InputPerMillionTokens { get; }

    /// <summary>Rate for generated output tokens.</summary>
    public decimal OutputPerMillionTokens { get; }

    /// <summary>Separate rate for input tokens read from cache, if applicable.</summary>
    public decimal? CachedInputPerMillionTokens { get; }

    /// <summary>Separate rate for input tokens written to cache, if applicable.</summary>
    public decimal? CacheWritePerMillionTokens { get; }

    /// <summary>Input count above which the long-context rates apply, if configured.</summary>
    public long? LongContextThresholdTokens { get; }

    /// <summary>Alternative rates for calls above the long-context threshold.</summary>
    public AgentTokenPricing? LongContextPricing { get; }

    /// <summary>Validates and stores the base rates and any paired long-context threshold and rates.</summary>
    public AgentTokenPricing(
        decimal inputPerMillionTokens,
        decimal outputPerMillionTokens,
        decimal? cachedInputPerMillionTokens = null,
        decimal? cacheWritePerMillionTokens = null,
        long? longContextThresholdTokens = null,
        AgentTokenPricing? longContextPricing = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(inputPerMillionTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(outputPerMillionTokens);
        if (cachedInputPerMillionTokens < 0)
            throw new ArgumentOutOfRangeException(nameof(cachedInputPerMillionTokens));

        if (cacheWritePerMillionTokens < 0 || longContextThresholdTokens is <= 0
            || (longContextThresholdTokens is null) != (longContextPricing is null))
            throw new ArgumentOutOfRangeException(nameof(longContextThresholdTokens));

        CacheWritePerMillionTokens = cacheWritePerMillionTokens;
        LongContextThresholdTokens = longContextThresholdTokens;
        LongContextPricing = longContextPricing;
        InputPerMillionTokens = inputPerMillionTokens;
        OutputPerMillionTokens = outputPerMillionTokens;
        CachedInputPerMillionTokens = cachedInputPerMillionTokens;
    }
}
