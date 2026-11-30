using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Judges.Reconciliation;

namespace ProjectTimeline.JudgeTestRunner.Additional;

/// <summary>Runs the production reconciliation agent over an authored synthetic frame.</summary>
internal static class ReconciliationAdapter
{
    internal static async Task<AdditionalCapture<ReconciliationRequest, ReconciliationRequest, ReconciliationEvaluationProjection.Verdict>> CaptureAsync(
        ReconciliationRequest request, CustomOpenAIClient client, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        static TimelineFactReconciliationAgent.Fact Convert(ReconciliationFact fact) =>
            new(fact.Id, fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote);
        var result = await new TimelineFactReconciliationAgent(client).JudgeAsync(
            Convert(request.Candidate), request.EffectiveAccepted.Select(Convert).ToArray(), ct);
        return new(request, result.Input ?? throw new InvalidOperationException("Missing runtime request."),
            ReconciliationEvaluationProjection.Project(result));
    }
}
