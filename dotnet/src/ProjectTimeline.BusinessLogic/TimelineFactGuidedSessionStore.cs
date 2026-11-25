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

    /// <summary>Creates a bounded process-local store with a fixed creation-based lifetime.</summary>
    /// <param name="capacity">The maximum number of retained sessions.</param>
    /// <param name="idleLifetime">A positive compatibility argument; the store uses its fixed lifetime.</param>
    /// <param name="timeProvider">The timestamp source, or null to use system time.</param>
    public TimelineFactGuidedSessionStore(int capacity, TimeSpan idleLifetime, TimeProvider? timeProvider = null)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        if (idleLifetime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(idleLifetime));

        this.capacity = capacity;
        clock = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Registers a baseline-only session and returns its ownership handle.</summary>
    public TimelineFactGuidedSessionHandle Register(TimelineFactGuidedBaseline baseline)
        => Locked(_ => RegisterCore(baseline));

    /// <summary>Allocates a session slot and capability under the store lock, optionally with a captured view.</summary>
    private TimelineFactGuidedSessionHandle RegisterCore(
        TimelineFactGuidedBaseline baseline,
        TimelineFactReviewSnapshot? original = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        if (sessions.Count >= capacity)
            throw new InvalidOperationException("Guided session capacity exhausted.");

        Guid id;
        do
        {
            id = Guid.NewGuid();
        } while (sessions.ContainsKey(id));

        var capability = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var state = new ProgressState();
        // Only a full capture can seed the initial effective view; identity-only registration cannot.
        if (original is not null)
            state.Captured = new(original, TimelineFactGuidedEffectiveState.Empty(new(id, baseline, original.Facts)));

        sessions.Add(id, (new(id, baseline), capability, clock.GetTimestamp(), state));
        return new TimelineFactGuidedSessionHandle(id, capability);
    }

    /// <summary>Finds the unexpired session for the supplied ownership handle and baseline.</summary>
    public TimelineFactGuidedSession? Find(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required) => Locked(_ =>
    {
        if (!Authorized(handle, required))
            return null;

        var slot = sessions[handle.Id];
        Touch(handle.Id);
        return slot.Session;
    });

    /// <summary>Removes the authorized session and schedules its cancellation outside the lock.</summary>
    public bool Cancel(
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedBaseline required) => Locked(retired =>
    {
        if (!Authorized(handle, required))
            return false;

        retired.Add(sessions[handle.Id].Session);
        sessions.Remove(handle.Id);
        return true;
    });

    /// <summary>Sweeps expired sessions and returns the number removed.</summary>
    public int Cleanup() => Locked(retired => retired.Count);

    /// <summary>Checks current membership, the opaque capability and the required baseline under the lock.</summary>
    private bool Authorized(TimelineFactGuidedSessionHandle handle, TimelineFactGuidedBaseline required)
        => handle is not null && required is not null && sessions.TryGetValue(handle.Id, out var slot)
            && handle.Capability is not null && handle.Capability.Length == slot.Capability.Length
            && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(handle.Capability),
                Encoding.UTF8.GetBytes(slot.Capability))
            && slot.Session.Baseline.Matches(required);

    /// <summary>Sweeps expired entries before a serialized store operation, then stops retired sessions outside the lock.</summary>
    private T Locked<T>(Func<List<TimelineFactGuidedSession>, T> operation)
    {
        var retired = new List<TimelineFactGuidedSession>();
        try
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var now = clock.GetTimestamp();
                // Materialize expired slots before removing entries from the dictionary.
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

    /// <summary>Closes the store, removes all sessions and stops them after releasing the lock.</summary>
    public void Dispose()
    {
        TimelineFactGuidedSession[] retired;
        lock (gate)
        {
            if (disposed)
                return;

            disposed = true;
            retired = sessions.Values.Select(x => x.Session).ToArray();
            sessions.Clear();
        }
        foreach (var session in retired) session.Stop();
    }
}
