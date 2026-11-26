using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests acquisition and lifetime of initial guided views bound to the original snapshot and store slot.</summary>
public sealed class TimelineFactGuidedSessionViewsTests
{
    /// <summary>Checks distinct, frozen initial views across supported generation metadata variants.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Original_capture_seeds_distinct_frozen_initial_views(int metadata)
    {
        await using var f = await SeedAsync(metadata);
        var writes = new WriteGuard();
        await using var db = Guarded(f, writes);
        var original = await TimelineFactReviewSnapshot.CaptureAsync(db, new(db, f.Scope, f.Actor.Id, false));
        var baseline = Baseline(original, Guid.NewGuid()); // Trusted owner need not be the source author.
        using var store = new TimelineFactGuidedSessionStore(4, TimeSpan.FromMinutes(10));
        var handle = store.RegisterCaptured(original, baseline.Identity.OwnerId);
        using var operation = Assert.IsType<TimelineFactGuidedOperation>(store.ReserveOperation(handle, baseline, 0, baseline.CandidateIds[0]));
        var pin = Assert.IsType<TimelineFactGuidedSessionStore.CurrentViewPin>(store.AcquireCurrentView(handle, baseline, operation));
        var view = pin.View;
        Assert.Equal(handle.Id, view.Anchor.SessionId);
        Assert.Equal(baseline.Identity, view.Anchor.Baseline.Identity);
        Assert.Equal(original.Generation!.Candidates.Select(x => x.Id), view.Anchor.Baseline.AdditionIds);
        Assert.Equal(2, view.Anchor.Baseline.AdditionIds.Count);
        Assert.Equal(2, original.Facts.Count);
        Assert.Equal(original.Facts, view.Anchor.OriginalFacts);
        Assert.Equal(original.Facts, view.ActiveHistory);
        Assert.Empty(view.ActiveOutputs);
        Assert.Empty(view.ActiveOutputIds);
        Assert.Empty(view.Responses);
        Assert.Empty(view.SelectedIntents);
        Assert.Equal(0, view.Identity.Version);
        var repeated = store.AcquireCurrentView(handle, baseline, operation)!;
        Assert.NotSame(pin, repeated);
        Assert.Same(view, repeated.View);
        Assert.True(store.ValidateCurrentView(handle, baseline, operation, pin));
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactSearchHit>)view.ActiveHistory).Clear());
        var prepared = view.Prepare(view.Anchor, view.Identity, [], [], []);
        Assert.NotSame(view, prepared.Next);
        Assert.Same(view, store.AcquireCurrentView(handle, baseline, operation)!.View);
        var other = store.RegisterCaptured(original, baseline.Identity.OwnerId);
        using var otherOperation = store.ReserveOperation(other, baseline, 0, baseline.CandidateIds[0])!;
        var otherPin = store.AcquireCurrentView(other, baseline, otherOperation)!;
        Assert.NotEqual(handle.Id, other.Id);
        Assert.NotSame(view.Anchor, otherPin.View.Anchor);
        Assert.NotEqual(view.Identity, otherPin.View.Identity);
        Assert.False(store.ValidateCurrentView(other, baseline, otherOperation, pin));
        var recaptured = await TimelineFactReviewSnapshot.CaptureAsync(db, new(db, f.Scope, f.Actor.Id, false));
        var third = store.RegisterCaptured(recaptured, baseline.Identity.OwnerId);
        using var thirdOperation = store.ReserveOperation(third, baseline, 0, baseline.CandidateIds[0])!;
        Assert.NotSame(view.Anchor, store.AcquireCurrentView(third, baseline, thirdOperation)!.View.Anchor);
        Assert.True(store.ValidateCurrentView(handle, baseline, operation, pin));
        Assert.Equal(operation.Version, store.GetProgress(handle, baseline)!.Version);
        Assert.Empty(store.GetProgress(handle, baseline)!.ConfirmedCandidates);
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Equal(0, writes.Attempts);
    }

    /// <summary>Distinguishes a usable locator copy from a foreign slot or fabricated operation.</summary>
    [Fact]
    public async Task Locator_clones_are_allowed_but_foreign_slots_and_constructed_operations_are_not()
    {
        await using var f = await SeedAsync(0);
        var writes = new WriteGuard();
        await using var db = Guarded(f, writes);
        var original = await TimelineFactReviewSnapshot.CaptureAsync(db, new(db, f.Scope, f.Actor.Id, false));
        var baseline = Baseline(original, f.Actor.Id);
        using var store = new TimelineFactGuidedSessionStore(4, TimeSpan.FromMinutes(10));
        using var foreign = new TimelineFactGuidedSessionStore(4, TimeSpan.FromMinutes(10));
        var handle = store.RegisterCaptured(original, f.Actor.Id);
        using var operation = store.ReserveOperation(handle, baseline, 0, baseline.CandidateIds[0])!;
        var pin = store.AcquireCurrentView(handle, baseline, operation)!;
        Assert.True(store.ValidateCurrentView(new(handle.Id, handle.Capability), Baseline(original, f.Actor.Id), operation, pin));
        Assert.Null(foreign.AcquireCurrentView(handle, baseline, operation));
        Assert.False(foreign.ValidateCurrentView(handle, baseline, operation, pin));
        var wrong = new TimelineFactGuidedBaseline(baseline.Identity with { OwnerId = Guid.NewGuid() }, baseline.AdditionIds);
        Assert.Null(store.AcquireCurrentView(handle, wrong, operation));
        Assert.False(store.ValidateCurrentView(handle, wrong, operation, pin));
        var reordered = new TimelineFactGuidedBaseline(baseline.Identity, baseline.AdditionIds.Reverse());
        Assert.Null(store.AcquireCurrentView(handle, reordered, operation));
        Assert.False(store.ValidateCurrentView(handle, reordered, operation, pin));
        Assert.False(store.ValidateCurrentView(new(handle.Id, "wrong"), baseline, operation, pin));
        Assert.False(store.ValidateCurrentView(new(Guid.NewGuid(), handle.Capability), baseline, operation, pin));
        Assert.Null(store.AcquireCurrentView(handle, baseline, null!));
        Assert.False(store.ValidateCurrentView(handle, baseline, null!, pin));
        Assert.False(store.ValidateCurrentView(handle, baseline, operation, null!));
        Assert.Null(store.ReserveOperation(handle, baseline, operation.Version, baseline.CandidateIds[0]));
        Assert.Null(store.ReserveOperation(handle, baseline, 0, baseline.CandidateIds[1]));
        foreach (var candidate in baseline.CandidateIds)
        {
            using var forged = new TimelineFactGuidedOperation(handle.Id, operation.Version, candidate, default, default);
            Assert.Null(store.AcquireCurrentView(handle, baseline, forged));
            Assert.False(store.ValidateCurrentView(handle, baseline, forged, pin));
        }
        using var wrongVersion = new TimelineFactGuidedOperation(handle.Id, operation.Version + 1, operation.Candidate, default, default);
        Assert.Null(store.AcquireCurrentView(handle, baseline, wrongVersion));
        Assert.False(store.ValidateCurrentView(handle, baseline, wrongVersion, pin));
        var legacy = store.Register(baseline);
        using var legacyOperation = store.ReserveOperation(legacy, baseline, 0, baseline.CandidateIds[0])!;
        Assert.Null(store.AcquireCurrentView(legacy, baseline, legacyOperation));
        Assert.False(store.ValidateCurrentView(legacy, baseline, legacyOperation, pin));
        Assert.False(store.ValidateCurrentView(legacy, baseline, operation, pin));
        var pinType = typeof(TimelineFactGuidedSessionStore.CurrentViewPin);
        Assert.All(pinType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), x => Assert.True(x.IsPrivate));
        Assert.Equal(new[] { "View" }, pinType.GetProperties().Select(x => x.Name));
        Assert.Empty(pinType.GetFields(BindingFlags.Instance | BindingFlags.Public));
        Assert.DoesNotContain(typeof(TimelineFactGuidedSessionStore).GetMethods(), x =>
            x.Name is "Advance" or "CAS" or "Install" || x.GetParameters().Any(p =>
                p.ParameterType == typeof(TimelineFactGuidedEffectiveState) || p.ParameterType == typeof(TimelineFactGuidedPreparedTransition)));
        Assert.True(store.ValidateCurrentView(handle, baseline, operation, pin));
        Assert.Equal(operation.Version, store.GetProgress(handle, baseline)!.Version);
        Assert.Equal(0, writes.Attempts);
    }

    /// <summary>Checks that a pin cannot be acquired or reused after its governing operation or slot retires.</summary>
    [Theory]
    [InlineData("caller")]
    [InlineData("operation")]
    [InlineData("cancel")]
    [InlineData("expiry")]
    [InlineData("dispose")]
    [InlineData("finish")]
    [InlineData("replace")]
    [InlineData("publish")]
    public async Task Pins_fail_closed_after_operation_or_slot_retirement(string retirement)
    {
        await using var f = await SeedAsync(0);
        var writes = new WriteGuard();
        await using var db = Guarded(f, writes);
        var original = await TimelineFactReviewSnapshot.CaptureAsync(db, new(db, f.Scope, f.Actor.Id, false));
        var baseline = Baseline(original, f.Actor.Id);
        var clock = new Clock();
        using var store = new TimelineFactGuidedSessionStore(2, TimeSpan.FromMinutes(20), clock);
        using var caller = new CancellationTokenSource();
        var handle = store.RegisterCaptured(original, f.Actor.Id);
        using var operation = store.ReserveOperation(handle, baseline, 0, baseline.CandidateIds[0], caller.Token)!;
        var pin = store.AcquireCurrentView(handle, baseline, operation)!;
        switch (retirement)
        {
            case "caller": caller.Cancel(); break;
            case "operation":
                operation.Dispose();
                Assert.Null(store.ReserveOperation(handle, baseline, 0, operation.Candidate));
                break;
            case "cancel": Assert.True(store.Cancel(handle, baseline)); break;
            case "expiry": clock.Advance(TimeSpan.FromMinutes(20)); break;
            case "dispose": store.Dispose(); break;
            case "finish":
                Assert.True(operation.TryComplete());
                Assert.Null(store.ReserveOperation(handle, baseline, operation.Version, baseline.CandidateIds[1]));
                break;
            case "publish": Assert.True(store.PublishTrustedOutcome(handle, baseline, operation.Version,
                operation.Candidate, operation, TimelineFactGuidedTrustedOutcome.Unresolved)); break;
            case "replace":
                operation.Dispose();
                using (var next = store.ReserveOperation(handle, baseline, operation.Version, operation.Candidate)!)
                {
                    Assert.False(store.ValidateCurrentView(handle, baseline, next, pin));
                    Assert.True(store.ValidateCurrentView(handle, baseline, next, store.AcquireCurrentView(handle, baseline, next)!));
                }
                break;
        }
        var progress = retirement is "dispose" or "cancel" or "expiry" ? null : store.GetProgress(handle, baseline);
        if (retirement == "dispose")
        {
            Assert.Throws<ObjectDisposedException>(() => store.AcquireCurrentView(handle, baseline, operation));
            Assert.Throws<ObjectDisposedException>(() => store.ValidateCurrentView(handle, baseline, operation, pin));
        }
        else
        {
            Assert.Null(store.AcquireCurrentView(handle, baseline, operation));
            Assert.False(store.ValidateCurrentView(handle, baseline, operation, pin));
            if (progress is not null)
            {
                Assert.Equal(progress.Version, store.GetProgress(handle, baseline)!.Version);
                Assert.Empty(store.GetProgress(handle, baseline)!.ConfirmedCandidates);
            }
        }
        Assert.Equal(0, writes.Attempts);
    }

    /// <summary>Builds a guided identity and ordered candidate baseline from the captured review snapshot.</summary>
    private static TimelineFactGuidedBaseline Baseline(TimelineFactReviewSnapshot s, Guid owner)
        => new(new(owner, new(s.ProjectId, s.Source.TimelineId, s.Source.Id), s.ExpectedRevision, s.SourceFingerprint,
            s.SourceStatus, s.SourceCreatedAtUtc, s.Source.AuthorId, s.Source.EntryNumber, s.Generation!.Id,
            s.Generation.ExpectedRevision, s.Generation.ExtractionRevision!.Value, s.Generation.ResultHash!,
            s.Generation.EffectiveInputFingerprint, s.Generation.InputJson, s.Generation.SupportJson, s.Coverage),
            s.Generation.Candidates.Select(x => x.Id));

    /// <summary>Seeds accepted history and a completed generation with the requested provenance metadata.</summary>
    private static async Task<TimelineFactReviewFixture> SeedAsync(int metadata)
    {
        var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        await f.AcceptAsync("Bob owns testing.", "bob");
        await f.NewSourceAsync();
        await using var raw = f.Unguarded();
        var timeline = await raw.Set<Timeline>().SingleAsync();
        var revision = timeline.FactRevision++;
        var id = Guid.NewGuid();
        var fingerprint = TimelineFactEvidence.Fingerprint(f.Entry);
        // Insert in reverse ID order so snapshot ordering cannot depend on insertion order.
        var additions = new[] {
            new TimelineFactAddition { Id = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"), ProposalId = id,
                Claim = "Alice owns delivery.", EntityKey = "alice", EntityType = "Person", SourceQuote = "Alice owns delivery." },
            new TimelineFactAddition { Id = Guid.Parse("00000000-0000-0000-0000-000000000001"), ProposalId = id,
                Claim = "Bob owns testing.", EntityKey = "bob", EntityType = "Person", SourceQuote = "Bob owns testing." } };
        var effective = TimelineEntryClarificationEvidence.EffectiveFingerprint(f.Entry, []);
        raw.AddRange(additions);
        raw.AddRange(new TimelineFactProposal { Id = id, EntryId = f.Entry.Id, Status = "Generated",
            ExpectedRevision = revision + 1, SourceFingerprint = fingerprint },
            new TimelineFactJob { Id = id, EntryId = f.Entry.Id, Kind = "Extraction", State = "Completed",
                WorkKey = $"extraction:{f.Entry.Id:N}:{id:N}", SourceFingerprint = fingerprint, ExtractionRevision = revision,
                ExtractionResultHash = TimelineFactEvidence.ResultHash(additions.OrderBy(x => x.Id).Select(TimelineFactEvidence.CandidateEvidence).ToArray()),
                EffectiveInputFingerprint = metadata == 0 ? null : effective,
                ExtractionInputJson = metadata == 0 ? null : JsonSerializer.Serialize(new TimelineExtractionSnapshot(
                    TimelineExtractionSource.From(f.Entry), new(id, fingerprint, effective, []), null)),
                ExtractionSupportJson = metadata == 2 ? "[]" : null });
        await raw.SaveChangesAsync();
        return f;
    }

    /// <summary>Reopens the fixture database with an interceptor that disallows writes during acquisition.</summary>
    private static ProjectTimelineDbContext Guarded(TimelineFactReviewFixture f, WriteGuard writes)
        => new(new DbContextOptionsBuilder<ProjectTimelineDbContext>(
            (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>()).AddInterceptors(writes).Options);

    /// <summary>Detects and rejects both synchronous and asynchronous attempts to write during acquisition.</summary>
    private sealed class WriteGuard : SaveChangesInterceptor
    {
        /// <summary>Counts intercepted writes, including attempts rejected before persistence.</summary>
        public int Attempts { get; private set; }

        /// <summary>Rejects synchronous saves in a read-only acquisition.</summary>
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Attempts++;
            throw new InvalidOperationException("Guided acquisition must not write.");
        }

        /// <summary>Rejects asynchronous saves in a read-only acquisition.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Attempts++;
            throw new InvalidOperationException("Guided acquisition must not write.");
        }
    }

    /// <summary>Provides a manually advanced monotonic clock for deterministic retirement tests.</summary>
    private sealed class Clock : TimeProvider
    {
        private long ticks;

        /// <summary>Expresses timestamp frequency in the same ticks used by the supplied durations.</summary>
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Returns the current synthetic timestamp.</summary>
        public override long GetTimestamp() => ticks;

        /// <summary>Moves the clock forward without a real delay.</summary>
        public void Advance(TimeSpan duration) => ticks += duration.Ticks;
    }
}
