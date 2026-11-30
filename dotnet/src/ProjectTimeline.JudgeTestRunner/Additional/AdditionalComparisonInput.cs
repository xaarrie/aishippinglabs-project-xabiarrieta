using System.Text.Json;
using System.Text.Json.Serialization;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.Judges.Comparison;
using ProjectTimeline.Judges.GuidedPair;
using ProjectTimeline.Judges.IsolatedReconciliation;
using ProjectTimeline.Judges.Reconciliation;

namespace ProjectTimeline.JudgeTestRunner.Additional;

/// <summary>Builds closed comparison cases from production captures, not proposed responses.</summary>
internal static class AdditionalComparisonInput
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true
    };

    private static AdditionalExpected Expected(JsonElement value) =>
        value.Deserialize<AdditionalExpected>(Json) ?? throw new FormatException("Invalid expected outcome.");

    private static T Admit<T>(T request) where T : ComparisonRequest => ComparisonJudge.IsValidAdditional(request)
        ? request : throw new FormatException("Invalid comparison capture.");

    internal static ReconciliationComparisonRequest Create(string question, JsonElement expected,
        AdditionalCapture<ReconciliationRequest, ReconciliationRequest, ReconciliationEvaluationProjection.Verdict> capture) =>
        Admit(new ReconciliationComparisonRequest("reconciliation", question, capture.AuthoredInput, capture.RuntimeInput,
            Expected(expected), new(capture.Response.State, capture.Response.Reason, capture.Response.RelatedIds), null, null));

    internal static IsolatedComparisonRequest Create(string question, JsonElement expected, IsolatedReconciliationAdapter.Capture capture)
    {
        var authored = capture.AuthoredInput.GetProperty("request").Deserialize<IsolatedRequest>(Json)
            ?? throw new FormatException("Invalid authored request.");
        var decision = capture.Response;
        return Admit(new IsolatedComparisonRequest("isolated-reconciliation", question, authored, capture.RuntimeInput,
            Expected(expected), new(decision.State, decision.Reason, decision.RelatedIds,
                decision.Invalidations.Select(i => new AdditionalInvalidation(i.FactId, i.Reason)).ToArray()),
            capture.EmittedFacts.Select(f => new AdditionalEmittedFact(f.Id, f.Claim)).ToArray(), null));
    }

    internal static RegenerationComparisonRequest Create(string question, JsonElement expected,
        AdditionalCapture<RegenerationRequest, RegenerationRequest, TimelineFactIsolatedReconciliationAgent.Fact> capture) =>
        Admit(Regeneration(question, expected, capture));

    private static RegenerationComparisonRequest Regeneration(string question, JsonElement expected,
        AdditionalCapture<RegenerationRequest, RegenerationRequest, TimelineFactIsolatedReconciliationAgent.Fact> capture)
    {
        var fact = capture.Response;
        if (fact.Id != capture.RuntimeInput.Candidate.Id) throw new FormatException("Invalid response identity.");
        return new RegenerationComparisonRequest("regeneration", question, capture.AuthoredInput, capture.RuntimeInput,
            Expected(expected), new(fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote, fact.SourceKind), null, null);
    }

    /// <summary>Keeps an authored proposed response as untrusted scenario evidence, never as the observed outcome.</summary>
    internal static RegenerationComparisonRequest Create(string question, JsonElement expected,
        AdditionalCapture<RegenerationRequest, RegenerationRequest, TimelineFactIsolatedReconciliationAgent.Fact> capture,
        JsonElement scenarioInput)
    {
        var comparison = Regeneration(question, expected, capture);
        if (!scenarioInput.TryGetProperty("proposedResponse", out var proposed)) return Admit(comparison);
        var decoded = proposed.Deserialize<RegenerationResponse>(Json) ?? throw new FormatException("Invalid proposed response.");
        return Admit(comparison with { ProposedResponse = decoded });
    }

    internal static GuidedPairComparisonRequest Create(string question, JsonElement expected, GuidedPairAdapter.Capture capture)
    {
        var answer = JsonSerializer.SerializeToElement(capture.Response, Json).Deserialize<AdditionalPairAnswer>(Json)
            ?? throw new FormatException("Invalid pair response.");
        var b = capture.Binding;
        return Admit(new GuidedPairComparisonRequest("guided-pair", question, capture.AuthoredInput, capture.RuntimeInput,
            Expected(expected), answer, null, new(b.AuthoredLeftId, b.RuntimeLeftId, b.AuthoredRightId, b.RuntimeRightId)));
    }
}
