using System.Collections.Concurrent;
using ProjectTimeline.BusinessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests one-time guided operation leases, ordered progress, and cancellation fences.</summary>
public sealed class TimelineFactGuidedSessionTransitionTests
{
    /// <summary>Allows only one reservation to win and rejects results from its disposed lease.</summary>
    [Fact]
    public void Parallel_reservations_have_one_winner_and_disposed_leases_cannot_publish()
    {
        using var h = new Harness();
        var winners = new ConcurrentBag<TimelineFactGuidedOperation>();
        Parallel.For(0, 24, _ =>
        {
            var lease = h.Store.ReserveOperation(h.Handle, h.Baseline, 0, h.First);
            if (lease is not null) winners.Add(lease);
        });
        using var winner = Assert.Single(winners);
        Assert.NotEqual(Guid.Empty, winner.Id);
        Assert.Equal(h.Handle.Id, winner.SessionId);
        Assert.Equal(1, winner.Version);
        Assert.Null(h.Store.ReserveOperation(h.Handle, h.Baseline, 1, h.First));
        winner.Dispose();
        using var next = h.Reserve(1);
        Assert.NotEqual(winner.Id, next.Id);
        Assert.False(h.Publish(winner));
        Assert.True(h.Publish(next));
    }

    /// <summary>Binds reservations and publication to the exact caller, version, candidate, and live lease.</summary>
    [Fact]
    public void Every_reservation_and_publication_requires_exact_authority_version_candidate_and_live_lease()
    {
        using var h = new Harness();
        var identity = h.Baseline.Identity;
        var baselines = new[] { identity with { OwnerId = Guid.NewGuid() },
            identity with { Scope = identity.Scope with { EntryId = Guid.NewGuid() } },
            identity with { ResultHash = "changed" }, identity with { SupportJson = null } }
            .Select(x => new TimelineFactGuidedBaseline(x, h.Baseline.AdditionIds)).ToArray();
        var handles = new[] { new TimelineFactGuidedSessionHandle(h.Handle.Id, "wrong"),
            new TimelineFactGuidedSessionHandle(Guid.NewGuid(), h.Handle.Capability) };
        var candidates = new[] { h.Baseline.CandidateIds[1], h.First with { GenerationId = Guid.NewGuid() },
            h.First with { EntryId = Guid.NewGuid() }, h.First with { AdditionId = Guid.NewGuid() } };
        foreach (var other in baselines)
        {
            Assert.Null(h.Store.GetProgress(h.Handle, other));
            Assert.Null(h.Store.ReserveOperation(h.Handle, other, 0, h.First));
        }
        foreach (var handle in handles)
            Assert.Null(h.Store.ReserveOperation(handle, h.Baseline, 0, h.First));
        foreach (var candidate in candidates)
            Assert.Null(h.Store.ReserveOperation(h.Handle, h.Baseline, 0, candidate));
        foreach (var version in new long[] { -1, 1, 2, long.MaxValue })
            Assert.Null(h.Store.ReserveOperation(h.Handle, h.Baseline, version, h.First));
        Assert.Equal(0, h.Progress.Version);
        using var lease = h.Reserve();
        foreach (var other in baselines)
            Assert.False(h.Store.PublishTrustedOutcome(h.Handle, other, 1, h.First, lease, TimelineFactGuidedTrustedOutcome.Resolved));
        foreach (var handle in handles)
            Assert.False(h.Store.PublishTrustedOutcome(handle, h.Baseline, 1, h.First, lease, TimelineFactGuidedTrustedOutcome.Resolved));
        foreach (var candidate in candidates)
            Assert.False(h.Store.PublishTrustedOutcome(h.Handle, h.Baseline, 1, candidate, lease, TimelineFactGuidedTrustedOutcome.Resolved));
        foreach (var version in new long[] { -1, 0, 2, long.MaxValue })
            Assert.False(h.Store.PublishTrustedOutcome(h.Handle, h.Baseline, version, h.First, lease, TimelineFactGuidedTrustedOutcome.Resolved));
        using var forged = new TimelineFactGuidedOperation(h.Handle.Id, 1, h.First, h.Session.Lifetime, default);
        Assert.False(h.Publish(forged));
        var second = h.Store.Register(h.Baseline);
        using var foreign = Assert.IsType<TimelineFactGuidedOperation>(h.Store.ReserveOperation(second, h.Baseline, 0, h.First));
        Assert.False(h.Publish(foreign));
        Assert.False(h.Publish(lease, (TimelineFactGuidedTrustedOutcome)99));
        Assert.True(h.Publish(lease));
        Assert.Null(h.Store.ReserveOperation(h.Handle, h.Baseline, 0, h.Baseline.CandidateIds[1]));
    }

    /// <summary>Keeps the cursor on unresolved work and confirms a resolved candidate at most once, in order.</summary>
    [Fact]
    public void Trusted_unresolved_outcomes_hold_the_cursor_and_resolution_confirms_in_order_at_most_once()
    {
        using var h = new Harness();
        using var unresolved = h.Reserve();
        Assert.True(h.Publish(unresolved, TimelineFactGuidedTrustedOutcome.Unresolved));
        Assert.False(h.Publish(unresolved));
        Assert.Equal(2, h.Progress.Version);
        Assert.Equal(h.First, h.Progress.CurrentCandidate);
        Assert.Empty(h.Progress.ConfirmedCandidates);
        using var first = h.Reserve(2);
        Assert.True(h.Publish(first));
        Assert.False(h.Publish(first));
        Assert.Equal(4, h.Progress.Version);
        Assert.Equal(h.Baseline.CandidateIds[1], h.Progress.CurrentCandidate);
        Assert.Equal(new[] { h.First }, h.Progress.ConfirmedCandidates);
        using var last = Assert.IsType<TimelineFactGuidedOperation>(h.Store.ReserveOperation(
            h.Handle, h.Baseline, 4, h.Baseline.CandidateIds[1]));
        Assert.False(h.Publish(first));
        Assert.True(h.Publish(last));
        Assert.Equal(6, h.Progress.Version);
        Assert.Null(h.Progress.CurrentCandidate);
        Assert.Equal(h.Baseline.CandidateIds, h.Progress.ConfirmedCandidates);
        Assert.Null(h.Store.ReserveOperation(h.Handle, h.Baseline, 6, h.First));
    }

    /// <summary>Checks that competing publishers can consume a live lease only once.</summary>
    [Fact]
    public void Parallel_publications_consume_the_lease_exactly_once()
    {
        using var h = new Harness();
        using var lease = h.Reserve();
        var published = 0;
        Parallel.For(0, 24, _ => { if (h.Publish(lease)) Interlocked.Increment(ref published); });
        Assert.Equal(1, published);
        Assert.Equal(2, h.Progress.Version);
        Assert.Equal(new[] { h.First }, h.Progress.ConfirmedCandidates);
    }

    /// <summary>Checks that callers cannot mutate session progress through a returned snapshot.</summary>
    [Fact]
    public void Progress_is_a_defensive_immutable_snapshot_not_a_mutable_cursor()
    {
        using var h = new Harness();
        var before = h.Progress;
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedCandidateId>)before.Candidates)[0] = default);
        using var lease = h.Reserve();
        Assert.True(h.Progress.OperationInFlight);
        Assert.False(before.OperationInFlight);
        Assert.True(h.Publish(lease));
        var after = h.Progress;
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedCandidateId>)after.ConfirmedCandidates).Clear());
        Assert.Empty(before.ConfirmedCandidates);
        Assert.Equal(0, before.Version);
        Assert.Equal(h.First, before.CurrentCandidate);
        Assert.Equal(h.Baseline.CandidateIds[1], after.CurrentCandidate);
    }

    /// <summary>Checks late-result rejection and linking to a session or lease that is already canceled.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("expire")]
    [InlineData("dispose")]
    [InlineData("caller")]
    public void Retired_or_cancelled_work_rejects_late_results_and_supports_actual_late_token_linking(string reason)
    {
        using var h = new Harness();
        using var caller = new CancellationTokenSource();
        using var lease = h.Reserve(caller: caller.Token);
        var retained = h.Progress;
        if (reason == "caller") caller.Cancel();
        else h.Retire(reason);
        if (reason == "dispose") Assert.Throws<ObjectDisposedException>(() => h.Publish(lease));
        else Assert.False(h.Publish(lease));
        using var linked = new TimelineFactGuidedOperation(h.Handle.Id, lease.Version, h.First,
            h.Session.Lifetime, caller.Token);
        Assert.True(linked.Lifetime.IsCancellationRequested);
        lease.Dispose();
        var callbacks = 0;
        using var late = lease.Lifetime.Register(() => callbacks++);
        Assert.Equal(1, callbacks);
        Assert.Empty(retained.ConfirmedCandidates);
        Assert.Equal(h.First, retained.CurrentCandidate);
        if (reason != "caller") Assert.True(h.Session.Lifetime.IsCancellationRequested);
    }

    /// <summary>Requires a new versioned lease after caller cancellation without confirming the pending candidate.</summary>
    [Fact]
    public void Caller_cancellation_does_not_confirm_and_retry_requires_a_fresh_versioned_lease()
    {
        using var h = new Harness();
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        Assert.Null(h.Store.ReserveOperation(h.Handle, h.Baseline, 0, h.First, caller.Token));
        Assert.Equal(0, h.Progress.Version);
        using var liveCaller = new CancellationTokenSource();
        using var cancelled = h.Reserve(caller: liveCaller.Token);
        liveCaller.Cancel();
        Assert.False(h.Publish(cancelled));
        Assert.False(h.Progress.OperationInFlight);
        Assert.Equal(h.First, h.Progress.CurrentCandidate);
        using var next = h.Reserve(1);
        Assert.Equal(2, next.Version);
        Assert.False(h.Publish(cancelled));
        using var callback = next.Lifetime.Register(() => Assert.False(h.Progress.OperationInFlight));
        next.Dispose();
        Assert.False(h.Publish(next));
        Assert.Empty(h.Progress.ConfirmedCandidates);
    }

    /// <summary>Checks that the original token and live membership govern publication even while linked callbacks are blocked.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("expire")]
    [InlineData("dispose")]
    [InlineData("caller")]
    public async Task Cancellation_and_membership_fence_publication_before_linked_token_callbacks_run(string reason)
    {
        using var h = new Harness();
        using var caller = new CancellationTokenSource();
        using var lease = h.Reserve(caller: caller.Token);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var token = reason == "caller" ? caller.Token : h.Session.Lifetime;
        using var blocking = token.Register(() => { entered.Set(); release.Wait(); });
        var removal = Task.Run(() => { if (reason == "caller") caller.Cancel(); else h.Retire(reason); });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(lease.Lifetime.IsCancellationRequested);
            if (reason == "dispose") Assert.Throws<ObjectDisposedException>(() => h.Publish(lease));
            else Assert.False(h.Publish(lease));
        }
        finally
        {
            release.Set();
            await removal.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.True(lease.Lifetime.IsCancellationRequested);
    }

    /// <summary>Owns two ordered candidates and exposes the real store operations used in transition tests.</summary>
    private sealed class Harness : IDisposable
    {
        /// <summary>Controls the expiry boundary without waiting on wall time.</summary>
        public Clock Clock { get; } = new();

        /// <summary>Holds the live registration and serializes transitions.</summary>
        public TimelineFactGuidedSessionStore Store { get; }

        /// <summary>Supplies fixed durable provenance and ordered candidate identities.</summary>
        public TimelineFactGuidedBaseline Baseline { get; } = new(new(Guid.NewGuid(),
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), 4, "source", "Draft", DateTime.UnixEpoch,
            Guid.NewGuid(), 1, Guid.NewGuid(), 2, 1, "result", "input", "{}", "[]", new(1, 0, "Completed")),
            [Guid.NewGuid(), Guid.NewGuid()]);

        /// <summary>Provides the capability returned by registration.</summary>
        public TimelineFactGuidedSessionHandle Handle { get; }

        /// <summary>Provides the original session and its cancellation lifetime.</summary>
        public TimelineFactGuidedSession Session { get; }

        /// <summary>Identifies the first candidate in the registered order.</summary>
        public TimelineFactGuidedCandidateId First => Baseline.CandidateIds[0];

        /// <summary>Reads a fresh snapshot using the original binding.</summary>
        public TimelineFactGuidedProgress Progress => Assert.IsType<TimelineFactGuidedProgress>(Store.GetProgress(Handle, Baseline));

        /// <summary>Registers the fixture baseline and captures its session.</summary>
        public Harness()
        {
            Store = new(2, TimeSpan.FromMinutes(20), Clock);
            Handle = Store.Register(Baseline);
            Session = Store.Find(Handle, Baseline)!;
        }

        /// <summary>Reserves the first candidate at the requested version and requires a real operation lease.</summary>
        public TimelineFactGuidedOperation Reserve(long version = 0, CancellationToken caller = default) =>
            Assert.IsType<TimelineFactGuidedOperation>(Store.ReserveOperation(Handle, Baseline, version, First, caller));

        /// <summary>Publishes the outcome using the version and candidate carried by the supplied lease.</summary>
        public bool Publish(TimelineFactGuidedOperation lease, TimelineFactGuidedTrustedOutcome outcome = TimelineFactGuidedTrustedOutcome.Resolved) =>
            Store.PublishTrustedOutcome(Handle, Baseline, lease.Version, lease.Candidate, lease, outcome);

        /// <summary>Ends the registration through cancellation, disposal, or expiry.</summary>
        public void Retire(string reason)
        {
            if (reason == "cancel") Assert.True(Store.Cancel(Handle, Baseline));
            else if (reason == "dispose") Store.Dispose();
            else { Clock.Advance(TimeSpan.FromMinutes(20)); Assert.Equal(1, Store.Cleanup()); }
        }

        /// <summary>Disposes the session store and its remaining lifetimes.</summary>
        public void Dispose() => Store.Dispose();
    }

    /// <summary>Supplies thread-safe synthetic time for concurrent lease tests.</summary>
    private sealed class Clock : TimeProvider
    {
        private long ticks;

        /// <summary>Reports timestamps in duration ticks.</summary>
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Reads the current synthetic timestamp atomically.</summary>
        public override long GetTimestamp() => Interlocked.Read(ref ticks);

        /// <summary>Advances the timestamp atomically.</summary>
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }
}
