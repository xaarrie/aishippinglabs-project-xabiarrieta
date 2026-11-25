namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Point-in-time immutable accounting; model labels are not approved telemetry attributes.</summary>
/// <param name="SessionId">Identifier of the operation scope.</param>
/// <param name="Currency">Currency used for all cost estimates in the snapshot.</param>
/// <param name="IsDisposed">Whether the session has frozen its accounting.</param>
/// <param name="Totals">Accounting across all models.</param>
/// <param name="Models">Accounting broken down by model.</param>
public sealed record AgentCostSnapshot(
    Guid SessionId,
    string Currency,
    bool IsDisposed,
    AgentCostTotals Totals,
    IReadOnlyList<AgentModelCostSnapshot> Models);

/// <summary>A null model identifies calls with neither a response nor a requested/configured model.</summary>
/// <param name="ModelId">Exact model label used for attribution, if known.</param>
/// <param name="Totals">Accounting for calls attributed to this model.</param>
public sealed record AgentModelCostSnapshot(string? ModelId, AgentCostTotals Totals);

/// <summary>
/// Null token totals mean at least one call is unknown/invalid, in flight, or the sum overflowed.
/// Cache/reasoning are optional subsets, never additional billable tokens. KnownEstimatedCost is
/// only the sum of priceable components, NOT a complete estimate (null on arithmetic overflow).
/// </summary>
/// <param name="CallCount">Number of calls recorded, including pending calls.</param>
/// <param name="InFlightCallCount">Number of calls with no completion recorded.</param>
/// <param name="UnknownUsageCallCount">Number of completed calls with incomplete or invalid usage.</param>
/// <param name="UnknownCostCallCount">Number of completed calls without a full cost estimate.</param>
/// <param name="InputTokenCount">Total reported input tokens, when known.</param>
/// <param name="OutputTokenCount">Total reported output tokens, when known.</param>
/// <param name="TotalTokenCount">Total reported tokens, when known.</param>
/// <param name="CachedInputTokenCount">Reported input tokens served from cache, when known.</param>
/// <param name="ReasoningTokenCount">Reported output tokens used for reasoning, when known.</param>
/// <param name="KnownEstimatedCost">Estimated cost of the components that could be priced.</param>
/// <param name="EstimatedTotalCost">Estimated cost of all calls, when complete and representable.</param>
public sealed record AgentCostTotals(
    long CallCount,
    long InFlightCallCount,
    long UnknownUsageCallCount,
    long UnknownCostCallCount,
    long? InputTokenCount,
    long? OutputTokenCount,
    long? TotalTokenCount,
    long? CachedInputTokenCount,
    long? ReasoningTokenCount,
    decimal? KnownEstimatedCost,
    decimal? EstimatedTotalCost)
{
    /// <summary>Whether all calls finished with valid usage and the base totals are known.</summary>
    public bool IsUsageComplete =>
        InFlightCallCount == 0 && UnknownUsageCallCount == 0 &&
        InputTokenCount.HasValue && OutputTokenCount.HasValue && TotalTokenCount.HasValue;

    /// <summary>Whether every call has a cost estimate and the aggregate is representable.</summary>
    public bool IsEstimatedCostComplete =>
        InFlightCallCount == 0 && UnknownCostCallCount == 0 && EstimatedTotalCost.HasValue;
}
