using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Judges.IsolatedReconciliation;

namespace ProjectTimeline.BusinessLogic.Agents;

/// <summary>Runs isolated fact regeneration and reconciliation. Neither result grants persistence authority.</summary>
internal sealed class TimelineFactIsolatedReconciliationAgent(CustomOpenAIClient client)
{
    /// <summary>A single candidate with source attribution.</summary>
    /// <param name="Id">The identifier preserved during regeneration.</param>
    /// <param name="Claim">The proposed claim text.</param>
    /// <param name="EntityKey">The candidate's entity identifier.</param>
    /// <param name="EntityType">The candidate's entity category.</param>
    /// <param name="SourceQuote">The quote supplied as support.</param>
    /// <param name="SourceKind">The source provenance category.</param>
    internal sealed record Fact(Guid Id, string Claim, string EntityKey, string EntityType, string SourceQuote, string SourceKind);

    /// <summary>The judge's candidate decision, mapped to application identifiers.</summary>
    /// <param name="Status">The judge's decision state.</param>
    /// <param name="Reason">The reason when supplied by the judge.</param>
    /// <param name="RelatedIds">The related accepted fact IDs selected by the judge.</param>
    /// <param name="Invalidations">The judge's proposed invalidations.</param>
    internal sealed record Decision(string Status, string? Reason, Guid[] RelatedIds, ClarificationInvalidation[] Invalidations);

    /// <summary>The policy model shared by both isolated judge operations.</summary>
    private const string Model = AgentModelPolicy.ChatModel;

    /// <summary>Requests a regenerated claim against the supplied source while preserving the candidate ID.</summary>
    internal async Task<Fact> RegenerateAsync(
        Fact candidate,
        string title,
        string content,
        string explanation,
        CancellationToken ct,
        Action<RegenerationRequest>? captureRequest = null)
    {
        var request = new RegenerationRequest(Guid.NewGuid().ToString("D"), Map(candidate), explanation, new(title, content));
        // Enforce the shared serialized input limit before entering the provider boundary.
        _ = TimelineFactStructuredResponse.SerializeInput(request);
        captureRequest?.Invoke(request);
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

    /// <summary>Judges one candidate against facts emitted by its bounded search tool.</summary>
    internal async Task<Decision> ReconcileAsync(
        Fact candidate,
        bool clarification,
        IIsolatedReconciliationSearch tools,
        CancellationToken ct,
        Action<IsolatedRequest>? captureRequest = null)
    {
        var request = new IsolatedRequest(Guid.NewGuid().ToString("D"), Map(candidate), clarification);
        _ = TimelineFactStructuredResponse.SerializeInput(request);
        captureRequest?.Invoke(request);
        return await TimelineFactProviderCall.RunAsync(async token =>
        {
            var limits = new TimelineFactResearchOptions();
            using var budget = AgentExecutionBudget.Start(new(limits.MaxModelCalls, TimelineFactReviewOptions.OutputTokens, limits.Deadline)
                { InputBudget = AgentModelPolicy.InputBudget() }, token);
            var chat = CustomOpenAIClient.StrictJsonSchemaOptions<IsolatedResponse>("timeline_fact_isolated_reconciliation");
            chat.MaxOutputTokens = TimelineFactReviewOptions.OutputTokens;
            chat.AllowMultipleToolCalls = false;
            // Apply the search limit to native tool calls before the SDK can execute them.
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

    /// <summary>Creates a judge backed by a factory for a fresh provider runner.</summary>
    private IsolatedReconciliationJudge CreateJudge() =>
        new(() => TimelineFactStructuredResponse.CreateAgent(client, Model), Invalid);

    /// <summary>Projects the candidate into the judge's data-only input shape.</summary>
    private static IsolatedFact Map(Fact fact) =>
        new(fact.Id, fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote, fact.SourceKind);

    /// <summary>Creates the domain error for an invalid reconciliation reply.</summary>
    private static TimelineFactProviderException Invalid() => new("InvalidResponse", "Reconciliation");
}
