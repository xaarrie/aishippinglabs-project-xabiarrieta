using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Judges.GuidedPair;

namespace ProjectTimeline.JudgeTestRunner.Additional;

/// <summary>Builds a synthetic bound view before running the production guided-pair agent.</summary>
internal static class GuidedPairAdapter
{
    internal sealed record PairBinding(Guid AuthoredLeftId, Guid RuntimeLeftId, Guid AuthoredRightId, Guid RuntimeRightId);
    internal sealed record Capture(GuidedPairRequest AuthoredInput, GuidedPairRequest RuntimeInput, object Response, PairBinding Binding);

    internal static async Task<Capture> CaptureAsync(
        GuidedPairRequest request, CustomOpenAIClient client, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var refs = request.Pair;
        if (refs is null || refs.SourceView is null || refs.Left is null || refs.Right is null ||
            refs.SourceView.AnchorId == Guid.Empty || refs.SourceView.ViewId == Guid.Empty || refs.SourceView.Version < 0 ||
            refs.Left.SessionId == Guid.Empty || refs.Left.SessionId != refs.Right.SessionId ||
            refs.Left.Value == Guid.Empty || refs.Right.Value == Guid.Empty || refs.Left.Value == refs.Right.Value ||
            string.IsNullOrWhiteSpace(request.InputId))
            throw new ArgumentException("Invalid authored guided pair.", nameof(request));
        var identity = new TimelineFactGuidedIdentity(Guid.NewGuid(),
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), 4, "synthetic", "Draft", DateTime.UnixEpoch,
            Guid.NewGuid(), 2, Guid.NewGuid(), 2, 1, "synthetic", null, null, null, new(2, 0, "Completed"));
        var anchor = new TimelineFactGuidedAnchor(Guid.NewGuid(), new(identity, [Guid.NewGuid(), Guid.NewGuid()]), []);
        var initial = TimelineFactGuidedEffectiveState.Empty(anchor);
        static TimelineFactCandidate Fact(GuidedPairClaim claim) =>
            new(claim.Claim, claim.EntityKey, claim.EntityType, claim.SourceQuote, claim.SourceKind);
        var response = TimelineFactGuidedResponse.Issue(initial, 7,
            new() { Additions = [Fact(request.Left), Fact(request.Right)] },
            initial.Anchor.Baseline.CandidateIds,
            [new(0, ["Entry:Content:0:13"], [], [], null), new(1, ["Entry:Content:0:13"], [], [], null)], []);
        var view = initial.Prepare(anchor, initial.Identity, [response], response.Outputs.Select(x => x.Id), []).Next;
        var pair = new TimelineFactGuidedSemanticWorklist(view).Pairs().Single();
        var result = await new TimelineFactGuidedPairJudgmentAgent(client, AgentModelPolicy.ChatModel).JudgeAsync(view, pair, ct);
        return new(request, result.Input, new { result.State, result.Rationale },
            new(request.Pair.Left.Value, result.Input.Pair.Left.Value, request.Pair.Right.Value, result.Input.Pair.Right.Value));
    }
}
