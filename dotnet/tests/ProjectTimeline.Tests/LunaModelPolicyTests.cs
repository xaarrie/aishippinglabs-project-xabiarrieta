using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.EvaluationAgents;
using ProjectTimeline.SearchFactsJudge;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class LunaModelPolicyTests
{
    [Fact]
    public void Judges_default_to_the_approved_Luna_identifier()
    {
        Assert.Equal("gpt-5.6-luna", StructuredComparisonJudge.DefaultModel);
        Assert.Equal("gpt-5.6-luna", SearchResponseJudge.DefaultModel);
    }

    [Theory]
    [InlineData(typeof(TimelineFactExtractionAgent))]
    [InlineData(typeof(TimelineFactSemanticVerifierAgent))]
    public void Domain_agents_default_to_Luna_but_keep_the_model_parameter(Type type)
    {
        var defaults = type.GetConstructors().SelectMany(x => x.GetParameters())
            .Where(x => x.Name == "model" && x.HasDefaultValue).ToArray();
        Assert.NotEmpty(defaults);
        Assert.All(defaults, x => Assert.Equal("gpt-5.6-luna", x.DefaultValue));
    }

    [Theory]
    [InlineData(122562, true)]
    [InlineData(922000, true)]
    [InlineData(922001, false)]
    public void Luna_admission_respects_the_separate_input_ceiling(long estimate, bool allowed)
    {
        var policy = AgentModelPolicy.InputBudget() with { Counter = new FixedCounter(estimate) };
        var options = new Microsoft.Extensions.AI.ChatOptions { MaxOutputTokens = 4096 };
        var error = Record.Exception(() => AgentInputBudget.Admit([], options, policy, CancellationToken.None));
        if (allowed) Assert.Null(error);
        else Assert.Equal(AgentInputBudgetReason.InputLimit, Assert.IsType<AgentInputBudgetException>(error).Reason);
        Assert.Equal(1050000, policy.ContextWindowTokens);
        Assert.Equal(922000, policy.MaximumInputTokens);
        Assert.Equal(128000, AgentModelPolicy.InputBudget("gpt-4o-mini").ContextWindowTokens);
    }

    private sealed class FixedCounter(long estimate) : IAgentRequestTokenCounter
    {
        public long CountTokens(IReadOnlyList<Microsoft.Extensions.AI.ChatMessage> messages,
            Microsoft.Extensions.AI.ChatOptions options, CancellationToken ct) => estimate;
    }

    [Fact]
    public void Luna_has_a_separate_pricing_entry_without_removing_embeddings_or_old_models()
    {
        Assert.True(AgentModelPricing.Usd.TryGetValue("gpt-5.6-luna", out var price));
        Assert.Equal(0.20m, price.InputPerMillionTokens);
        Assert.Equal(1.20m, price.OutputPerMillionTokens);
        Assert.Equal(0.02m, price.CachedInputPerMillionTokens);
        Assert.Equal(0.02m, AgentModelPricing.Usd["text-embedding-3-small"].InputPerMillionTokens);
        Assert.True(AgentModelPricing.Usd.ContainsKey("gpt-4o-mini"));
    }
}
