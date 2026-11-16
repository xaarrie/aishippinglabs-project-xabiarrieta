using ProjectTimeline.BusinessLogic.Agents;

namespace ProjectTimeline.BusinessLogic;

// Accounting only: future internal callers must validate semantic evidence before reporting Resolved.
internal enum TimelineFactGuidedTrustedOutcome { Unresolved, Resolved }

internal sealed class TimelineFactGuidedProgress
{
    public long Version { get; }
    public IReadOnlyList<TimelineFactGuidedCandidateId> Candidates { get; }
    public IReadOnlyList<TimelineFactGuidedCandidateId> ConfirmedCandidates { get; }
    public TimelineFactGuidedCandidateId? CurrentCandidate { get; }
    public bool OperationInFlight { get; }

    internal TimelineFactGuidedProgress(long version, IEnumerable<TimelineFactGuidedCandidateId> candidates,
        int confirmedCount, bool operationInFlight)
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
    public Guid Id { get; } = Guid.NewGuid();
    public Guid SessionId { get; }
    public long Version { get; }
    public TimelineFactGuidedCandidateId Candidate { get; }
    public CancellationToken Lifetime { get; }
    // A blocking source callback can delay linked cancellation; inspect the original cached tokens too.
    internal bool IsLive => Volatile.Read(ref finished) == 0 && !Lifetime.IsCancellationRequested
        && !sessionLifetime.IsCancellationRequested && !callerLifetime.IsCancellationRequested;

    internal TimelineFactGuidedOperation(Guid sessionId, long version, TimelineFactGuidedCandidateId candidate,
        CancellationToken sessionLifetime, CancellationToken callerLifetime)
    {
        SessionId = sessionId;
        Version = version;
        Candidate = candidate;
        this.sessionLifetime = sessionLifetime;
        this.callerLifetime = callerLifetime;
        linked = CancellationTokenSource.CreateLinkedTokenSource(sessionLifetime, callerLifetime);
        Lifetime = linked.Token;
    }

    internal bool TryComplete() => IsLive && Interlocked.CompareExchange(ref finished, 1, 0) == 0;

    public void Dispose()
    {
        Interlocked.Exchange(ref finished, 1);
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { linked.Cancel(); }
        catch (AggregateException) { /* Callback failure cannot resurrect a finished operation. */ }
        finally { linked.Dispose(); }
    }
}

internal sealed partial class TimelineFactGuidedSessionStore
{
    // Private to the store: retaining a session or a snapshot grants no mutation authority.
    private sealed partial class ProgressState
    {
        public long Version;
        public int ConfirmedCount;
        public TimelineFactGuidedOperation? Operation;
        public TimelineFactGuidedQuestionRound? UnansweredRound;
        public readonly List<TimelineFactGuidedQuestionRound> Rounds = [];
        public readonly List<TimelineFactGuidedActualAnswer> Answers = [];
    }

    public TimelineFactGuidedProgress? GetProgress(TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required) => Locked<TimelineFactGuidedProgress?>(_ =>
    {
        if (!Authorized(handle, required)) return null;
        var slot = sessions[handle.Id];
        Touch(handle.Id);
        return new(slot.State.Version, slot.Session.Baseline.CandidateIds, slot.State.ConfirmedCount,
            slot.State.Operation?.IsLive == true);
    });

    public TimelineFactGuidedOperation? ReserveOperation(TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required, long expectedVersion, TimelineFactGuidedCandidateId candidate,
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

    public bool PublishTrustedOutcome(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required,
        long expectedVersion, TimelineFactGuidedCandidateId candidate, TimelineFactGuidedOperation operation,
        TimelineFactGuidedTrustedOutcome outcome) => PublishOutcome(handle, required, expectedVersion, candidate,
            operation, outcome, null);

    private bool PublishOutcome(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required,
        long expectedVersion, TimelineFactGuidedCandidateId candidate, TimelineFactGuidedOperation operation,
        TimelineFactGuidedTrustedOutcome outcome, TimelineFactGuidedQuestionRound? round) => Locked(_ =>
    {
        if (operation is null || !Authorized(handle, required) || outcome is not (TimelineFactGuidedTrustedOutcome.Unresolved
            or TimelineFactGuidedTrustedOutcome.Resolved)) return false;
        var slot = sessions[handle.Id];
        var state = slot.State;
        if (state.Finalization is not null || state.UnansweredRound is not null
            || !ReferenceEquals(state.Operation, operation) || state.Version != expectedVersion
            || state.Version == long.MaxValue || operation.Version != expectedVersion || operation.SessionId != handle.Id
            || operation.Candidate != candidate || state.ConfirmedCount >= slot.Session.Baseline.CandidateIds.Count
            || slot.Session.Baseline.CandidateIds[state.ConfirmedCount] != candidate || !operation.TryComplete()) return false;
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

    // Called only with a prebuilt root and actual owned outcome; legacy accounting stays separate.
    private bool PublishCapturedOutcome(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required,
        TimelineFactGuidedOperation operation, CurrentViewPin pin, CapturedRoot expected, CapturedRoot prepared,
        TimelineFactGuidedQuestionRound? round, TimelineFactGuidedToolConversation owner,
        TimelineFactGuidedToolConversation.CandidateOutcomeReceipt outcome, CancellationToken ct) => Locked(retired =>
    {
        var catalogue = owner.RequireAdvanceBinding(outcome, this, handle, operation, pin, ct);
        if (!ReferenceEquals(CurrentCaptured(handle, required, operation), expected) || operation.Version == long.MaxValue) return false;
        var slot = sessions[handle.Id];
        var state = slot.State;
        if (!ReferenceEquals(state.AnswerCatalogue, catalogue)) return false;
        if (round is not null) state.Rounds.EnsureCapacity(checked(state.Rounds.Count + 1));
        // Recheck after preparation, including original cancellation tokens and current ownership.
        if (!ReferenceEquals(state.AnswerCatalogue, owner.RequireAdvanceBinding(outcome, this, handle, operation, pin, ct))) return false;
        if (!ReferenceEquals(CurrentCaptured(handle, required, operation), expected)) return false;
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

    // Existing callers signal activity, but activity must not renew the creation deadline.
    private void Touch(Guid id) { }
}
