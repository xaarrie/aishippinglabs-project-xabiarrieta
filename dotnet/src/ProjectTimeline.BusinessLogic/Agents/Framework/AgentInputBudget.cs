using Microsoft.Extensions.AI;

namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>
/// Opt-in per-request context limits. Output is reserved from the effective, execution-capped
/// MaxOutputTokens; the safety margin is additional. Counter implementations are trusted policy.
/// </summary>
/// <param name="ContextWindowTokens">Total context capacity configured for the request.</param>
/// <param name="SafetyMarginTokens">Context headroom reserved in addition to output.</param>
public sealed record AgentInputBudgetOptions(int ContextWindowTokens = 32768, int SafetyMarginTokens = 2048)
{
    /// <summary>Trusted counter used to bound the materialized request.</summary>
    public IAgentRequestTokenCounter Counter { get; init; } = new AgentRequestTokenCounter();

    /// <summary>Optional input ceiling that can further reduce the remaining context.</summary>
    public int? MaximumInputTokens { get; init; }

    /// <summary>Returns the input allowance after reserves and the optional input ceiling.</summary>
    public long AvailableTokens(int reservedOutputTokens) => Math.Min(
        (long)ContextWindowTokens - SafetyMarginTokens - reservedOutputTokens,
        MaximumInputTokens ?? long.MaxValue);
}

/// <summary>Validates optional context policy and enforces it on each task-based provider turn.</summary>
internal static class AgentInputBudget
{
    /// <summary>Ensures the configured limits leave room for input at the maximum output allowance.</summary>
    internal static void Validate(AgentExecutionBudgetOptions execution)
    {
        if (execution.InputBudget is not { } input)
            return;

        if (input.Counter is null || input.ContextWindowTokens <= 0 || input.SafetyMarginTokens <= 0 ||
            input.MaximumInputTokens is <= 0 ||
            (long)execution.MaxOutputTokens + input.SafetyMarginTokens >= input.ContextWindowTokens)
            throw new ArgumentOutOfRangeException(nameof(execution), "Input limits must leave positive context after output and safety reserves.");
    }

    /// <summary>Returns an admitted turn, or forwards the original sequence when no input policy is configured.</summary>
    internal static IEnumerable<ChatMessage> Admit(
        IEnumerable<ChatMessage> messages,
        ChatOptions options,
        AgentInputBudgetOptions? input,
        CancellationToken ct)
    {
        if (input is null)
            return messages; // Preserve non-opted-in enumerable/options behavior.

        try
        {
            ct.ThrowIfCancellationRequested();
            // Count and forward the same turn rather than enumerating the original sequence twice.
            var materialized = new List<ChatMessage>();
            foreach (var message in messages)
            {
                ct.ThrowIfCancellationRequested();
                materialized.Add(message);
            }

            if (options.MaxOutputTokens is not > 0)
                throw new AgentInputBudgetException(AgentInputBudgetReason.InvalidRequest);

            var count = input.Counter.CountTokens(materialized, options, ct);
            ct.ThrowIfCancellationRequested();
            if (count < 0)
                throw new AgentInputBudgetException(AgentInputBudgetReason.InvalidRequest);

            var available = input.AvailableTokens(options.MaxOutputTokens.Value);
            if (count > available)
                throw new AgentInputBudgetException(AgentInputBudgetReason.InputLimit);

            return materialized;
        }
        catch (AgentInputBudgetException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Never retain enumeration/serialization/counter exception data (including InnerException).
            throw new AgentInputBudgetException(AgentInputBudgetReason.InvalidRequest);
        }
    }
}

/// <summary>Identifies whether input admission failed on size, support, or validity.</summary>
public enum AgentInputBudgetReason
{
    InputLimit,
    UnsupportedRequest,
    InvalidRequest
}

/// <summary>Stable reason only; never includes request data or a wrapped exception.</summary>
public sealed class AgentInputBudgetException : Exception
{
    /// <summary>Stable reason the request could not be admitted.</summary>
    public AgentInputBudgetReason Reason { get; }

    /// <summary>Creates an admission error without attaching request data.</summary>
    internal AgentInputBudgetException(AgentInputBudgetReason reason)
        : base($"Agent input admission stopped: {reason}.") => Reason = reason;
}
