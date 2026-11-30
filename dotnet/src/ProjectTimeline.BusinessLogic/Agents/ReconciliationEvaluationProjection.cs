namespace ProjectTimeline.BusinessLogic.Agents;

/// <summary>Projects the admitted reconciliation verdict without exposing the stored domain type.</summary>
internal static class ReconciliationEvaluationProjection
{
    internal sealed record Verdict(string State, string? Reason, IReadOnlyList<Guid> RelatedIds);

    internal sealed record Invalidation(Guid FactId, string Reason);
    internal sealed record IsolatedVerdict(string State, string? Reason, IReadOnlyList<Guid> RelatedIds,
        IReadOnlyList<Invalidation> Invalidations);

    internal static Verdict Project(TimelineFactReconciliationAgent.Judgment judgment) =>
        new(judgment.Verdict.Status, judgment.Verdict.Reason, judgment.Verdict.RelatedIds.ToArray());

    internal static IsolatedVerdict Project(TimelineFactIsolatedReconciliationAgent.Decision decision) =>
        new(decision.Status, decision.Reason, decision.RelatedIds.ToArray(),
            decision.Invalidations.Select(i => new Invalidation(i.FactId, i.Reason)).ToArray());
}
