using System.Text.Json;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Defines server-side evidence limits and the separate token limits used to plan review requests.</summary>
public sealed record TimelineFactReviewOptions
{
    /// <summary>The model context window defined by the shared provider policy.</summary>
    internal const int ContextTokens = Agents.Framework.AgentModelPolicy.ContextWindowTokens;

    /// <summary>The output-token limit configured for review.</summary>
    internal const int OutputTokens = 4096;

    /// <summary>The provider-policy input allowance after reserving review output tokens.</summary>
    internal static long AvailableInputTokens => Agents.Framework.AgentModelPolicy.InputBudget().AvailableTokens(OutputTokens);

    /// <summary>The safety margin expected on the shared review input budget.</summary>
    internal const int SafetyTokens = 2048;

    /// <summary>The operation-wide maximum number of provider requests.</summary>
    internal const int MaximumProviderRequests = 32;

    /// <summary>Input tokens left free when fitting an initial request, for later turns.</summary>
    internal const int ContinuationReserveUnits = 12288;

    /// <summary>The fact-count limit for snapshot capture.</summary>
    public int MaximumFacts { get; init; } = 4096;

    /// <summary>The serialized UTF-8 byte limit for captured state.</summary>
    public int MaximumCaptureBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>The serialized UTF-8 byte limit for a historical source document.</summary>
    public int MaximumHistoricalDocumentBytes { get; init; } = 1024 * 1024;

    /// <summary>The cumulative serialized byte allowance for passage catalogues.</summary>
    public int MaximumCatalogueBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>The serialized UTF-8 byte limit for an individual tool reply.</summary>
    public int MaximumToolReplyBytes { get; init; } = 128 * 1024;

    /// <summary>The character threshold for treating a historical document as small.</summary>
    public int SmallDocumentCharacters { get; init; } = 2048;

    /// <summary>The maximum number of passages in a context expansion.</summary>
    public int MaximumExpansionPassages { get; init; } = 16;

    /// <summary>Rejects configured evidence limits outside the server's supported bounds.</summary>
    internal void Validate()
    {
        if (MaximumFacts is < 1 or > 4096 || MaximumCaptureBytes is < 1 or > 8 * 1024 * 1024
            || MaximumHistoricalDocumentBytes is < 1 or > 1024 * 1024
            || MaximumCatalogueBytes is < 1 or > 8 * 1024 * 1024
            || MaximumToolReplyBytes is < 1 or > 128 * 1024 || SmallDocumentCharacters is < 0 or > 2048
            || MaximumExpansionPassages is < 1 or > 16)
            throw new ArgumentOutOfRangeException(nameof(TimelineFactReviewOptions));
    }

    /// <summary>Returns the larger UTF-8 size of the default and web JSON projections, rejecting overflow rather than truncating either.</summary>
    internal int RequireBytes<T>(T value, int maximum)
    {
        var bytes = Math.Max(JsonSerializer.SerializeToUtf8Bytes(value).Length,
            JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web).Length);
        if (bytes > maximum) throw new TimelineFactConflictException("Fact review serialized byte limit exceeded.");
        return bytes;
    }

    /// <summary>Reports the serializer size limit as review budget exhaustion at evidence boundaries.</summary>
    internal int RequireBudgetBytes<T>(T value, int maximum)
    {
        var bytes = Math.Max(JsonSerializer.SerializeToUtf8Bytes(value).Length,
            JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web).Length);
        if (bytes > maximum)
            throw new TimelineFactBudgetDiagnostic(TimelineFactBudgetKind.ReviewSerializedBytes, 0, bytes, maximum).Reject();
        return bytes;
    }
}
