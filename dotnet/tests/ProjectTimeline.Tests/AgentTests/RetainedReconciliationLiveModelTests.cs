using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.Tests.AgentTests.Support;
using Xunit;
using static ProjectTimeline.Tests.TimelineFactGuidedEffectiveStateTests;

namespace ProjectTimeline.Tests.AgentTests;

/// <summary>Exercises conflict recognition for an explicit contradiction in the same scope.</summary>
[Collection(IsolatedAgentCollection.Name)]
[Trait("Category", "LiveModel")]
public sealed class TimelineFactReconciliationLiveModelTests
{
    /// <summary>Requires a reason and the single accepted fact ID that the candidate negates.</summary>
    [LiveModelFact]
    public async Task Explicit_same_scope_negation_identifies_only_the_conflicting_fact()
    {
        const string claim = "Atlas delivery is red.";
        var accepted = new TimelineFactReconciliationAgent.Fact(Guid.NewGuid(), claim, "atlas-delivery", "Delivery", claim);
        const string opposite = "Atlas delivery is not red.";
        var candidate = new TimelineFactReconciliationAgent.Fact(Guid.NewGuid(), opposite, "atlas-delivery", "Delivery", opposite);
        var result = await new TimelineFactReconciliationAgent(FactAgentLiveFixtures.CreateClient())
            .JudgeAsync(candidate, [accepted], CancellationToken.None);
        Assert.Equal("Conflict", result.Verdict.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Verdict.Reason));
        Assert.Equal(accepted.Id, Assert.Single(result.Verdict.RelatedIds));
    }
}

/// <summary>Exercises regeneration and reconciliation without allowing judgment to publish facts.</summary>
[Collection(IsolatedAgentCollection.Name)]
[Trait("Category", "LiveModel")]
public sealed class TimelineFactIsolatedReconciliationLiveModelTests
{
    /// <summary>Checks that regeneration keeps the candidate ID and grounds the revised claim in the clarification.</summary>
    [LiveModelFact]
    public async Task Regeneration_preserves_identity_and_quotes_the_explicit_correction()
    {
        const string original = "Alice owns Atlas delivery.";
        const string explanation = "Correction: Bob, not Alice, owns Atlas delivery.";
        var candidate = new TimelineFactIsolatedReconciliationAgent.Fact(Guid.NewGuid(), original,
            "atlas-delivery", "Responsibility", original, "Entry");
        var result = await new TimelineFactIsolatedReconciliationAgent(FactAgentLiveFixtures.CreateClient())
            .RegenerateAsync(candidate, "Atlas delivery", original, explanation, CancellationToken.None);
        Assert.Equal(candidate.Id, result.Id);
        Assert.Contains("Bob", result.Claim, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Clarification", result.SourceKind);
        Assert.False(string.IsNullOrWhiteSpace(result.SourceQuote));
        Assert.Contains(result.SourceQuote, explanation, StringComparison.Ordinal);
    }

    /// <summary>Distinguishes a compatible recommendation from a database update or invalidation.</summary>
    [LiveModelFact]
    public async Task Compatible_draft_uses_scoped_search_without_invalidations_or_persistence()
    {
        await using var f = await FactAgentLiveDatabase.CreateAsync();
        var accepted = await f.AcceptAsync("Alice owns Atlas delivery.");
        const string claim = "Atlas delivery starts on Monday.";
        var entry = await f.EntryAsync(claim);
        await f.GenerateAsync(entry, FactAgentLiveFixtures.Candidate(claim, "atlas-delivery", "Schedule"));
        var draft = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == entry.Id);
        var candidate = new TimelineFactIsolatedReconciliationAgent.Fact(draft.Id, draft.Claim,
            draft.EntityKey, draft.EntityType, draft.SourceQuote, draft.SourceKind);
        var tools = new TimelineFactIsolatedReconciliationTools(f.Db, new TimelineFactSearch(f.Db, f.Scope(entry), f.Actor.Id, false));
        var result = await new TimelineFactIsolatedReconciliationAgent(FactAgentLiveFixtures.CreateClient())
            .ReconcileAsync(candidate, false, tools, CancellationToken.None);
        Assert.Equal("Accepted", result.Status);
        Assert.Null(result.Reason);
        Assert.Empty(result.RelatedIds);
        Assert.Empty(result.Invalidations);
        Assert.True(tools.Successful > 0);

        // Re-read persisted rows to separate the verdict from durable state.
        var stored = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id);
        Assert.Equal("Draft", stored.Status);
        Assert.Null(stored.Embedding);
        Assert.True((await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == accepted.Id)).Valid);
    }
}

/// <summary>Exercises the pair judge against a prepared view containing virtual claims.</summary>
[Collection(IsolatedAgentCollection.Name)]
[Trait("Category", "LiveModel")]
public sealed class TimelineFactGuidedPairJudgmentLiveModelTests
{
    /// <summary>Requires the conflict verdict to identify the exact pair the worklist supplied.</summary>
    [LiveModelFact]
    public async Task Opposing_virtual_claims_return_a_bound_conflict()
    {
        // Synthetic structural DATA, not authenticated original-source ownership.
        var initial = TimelineFactGuidedEffectiveState.Empty(Anchor([]));
        const string left = "Atlas delivery is red.";
        const string right = "Atlas delivery is not red.";
        var response = TimelineFactGuidedResponse.Issue(initial, 7,
            new() { Additions = [Addition(left) with { SourceQuote = left }, Addition(right) with { SourceQuote = right }] },
            initial.Anchor.Baseline.CandidateIds, [Evidence(0), Evidence(1)], []);
        var view = initial.Prepare(initial.Anchor, initial.Identity, [response], response.Outputs.Select(x => x.Id), []).Next;
        var pair = Assert.Single(new TimelineFactGuidedSemanticWorklist(view).Pairs());
        var result = await new TimelineFactGuidedPairJudgmentAgent(FactAgentLiveFixtures.CreateClient(), "gpt-4o-mini")
            .JudgeAsync(view, pair, CancellationToken.None);
        Assert.Equal(pair, result.Pair);
        Assert.Equal("Conflict", result.State);
        Assert.False(string.IsNullOrWhiteSpace(result.Rationale));
    }
}

/// <summary>Exercises guided candidate judgment over synthetic data, not ownership admission.</summary>
[Collection(IsolatedAgentCollection.Name)]
[Trait("Category", "LiveModel")]
public sealed class TimelineFactGuidedCandidateDecisionLiveModelTests
{
    /// <summary>Checks that redundant evidence resolves without clarification and stays bound to the supplied identifiers.</summary>
    [LiveModelFact]
    public async Task Already_covered_claim_resolves_with_bound_DATA_ids_and_no_questions()
    {
        // Exercises the DATA overload only; this does not prove owned-capability admission.
        var candidate = new TimelineFactGuidedCandidateId(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var view = new TimelineFactGuidedViewId(Guid.NewGuid(), Guid.NewGuid(), 3);
        var responseId = Guid.NewGuid();
        const string claim = "Alice owns Atlas delivery.";
        var evidence = JsonSerializer.SerializeToElement(new { source = claim, currentClaim = claim,
            acceptedFacts = new[] { claim }, alreadyCovered = true,
            proposedPlan = new { additions = Array.Empty<object>(), invalidations = Array.Empty<object>() },
            unresolvedConflicts = Array.Empty<object>(), missingInformation = Array.Empty<object>() });
        var result = await new TimelineFactGuidedCandidateDecisionAgent(FactAgentLiveFixtures.CreateClient(), "gpt-4o-mini")
            .DecideAsync(candidate, view, responseId, evidence, CancellationToken.None);
        Assert.Equal(candidate, result.Candidate);
        Assert.Equal(view, result.View);
        Assert.Equal(responseId, result.ResponseId);
        Assert.Equal("Resolved", result.Decision);
        Assert.Empty(result.Questions);
        Assert.False(string.IsNullOrWhiteSpace(result.Rationale));
    }
}
