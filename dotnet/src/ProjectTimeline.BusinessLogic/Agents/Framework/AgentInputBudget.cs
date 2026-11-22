using Microsoft.Extensions.AI;

namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>
/// Opt-in per-request context limits. Output is reserved from the effective, execution-capped
/// MaxOutputTokens; the safety margin is additional. Counter implementations are trusted policy.
/// </summary>
public sealed record AgentInputBudgetOptions(int ContextWindowTokens = 32768, int SafetyMarginTokens = 2048)
{
    public IAgentRequestTokenCounter Counter { get; init; } = new AgentRequestTokenCounter();
    public int? MaximumInputTokens { get; init; }
    public long AvailableTokens(int reservedOutputTokens) => Math.Min(
        (long)ContextWindowTokens - SafetyMarginTokens - reservedOutputTokens, MaximumInputTokens ?? long.MaxValue);
}

internal static class AgentInputBudget
{
    internal static void Validate(AgentExecutionBudgetOptions execution)
    {
        if (execution.InputBudget is not { } input) return;
        if (input.Counter is null || input.ContextWindowTokens <= 0 || input.SafetyMarginTokens <= 0 || input.MaximumInputTokens is <= 0 ||
            (long)execution.MaxOutputTokens + input.SafetyMarginTokens >= input.ContextWindowTokens)
            throw new ArgumentOutOfRangeException(nameof(execution), "Input limits must leave positive context after output and safety reserves.");
    }

    internal static IEnumerable<ChatMessage> Admit(IEnumerable<ChatMessage> messages, ChatOptions options,
        AgentInputBudgetOptions? input, CancellationToken ct)
    {
        if (input is null) return messages; // Preserve non-opted-in enumerable/options behavior.
        try
        {
            ct.ThrowIfCancellationRequested();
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
            if (count < 0) throw new AgentInputBudgetException(AgentInputBudgetReason.InvalidRequest);
            var available = input.AvailableTokens(options.MaxOutputTokens.Value);
            if (count > available) throw new AgentInputBudgetException(AgentInputBudgetReason.InputLimit);
            return materialized;
        }
        catch (AgentInputBudgetException) { throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Never retain enumeration/serialization/counter exception data (including InnerException).
            throw new AgentInputBudgetException(AgentInputBudgetReason.InvalidRequest);
        }
    }
}

public enum AgentInputBudgetReason { InputLimit, UnsupportedRequest, InvalidRequest }

/// <summary>Stable reason only; never includes request data or a wrapped exception.</summary>
public sealed class AgentInputBudgetException : Exception
{
    public AgentInputBudgetReason Reason { get; }
    internal AgentInputBudgetException(AgentInputBudgetReason reason)
        : base($"Agent input admission stopped: {reason}.") => Reason = reason;
}
