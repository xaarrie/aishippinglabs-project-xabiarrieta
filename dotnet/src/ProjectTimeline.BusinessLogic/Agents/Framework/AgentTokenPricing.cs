namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Externally supplied prices per million tokens, all in the owning session's currency.</summary>
public sealed record AgentTokenPricing
{
    public decimal InputPerMillionTokens { get; }
    public decimal OutputPerMillionTokens { get; }
    public decimal? CachedInputPerMillionTokens { get; }
    public decimal? CacheWritePerMillionTokens { get; }
    public long? LongContextThresholdTokens { get; }
    public AgentTokenPricing? LongContextPricing { get; }

    public AgentTokenPricing(decimal inputPerMillionTokens, decimal outputPerMillionTokens,
        decimal? cachedInputPerMillionTokens = null, decimal? cacheWritePerMillionTokens = null,
        long? longContextThresholdTokens = null, AgentTokenPricing? longContextPricing = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(inputPerMillionTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(outputPerMillionTokens);
        if (cachedInputPerMillionTokens < 0) throw new ArgumentOutOfRangeException(nameof(cachedInputPerMillionTokens));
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
