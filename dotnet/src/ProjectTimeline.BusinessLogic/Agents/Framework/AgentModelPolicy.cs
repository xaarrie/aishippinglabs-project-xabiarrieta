namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Documented provider ceilings, distinct from operation caps and conservative request estimates.</summary>
public static class AgentModelPolicy
{
    public const string ChatModel = "gpt-5.6-luna";
    public const int ContextWindowTokens = 1_050_000;
    public const int MaximumInputTokens = 922_000;
    public const int MaximumOutputTokens = 128_000;
    public const int SafetyMarginTokens = 2_048;
    public const string Source = "https://developers.openai.com/api/docs/models/gpt-5.6-luna";

    // Caller keeps its existing (usually much smaller) output, call-count and deadline caps.
    public static AgentInputBudgetOptions InputBudget(string model = ChatModel) => model == ChatModel
        ? new(ContextWindowTokens, SafetyMarginTokens) { MaximumInputTokens = MaximumInputTokens }
        : new(model is "gpt-4o-mini" or "gpt-4o-mini-2024-07-18" ? 128_000 : 32_768, SafetyMarginTokens);
}
