using System.Collections.Concurrent;
using ProjectTimeline.BusinessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class TimelineFactGuidedSessionTransitionTests
{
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

    private sealed class Harness : IDisposable
    {
        public Clock Clock { get; } = new();
        public TimelineFactGuidedSessionStore Store { get; }
        public TimelineFactGuidedBaseline Baseline { get; } = new(new(Guid.NewGuid(),
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), 4, "source", "Draft", DateTime.UnixEpoch,
            Guid.NewGuid(), 1, Guid.NewGuid(), 2, 1, "result", "input", "{}", "[]", new(1, 0, "Completed")),
            [Guid.NewGuid(), Guid.NewGuid()]);
        public TimelineFactGuidedSessionHandle Handle { get; }
        public TimelineFactGuidedSession Session { get; }
        public TimelineFactGuidedCandidateId First => Baseline.CandidateIds[0];
        public TimelineFactGuidedProgress Progress => Assert.IsType<TimelineFactGuidedProgress>(Store.GetProgress(Handle, Baseline));
        public Harness()
        {
            Store = new(2, TimeSpan.FromMinutes(20), Clock);
            Handle = Store.Register(Baseline);
            Session = Store.Find(Handle, Baseline)!;
        }
        public TimelineFactGuidedOperation Reserve(long version = 0, CancellationToken caller = default) =>
            Assert.IsType<TimelineFactGuidedOperation>(Store.ReserveOperation(Handle, Baseline, version, First, caller));
        public bool Publish(TimelineFactGuidedOperation lease, TimelineFactGuidedTrustedOutcome outcome = TimelineFactGuidedTrustedOutcome.Resolved) =>
            Store.PublishTrustedOutcome(Handle, Baseline, lease.Version, lease.Candidate, lease, outcome);
        public void Retire(string reason)
        {
            if (reason == "cancel") Assert.True(Store.Cancel(Handle, Baseline));
            else if (reason == "dispose") Store.Dispose();
            else { Clock.Advance(TimeSpan.FromMinutes(20)); Assert.Equal(1, Store.Cleanup()); }
        }
        public void Dispose() => Store.Dispose();
    }

    private sealed class Clock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }
}
