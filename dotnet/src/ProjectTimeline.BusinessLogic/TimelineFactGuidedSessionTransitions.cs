using ProjectTimeline.BusinessLogic.Agents;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Accounting outcome reported by a trusted caller, not proof of semantic validation.</summary>
internal enum TimelineFactGuidedTrustedOutcome
{
    /// <summary>The candidate remains current for further work.</summary>
    Unresolved,

    /// <summary>Accounting advances to the next candidate after the caller validates resolution.</summary>
    Resolved
}

/// <summary>A detached snapshot of candidate accounting and operation activity.</summary>
internal sealed class TimelineFactGuidedProgress
{
    /// <summary>Gets the session version at capture.</summary>
    public long Version { get; }

    /// <summary>Gets all candidates in baseline order.</summary>
    public IReadOnlyList<TimelineFactGuidedCandidateId> Candidates { get; }

    /// <summary>Gets the leading candidates already confirmed by the store's accounting.</summary>
    public IReadOnlyList<TimelineFactGuidedCandidateId> ConfirmedCandidates { get; }

    /// <summary>Gets the next candidate to account for, or null if all are confirmed.</summary>
    public TimelineFactGuidedCandidateId? CurrentCandidate { get; }

    /// <summary>Gets whether a live operation existed at capture.</summary>
    public bool OperationInFlight { get; }

    /// <summary>Snapshots candidate order and derives the confirmed prefix and next candidate.</summary>
    internal TimelineFactGuidedProgress(
        long version,
        IEnumerable<TimelineFactGuidedCandidateId> candidates,
        int confirmedCount,
        bool operationInFlight)
    {
        Version = version;
        Candidates = Array.AsReadOnly(candidates.ToArray());
        ConfirmedCandidates = Array.AsReadOnly(Candidates.Take(confirmedCount).ToArray());
        CurrentCandidate = confirmedCount < Candidates.Count ? Candidates[confirmedCount] : null;
        OperationInFlight = operationInFlight;
    }
}

/// <summary>Server-issued, process-local lease. The caller owns disposal after work, outside the store gate.</summary>
internal sealed class TimelineFactGuidedOperation : IDisposable
{
    private readonly CancellationTokenSource linked;
    private readonly CancellationToken sessionLifetime;
    private readonly CancellationToken callerLifetime;
    private int finished;
    private int disposed;

    /// <summary>Gets the unique operation identity.</summary>
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Gets the session that issued the operation.</summary>
    public Guid SessionId { get; }

    /// <summary>Gets the session version assigned at reservation.</summary>
    public long Version { get; }

    /// <summary>Gets the durable candidate the operation may process.</summary>
    public TimelineFactGuidedCandidateId Candidate { get; }

    /// <summary>Gets the token linked to the session and the caller.</summary>
    public CancellationToken Lifetime { get; }

    /// <summary>Gets whether the operation is unfinished and none of its lifetime tokens are canceled.</summary>
    /// <remarks>A blocking source callback can delay the linked token, so check the original tokens too.</remarks>
    internal bool IsLive => Volatile.Read(ref finished) == 0 && !Lifetime.IsCancellationRequested
        && !sessionLifetime.IsCancellationRequested && !callerLifetime.IsCancellationRequested;

    /// <summary>Creates the candidate lease and links the session and caller cancellation tokens.</summary>
    internal TimelineFactGuidedOperation(
        Guid sessionId,
        long version,
        TimelineFactGuidedCandidateId candidate,
        CancellationToken sessionLifetime,
        CancellationToken callerLifetime)
    {
        SessionId = sessionId;
        Version = version;
        Candidate = candidate;
        this.sessionLifetime = sessionLifetime;
        this.callerLifetime = callerLifetime;
        linked = CancellationTokenSource.CreateLinkedTokenSource(sessionLifetime, callerLifetime);
        Lifetime = linked.Token;
    }

    /// <summary>Attempts to consume the live operation exactly once without invoking callbacks.</summary>
    internal bool TryComplete() => IsLive && Interlocked.CompareExchange(ref finished, 1, 0) == 0;

    /// <summary>Retires the operation and cancels and disposes its linked source once.</summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref finished, 1);
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        try
        {
            linked.Cancel();
        }
        catch (AggregateException)
        {
            // Callback failure cannot resurrect a finished operation.
        }
        finally
        {
            linked.Dispose();
        }
    }
}

internal sealed partial class TimelineFactGuidedSessionStore
{
    /// <summary>Mutable bookkeeping for a session slot, accessible only under the owning store's lock.</summary>
    /// <remarks>Retaining a session or snapshot does not grant mutation authority.</remarks>
    private sealed partial class ProgressState
    {
        public long Version;
        public int ConfirmedCount;
        public TimelineFactGuidedOperation? Operation;
        public TimelineFactGuidedQuestionRound? UnansweredRound;
        public readonly List<TimelineFactGuidedQuestionRound> Rounds = [];
        public readonly List<TimelineFactGuidedActualAnswer> Answers = [];
    }

    /// <summary>Snapshots the authorized session's candidate accounting, or returns null.</summary>
    public TimelineFactGuidedProgress? GetProgress(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required) => Locked<TimelineFactGuidedProgress?>(_ =>
    {
        if (!Authorized(handle, required))
            return null;
        var slot = sessions[handle.Id];
        Touch(handle.Id);
        return new(slot.State.Version, slot.Session.Baseline.CandidateIds, slot.State.ConfirmedCount,
            slot.State.Operation?.IsLive == true);
    });

    /// <summary>Reserves a new versioned lease for the current candidate when the session can proceed.</summary>
    public TimelineFactGuidedOperation? ReserveOperation(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        long expectedVersion,
        TimelineFactGuidedCandidateId candidate,
        CancellationToken callerLifetime = default) => Locked<TimelineFactGuidedOperation?>(_ =>
    {
        if (!Authorized(handle, required) || callerLifetime.IsCancellationRequested) return null;
        var slot = sessions[handle.Id];
        var state = slot.State;
        if (state.Version != expectedVersion || state.Version == long.MaxValue || state.Operation?.IsLive == true
            || state.UnansweredRound is not null || state.Finalization is not null
            || state.ConfirmedCount >= slot.Session.Baseline.CandidateIds.Count
            || slot.Session.Baseline.CandidateIds[state.ConfirmedCount] != candidate) return null;
        // Link while membership is protected, before removal can cancel/dispose the session's source.
        var operation = new TimelineFactGuidedOperation(handle.Id, state.Version + 1, candidate,
            slot.Session.Lifetime, callerLifetime);
        state.Version = operation.Version;
        state.Operation = operation;
        Touch(handle.Id);
        return operation;
    });

    /// <summary>Publishes a trusted accounting outcome without adding a question round.</summary>
    public bool PublishTrustedOutcome(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        long expectedVersion,
        TimelineFactGuidedCandidateId candidate,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedTrustedOutcome outcome)
        => PublishOutcome(handle, required, expectedVersion, candidate, operation, outcome, null);

    /// <summary>Consumes the exact lease and advances accounting or records a supplied question round.</summary>
    private bool PublishOutcome(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        long expectedVersion,
        TimelineFactGuidedCandidateId candidate,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedTrustedOutcome outcome,
        TimelineFactGuidedQuestionRound? round) => Locked(_ =>
    {
        if (operation is null || !Authorized(handle, required) || outcome is not (TimelineFactGuidedTrustedOutcome.Unresolved
            or TimelineFactGuidedTrustedOutcome.Resolved)) return false;
        var slot = sessions[handle.Id];
        var state = slot.State;
        if (state.Finalization is not null || state.UnansweredRound is not null
            || !ReferenceEquals(state.Operation, operation) || state.Version != expectedVersion
            || state.Version == long.MaxValue || operation.Version != expectedVersion || operation.SessionId != handle.Id
            || operation.Candidate != candidate || state.ConfirmedCount >= slot.Session.Baseline.CandidateIds.Count
            || slot.Session.Baseline.CandidateIds[state.ConfirmedCount] != candidate || !operation.TryComplete())
            return false;

        // Only the caller that consumed the lease can update the session's version and accounting.
        state.Operation = null;
        state.Version++;
        if (round is not null)
        {
            state.UnansweredRound = round;
            state.Rounds.Add(round);
        }
        if (outcome == TimelineFactGuidedTrustedOutcome.Resolved) state.ConfirmedCount++;
        Touch(handle.Id);
        return true;
    });

    /// <summary>Atomically installs a prepared root for an owned outcome and its exact predecessor.</summary>
    private bool PublishCapturedOutcome(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required,
        TimelineFactGuidedOperation operation,
        CurrentViewPin pin,
        CapturedRoot expected,
        CapturedRoot prepared,
        TimelineFactGuidedQuestionRound? round,
        TimelineFactGuidedToolConversation owner,
        TimelineFactGuidedToolConversation.CandidateOutcomeReceipt outcome,
        CancellationToken ct) => Locked(retired =>
    {
        var catalogue = owner.RequireAdvanceBinding(outcome, this, handle, operation, pin, ct);
        if (!ReferenceEquals(CurrentCaptured(handle, required, operation), expected) || operation.Version == long.MaxValue)
            return false;

        var slot = sessions[handle.Id];
        var state = slot.State;
        if (!ReferenceEquals(state.AnswerCatalogue, catalogue))
            return false;

        // Allocate any needed storage before consuming the operation.
        if (round is not null)
            state.Rounds.EnsureCapacity(checked(state.Rounds.Count + 1));

        // Recheck after preparation, including original cancellation tokens and current ownership.
        if (!ReferenceEquals(state.AnswerCatalogue, owner.RequireAdvanceBinding(outcome, this, handle, operation, pin, ct)))
            return false;
        if (!ReferenceEquals(CurrentCaptured(handle, required, operation), expected))
            return false;

        if (clock.GetElapsedTime(slot.Touched, clock.GetTimestamp()) >= idleLifetime)
        {
            retired.Add(slot.Session);
            sessions.Remove(handle.Id);
            return false;
        }
        if (!operation.TryComplete()) return false;
        // No allocations, callbacks, awaits or rejecting checks after this linearization point.
        state.Captured = prepared;
        state.Operation = null;
        state.Version++;
        if (round is not null)
        {
            state.UnansweredRound = round;
            state.Rounds.Add(round);
        }
        else state.ConfirmedCount++;
        sessions[handle.Id] = (slot.Session, slot.Capability, slot.Touched, state);
        return true;
    });

    /// <summary>Accepts an activity signal without renewing the session's fixed creation deadline.</summary>
    private void Touch(Guid id) { }
}
