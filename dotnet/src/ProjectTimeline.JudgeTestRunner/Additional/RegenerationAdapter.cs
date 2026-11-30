using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Judges.IsolatedReconciliation;

namespace ProjectTimeline.JudgeTestRunner.Additional;

/// <summary>Runs production regeneration on synthetic scenario data.</summary>
internal static class RegenerationAdapter
{
    internal static async Task<AdditionalCapture<RegenerationRequest, RegenerationRequest, TimelineFactIsolatedReconciliationAgent.Fact>> CaptureAsync(
        RegenerationRequest request, CustomOpenAIClient client, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fact = request.Candidate;
        RegenerationRequest? runtime = null;
        var response = await new TimelineFactIsolatedReconciliationAgent(client).RegenerateAsync(
            new(fact.Id, fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote, fact.SourceKind),
            request.Source.Title, request.Source.Content, request.Explanation, ct, value => runtime = value);
        return new(request, runtime ?? throw new InvalidOperationException("Missing runtime request."), response);
    }
}
