using System.Reflection;
using ProjectTimeline.BusinessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises guided-session ownership, defensive snapshots, capacity, and deterministic expiry.</summary>
public sealed class TimelineFactGuidedSessionStoreTests
{
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(20);

    /// <summary>Creates a complete, independently identified owner and generation for store tests.</summary>
    private static TimelineFactGuidedIdentity Identity() => new(Guid.NewGuid(),
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), 4, "source", "Draft", DateTime.UnixEpoch,
        Guid.NewGuid(), 1, Guid.NewGuid(), 2, 1, "result", "input-fingerprint", "{}", "[]",
        new(1, 0, "Completed"));
    /// <summary>Builds a baseline from the supplied or default identity and candidate order.</summary>
    private static TimelineFactGuidedBaseline Baseline(TimelineFactGuidedIdentity? identity = null,
        IEnumerable<Guid>? ids = null) => new(identity ?? Identity(), ids ?? [Guid.NewGuid(), Guid.NewGuid()]);

    /// <summary>Checks unique registrations and verifies that the in-memory store does not depend on persistence.</summary>
    [Fact]
    public void Registration_is_random_owned_and_has_no_persistence_dependencies()
    {
        using var store = new TimelineFactGuidedSessionStore(4, Idle);
        var baseline = Baseline();
        var first = store.Register(baseline);
        var second = store.Register(baseline);
        Assert.NotEqual(Guid.Empty, first.Id);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(64, first.Capability.Length);
        Assert.NotEqual(first.Capability, second.Capability);
        var session = Assert.IsType<TimelineFactGuidedSession>(store.Find(first, baseline));
        Assert.Equal(first.Id, session.Id);
        Assert.Same(baseline, session.Baseline);
        Assert.False(session.Lifetime.IsCancellationRequested);
        Assert.DoesNotContain(first.Capability, first.ToString()!);
        var parameters = typeof(TimelineFactGuidedSessionStore).GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single().GetParameters();
        Assert.Equal(new[] { typeof(int), typeof(TimeSpan), typeof(TimeProvider) }, parameters.Select(x => x.ParameterType));
    }

    /// <summary>Rejects mismatched lookup credentials and identity fields without retiring the valid registration.</summary>
    [Fact]
    public void Wrong_capability_scope_owner_and_every_required_identity_are_denied_without_destroying_the_owner()
    {
        using var store = new TimelineFactGuidedSessionStore(2, Idle);
        var baseline = Baseline();
        var handle = store.Register(baseline);
        var i = baseline.Identity;
        var changes = new[] {
            i with { OwnerId = Guid.NewGuid() }, i with { Scope = i.Scope with { ProjectId = Guid.NewGuid() } },
            i with { Scope = i.Scope with { TimelineId = Guid.NewGuid() } }, i with { Scope = i.Scope with { EntryId = Guid.NewGuid() } },
            i with { ExpectedRevision = 5 }, i with { SourceFingerprint = "changed" }, i with { SourceStatus = "Published" },
            i with { SourceCreatedAtUtc = i.SourceCreatedAtUtc.AddTicks(1) }, i with { SourceAuthorId = Guid.NewGuid() },
            i with { EntryNumber = 2 }, i with { GenerationId = Guid.NewGuid() },
            i with { GenerationRevision = 3, ExtractionRevision = 2 }, i with { ResultHash = "changed" },
            i with { EffectiveInputFingerprint = "changed" }, i with { InputJson = "{ }" }, i with { SupportJson = "[ ]" },
            i with { Coverage = i.Coverage with { Entries = 2 } } };
        foreach (var change in changes)
        {
            var other = Baseline(change, baseline.AdditionIds);
            Assert.Null(store.Find(handle, other));
            Assert.False(store.Cancel(handle, other));
        }
        foreach (var wrong in new[] { new TimelineFactGuidedSessionHandle(Guid.NewGuid(), handle.Capability),
            new TimelineFactGuidedSessionHandle(handle.Id, new string('0', 64)), new TimelineFactGuidedSessionHandle(handle.Id, "") })
        {
            Assert.Null(store.Find(wrong, baseline));
            Assert.False(store.Cancel(wrong, baseline));
        }
        Assert.Null(store.Find(handle, Baseline(i, baseline.AdditionIds.Reverse())));
        Assert.Null(store.Find(handle, Baseline(i)));
        Assert.NotNull(store.Find(handle, baseline));
    }

    /// <summary>Checks that caller mutations cannot alter stored candidate order or the original durable identity.</summary>
    [Fact]
    public void Baseline_owns_candidate_order_and_exact_durable_identity_not_caller_collections()
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var original = ids.ToArray();
        var list = ids.ToList();
        var identity = Identity();
        var arrayBaseline = Baseline(identity, ids);
        var listBaseline = Baseline(identity, list);
        ids[0] = Guid.NewGuid();
        list.Clear();
        Assert.Equal(original, arrayBaseline.AdditionIds);
        Assert.True(arrayBaseline.Matches(listBaseline));
        Assert.Throws<NotSupportedException>(() => ((IList<Guid>)arrayBaseline.AdditionIds).Clear());
        Assert.Equal(new TimelineFactGuidedCandidateId(identity.Scope.EntryId, identity.GenerationId, original[0]),
            arrayBaseline.CandidateIds[0]);
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedCandidateId>)arrayBaseline.CandidateIds).Clear());
    }

    /// <summary>Rejects invalid baselines and bounds without exposing evidence in errors.</summary>
    [Fact]
    public void Invalid_baselines_and_store_limits_fail_without_evidence_in_messages()
    {
        var i = Identity();
        var invalid = new[] { i with { OwnerId = Guid.Empty }, i with { Scope = i.Scope with { ProjectId = Guid.Empty } },
            i with { Scope = i.Scope with { TimelineId = Guid.Empty } }, i with { Scope = i.Scope with { EntryId = Guid.Empty } },
            i with { GenerationId = Guid.Empty }, i with { SourceAuthorId = Guid.Empty }, i with { ExpectedRevision = -1 },
            i with { EntryNumber = 0 }, i with { ExtractionRevision = -1 }, i with { GenerationRevision = 0 },
            i with { ExpectedRevision = 1 }, i with { SourceCreatedAtUtc = default }, i with { SupportJson = " " },
            i with { SourceFingerprint = " " }, i with { ResultHash = "" }, i with { SourceStatus = "" },
            i with { EffectiveInputFingerprint = null }, i with { InputJson = null },
            i with { Coverage = i.Coverage with { Entries = -1 } } };
        foreach (var identity in invalid)
        {
            var error = Assert.Throws<ArgumentException>(() => Baseline(identity));
            Assert.DoesNotContain(i.InputJson!, error.Message);
            Assert.DoesNotContain(i.SourceFingerprint, error.Message);
        }
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => Baseline(i, [id, id]));
        Assert.Throws<ArgumentException>(() => Baseline(i, [Guid.Empty]));
        Assert.Throws<ArgumentException>(() => Baseline(i, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineFactGuidedSessionStore(0, Idle));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineFactGuidedSessionStore(1, TimeSpan.Zero));
        Assert.NotNull(Baseline(i with { InputJson = null, EffectiveInputFingerprint = null, SupportJson = null }));
    }

    /// <summary>Checks the fixed twenty-minute lifetime from registration despite intervening lookups and constructor settings.</summary>
    [Theory]
    [InlineData(10)]
    [InlineData(60)]
    public void Session_expires_twenty_minutes_after_creation_despite_access_and_configured_lifetime(int configuredMinutes)
    {
        var clock = new Clock();
        using var store = new TimelineFactGuidedSessionStore(1, TimeSpan.FromMinutes(configuredMinutes), clock);
        var baseline = Baseline();
        var handle = store.Register(baseline);
        var session = store.Find(handle, baseline)!;
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Same(session, store.Find(handle, baseline));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Same(session, store.Find(handle, baseline));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(store.Find(handle, baseline));
        Assert.True(session.Lifetime.IsCancellationRequested);
    }

    /// <summary>Checks that access cannot extend absolute lifetime and that cleanup cancels at the boundary.</summary>
    [Fact]
    public void Absolute_expiry_ignores_access_and_cleanup_cancels_at_the_boundary()
    {
        var clock = new Clock();
        using var store = new TimelineFactGuidedSessionStore(1, Idle, clock);
        var baseline = Baseline();
        var handle = store.Register(baseline);
        var session = store.Find(handle, baseline)!;
        // Touch the session just before expiry to distinguish absolute lifetime from an access-renewed timeout.
        clock.Advance(Idle - TimeSpan.FromSeconds(2));
        Assert.Same(session, store.Find(handle, baseline));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(store.Find(new(handle.Id, "wrong"), baseline));
        Assert.Equal(0, store.Cleanup());
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, store.Cleanup());
        Assert.True(session.Lifetime.IsCancellationRequested);
        Assert.Null(store.Find(handle, baseline));
        Assert.False(store.Cancel(handle, baseline));
    }

    /// <summary>Requires capacity pressure to reclaim expired slots without evicting live owners.</summary>
    [Fact]
    public void Capacity_never_evicts_live_sessions_but_registration_purges_expired_slots()
    {
        var clock = new Clock();
        using var store = new TimelineFactGuidedSessionStore(1, Idle, clock);
        var baseline = Baseline();
        var first = store.Register(baseline);
        var token = store.Find(first, baseline)!.Lifetime;
        Assert.Throws<InvalidOperationException>(() => store.Register(baseline));
        Assert.NotNull(store.Find(first, baseline));
        clock.Advance(Idle);
        var next = store.Register(baseline);
        Assert.True(token.IsCancellationRequested);
        Assert.Null(store.Find(first, baseline));
        Assert.NotNull(store.Find(next, baseline));
    }

    /// <summary>Checks invalidation on cancellation and disposal even if callbacks reenter or throw.</summary>
    [Fact]
    public void Cancellation_and_disposal_invalidate_access_even_with_reentrant_throwing_callbacks()
    {
        var store = new TimelineFactGuidedSessionStore(1, Idle);
        var baseline = Baseline();
        var handle = store.Register(baseline);
        var lifetime = store.Find(handle, baseline)!.Lifetime;
        var callbackRan = false;
        TimelineFactGuidedSession? observed = null;
        using var callback = lifetime.Register(() =>
        {
            callbackRan = true;
            observed = store.Find(handle, baseline);
            throw new InvalidOperationException();
        });
        Assert.True(store.Cancel(handle, baseline));
        Assert.True(callbackRan);
        Assert.Null(observed);
        Assert.True(lifetime.IsCancellationRequested);
        Assert.False(store.Cancel(handle, baseline));
        var next = store.Register(baseline);
        var token = store.Find(next, baseline)!.Lifetime;
        store.Dispose();
        store.Dispose();
        Assert.True(token.IsCancellationRequested);
        Assert.Throws<ObjectDisposedException>(() => store.Find(next, baseline));
        Assert.Throws<ObjectDisposedException>(() => store.Register(baseline));
        Assert.Throws<ObjectDisposedException>(() => store.Cancel(next, baseline));
        Assert.Throws<ObjectDisposedException>(() => store.Cleanup());
    }

    /// <summary>Checks registration, lookup, and cancellation races for consistent ownership and resource cleanup.</summary>
    [Fact]
    public void Concurrent_registration_cancellation_and_lookup_keep_owned_resources_consistent()
    {
        using var store = new TimelineFactGuidedSessionStore(32, Idle);
        var baseline = Baseline();
        Parallel.For(0, 32, _ =>
        {
            var handle = store.Register(baseline);
            var token = store.Find(handle, baseline)!.Lifetime;
            Assert.True(store.Cancel(handle, baseline));
            Assert.True(token.IsCancellationRequested);
            Assert.Null(store.Find(handle, baseline));
        });
    }

    /// <summary>Checks that ordinary lookup retires an idle slot without a sweep or reconstruction.</summary>
    [Fact]
    public void Lookup_alone_expires_idle_sessions_without_reconstructing_them()
    {
        var baseline = Baseline();
        var clock = new Clock();
        using var expiring = new TimelineFactGuidedSessionStore(1, Idle, clock);
        var expired = expiring.Register(baseline);
        var lifetime = expiring.Find(expired, baseline)!.Lifetime;
        clock.Advance(Idle);
        Assert.Null(expiring.Find(expired, baseline));
        Assert.True(lifetime.IsCancellationRequested);
    }

    /// <summary>Lets tests cross expiry boundaries without delays or wall-clock races.</summary>
    private sealed class Clock : TimeProvider
    {
        private long ticks;

        /// <summary>Expresses timestamp frequency in duration ticks.</summary>
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Returns the manually controlled timestamp.</summary>
        public override long GetTimestamp() => ticks;

        /// <summary>Advances the monotonic test clock by the supplied duration.</summary>
        public void Advance(TimeSpan duration) => ticks += duration.Ticks;
    }
}
