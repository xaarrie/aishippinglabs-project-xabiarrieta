namespace ProjectTimeline.BusinessLogic;

internal enum TimelineFactGuidedFinalizationStatus
{
    Reserved, CanceledBeforeFence, Finalizing, ConfirmedCommit, UncertainCommit
}

// Process-local identity, not semantic validation or permission to write to a database.
internal sealed class TimelineFactGuidedFinalization(Guid sessionId, TimelineFactGuidedBaseline baseline,
    long version, Guid proposalId, object authority)
{
    public Guid SessionId { get; } = sessionId;
    public TimelineFactGuidedBaseline Baseline { get; } = baseline;
    public long Version { get; } = version;
    public Guid ProposalId { get; } = proposalId;
    internal object Authority { get; } = authority;
}

internal sealed partial class TimelineFactGuidedSessionStore
{
    private readonly object finalizationOwner = new();

    private sealed partial class ProgressState
    {
        public TimelineFactGuidedFinalization? Finalization;
    }

    // Retained by the reservation, not a store-wide ledger. Its baseline, anchor and cached tokens
    // live only as long as references to that reservation; tokens remain readable after source disposal.
    // The opaque owner marker retains neither the store nor other sessions or scoped services.
    private sealed class FinalizationState(object owner, CancellationToken sessionLifetime, CancellationToken callerLifetime)
    {
        public object Owner { get; } = owner;
        public CancellationToken SessionLifetime { get; } = sessionLifetime;
        public CancellationToken CallerLifetime { get; } = callerLifetime;
        public TimelineFactGuidedFinalization Reservation = null!;
        public TimelineFactGuidedFinalizationStatus Status = TimelineFactGuidedFinalizationStatus.Reserved;
    }

    // Complete accounting is necessary, NOT sufficient: G2/G3 evidence and G4 database authorization
    // remain independent requirements. This inactive seam supplies no validated-proof/readiness token.
    public TimelineFactGuidedFinalization? ReserveFinalization(TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required, long expectedVersion, CancellationToken callerLifetime = default) =>
        Locked<TimelineFactGuidedFinalization?>(_ =>
        {
            if (!Authorized(handle, required) || callerLifetime.IsCancellationRequested) return null;
            var slot = sessions[handle.Id];
            var state = slot.State;
            if (state.Version != expectedVersion || state.Version == long.MaxValue || state.Finalization is not null
                || state.ConfirmedCount != slot.Session.Baseline.CandidateIds.Count || state.UnansweredRound is not null
                || state.Operation?.IsLive == true || slot.Session.Lifetime.IsCancellationRequested) return null;
            var anchor = new FinalizationState(finalizationOwner, slot.Session.Lifetime, callerLifetime);
            var reservation = new TimelineFactGuidedFinalization(handle.Id, slot.Session.Baseline,
                state.Version + 1, Guid.NewGuid(), anchor);
            if (callerLifetime.IsCancellationRequested || slot.Session.Lifetime.IsCancellationRequested) return null;
            anchor.Reservation = reservation;
            state.Finalization = reservation;
            state.Version = reservation.Version;
            Touch(handle.Id);
            return reservation;
        });

    public bool TryBeginFinalization(TimelineFactGuidedFinalization reservation)
    {
        lock (gate)
        {
            if (IssuedFinalization(reservation) is not { } state) return false;
            RefreshReservedFinalization(state);
            if (state.Status != TimelineFactGuidedFinalizationStatus.Reserved) return false;
            state.Status = TimelineFactGuidedFinalizationStatus.Finalizing;
            return true;
        }
    }

    // Deliberately not Locked(): retained outcomes must remain observable after store disposal.
    // Inspection does not renew idle lifetime, sweep sessions, or invoke cancellation callbacks.
    public TimelineFactGuidedFinalizationStatus? GetFinalizationStatus(TimelineFactGuidedFinalization reservation)
    {
        lock (gate)
        {
            if (IssuedFinalization(reservation) is not { } state) return null;
            RefreshReservedFinalization(state);
            return state.Status;
        }
    }

    private FinalizationState? IssuedFinalization(TimelineFactGuidedFinalization reservation) =>
        reservation?.Authority is FinalizationState state && ReferenceEquals(state.Owner, finalizationOwner)
            && ReferenceEquals(state.Reservation, reservation) ? state : null;

    private void RefreshReservedFinalization(FinalizationState state)
    {
        if (state.Status != TimelineFactGuidedFinalizationStatus.Reserved) return;
        var reservation = state.Reservation;
        // Membership removal wins before Stop callbacks run; original tokens cover delayed linked notification.
        if (disposed || state.SessionLifetime.IsCancellationRequested || state.CallerLifetime.IsCancellationRequested
            || !sessions.TryGetValue(reservation.SessionId, out var slot)
            || !ReferenceEquals(slot.State.Finalization, reservation) || slot.State.Version != reservation.Version
            || clock.GetElapsedTime(slot.Touched, clock.GetTimestamp()) >= idleLifetime)
            state.Status = TimelineFactGuidedFinalizationStatus.CanceledBeforeFence;
    }

    // Trusted internal caller only: report confirmation ONLY with actual commit evidence, never on
    // timeout/cancellation. This pure lifecycle layer performs no commit and manufactures no SQL proof.
    public bool ReportConfirmedCommit(TimelineFactGuidedFinalization reservation) =>
        ReportFinalizationOutcome(reservation, TimelineFactGuidedFinalizationStatus.ConfirmedCommit);

    public bool ReportUncertainCommit(TimelineFactGuidedFinalization reservation) =>
        ReportFinalizationOutcome(reservation, TimelineFactGuidedFinalizationStatus.UncertainCommit);

    private bool ReportFinalizationOutcome(TimelineFactGuidedFinalization reservation,
        TimelineFactGuidedFinalizationStatus outcome)
    {
        TimelineFactGuidedSession? retired = null;
        lock (gate)
        {
            if (IssuedFinalization(reservation) is not { } state) return false;
            if (state.Status == outcome) return true;
            if (state.Status != TimelineFactGuidedFinalizationStatus.Finalizing) return false;
            // Cancellation after the fence is advisory, not evidence of transaction rollback.
            state.Status = outcome;
            if (sessions.TryGetValue(reservation.SessionId, out var slot)
                && ReferenceEquals(slot.State.Finalization, reservation))
            {
                sessions.Remove(reservation.SessionId);
                retired = slot.Session;
            }
        }
        retired?.Stop(); // Reentrant/throwing callbacks cannot block the gate or undo the terminal outcome.
        return true;
    }

    // Uncertainty and abandoned post-fence work never reopen preparation or allocate another proposal.
    // Future G4 must resolve durable receipts independently: another session for the same baseline and
    // process restart are possible. There is no cross-session/process idempotency claim here.
}
