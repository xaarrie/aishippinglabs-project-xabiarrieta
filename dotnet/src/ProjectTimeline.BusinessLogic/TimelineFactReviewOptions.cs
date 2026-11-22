using System.Text.Json;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Server-side memory and serialized UTF-8 byte limits, NOT provider token admission.</summary>
public sealed record TimelineFactReviewOptions
{
    // Provider capabilities are centralized; operation output/call limits remain unchanged.
    internal const int ContextTokens = Agents.Framework.AgentModelPolicy.ContextWindowTokens;
    internal const int OutputTokens = 4096;
    internal static long AvailableInputTokens => Agents.Framework.AgentModelPolicy.InputBudget().AvailableTokens(OutputTokens);
    internal const int SafetyTokens = 2048;
    internal const int MaximumProviderRequests = 32;
    internal const int ContinuationReserveUnits = 12288;

    public int MaximumFacts { get; init; } = 4096;
    public int MaximumCaptureBytes { get; init; } = 8 * 1024 * 1024;
    public int MaximumHistoricalDocumentBytes { get; init; } = 1024 * 1024;
    public int MaximumCatalogueBytes { get; init; } = 8 * 1024 * 1024;
    public int MaximumToolReplyBytes { get; init; } = 128 * 1024;
    public int SmallDocumentCharacters { get; init; } = 2048;
    public int MaximumExpansionPassages { get; init; } = 16;

    internal void Validate()
    {
        if (MaximumFacts is < 1 or > 4096 || MaximumCaptureBytes is < 1 or > 8 * 1024 * 1024
            || MaximumHistoricalDocumentBytes is < 1 or > 1024 * 1024
            || MaximumCatalogueBytes is < 1 or > 8 * 1024 * 1024
            || MaximumToolReplyBytes is < 1 or > 128 * 1024 || SmallDocumentCharacters is < 0 or > 2048
            || MaximumExpansionPassages is < 1 or > 16)
            throw new ArgumentOutOfRangeException(nameof(TimelineFactReviewOptions));
    }

    // Both default (seed envelope) and web/SDK camel-case projections must fit. Do not forward truncated JSON.
    internal int RequireBytes<T>(T value, int maximum)
    {
        var bytes = Math.Max(JsonSerializer.SerializeToUtf8Bytes(value).Length,
            JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web).Length);
        if (bytes > maximum) throw new TimelineFactConflictException("Fact review serialized byte limit exceeded.");
        return bytes;
    }

    // Convert only this known byte-bound failure at review-owned evidence boundaries.
    internal int RequireBudgetBytes<T>(T value, int maximum)
    {
        try { return RequireBytes(value, maximum); }
        catch (TimelineFactConflictException) { throw new TimelineFactBudgetExceededException(); }
    }
}
