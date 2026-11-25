namespace ProjectTimeline.BusinessLogic;

/// <summary>Process-local lifecycle of a finalization reservation.</summary>
internal enum TimelineFactGuidedFinalizationStatus
{
    /// <summary>Reserved, but not yet admitted past the finalization fence.</summary>
    Reserved,

    /// <summary>Canceled or expired before finalization could begin.</summary>
    CanceledBeforeFence,

    /// <summary>Past the fence, with no terminal outcome recorded.</summary>
    Finalizing,

    /// <summary>The trusted caller reported a confirmed commit.</summary>
    ConfirmedCommit,

    /// <summary>The trusted caller reported that the commit outcome is unknown.</summary>
    UncertainCommit
}

/// <summary>Process-local reservation identity, not semantic validation or database write permission.</summary>
/// <param name="sessionId">The session for which finalization was reserved.</param>
/// <param name="baseline">The session's original baseline.</param>
/// <param name="version">The session version assigned to the reservation.</param>
/// <param name="proposalId">The proposal identity assigned to the reservation.</param>
/// <param name="authority">The opaque state used by the issuing store.</param>
internal sealed class TimelineFactGuidedFinalization(
    Guid sessionId,
    TimelineFactGuidedBaseline baseline,
    long version,
    Guid proposalId,
    object authority)
{
    /// <summary>Gets the session for which finalization was reserved.</summary>
    public Guid SessionId { get; } = sessionId;

    /// <summary>Gets the session's original baseline.</summary>
    public TimelineFactGuidedBaseline Baseline { get; } = baseline;

    /// <summary>Gets the session version assigned at reservation.</summary>
    public long Version { get; } = version;

    /// <summary>Gets the proposal identity assigned at reservation.</summary>
    public Guid ProposalId { get; } = proposalId;

    /// <summary>Gets the opaque state used to verify issuance by the originating store.</summary>
    internal object Authority { get; } = authority;
}

internal sealed partial class TimelineFactGuidedSessionStore
{
    private readonly object finalizationOwner = new();

    private sealed partial class ProgressState
    {
        public TimelineFactGuidedFinalization? Finalization;
    }

    /// <summary>Lifecycle state retained by one reservation, not a store-wide ledger.</summary>
    /// <remarks>Cached tokens remain readable after their sources are disposed.</remarks>
    /// <param name="owner">The issuing store's opaque marker, not the store itself.</param>
    /// <param name="sessionLifetime">The original session token.</param>
    /// <param name="callerLifetime">The original caller token.</param>
    private sealed class FinalizationState(
        object owner,
        CancellationToken sessionLifetime,
        CancellationToken callerLifetime)
    {
        /// <summary>Gets the issuing store's opaque marker without retaining the store.</summary>
        public object Owner { get; } = owner;

        /// <summary>Gets the original session token.</summary>
        public CancellationToken SessionLifetime { get; } = sessionLifetime;

        /// <summary>Gets the original caller token.</summary>
        public CancellationToken CallerLifetime { get; } = callerLifetime;

        public TimelineFactGuidedFinalization Reservation = null!;
        public TimelineFactGuidedFinalizationStatus Status = TimelineFactGuidedFinalizationStatus.Reserved;
    }

    /// <summary>Reserves finalization for an authorized session with complete candidate accounting.</summary>
    /// <remarks>Complete accounting does not establish evidence validity or database write authorization.</remarks>
    public TimelineFactGuidedFinalization? ReserveFinalization(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        long expectedVersion,
        CancellationToken callerLifetime = default) =>
        Locked<TimelineFactGuidedFinalization?>(_ =>
        {
            if (!Authorized(handle, required) || callerLifetime.IsCancellationRequested) return null;
            var slot = sessions[handle.Id];
            var state = slot.State;
            if (state.Version != expectedVersion || state.Version == long.MaxValue || state.Finalization is not null
                || state.ConfirmedCount != slot.Session.Baseline.CandidateIds.Count || state.UnansweredRound is not null
                || state.Operation?.IsLive == true || slot.Session.Lifetime.IsCancellationRequested) return null;

            // Cache the original tokens so the fence does not depend on linked cancellation callbacks.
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

    /// <summary>Moves a still-current issued reservation past the finalization fence exactly once.</summary>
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

    /// <summary>Reads an issued reservation's status even after store disposal.</summary>
    /// <remarks>Inspection does not renew lifetime, sweep sessions or invoke cancellation callbacks.</remarks>
    public TimelineFactGuidedFinalizationStatus? GetFinalizationStatus(TimelineFactGuidedFinalization reservation)
    {
        lock (gate)
        {
            if (IssuedFinalization(reservation) is not { } state) return null;
            RefreshReservedFinalization(state);
            return state.Status;
        }
    }

    /// <summary>Finds the private state only for the exact reservation issued by this store.</summary>
    private FinalizationState? IssuedFinalization(TimelineFactGuidedFinalization reservation)
        => reservation?.Authority is FinalizationState state && ReferenceEquals(state.Owner, finalizationOwner)
            && ReferenceEquals(state.Reservation, reservation)
            ? state
            : null;

    /// <summary>Marks a pending reservation canceled if its session, version or lifetime is no longer current.</summary>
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

    /// <summary>Records a confirmed commit; the trusted caller must already have actual commit evidence.</summary>
    public bool ReportConfirmedCommit(TimelineFactGuidedFinalization reservation)
        => ReportFinalizationOutcome(reservation, TimelineFactGuidedFinalizationStatus.ConfirmedCommit);

    /// <summary>Records that the commit outcome could not be determined, without reopening the session.</summary>
    public bool ReportUncertainCommit(TimelineFactGuidedFinalization reservation)
        => ReportFinalizationOutcome(reservation, TimelineFactGuidedFinalizationStatus.UncertainCommit);

    /// <summary>Records a terminal outcome once and removes the session, accepting identical repeat reports.</summary>
    private bool ReportFinalizationOutcome(
        TimelineFactGuidedFinalization reservation,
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
