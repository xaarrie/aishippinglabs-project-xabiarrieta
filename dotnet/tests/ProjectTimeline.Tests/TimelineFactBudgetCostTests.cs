using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Measures the request-cost impact of changes to the fact review policy and tool descriptions.</summary>
public sealed class TimelineFactBudgetCostTests
{
    /// <summary>Isolates the prompt delta from the tool-description delta in the serialized review request.</summary>
    [Fact]
    public async Task Actual_serialized_request_accounts_for_review_policy_prompt_and_tool_description_delta()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db);
        var request = TimelineFactOptimizationAgent.Prepare(new { }, tools);
        var current = request.Options.ChatOptions.Clone();
        current.Instructions = request.Instructions;
        current.Tools = request.Tools;

        // Swap only the policy paragraph to isolate its contribution before changing the tools.
        const string currentLimits = "At most 20 queries per batch; 60 shared reads (60 remaining). Seeds and failed uncached query/fetch/expand attempts count; cache hits spend no reads.\nAt most four search attempts across the entire operation, including seeds, cached and invalid searches. BudgetExceeded is terminal and supplies no evidence.";
        const string previousLimits = "Search in batches of up to 20 queries.\nThe shared budget is 60 counted backend-read attempts total, with 60 remaining at model start.\nThis is not a count of SDK tool invocations. The planner's seed-context read is already counted.\nEach uncached query and each fetch_facts/fetch_fact_contexts/expand_current_source attempt consumes one read, including failed backend attempts.";
        Assert.Contains(currentLimits, request.Instructions, StringComparison.Ordinal);
        var previous = current.Clone();
        previous.Instructions = request.Instructions.Replace(currentLimits, previousLimits, StringComparison.Ordinal);
        var previousTools = new List<AITool>();
        foreach (var item in request.Tools)
        {
            var function = Assert.IsAssignableFrom<AIFunctionDeclaration>(item);
            var description = function.Name switch
            {
                "search_facts_batch" => "Search frozen accepted valid facts in authorized effective scope. Provide 1..20 query strings, <=300 characters each; first 12 distinct terms used. Limit 1..50 per query. Groups retain input order and rank. Lexical recall is NOT exhaustive. Cache hits spend no reads; each uncached query spends one shared read. Hits reference historical answers, not their bodies. Hard serialized UTF-8 byte overflow fails, never truncates.",
                "fetch_facts" => "Read accepted valid facts by up to 50 distinct IDs in the authorized effective scope. Missing IDs are excluded. Does not read raw entry history. Historical answer bodies use catalogue references. Serialized UTF-8 byte overflow fails, never truncates.",
                "fetch_fact_contexts" => "Historical context for <=50 distinct effective fact IDs; one shared read. passageStart=-1 selects quote neighbors (small bodies may be full). Explicit start>=0/count 1..16 indexes each fact catalogue; remaining byte allowance may lower count. Follow NextPassageStart. Complete=ALL original title/content/actual answers delivered in THIS conversation; Partial/Unavailable cannot authorize invalidation. AlreadyDelivered references ONLY earlier conversation passages. Literal IDs bind source/fingerprint/field/answer/UTF-16 offset. TotalPassages is per fact. Hard UTF-8 byte overflow fails; NOT a token or retrieval-completeness guarantee.",
                "expand_current_source" => "Expand frozen CURRENT source only, not history. start>=0/count 1..16; allowance may lower count. Follow NextPassageStart. Literal attributed UTF-16 passages, one shared read. Complete=ALL current title/content/actual answers delivered in THIS conversation. Hard UTF-8 byte bound, NOT tokens; no summaries/truncation.",
                _ => throw new InvalidOperationException("Unexpected review tool.")
            };
            previousTools.Add(AIFunctionFactory.CreateDeclaration(function.Name, description, function.JsonSchema, function.ReturnJsonSchema));
        }

        // Save the prompt-only variant before installing the older tool declarations.
        var withOldInstructions = previous.Clone();
        previous.Tools = previousTools;
        ChatMessage[] messages = [new(ChatRole.User, request.Payload)];
        var counter = new AgentRequestTokenCounter();
        var now = counter.CountTokens(messages, current, default);
        var oldPrompt = counter.CountTokens(messages, withOldInstructions, default);
        var oldAll = counter.CountTokens(messages, previous, default);
        Assert.NotEqual(now, oldPrompt);
        Assert.NotEqual(oldPrompt, oldAll);
        // Old limits had two more line breaks; LF removes two escaped CR bytes per break.
        Assert.Equal(1734 - 2 * 2 * 6, oldAll - now);
    }
}
