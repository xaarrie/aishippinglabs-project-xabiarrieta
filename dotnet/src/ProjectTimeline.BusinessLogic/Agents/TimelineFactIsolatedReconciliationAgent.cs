using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Judges.IsolatedReconciliation;

namespace ProjectTimeline.BusinessLogic.Agents;

// Each operation receives fresh agent and tool state; neither result grants persistence authority.
internal sealed class TimelineFactIsolatedReconciliationAgent(CustomOpenAIClient client)
{
    internal sealed record Fact(Guid Id, string Claim, string EntityKey, string EntityType, string SourceQuote, string SourceKind);
    internal sealed record Decision(string Status, string? Reason, Guid[] RelatedIds, ClarificationInvalidation[] Invalidations);
    private const string Model = AgentModelPolicy.ChatModel;

    internal async Task<Fact> RegenerateAsync(Fact candidate, string title, string content, string explanation, CancellationToken ct)
    {
        var request = new RegenerationRequest(Guid.NewGuid().ToString("D"), Map(candidate), explanation, new(title, content));
        _ = TimelineFactStructuredResponse.SerializeInput(request);
        return await TimelineFactProviderCall.RunAsync(async token =>
        {
            using var budget = AgentExecutionBudget.Start(new(1, TimelineFactReviewOptions.OutputTokens, TimeSpan.FromSeconds(90))
                { InputBudget = AgentModelPolicy.InputBudget() }, token);
            var chat = CustomOpenAIClient.StrictJsonSchemaOptions<RegenerationResponse>("timeline_fact_regeneration");
            chat.MaxOutputTokens = TimelineFactReviewOptions.OutputTokens;
            var judge = CreateJudge();
            var response = await judge.RegenerateAsync(request, Model, chat, budget.ThrowIfStopped, budget.Token);
            budget.ThrowIfStopped();
            var fact = response.Fact;
            return new Fact(candidate.Id, fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote, fact.SourceKind);
        }, ct);
    }

    internal async Task<Decision> ReconcileAsync(Fact candidate, bool clarification, TimelineFactIsolatedReconciliationTools tools, CancellationToken ct)
    {
        var request = new IsolatedRequest(Guid.NewGuid().ToString("D"), Map(candidate), clarification);
        _ = TimelineFactStructuredResponse.SerializeInput(request);
        return await TimelineFactProviderCall.RunAsync(async token =>
        {
            var limits = new TimelineFactResearchOptions();
            using var budget = AgentExecutionBudget.Start(new(limits.MaxModelCalls, TimelineFactReviewOptions.OutputTokens, limits.Deadline)
                { InputBudget = AgentModelPolicy.InputBudget() }, token);
            var chat = CustomOpenAIClient.StrictJsonSchemaOptions<IsolatedResponse>("timeline_fact_isolated_reconciliation");
            chat.MaxOutputTokens = TimelineFactReviewOptions.OutputTokens;
            chat.AllowMultipleToolCalls = false;
            CustomOpenAIClient.RequireSearchToolCallAdmission(chat, tools.MaxAttempts, budgetSignal: true);
            var judge = CreateJudge();
            var response = await judge.RunAsync(request, Model, chat, tools.Function, () => tools.Ids, tools.RequireSuccess,
                (options, admission) => CustomOpenAIClient.RequireSearchResponseAdmission(options, admission),
                budget.ThrowIfStopped, budget.Token);
            budget.ThrowIfStopped();
            tools.RequireSuccess();
            return new Decision(response.State, response.Reason, response.RelatedIds.Select(Guid.Parse).ToArray(),
                response.Invalidations.Select(x => new ClarificationInvalidation(Guid.Parse(x.FactId), x.Reason)).ToArray());
        }, ct);
    }

    private IsolatedReconciliationJudge CreateJudge() =>
        new(() => TimelineFactStructuredResponse.CreateAgent(client, Model), Invalid);

    private static IsolatedFact Map(Fact fact) =>
        new(fact.Id, fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote, fact.SourceKind);

    private static TimelineFactProviderException Invalid() => new("InvalidResponse", "Reconciliation");
}
