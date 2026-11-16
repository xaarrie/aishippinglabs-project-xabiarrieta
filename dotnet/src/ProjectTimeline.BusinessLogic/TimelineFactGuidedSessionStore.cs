using System.Security.Cryptography;
using System.Text;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Process-owned, inactive foundation. Expiry is swept on access or explicit Cleanup, not an entry-wide deadline.</summary>
internal sealed partial class TimelineFactGuidedSessionStore : IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, (TimelineFactGuidedSession Session, string Capability, long Touched,
        ProgressState State)> sessions = [];
    private readonly int capacity;
    // The stored timestamp is the creation time; activity never extends this lifetime.
    private readonly TimeSpan idleLifetime = TimeSpan.FromMinutes(20);
    private readonly TimeProvider clock;
    private bool disposed;

    public TimelineFactGuidedSessionStore(int capacity, TimeSpan idleLifetime, TimeProvider? timeProvider = null)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (idleLifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(idleLifetime));
        this.capacity = capacity;
        clock = timeProvider ?? TimeProvider.System;
    }

    public TimelineFactGuidedSessionHandle Register(TimelineFactGuidedBaseline baseline) => Locked(_ => RegisterCore(baseline));

    private TimelineFactGuidedSessionHandle RegisterCore(TimelineFactGuidedBaseline baseline,
        TimelineFactReviewSnapshot? original = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        if (sessions.Count >= capacity) throw new InvalidOperationException("Guided session capacity exhausted.");
        Guid id;
        do { id = Guid.NewGuid(); } while (sessions.ContainsKey(id));
        var capability = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var state = new ProgressState();
        if (original is not null)
            state.Captured = new(original, TimelineFactGuidedEffectiveState.Empty(new(id, baseline, original.Facts)));
        sessions.Add(id, (new(id, baseline), capability, clock.GetTimestamp(), state));
        return new TimelineFactGuidedSessionHandle(id, capability);
    }

    public TimelineFactGuidedSession? Find(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required) => Locked(_ =>
    {
        if (!Authorized(handle, required)) return null;
        var slot = sessions[handle.Id];
        Touch(handle.Id);
        return slot.Session;
    });

    public bool Cancel(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required) => Locked(retired =>
    {
        if (!Authorized(handle, required)) return false;
        retired.Add(sessions[handle.Id].Session);
        sessions.Remove(handle.Id);
        return true;
    });

    public int Cleanup() => Locked(retired => retired.Count);

    private bool Authorized(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required) =>
        handle is not null && required is not null && sessions.TryGetValue(handle.Id, out var slot)
        && handle.Capability is not null && handle.Capability.Length == slot.Capability.Length
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(handle.Capability), Encoding.UTF8.GetBytes(slot.Capability))
        && slot.Session.Baseline.Matches(required);

    private T Locked<T>(Func<List<TimelineFactGuidedSession>, T> operation)
    {
        var retired = new List<TimelineFactGuidedSession>();
        try
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var now = clock.GetTimestamp();
                foreach (var pair in sessions.Where(x => clock.GetElapsedTime(x.Value.Touched, now) >= idleLifetime).ToArray())
                {
                    retired.Add(pair.Value.Session);
                    sessions.Remove(pair.Key);
                }
                return operation(retired);
            }
        }
        finally
        {
            // Removal is serialized; callbacks execute outside the gate and may safely reenter the store.
            foreach (var session in retired) session.Stop();
        }
    }

    public void Dispose()
    {
        TimelineFactGuidedSession[] retired;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            retired = sessions.Values.Select(x => x.Session).ToArray();
            sessions.Clear();
        }
        foreach (var session in retired) session.Stop();
    }
}
