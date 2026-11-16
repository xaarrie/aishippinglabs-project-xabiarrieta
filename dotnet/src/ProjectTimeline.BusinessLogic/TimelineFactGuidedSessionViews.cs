using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

internal sealed partial class TimelineFactGuidedSessionStore
{
    // Original capture ownership is RAM state, not current database permission or semantic authority.
    private sealed record CapturedRoot(TimelineFactReviewSnapshot Original, TimelineFactGuidedEffectiveState View,
        TimelineFactGuidedCandidateDecisionAgent.Result? Decision = null);

    private sealed partial class ProgressState
    {
        public CapturedRoot? Captured;
    }

    public TimelineFactGuidedSessionHandle RegisterCaptured(TimelineFactReviewSnapshot original, Guid serverOwnerId) => Locked(_ =>
    {
        ArgumentNullException.ThrowIfNull(original);
        var generation = original.Generation ?? throw new ArgumentException("Missing captured generation.");
        var revision = generation.ExtractionRevision ?? throw new ArgumentException("Missing extraction revision.");
        var hash = generation.ResultHash ?? throw new ArgumentException("Missing extraction result hash.");
        var baseline = new TimelineFactGuidedBaseline(new(serverOwnerId,
            new(original.ProjectId, original.Source.TimelineId, original.Source.Id), original.ExpectedRevision,
            original.SourceFingerprint, original.SourceStatus, original.SourceCreatedAtUtc, original.Source.AuthorId,
            original.Source.EntryNumber, generation.Id, generation.ExpectedRevision, revision, hash,
            generation.EffectiveInputFingerprint, generation.InputJson, generation.SupportJson, original.Coverage),
            generation.Candidates.Select(x => x.Id));
        return RegisterCore(baseline, original);
    });

    public CurrentViewPin? AcquireCurrentView(TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required, TimelineFactGuidedOperation operation)
        => CurrentViewPin.Acquire(this, handle, required, operation);

    public bool ValidateCurrentView(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required,
        TimelineFactGuidedOperation operation, CurrentViewPin pin)
        => CurrentViewPin.Validate(this, handle, required, operation, pin);

    // This tuple is data; only the owned input factory performs fresh authorization before returning an input.
    internal (TimelineFactReviewSnapshot Original, TimelineFactGuidedBaseline Baseline) RequireCapturedOriginal(
        TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required,
        TimelineFactGuidedOperation operation, CurrentViewPin pin)
        => CurrentViewPin.RequireOriginal(this, handle, required, operation, pin);

    private CapturedRoot? CurrentCaptured(TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required, TimelineFactGuidedOperation operation)
    {
        if (operation is null || !Authorized(handle, required)) return null;
        var slot = sessions[handle.Id];
        var state = slot.State;
        if (state.Captured is null || state.Finalization is not null || state.UnansweredRound is not null
            || !ReferenceEquals(state.Operation, operation) || state.Version != operation.Version
            || operation.SessionId != handle.Id || !operation.IsLive
            || state.ConfirmedCount >= slot.Session.Baseline.CandidateIds.Count
            || operation.Candidate != slot.Session.Baseline.CandidateIds[state.ConfirmedCount]) return null;
        return state.Captured;
    }

    // Only immutable data and opaque ownership/operation identity survive in a pin; no lease resources.
    internal sealed class CurrentViewPin
    {
        private readonly CapturedRoot root;
        private readonly Guid operationId;
        public TimelineFactGuidedEffectiveState View => root.View;
        internal TimelineFactGuidedCandidateDecisionAgent.Result? Decision => root.Decision;

        private CurrentViewPin(CapturedRoot root, Guid operationId)
        {
            this.root = root;
            this.operationId = operationId;
        }

        // Only the existing conversation-owned outcome can reach publication. Prepared roots and
        // rounds are values on this stack, never new authority or retained transport resources.
        internal static async Task AdvanceAsync(TimelineFactGuidedSessionStore store,
            TimelineFactGuidedSessionHandle handle, TimelineFactGuidedReviewInput input,
            TimelineFactGuidedOperation operation, CurrentViewPin pin, TimelineFactGuidedToolConversation owner,
            TimelineFactGuidedToolConversation.CandidateOutcomeReceipt outcome, CancellationToken ct)
        {
            await owner.RequireIssuedCandidateOutcomeAsync(outcome, ct);
            var prospective = outcome.Frame.Coverage.Prospective;
            if (!ReferenceEquals(prospective.Input, input) || !ReferenceEquals(prospective.Previous, pin.View))
                throw new TimelineFactConflictException("Foreign guided RAM predecessor.");
            var resolved = outcome.Result.Decision == "Resolved";
            var prepared = new CapturedRoot(pin.root.Original, resolved ? prospective.Next : pin.View, outcome.Result);
            var round = resolved ? null : PrepareQuestionRound(operation, outcome.Result.Questions.Select(x => x.Question).ToArray())
                ?? throw new TimelineFactConflictException("Invalid guided RAM questions.");
            // All value preparation precedes the last fresh, disposed source/permission scope.
            await owner.RequireIssuedCandidateOutcomeAsync(outcome, ct);
            if (!store.PublishCapturedOutcome(handle, input.Baseline, operation, pin, pin.root, prepared, round, owner, outcome, ct))
                throw new TimelineFactConflictException("Stale guided RAM publication.");
            // Success retires the operation: no live readback or cancellation check follows commit.
        }

        // Even internal issuance must look up the actual slot under its owning store gate.
        internal static CurrentViewPin? Acquire(TimelineFactGuidedSessionStore store,
            TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required, TimelineFactGuidedOperation operation)
            => store.Locked<CurrentViewPin?>(_ =>
            {
                var root = store.CurrentCaptured(handle, required, operation);
                if (root is null) return null;
                store.Touch(handle.Id);
                return new(root, operation.Id);
            });

        internal static (TimelineFactReviewSnapshot Original, TimelineFactGuidedBaseline Baseline) RequireOriginal(
            TimelineFactGuidedSessionStore store, TimelineFactGuidedSessionHandle handle,
            TimelineFactGuidedBaseline required, TimelineFactGuidedOperation operation, CurrentViewPin pin)
            => store.Locked(_ =>
            {
                if (pin is null || !ReferenceEquals(pin.root, store.CurrentCaptured(handle, required, operation))
                    || pin.operationId != operation.Id)
                    throw new TimelineFactConflictException("Stale guided original ownership.");
                return (pin.root.Original, store.sessions[handle.Id].Session.Baseline);
            });

        internal static bool Validate(TimelineFactGuidedSessionStore store, TimelineFactGuidedSessionHandle handle,
            TimelineFactGuidedBaseline required, TimelineFactGuidedOperation operation, CurrentViewPin pin)
            => store.Locked(_ => pin is not null && ReferenceEquals(pin.root, store.CurrentCaptured(handle, required, operation))
                && pin.operationId == operation.Id);
    }
}
