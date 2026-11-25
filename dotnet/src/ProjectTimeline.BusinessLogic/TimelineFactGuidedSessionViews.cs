using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

internal sealed partial class TimelineFactGuidedSessionStore
{
    /// <summary>The process-local original capture and currently installed guided view.</summary>
    /// <param name="Original">The exact snapshot captured at registration.</param>
    /// <param name="View">The effective view installed for the session.</param>
    /// <param name="Decision">The last published decision, if any.</param>
    private sealed record CapturedRoot(
        TimelineFactReviewSnapshot Original,
        TimelineFactGuidedEffectiveState View,
        TimelineFactGuidedCandidateDecisionAgent.Result? Decision = null);

    private sealed partial class ProgressState
    {
        public CapturedRoot? Captured;
    }

    /// <summary>Registers a captured snapshot with a new baseline and initial effective view.</summary>
    public TimelineFactGuidedSessionHandle RegisterCaptured(TimelineFactReviewSnapshot original, Guid serverOwnerId) => Locked(_ =>
    {
        ArgumentNullException.ThrowIfNull(original);
        var generation = original.Generation ?? throw new ArgumentException("Missing captured generation.");
        var revision = generation.ExtractionRevision ?? throw new ArgumentException("Missing extraction revision.");
        var hash = generation.ResultHash ?? throw new ArgumentException("Missing extraction result hash.");
        var baseline = new TimelineFactGuidedBaseline(
            new(
                serverOwnerId,
                new(original.ProjectId, original.Source.TimelineId, original.Source.Id),
                original.ExpectedRevision,
                original.SourceFingerprint,
                original.SourceStatus,
                original.SourceCreatedAtUtc,
                original.Source.AuthorId,
                original.Source.EntryNumber,
                generation.Id,
                generation.ExpectedRevision,
                revision,
                hash,
                generation.EffectiveInputFingerprint,
                generation.InputJson,
                generation.SupportJson,
                original.Coverage),
            generation.Candidates.Select(x => x.Id));

        // Use the common registration path so captures obey the same capacity and lifetime rules.
        return RegisterCore(baseline, original);
    });

    /// <summary>Acquires an immutable pin to the captured view for the supplied live operation.</summary>
    public CurrentViewPin? AcquireCurrentView(TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required, TimelineFactGuidedOperation operation)
        => CurrentViewPin.Acquire(this, handle, required, operation);

    /// <summary>Checks that the operation and captured root still match the pin.</summary>
    public bool ValidateCurrentView(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required,
        TimelineFactGuidedOperation operation, CurrentViewPin pin)
        => CurrentViewPin.Validate(this, handle, required, operation, pin);

    /// <summary>Gets the exact pinned original and baseline without rechecking database permission.</summary>
    internal (TimelineFactReviewSnapshot Original, TimelineFactGuidedBaseline Baseline) RequireCapturedOriginal(
        TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required,
        TimelineFactGuidedOperation operation, CurrentViewPin pin)
        => CurrentViewPin.RequireOriginal(this, handle, required, operation, pin);

    /// <summary>Gets the operative captured root under the lock, or null if the slot or lease is stale.</summary>
    private CapturedRoot? CurrentCaptured(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        TimelineFactGuidedOperation operation)
    {
        if (operation is null || !Authorized(handle, required))
            return null;
        var slot = sessions[handle.Id];
        var state = slot.State;
        if (state.Captured is null || state.Finalization is not null || state.UnansweredRound is not null
            || !ReferenceEquals(state.Operation, operation) || state.Version != operation.Version
            || operation.SessionId != handle.Id || !operation.IsLive
            || state.ConfirmedCount >= slot.Session.Baseline.CandidateIds.Count
            || operation.Candidate != slot.Session.Baseline.CandidateIds[state.ConfirmedCount])
            return null;

        return state.Captured;
    }

    /// <summary>Identifies the exact captured root and operation without retaining lease resources.</summary>
    internal sealed class CurrentViewPin
    {
        private readonly CapturedRoot root;
        private readonly Guid operationId;

        /// <summary>Gets the immutable view at acquisition, not a fresh store lookup.</summary>
        public TimelineFactGuidedEffectiveState View => root.View;

        /// <summary>Gets the decision retained on the pinned root, if any.</summary>
        internal TimelineFactGuidedCandidateDecisionAgent.Result? Decision => root.Decision;

        /// <summary>Binds the root by identity to the operation that acquired it.</summary>
        private CurrentViewPin(CapturedRoot root, Guid operationId)
        {
            this.root = root;
            this.operationId = operationId;
        }

        /// <summary>Publishes a conversation-owned outcome against the exact pinned predecessor.</summary>
        /// <remarks>Prepared roots and rounds do not supply independent authority or retain transport resources.</remarks>
        internal static async Task AdvanceAsync(
            TimelineFactGuidedSessionStore store,
            TimelineFactGuidedSessionHandle handle,
            TimelineFactGuidedReviewInput input,
            TimelineFactGuidedOperation operation,
            CurrentViewPin pin,
            TimelineFactGuidedToolConversation owner,
            TimelineFactGuidedToolConversation.CandidateOutcomeReceipt outcome,
            CancellationToken ct)
        {
            await owner.RequireIssuedCandidateOutcomeAsync(outcome, ct);
            var prospective = outcome.Frame.Coverage.Prospective;
            if (!ReferenceEquals(prospective.Input, input) || !ReferenceEquals(prospective.Previous, pin.View))
                throw new TimelineFactConflictException("Foreign guided RAM predecessor.");

            // An unresolved outcome publishes a question round but keeps the predecessor view installed.
            var resolved = outcome.Result.Decision == "Resolved";
            var prepared = new CapturedRoot(pin.root.Original, resolved ? prospective.Next : pin.View, outcome.Result);
            var round = resolved
                ? null
                : PrepareQuestionRound(operation, outcome.Result.Questions.Select(x => x.Question).ToArray())
                    ?? throw new TimelineFactConflictException("Invalid guided RAM questions.");
            // All value preparation precedes the last fresh, disposed source/permission scope.
            await owner.RequireIssuedCandidateOutcomeAsync(outcome, ct);
            if (!store.PublishCapturedOutcome(handle, input.Baseline, operation, pin, pin.root, prepared, round, owner, outcome, ct))
                throw new TimelineFactConflictException("Stale guided RAM publication.");
            // Success retires the operation: no live readback or cancellation check follows commit.
        }

        /// <summary>Issues a pin from the actual session slot under its owning store lock.</summary>
        internal static CurrentViewPin? Acquire(TimelineFactGuidedSessionStore store,
            TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required, TimelineFactGuidedOperation operation)
            => store.Locked<CurrentViewPin?>(_ =>
            {
                var root = store.CurrentCaptured(handle, required, operation);
                if (root is null) return null;
                store.Touch(handle.Id);
                return new(root, operation.Id);
            });

        /// <summary>Returns original captured values only when the supplied pin still matches the live slot.</summary>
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

        /// <summary>Checks the pin's root and operation identity under the owning store lock.</summary>
        internal static bool Validate(TimelineFactGuidedSessionStore store, TimelineFactGuidedSessionHandle handle,
            TimelineFactGuidedBaseline required, TimelineFactGuidedOperation operation, CurrentViewPin pin)
            => store.Locked(_ => pin is not null && ReferenceEquals(pin.root, store.CurrentCaptured(handle, required, operation))
                && pin.operationId == operation.Id);
    }
}
