using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using ProjectTimeline.BusinessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests guided finalization reservations, one-time write fences, retirement, and commit reporting.</summary>
public sealed class TimelineFactGuidedSessionFinalizationTests
{
    /// <summary>Requires complete ordered confirmation before reserving a stable proposal and crossing the fence once.</summary>
    [Fact]
    public void Complete_ordered_accounting_reserves_one_stable_proposal_and_fences_once()
    {
        using var h = new Harness();
        h.ConfirmAll();
        var reservation = h.Reserve();
        Assert.Equal(h.Handle.Id, reservation.SessionId);
        Assert.Same(h.Baseline, reservation.Baseline);
        Assert.Equal(5, reservation.Version);
        Assert.NotEqual(Guid.Empty, reservation.ProposalId);
        var proposalId = reservation.ProposalId;
        Assert.Equal(TimelineFactGuidedFinalizationStatus.Reserved, h.Status(reservation));
        Assert.False(h.Store.ReportConfirmedCommit(reservation));
        Assert.False(h.Store.ReportUncertainCommit(reservation));
        Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, reservation.Version));
        Assert.True(h.Store.TryBeginFinalization(reservation));
        Assert.False(h.Store.TryBeginFinalization(reservation));
        Assert.Equal(TimelineFactGuidedFinalizationStatus.Finalizing, h.Status(reservation));
        Assert.Equal(proposalId, reservation.ProposalId);
    }

    /// <summary>Rejects finalization while work is incomplete, leased, or waiting for resolution after questions and answers.</summary>
    [Fact]
    public void Incomplete_coverage_live_work_questions_and_answers_alone_cannot_reserve()
    {
        using var h = new Harness();
        Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, 0));
        var candidate = h.Baseline.CandidateIds[0];
        using var operation = Assert.IsType<TimelineFactGuidedOperation>(h.Store.ReserveOperation(
            h.Handle, h.Baseline, 0, candidate));
        Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, operation.Version));
        Assert.True(h.Store.PublishTrustedQuestions(h.Handle, h.Baseline, operation.Version, candidate, operation, ["Why?"]));
        var questions = h.Store.GetQuestions(h.Handle, h.Baseline)!;
        Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, questions.Version));
        Assert.True(h.Store.SubmitAnswers(h.Handle, h.Baseline, questions.Version, candidate,
            [new(Assert.Single(questions.UnansweredRound!.Questions).Id, "Actual answer")]));
        Assert.Empty(h.Progress.ConfirmedCandidates);
        Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, h.Progress.Version));
        using var resolved = Assert.IsType<TimelineFactGuidedOperation>(h.Store.ReserveOperation(
            h.Handle, h.Baseline, h.Progress.Version, candidate));
        Assert.True(h.Store.PublishTrustedOutcome(h.Handle, h.Baseline, resolved.Version, candidate,
            resolved, TimelineFactGuidedTrustedOutcome.Resolved));
        Assert.Single(h.Progress.ConfirmedCandidates);
        Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, h.Progress.Version));
    }

    /// <summary>Rejects incorrect authority, candidate order, or versions without changing progress.</summary>
    [Fact]
    public void Wrong_authority_baseline_order_and_stale_versions_leave_progress_unchanged()
    {
        using var h = new Harness();
        h.ConfirmAll();
        var before = h.Progress;
        var identity = h.Baseline.Identity;
        var baselines = new[] { identity with { OwnerId = Guid.NewGuid() },
            identity with { Scope = identity.Scope with { TimelineId = Guid.NewGuid() } },
            identity with { ExpectedRevision = 5 }, identity with { ResultHash = "changed" },
            identity with { SupportJson = null } }
            .Select(x => new TimelineFactGuidedBaseline(x, h.Baseline.AdditionIds))
            .Append(new(h.Baseline.Identity, h.Baseline.AdditionIds.Reverse()));
        foreach (var baseline in baselines)
            Assert.Null(h.Store.ReserveFinalization(h.Handle, baseline, before.Version));
        foreach (var handle in new[] { new TimelineFactGuidedSessionHandle(h.Handle.Id, "wrong"),
            new TimelineFactGuidedSessionHandle(Guid.NewGuid(), h.Handle.Capability) })
            Assert.Null(h.Store.ReserveFinalization(handle, h.Baseline, before.Version));
        foreach (var version in new[] { -1L, before.Version - 1, before.Version + 1, long.MaxValue })
            Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, version));
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, before.Version, caller.Token));
        Assert.Equal(before.Version, h.Progress.Version);
        Assert.Equal(before.ConfirmedCandidates, h.Progress.ConfirmedCandidates);
        Assert.Null(h.Progress.CurrentCandidate);
        Assert.NotNull(h.Reserve());
    }

    /// <summary>Tests the last representable version and checks that exhaustion cannot wrap around.</summary>
    [Fact]
    public void Version_capacity_is_checked_and_the_last_available_version_can_be_fenced()
    {
        using var h = new Harness();
        h.ConfirmAll();
        h.SetVersion(long.MaxValue);
        Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, long.MaxValue));
        Assert.Equal(long.MaxValue, h.Progress.Version);
        h.SetVersion(long.MaxValue - 1);
        var reservation = h.Reserve();
        Assert.Equal(long.MaxValue, reservation.Version);
        Assert.True(h.Store.TryBeginFinalization(reservation));
    }

    /// <summary>Cancels a reservation when its captured version changes without altering candidate accounting.</summary>
    [Fact]
    public void A_changed_captured_version_cancels_the_reservation_without_changing_accounting()
    {
        using var h = new Harness();
        h.ConfirmAll();
        var reservation = h.Reserve();
        h.SetVersion(reservation.Version + 1);
        Assert.False(h.Store.TryBeginFinalization(reservation));
        Assert.Equal(TimelineFactGuidedFinalizationStatus.CanceledBeforeFence, h.Status(reservation));
        Assert.Equal(reservation.Version + 1, h.Progress.Version);
        Assert.Equal(h.Baseline.CandidateIds, h.Progress.ConfirmedCandidates);
        Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, h.Progress.Version));
    }

    /// <summary>Checks that one concurrent reservation wins and only one attempt crosses its fence.</summary>
    [Fact]
    public void Parallel_reservations_and_fences_each_have_exactly_one_winner()
    {
        using var h = new Harness();
        h.ConfirmAll();
        var reservations = new ConcurrentBag<TimelineFactGuidedFinalization>();
        Parallel.For(0, 24, _ =>
        {
            var reservation = h.Store.ReserveFinalization(h.Handle, h.Baseline, 4);
            if (reservation is not null) reservations.Add(reservation);
        });
        var winner = Assert.Single(reservations);
        var fences = 0;
        Parallel.For(0, 24, _ => { if (h.Store.TryBeginFinalization(winner)) Interlocked.Increment(ref fences); });
        Assert.Equal(1, fences);
        Assert.Equal(5, h.Progress.Version);
        Assert.Equal(TimelineFactGuidedFinalizationStatus.Finalizing, h.Status(winner));
    }

    /// <summary>Requires the original reservation and rejects copied, forged, and foreign references.</summary>
    [Fact]
    public void Copies_forged_and_foreign_references_never_convey_authority()
    {
        using var h = new Harness();
        using var other = new Harness();
        h.ConfirmAll();
        other.ConfirmAll();
        var issued = h.Reserve();
        var foreign = other.Reserve();
        var copies = new[] { new TimelineFactGuidedFinalization(issued.SessionId, issued.Baseline,
            issued.Version, issued.ProposalId, issued.Authority), new TimelineFactGuidedFinalization(
            issued.SessionId, issued.Baseline, issued.Version, issued.ProposalId, new object()), foreign, null! };
        foreach (var invalid in copies)
        {
            Assert.Null(h.Status(invalid));
            Assert.False(h.Store.TryBeginFinalization(invalid));
            Assert.False(h.Store.ReportConfirmedCommit(invalid));
            Assert.False(h.Store.ReportUncertainCommit(invalid));
        }
        Assert.False(other.Store.TryBeginFinalization(issued));
        Assert.Equal(TimelineFactGuidedFinalizationStatus.Reserved, h.Status(issued));
        Assert.Equal(TimelineFactGuidedFinalizationStatus.Reserved, other.Status(foreign));
        Assert.True(h.Store.TryBeginFinalization(issued));
    }

    /// <summary>Requires retirement before the fence to be terminal and keeps the final status readable after disposal.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("expire")]
    [InlineData("dispose")]
    [InlineData("caller")]
    public void Retirement_before_the_fence_is_terminal_and_retained_status_survives_disposal(string reason)
    {
        using var h = new Harness();
        using var caller = new CancellationTokenSource();
        h.ConfirmAll();
        var reservation = h.Reserve(caller.Token);
        h.Retire(reason, caller);
        Assert.Equal(TimelineFactGuidedFinalizationStatus.CanceledBeforeFence, h.Status(reservation));
        Assert.False(h.Store.TryBeginFinalization(reservation));
        Assert.False(h.Store.ReportConfirmedCommit(reservation));
        Assert.False(h.Store.ReportUncertainCommit(reservation));
        if (reason != "dispose") Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, reservation.Version));
    }

    /// <summary>Checks expiry at the idle boundary without a sweep and verifies that status inspection does not renew the slot.</summary>
    [Fact]
    public void Exact_idle_expiry_blocks_the_fence_without_a_sweep_and_inspection_does_not_renew_it()
    {
        using var h = new Harness();
        h.ConfirmAll();
        var reservation = h.Reserve();
        h.Clock.Advance(TimeSpan.FromMinutes(20) - TimeSpan.FromTicks(1));
        Assert.Equal(TimelineFactGuidedFinalizationStatus.Reserved, h.Status(reservation));
        h.Clock.Advance(TimeSpan.FromTicks(1));
        Assert.False(h.Store.TryBeginFinalization(reservation));
        Assert.Equal(TimelineFactGuidedFinalizationStatus.CanceledBeforeFence, h.Status(reservation));
        Assert.Equal(1, h.Store.Cleanup());
    }

    /// <summary>Checks that original cancellation is authoritative before linked-token notification finishes.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("expire")]
    [InlineData("dispose")]
    [InlineData("caller")]
    public async Task Original_cancellation_is_observed_while_linked_notification_is_blocked(string reason)
    {
        using var h = new Harness();
        using var caller = new CancellationTokenSource();
        h.ConfirmAll();
        var reservation = h.Reserve(caller.Token);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(h.Session.Lifetime, caller.Token);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var original = reason == "caller" ? caller.Token : h.Session.Lifetime;
        using var blocking = original.Register(() => { entered.Set(); release.Wait(); });
        var removal = Task.Run(() => h.Retire(reason, caller));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(original.IsCancellationRequested);
            Assert.False(linked.IsCancellationRequested);
            Assert.False(h.Store.TryBeginFinalization(reservation));
            Assert.Equal(TimelineFactGuidedFinalizationStatus.CanceledBeforeFence, h.Status(reservation));
        }
        finally { release.Set(); await removal.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>Checks that removing the store slot blocks finalization before the session token is notified.</summary>
    [Theory]
    [InlineData("expire")]
    [InlineData("dispose")]
    public async Task Membership_removal_wins_even_before_the_original_session_token_is_notified(string reason)
    {
        using var h = new Harness();
        var later = h.Store.Register(h.Baseline);
        var session = h.Store.Find(later, h.Baseline)!;
        h.ConfirmAll(later);
        var reservation = h.Store.ReserveFinalization(later, h.Baseline, 4)!;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var blocking = h.Session.Lifetime.Register(() => { entered.Set(); release.Wait(); });
        var removal = Task.Run(() =>
        {
            if (reason == "dispose") h.Store.Dispose();
            else { h.Clock.Advance(TimeSpan.FromMinutes(20)); Assert.Equal(2, h.Store.Cleanup()); }
        });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(session.Lifetime.IsCancellationRequested);
            Assert.False(h.Store.TryBeginFinalization(reservation));
            Assert.Equal(TimelineFactGuidedFinalizationStatus.CanceledBeforeFence, h.Status(reservation));
        }
        finally { release.Set(); await removal.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>Distinguishes cancellation that prevents crossing the fence from a signal delivered after crossing.</summary>
    [Theory]
    [InlineData("cancel", true)]
    [InlineData("cancel", false)]
    [InlineData("expire", true)]
    [InlineData("expire", false)]
    [InlineData("dispose", true)]
    [InlineData("dispose", false)]
    [InlineData("caller", true)]
    [InlineData("caller", false)]
    public async Task Ordered_fence_and_retirement_distinguish_advisory_cancellation_from_write_prevention(
        string reason, bool fenceFirst)
    {
        using var h = new Harness();
        using var caller = new CancellationTokenSource();
        using var firstFinished = new ManualResetEventSlim();
        h.ConfirmAll();
        var reservation = h.Reserve(caller.Token);
        var fence = Task.Run(() =>
        {
            if (!fenceFirst) Assert.True(firstFinished.Wait(TimeSpan.FromSeconds(5)));
            try { return h.Store.TryBeginFinalization(reservation); }
            finally { if (fenceFirst) firstFinished.Set(); }
        });
        var removal = Task.Run(() =>
        {
            if (fenceFirst) Assert.True(firstFinished.Wait(TimeSpan.FromSeconds(5)));
            try { h.Retire(reason, caller); }
            finally { if (!fenceFirst) firstFinished.Set(); }
        });
        await Task.WhenAll(fence, removal).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(fenceFirst, await fence);
        Assert.Equal(fenceFirst ? TimelineFactGuidedFinalizationStatus.Finalizing
            : TimelineFactGuidedFinalizationStatus.CanceledBeforeFence, h.Status(reservation));
        // Simulated trusted commit evidence only, not an actual database commit or rollback assertion.
        Assert.Equal(fenceFirst, h.Store.ReportConfirmedCommit(reservation));
        if (fenceFirst) Assert.Equal(TimelineFactGuidedFinalizationStatus.ConfirmedCommit, h.Status(reservation));
    }

    /// <summary>Accepts trusted commit reporting even while callbacks are stalled after retirement.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("expire")]
    [InlineData("dispose")]
    public async Task Trusted_commit_reports_remain_valid_while_retirement_callbacks_are_blocked(string reason)
    {
        using var h = new Harness();
        using var caller = new CancellationTokenSource();
        h.ConfirmAll();
        var reservation = h.Reserve(caller.Token);
        Assert.True(h.Store.TryBeginFinalization(reservation));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var blocking = h.Session.Lifetime.Register(() => { entered.Set(); release.Wait(); });
        var removal = Task.Run(() => h.Retire(reason, caller));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal(TimelineFactGuidedFinalizationStatus.Finalizing, h.Status(reservation));
            Assert.True(h.Store.ReportConfirmedCommit(reservation));
            Assert.True(h.Store.ReportConfirmedCommit(reservation));
            Assert.False(h.Store.ReportUncertainCommit(reservation));
            Assert.Equal(TimelineFactGuidedFinalizationStatus.ConfirmedCommit, h.Status(reservation));
        }
        finally { release.Set(); await removal.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>Checks that retirement callbacks can reenter safely and cannot retain the gate or undo confirmed retirement.</summary>
    [Fact]
    public async Task Confirmed_retirement_callbacks_are_outside_the_gate_reentrant_and_failure_safe()
    {
        using var h = new Harness();
        h.ConfirmAll();
        var reservation = h.Reserve();
        Assert.True(h.Store.TryBeginFinalization(reservation));
        using var observed = new ManualResetEventSlim();
        var unlocked = false;
        var duplicate = false;
        var callbacks = 0;
        Task? probe = null;
        using var counting = h.Session.Lifetime.Register(() => Interlocked.Increment(ref callbacks));
        using var callback = h.Session.Lifetime.Register(() =>
        {
            probe = Task.Run(() =>
            {
                duplicate = h.Store.ReportConfirmedCommit(reservation);
                Assert.Equal(TimelineFactGuidedFinalizationStatus.ConfirmedCommit, h.Status(reservation));
                observed.Set();
            });
            unlocked = observed.Wait(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("Synthetic callback failure");
        });
        Assert.True(await Task.Run(() => h.Store.ReportConfirmedCommit(reservation)).WaitAsync(TimeSpan.FromSeconds(10)));
        await probe!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(unlocked);
        Assert.True(duplicate);
        Assert.Equal(1, callbacks);
        Assert.Null(h.Store.Find(h.Handle, h.Baseline));
        Assert.True(h.Store.ReportConfirmedCommit(reservation));
        Assert.False(h.Store.ReportUncertainCommit(reservation));
        Assert.Equal(TimelineFactGuidedFinalizationStatus.ConfirmedCommit, h.Status(reservation));
    }

    /// <summary>Prevents reopening or allocating another proposal after abandoned or uncertain work beyond the fence.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Abandoned_or_uncertain_post_fence_work_never_reopens_or_reallocates(bool uncertain)
    {
        using var h = new Harness();
        h.ConfirmAll();
        var reservation = h.Reserve();
        var proposalId = reservation.ProposalId;
        Assert.True(h.Store.TryBeginFinalization(reservation));
        if (uncertain)
        {
            Assert.True(h.Store.ReportUncertainCommit(reservation));
            Assert.True(h.Store.ReportUncertainCommit(reservation));
            Assert.False(h.Store.ReportConfirmedCommit(reservation));
        }
        Assert.Equal(uncertain ? TimelineFactGuidedFinalizationStatus.UncertainCommit
            : TimelineFactGuidedFinalizationStatus.Finalizing, h.Status(reservation));
        Assert.False(h.Store.TryBeginFinalization(reservation));
        Assert.Null(h.Store.ReserveFinalization(h.Handle, h.Baseline, reservation.Version));
        Assert.Null(h.Store.ReserveOperation(h.Handle, h.Baseline, reservation.Version, h.Baseline.CandidateIds[0]));
        using var stale = new TimelineFactGuidedOperation(h.Handle.Id, reservation.Version,
            h.Baseline.CandidateIds[0], h.Session.Lifetime, default);
        Assert.False(h.Store.PublishTrustedOutcome(h.Handle, h.Baseline, stale.Version, stale.Candidate,
            stale, TimelineFactGuidedTrustedOutcome.Resolved));
        Assert.Equal(proposalId, reservation.ProposalId);
    }

    /// <summary>Sets up the original two-candidate session and drives genuine confirmation and finalization.</summary>
    private sealed class Harness : IDisposable
    {
        /// <summary>Controls the expiry boundary independently of real time.</summary>
        public Clock Clock { get; } = new();

        /// <summary>Owns candidate accounting and finalization records.</summary>
        public TimelineFactGuidedSessionStore Store { get; }

        /// <summary>Defines the exact durable binding and ordered candidates under test.</summary>
        public TimelineFactGuidedBaseline Baseline { get; } = new(new(Guid.NewGuid(),
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), 4, "source", "Draft", DateTime.UnixEpoch,
            Guid.NewGuid(), 1, Guid.NewGuid(), 2, 1, "result", "input", "{}", "[]", new(1, 0, "Completed")),
            [Guid.NewGuid(), Guid.NewGuid()]);

        /// <summary>Holds the capability returned at registration.</summary>
        public TimelineFactGuidedSessionHandle Handle { get; }

        /// <summary>Holds the original session and its lifetime.</summary>
        public TimelineFactGuidedSession Session { get; }

        /// <summary>Reads a fresh, correctly bound progress snapshot.</summary>
        public TimelineFactGuidedProgress Progress => Assert.IsType<TimelineFactGuidedProgress>(Store.GetProgress(Handle, Baseline));

        /// <summary>Registers the baseline and captures the live session.</summary>
        public Harness()
        {
            Store = new(2, TimeSpan.FromMinutes(20), Clock);
            Handle = Store.Register(Baseline);
            Session = Store.Find(Handle, Baseline)!;
        }

        /// <summary>Confirms each candidate in order using a genuine lease and trusted outcome.</summary>
        public void ConfirmAll(TimelineFactGuidedSessionHandle? handle = null)
        {
            handle ??= Handle;
            foreach (var candidate in Baseline.CandidateIds)
            {
                using var operation = Assert.IsType<TimelineFactGuidedOperation>(Store.ReserveOperation(
                    handle, Baseline, Store.GetProgress(handle, Baseline)!.Version, candidate));
                Assert.True(Store.PublishTrustedOutcome(handle, Baseline, operation.Version, candidate,
                    operation, TimelineFactGuidedTrustedOutcome.Resolved));
            }
        }

        /// <summary>Injects a version boundary through reflection because the store exposes no version or cursor setter.</summary>
        public void SetVersion(long version)
        {
            var field = typeof(TimelineFactGuidedSessionStore).GetField("sessions", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var slot = ((IDictionary)field.GetValue(Store)!)[Handle.Id]!;
            var state = slot.GetType().GetField("Item4")!.GetValue(slot)!;
            state.GetType().GetField("Version")!.SetValue(state, version);
        }

        /// <summary>Triggers caller cancellation, store cancellation, disposal, or expiry.</summary>
        public void Retire(string reason, CancellationTokenSource caller)
        {
            if (reason == "caller") caller.Cancel();
            else if (reason == "cancel") Assert.True(Store.Cancel(Handle, Baseline));
            else if (reason == "dispose") Store.Dispose();
            else { Clock.Advance(TimeSpan.FromMinutes(20)); Assert.Equal(1, Store.Cleanup()); }
        }

        /// <summary>Reserves finalization at the current version and requires an issued reservation.</summary>
        public TimelineFactGuidedFinalization Reserve(CancellationToken caller = default) =>
            Assert.IsType<TimelineFactGuidedFinalization>(Store.ReserveFinalization(Handle, Baseline, Progress.Version, caller));

        /// <summary>Reads retained finalization status using the exact reservation object.</summary>
        public TimelineFactGuidedFinalizationStatus? Status(TimelineFactGuidedFinalization reservation) =>
            Store.GetFinalizationStatus(reservation);

        /// <summary>Releases the store and its remaining session lifetimes.</summary>
        public void Dispose() => Store.Dispose();
    }

    /// <summary>Provides atomic, manually advanced timestamps for retirement races.</summary>
    private sealed class Clock : TimeProvider
    {
        private long ticks;

        /// <summary>Expresses timestamps in duration ticks.</summary>
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Reads the current timestamp atomically.</summary>
        public override long GetTimestamp() => Interlocked.Read(ref ticks);

        /// <summary>Moves the synthetic timestamp forward atomically.</summary>
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }
}
