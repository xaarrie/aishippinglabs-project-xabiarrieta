using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests that a review snapshot is bound to the project authorized at capture time without changing its public JSON.</summary>
public sealed class TimelineFactReviewSnapshotProjectTests
{
    /// <summary>Verifies the private project identity, public projection, exact capture limit, and absence of writes.</summary>
    [Fact]
    public async Task Genuine_capture_retains_project_without_changing_public_json_or_capture_budget()
    {
        await using var f = await SeedAsync();
        var writes = new WriteGuard();
        await using var db = Guarded(f, writes);
        var search = new TimelineFactSearch(db, f.Scope, f.Actor.Id, false);
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(db, search);
        Assert.Equal(f.Project.Id, snapshot.ProjectId);
        Assert.NotNull(snapshot.Generation);
        Assert.Single(snapshot.Generation.Candidates);
        await snapshot.RevalidateAsync(db, search);
        // Generated additions are not physical source facts. The private source-local freshness
        // fence is nevertheless serialized as an explicit empty array in this fixture.
        Assert.Empty(await db.TimelineFacts.AsNoTracking().Where(x => x.EntryId == f.Entry.Id).ToArrayAsync());
        var oldProjection = new { snapshot.Source, snapshot.Generation, snapshot.Facts, snapshot.Questions,
            snapshot.Answers, snapshot.PreviousProposal, snapshot.Coverage };
        var projection = new { snapshot.Source, snapshot.Generation, snapshot.Facts, sourceFacts = Array.Empty<object>(),
            snapshot.Questions, snapshot.Answers, snapshot.PreviousProposal, snapshot.Coverage };

        // Use the larger representation so either serializer's naming policy fits the budget.
        static int SerializedBytes<T>(T value) => Math.Max(JsonSerializer.SerializeToUtf8Bytes(value).Length,
            JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web).Length);
        var oldBytes = SerializedBytes(oldProjection);
        var bytes = SerializedBytes(projection);
        Assert.True(bytes > oldBytes);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => TimelineFactReviewSnapshot.CaptureAsync(db, search,
            options: new() { MaximumCaptureBytes = oldBytes }));
        Console.WriteLine($"capture fixture sourceFacts=0 staleProjectionBytes={oldBytes} actualProjectionBytes={bytes}");
        var bounded = await TimelineFactReviewSnapshot.CaptureAsync(db, search,
            options: new() { MaximumCaptureBytes = bytes });
        Assert.Equal(f.Project.Id, bounded.ProjectId);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => TimelineFactReviewSnapshot.CaptureAsync(db, search,
            options: new() { MaximumCaptureBytes = bytes - 1 }));
        string[] publicNames = ["Source", "SourceFingerprint", "SourceStatus", "SourceCreatedAtUtc", "ExpectedRevision",
            "Coverage", "Generation", "Candidates", "Facts", "Questions", "Answers", "PreviousProposal", "Options"];
        Assert.Equal(publicNames.Order(), JsonSerializer.SerializeToElement(snapshot).EnumerateObject().Select(x => x.Name).Order());
        Assert.False(JsonSerializer.SerializeToElement(snapshot, JsonSerializerOptions.Web).TryGetProperty("projectId", out _));
        Assert.Equal(TimelineExtractionSource.From(f.Entry), snapshot.Source);
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Equal(0, writes.Attempts);
    }

    /// <summary>Shows that authorization in the new project permits a fresh capture, not reuse of the original snapshot.</summary>
    [Fact]
    public async Task Another_permitted_search_cannot_replace_the_original_project()
    {
        await using var f = await SeedAsync();
        var destination = await AddDestinationAsync(f);
        var writes = new WriteGuard();
        await using var db = Guarded(f, writes);
        var originalSearch = new TimelineFactSearch(db, f.Scope, f.Actor.Id, false);
        var original = await TimelineFactReviewSnapshot.CaptureAsync(db, originalSearch);
        Move(f, destination.Id); // Fixture mutation is deliberately outside the measured context.
        var alternate = new TimelineFactSearch(db, new(destination.Id, f.Timeline.Id, f.Entry.Id), f.Actor.Id, false);
        Assert.Equal(original.Source, TimelineExtractionSource.From(await alternate.AuthorizePlanningAsync(default)));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => original.RevalidateAsync(db, alternate));
        Assert.Equal(f.Project.Id, original.ProjectId);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => original.RevalidateAsync(db, originalSearch));
        var recaptured = await TimelineFactReviewSnapshot.CaptureAsync(db, alternate);
        Assert.Equal(destination.Id, recaptured.ProjectId);
        Assert.Equal(original.Source, recaptured.Source);
        Assert.Equal(f.Project.Id, original.ProjectId);
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Equal(0, writes.Attempts);
    }

    /// <summary>Moves the timeline during capture and verifies that the final authorization check rejects the snapshot.</summary>
    [Fact]
    public async Task Actual_project_move_during_capture_is_rejected_by_the_capture_bracket()
    {
        await using var f = await SeedAsync();
        var destination = await AddDestinationAsync(f);
        var writes = new WriteGuard();
        var mutation = new CaptureMutation(() => Move(f, destination.Id));
        await using var db = Guarded(f, writes, mutation);
        var search = new TimelineFactSearch(db, f.Scope, f.Actor.Id, false);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => TimelineFactReviewSnapshot.CaptureAsync(db, search));
        Assert.Equal(1, mutation.Fired);
        await using var raw = f.Unguarded();
        Assert.Equal(destination.Id, (await raw.Set<Timeline>().SingleAsync()).ProjectId);
        Assert.Equal(TimelineExtractionSource.From(f.Entry),
            TimelineExtractionSource.From(await raw.Set<TimelineEntry>().SingleAsync()));
        Assert.Equal(0, writes.Attempts);
    }

    /// <summary>Seeds one completed extraction with a generated candidate, but no accepted fact.</summary>
    private static async Task<TimelineFactReviewFixture> SeedAsync()
    {
        var f = await TimelineFactReviewFixture.CreateAsync();
        await using var raw = f.Unguarded();
        var id = Guid.NewGuid();
        var addition = new TimelineFactAddition { ProposalId = id, Claim = "Alice owns delivery.", EntityKey = "alice",
            EntityType = "Person", SourceQuote = "Alice owns delivery." };
        (await raw.Set<Timeline>().SingleAsync()).FactRevision = 1;
        raw.AddRange(addition, new TimelineFactProposal { Id = id, EntryId = f.Entry.Id, Status = "Generated",
            ExpectedRevision = 1, SourceFingerprint = TimelineFactEvidence.Fingerprint(f.Entry) },
            new TimelineFactJob { Id = id, EntryId = f.Entry.Id, State = "Completed", Kind = "Extraction",
                WorkKey = $"extraction:{f.Entry.Id:N}:{id:N}", ExtractionRevision = 0,
                SourceFingerprint = TimelineFactEvidence.Fingerprint(f.Entry),
                ExtractionResultHash = TimelineFactEvidence.ResultHash([TimelineFactEvidence.CandidateEvidence(addition)]) });
        await raw.SaveChangesAsync();
        return f;
    }

    /// <summary>Creates another project owned by the same test actor.</summary>
    private static async Task<Project> AddDestinationAsync(TimelineFactReviewFixture f)
    {
        var destination = new Project { Code = "B", Name = "Other permitted project", OwnerId = f.Actor.Id };
        await using var raw = f.Unguarded();
        raw.Add(destination);
        await raw.SaveChangesAsync();
        return destination;
    }

    /// <summary>Moves the fixture timeline without changing entry content or using the guarded context.</summary>
    private static void Move(TimelineFactReviewFixture f, Guid projectId)
    {
        using var raw = f.Unguarded();
        raw.Set<Timeline>().Single().ProjectId = projectId;
        raw.SaveChanges();
    }

    /// <summary>Opens a context on the fixture store with the supplied observation interceptors.</summary>
    private static ProjectTimelineDbContext Guarded(TimelineFactReviewFixture f, params IInterceptor[] interceptors)
        => new(new DbContextOptionsBuilder<ProjectTimelineDbContext>(
            (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>()).AddInterceptors(interceptors).Options);

    /// <summary>Injects a single concurrent mutation at the first fact-hit query.</summary>
    private sealed class CaptureMutation(Action mutate) : IQueryExpressionInterceptor
    {
        /// <summary>Number of injected mutations.</summary>
        public int Fired { get; private set; }

        /// <summary>Runs the mutation once for the matching query and returns the original expression.</summary>
        public Expression QueryCompilationStarting(Expression expression, QueryExpressionEventData eventData)
        {
            if (Fired == 0 && expression.ToString().Contains("TimelineFactSearchHit", StringComparison.Ordinal))
            {
                Fired++;
                mutate();
            }
            return expression;
        }
    }

    /// <summary>Rejects save attempts from the context used to measure capture and revalidation.</summary>
    private sealed class WriteGuard : SaveChangesInterceptor
    {
        /// <summary>Number of attempted saves, including rejected ones.</summary>
        public int Attempts { get; private set; }

        /// <summary>Records and rejects a synchronous save attempt.</summary>
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Attempts++;
            throw new InvalidOperationException("Capture/revalidation must not write.");
        }

        /// <summary>Records and rejects an asynchronous save attempt.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Attempts++;
            throw new InvalidOperationException("Capture/revalidation must not write.");
        }
    }
}
