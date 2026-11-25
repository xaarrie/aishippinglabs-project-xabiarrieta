namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Documented provider ceilings, distinct from operation caps and conservative request estimates.</summary>
public static class AgentModelPolicy
{
    /// <summary>Exact model identifier for the documented ceilings below.</summary>
    public const string ChatModel = "gpt-5.6-luna";

    /// <summary>Total context capacity of the chat model.</summary>
    public const int ContextWindowTokens = 1_050_000;

    /// <summary>Provider ceiling for input tokens on the chat model.</summary>
    public const int MaximumInputTokens = 922_000;

    /// <summary>Provider ceiling for output tokens, not the application's per-call cap.</summary>
    public const int MaximumOutputTokens = 128_000;

    /// <summary>Additional context headroom reserved by the request admission policy.</summary>
    public const int SafetyMarginTokens = 2_048;

    /// <summary>Provider documentation for the chat model.</summary>
    public const string Source = "https://developers.openai.com/api/docs/models/gpt-5.6-luna";

    /// <summary>
    /// Selects input admission limits for the model without replacing the caller's existing
    /// (usually much smaller) output, call-count, and deadline caps.
    /// </summary>
    public static AgentInputBudgetOptions InputBudget(string model = ChatModel) =>
        model == ChatModel
            ? new(ContextWindowTokens, SafetyMarginTokens) { MaximumInputTokens = MaximumInputTokens }
            : new(model is "gpt-4o-mini" or "gpt-4o-mini-2024-07-18" ? 128_000 : 32_768, SafetyMarginTokens);
}
