using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests extraction and embedding jobs, lease and retry boundaries, and explicit backfill with an in-memory store.</summary>
public sealed class TimelineFactProcessingTests
{
    /// <summary>Lets tests advance retry and lease deadlines without waiting in real time.</summary>
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Value = DateTimeOffset.UtcNow;

        /// <summary>Returns the time currently selected by the test.</summary>
        public override DateTimeOffset GetUtcNow() => Value;
    }

    /// <summary>Supplies staged claims, vectors, or errors and records which processing calls reached the provider.</summary>
    private sealed class FakeProvider : ITimelineFactProvider
    {
        /// <summary>Model label used for extraction jobs in this fixture.</summary>
        public string ExtractionModel => "fake-model";
        public int Extractions, Embeddings;
        public Action? DuringExtraction;
        public Exception? Error;
        public IReadOnlyList<TimelineFactCandidate> Claims = [new("Alice owns delivery", "alice", "Person", "Alice owns delivery.")];
        public float[] Vector = Enumerable.Repeat(0.1f, 1536).ToArray();

        /// <summary>Records extraction, runs the optional in-flight hook, and returns candidates or throws the configured error.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            Extractions++;
            DuringExtraction?.Invoke();
            if (Error is not null) throw Error;
            return Task.FromResult(Claims);
        }

        /// <summary>Records one embedding request and returns the configured vector or error.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct)
        {
            Embeddings++;
            if (Error is not null) throw Error;
            return Task.FromResult(Vector);
        }
    }

    /// <summary>Owns the store, scripted provider, and clock shared by the fixture's workers.</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DbContextOptions<ProjectTimelineDbContext> options = new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

        /// <summary>Primary context for fixture setup and verification.</summary>
        public ProjectTimelineDbContext Db { get; }

        /// <summary>Creates a separate context over the same store for worker and race scenarios.</summary>
        public ProjectTimelineDbContext NewContext() => new(options);
        public readonly Clock Clock = new();
        public readonly FakeProvider Provider = new();

        /// <summary>Creates a worker using the fixture's context factory, provider, and clock.</summary>
        public TimelineFactProcessing Worker => new(NewContext, Provider, Clock);
        public readonly User Actor = new() { Email = "worker@example.test", DisplayName = "Author", PasswordHash = "test" };
        public readonly Project Project = new() { Code = "P", Name = "Project" };
        public readonly Timeline Timeline = new() { Code = "T", Name = "Timeline" };
        public TimelineEntry Entry = null!;

        /// <summary>Identifies the seeded entry and its enclosing timeline and project.</summary>
        public TimelineFactScope Scope => new(Project.Id, Timeline.Id, Entry.Id);

        /// <summary>Opens the primary context for a new isolated fixture.</summary>
        public Fixture() => Db = NewContext();

        /// <summary>Seeds the owner and timeline, then adds an entry normally and returns its queued extraction job ID.</summary>
        public async Task<Guid> InitializeAsync()
        {
            Project.OwnerId = Actor.Id;
            Timeline.ProjectId = Project.Id;
            Db.AddRange(Actor, Project, Timeline);
            await Db.SaveChangesAsync();
            Entry = await new TimelineService(Db).AddEntryAsync(Timeline.Id, Actor.Id, "Title", "Alice owns delivery.", default);
            return await Db.TimelineFactJobs.Select(x => x.Id).SingleAsync();
        }

        /// <summary>Prepares and accepts the provider candidates through the legacy proposal path.</summary>
        public async Task<TimelineFactProposal> AcceptLegacyAsync()
        {
            await using var db = NewContext();
            var service = new TimelineFactService(db);
            var proposal = await service.PrepareAsync(Scope, Actor.Id, false,
                await db.Timelines.Select(x => x.FactRevision).SingleAsync(), new(Provider.Claims, [], []));
            return await service.AcceptAsync(Scope, proposal.Id, Actor.Id, false);
        }

        /// <summary>Verifies that a generated draft shares its addition's identity and evidence but is not yet effective.</summary>
        public async Task AssertGeneratedDraftAsync()
        {
            var addition = await Db.TimelineFactAdditions.AsNoTracking().SingleAsync();
            var fact = await Db.TimelineFacts.AsNoTracking().SingleAsync();
            Assert.Equal("Draft", fact.Status); Assert.Equal(addition.Id, fact.Id); Assert.Equal(addition.Id, fact.AdditionId);
            Assert.Equal(addition.ProposalId, fact.CreationReviewId); Assert.Equal(addition.Claim, fact.Claim);
            Assert.Equal(addition.SourceQuote, fact.SourceQuote);
            Assert.Empty(await new TimelineFactService(Db).EffectiveAsync(Scope, Actor.Id, false));
        }

        /// <summary>Disposes the primary context owned by the fixture.</summary>
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    /// <summary>Checks that extraction creates a pending draft and repeated job execution does not duplicate candidates or request embeddings.</summary>
    [Fact]
    public async Task Extraction_is_pending_and_replay_never_duplicates_candidates_or_embeddings()
    {
        await using var f = new Fixture(); var id = await f.InitializeAsync();
        Assert.Equal("Completed", await f.Worker.ProcessAsync(id, "one"));
        Assert.Equal("Generated", (await f.Db.TimelineFactProposals.SingleAsync()).Status);
        Assert.Single(await f.Db.TimelineFactAdditions.ToListAsync());
        Assert.Empty(await new TimelineFactService(f.Db).EffectiveAsync(f.Scope, f.Actor.Id, false));
        Assert.Empty(await f.Db.TimelineFactJobs.Where(x => x.Kind == "Embedding").ToListAsync());
        Assert.Equal(0, f.Provider.Embeddings);
        for (var i = 0; i < 3; i++) Assert.Equal("Completed", await f.Worker.ProcessAsync(id, "restarted"));
        Assert.Equal(1, f.Provider.Extractions);
        Assert.Single(await f.Db.TimelineFactProposals.ToListAsync());
        await f.AssertGeneratedDraftAsync();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.AcceptLegacyAsync());
    }

    /// <summary>Checks that legacy acceptance still queues a job whose completion records embedding provenance without changing the source.</summary>
    [Fact]
    public async Task Legacy_unconverted_proposal_acceptance_can_still_enqueue_and_process_embedding()
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        await f.AcceptLegacyAsync();
        await using var acceptance = f.NewContext();
        var embedId = await acceptance.TimelineFactJobs.Where(x => x.Kind == "Embedding").Select(x => x.Id).SingleAsync();
        Assert.Equal("Completed", await f.Worker.ProcessAsync(embedId, "embedder"));
        var fact = await acceptance.TimelineFacts.AsNoTracking().SingleAsync();
        Assert.NotNull(fact.EmbeddedAtUtc); Assert.Equal("text-embedding-3-small", fact.EmbeddingModel);
        Assert.Equal(1, f.Provider.Embeddings);
        Assert.Equal("Alice owns delivery.", (await acceptance.TimelineEntries.AsNoTracking().SingleAsync()).Content);
    }

    /// <summary>Checks the safe stored error and backoff, then advances the clock and verifies successful recovery.</summary>
    [Fact]
    public async Task Retry_retains_error_backoff_and_recovers_with_pending_candidates()
    {
        await using var f = new Fixture(); var id = await f.InitializeAsync();
        f.Provider.Error = new Exception("PRIVATE provider payload");
        Assert.Equal("Retry", await f.Worker.ProcessAsync(id, "worker"));
        var failed = await f.Db.TimelineFactJobs.AsNoTracking().SingleAsync();
        Assert.Equal("Unavailable", failed.LastErrorCode); Assert.Equal(1, failed.Attempts);
        Assert.Equal("NotDue", await f.Worker.ProcessAsync(id, "worker"));
        Assert.Empty(await f.Db.TimelineFactProposals.ToListAsync());
        f.Clock.Value = f.Clock.Value.AddHours(1); f.Provider.Error = null;
        Assert.Equal("Completed", await f.Worker.ProcessAsync(id, "worker"));
        await f.AssertGeneratedDraftAsync();
    }

    /// <summary>Expires the lease during extraction and verifies that only a worker with a newly claimed lease can persist the draft.</summary>
    [Fact]
    public async Task Expired_lease_discards_remote_result_and_can_be_reclaimed_after_crash()
    {
        await using var f = new Fixture(); var id = await f.InitializeAsync();
        f.Provider.DuringExtraction = () => f.Clock.Value = f.Clock.Value.AddMinutes(4);
        Assert.Equal("LostLease", await f.Worker.ProcessAsync(id, "old"));
        Assert.Empty(await f.Db.TimelineFactProposals.ToListAsync());
        Assert.Empty(await f.Db.TimelineFacts.ToListAsync());
        f.Provider.DuringExtraction = null;
        Assert.Equal("Completed", await f.Worker.ProcessAsync(id, "new"));
        await f.AssertGeneratedDraftAsync();
    }

    /// <summary>Changes the lease owner in another context during extraction and checks that the stale worker commits nothing.</summary>
    [Fact]
    public async Task Changed_durable_version_prevents_old_owner_from_committing_result()
    {
        await using var f = new Fixture(); var id = await f.InitializeAsync();
        f.Provider.DuringExtraction = () =>
        {
            using var competing = f.NewContext();
            var job = competing.TimelineFactJobs.Single(x => x.Id == id);
            job.LeaseOwner = "recovered-owner";
            competing.SaveChanges(); // Guards generate a new concurrency version.
        };
        Assert.Equal("LostLease", await f.Worker.ProcessAsync(id, "original-owner"));
        Assert.Empty(await f.Db.TimelineFactProposals.ToListAsync());
        Assert.Empty(await f.Db.TimelineFacts.ToListAsync());
        f.Provider.DuringExtraction = null; f.Clock.Value = f.Clock.Value.AddMinutes(4);
        Assert.Equal("Completed", await f.Worker.ProcessAsync(id, "recovery"));
        await f.AssertGeneratedDraftAsync();
    }

    /// <summary>Checks that an active worker lease excludes competitors and that repeated provider failures stop after eight attempts.</summary>
    [Fact]
    public async Task Active_lease_excludes_second_worker_and_retry_budget_is_bounded()
    {
        await using var f = new Fixture(); var id = await f.InitializeAsync();
        // Probe the second worker while the first still holds the lease.
        f.Provider.DuringExtraction = () => Assert.Equal("NotDue", f.Worker.ProcessAsync(id, "second").GetAwaiter().GetResult());
        f.Provider.Error = new TimelineFactProviderException("RateLimited");
        for (var attempt = 1; attempt <= 8; attempt++)
        {
            Assert.Equal(attempt == 8 ? "Failed" : "Retry", await f.Worker.ProcessAsync(id, "worker"));
            f.Clock.Value = f.Clock.Value.AddHours(2);
        }
        Assert.Equal("Failed", await f.Worker.ProcessAsync(id, "restart"));
        Assert.Equal(8, f.Provider.Extractions);
        Assert.Empty(await f.Db.TimelineFactProposals.ToListAsync());
    }

    /// <summary>Accepts a correction before processing the old fact's job and checks that embedding is skipped without losing review lineage.</summary>
    [Fact]
    public async Task Invalidation_before_embedding_skips_provider_and_keeps_accepted_provenance()
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        var accepted = await f.AcceptLegacyAsync();
        await using var db = f.NewContext();
        var fact = await db.TimelineFacts.SingleAsync();
        var embedId = await db.TimelineFactJobs.Where(x => x.Kind == "Embedding").Select(x => x.Id).SingleAsync();
        var correction = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id,
            EntryNumber = f.Entry.EntryNumber + 1, Title = f.Entry.Title, Content = f.Entry.Content };
        db.Add(correction); await db.SaveChangesAsync();
        var correctionScope = f.Scope with { EntryId = correction.Id };
        var revision = await db.Timelines.Select(x => x.FactRevision).SingleAsync();
        var retraction = await new TimelineFactService(db).PrepareAsync(correctionScope, f.Actor.Id, false, revision,
            new([new("Bob owns delivery.", "bob", "Person", "Bob owns delivery.", "Clarification")],
                [new(fact.Id, "Owner corrected", 0)], [new("Who owns delivery now?", "Bob owns delivery.")]));
        await new TimelineFactService(db).AcceptAsync(correctionScope, retraction.Id, f.Actor.Id, false);
        Assert.Equal("Skipped", await f.Worker.ProcessAsync(embedId, "embedder"));
        Assert.Equal(0, f.Provider.Embeddings);
        var original = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == fact.Id);
        var replacement = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.CreationReviewId == retraction.Id);
        Assert.Null(original.EmbeddedAtUtc);
        Assert.Null(original.ExtractionJobId);
        Assert.Equal(accepted.Id, original.CreationReviewId);
        Assert.Equal(replacement.Id, original.InvalidatedByFactId);
        Assert.Equal(retraction.Id, original.InvalidationReviewId);
        Assert.Equal(f.Entry.Id, original.EntryId); Assert.Equal(correction.Id, replacement.EntryId);
        Assert.Equal("Clarification", replacement.SourceKind); Assert.Contains("Bob owns delivery.", replacement.ClarificationEvidence);
        Assert.True(replacement.Valid);
    }

    /// <summary>Cancels during provider execution and checks that the job can retry without a proposal or source loss.</summary>
    [Fact]
    public async Task Cancellation_releases_work_for_retry_without_losing_source()
    {
        await using var f = new Fixture(); var id = await f.InitializeAsync();
        using var cts = new CancellationTokenSource();
        f.Provider.DuringExtraction = cts.Cancel;
        Assert.Equal("Cancelled", await f.Worker.ProcessAsync(id, "worker", cts.Token));
        Assert.Equal("Retry", (await f.Db.TimelineFactJobs.AsNoTracking().SingleAsync()).State);
        Assert.Empty(await f.Db.TimelineFactProposals.ToListAsync());
        Assert.Single(await f.Db.TimelineEntries.ToListAsync());
    }

    /// <summary>Checks that an unsupported quote retries, whereas a subsequent empty extraction completes without effective facts.</summary>
    [Fact]
    public async Task Unsupported_evidence_retries_and_empty_extraction_completes_without_active_facts()
    {
        await using var f = new Fixture(); var id = await f.InitializeAsync();
        f.Provider.Claims = [new("Invented", "alice", "Person", "Not in source")];
        Assert.Equal("Retry", await f.Worker.ProcessAsync(id, "worker"));
        Assert.Equal("InvalidResponse", (await f.Db.TimelineFactJobs.AsNoTracking().SingleAsync()).LastErrorCode);
        f.Clock.Value = f.Clock.Value.AddHours(1); f.Provider.Claims = [];
        Assert.Equal("Completed", await f.Worker.ProcessAsync(id, "worker"));
        Assert.Empty(await f.Db.TimelineFacts.ToListAsync()); Assert.Equal("Generated", (await f.Db.TimelineFactProposals.SingleAsync()).Status);
        Assert.Empty(await f.Db.TimelineFactAdditions.ToListAsync());
    }

    /// <summary>Places a valid candidate before an invalid one and checks that neither persists and only a safe diagnostic is reported.</summary>
    [Theory]
    [InlineData("quote", "UnsupportedQuote")]
    [InlineData("key", "CandidateShape")]
    [InlineData("origin", "CandidateShape")]
    [InlineData("duplicate", "DuplicateCandidate")]
    public async Task Invalid_batches_emit_only_safe_diagnostics_and_never_commit_a_valid_prefix(string variant, string diagnostic)
    {
        await using var f = new Fixture(); var id = await f.InitializeAsync();
        var valid = f.Provider.Claims[0];
        var invalid = variant switch
        {
            "quote" => valid with { SourceQuote = "PRIVATE unsupported quote" },
            "key" => valid with { EntityKey = new string('x', 301) },
            "origin" => valid with { SourceKind = "Clarification" },
            _ => valid
        };
        f.Provider.Claims = [valid, invalid];
        var diagnostics = new List<string>();
        var worker = new TimelineFactProcessing(f.NewContext, f.Provider, f.Clock, diagnostics.Add);
        Assert.Equal("Retry", await worker.ProcessAsync(id, "worker"));
        Assert.Equal(diagnostic, Assert.Single(diagnostics));
        Assert.Empty(await f.Db.TimelineFacts.ToListAsync());
        Assert.Empty(await f.Db.TimelineFactProposals.ToListAsync());
        Assert.Empty(await f.Db.TimelineFactJobs.Where(x => x.Kind == "Embedding").ToListAsync());
        var job = await f.Db.TimelineFactJobs.AsNoTracking().SingleAsync();
        Assert.Equal("InvalidResponse", job.LastErrorCode);
        Assert.Null(job.ExtractionResultHash);
    }

    /// <summary>Checks that zero, wrong-sized, NaN, and infinite vectors leave the embedding job retryable and the fact unembedded.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Invalid_embedding_retains_retry_state(int variant)
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        await f.AcceptLegacyAsync();
        await using var db = f.NewContext();
        var embedId = await db.TimelineFactJobs.Where(x => x.Kind == "Embedding").Select(x => x.Id).SingleAsync();
        f.Provider.Vector = variant switch
        {
            0 => new float[1536], 1 => new float[12],
            2 => Enumerable.Repeat(float.NaN, 1536).ToArray(),
            _ => Enumerable.Repeat(float.PositiveInfinity, 1536).ToArray()
        };
        Assert.Equal("Retry", await f.Worker.ProcessAsync(embedId, "embed"));
        Assert.Equal("InvalidResponse", (await db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id == embedId)).LastErrorCode);
        Assert.Null((await db.TimelineFacts.AsNoTracking().SingleAsync()).EmbeddedAtUtc);
    }

    /// <summary>Checks backfill access and the use of entry-number cursors to enqueue missing work once.</summary>
    [Fact]
    public async Task Backfill_is_explicit_bounded_authorized_resumable_and_idempotent()
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        var legacy = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 2, Title = "Legacy", Content = "Alice owns delivery." };
        f.Db.Add(legacy); await f.Db.SaveChangesAsync();
        Assert.Single(await f.Db.TimelineFactJobs.ToListAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Worker.EnqueueAsync(f.Project.Id, f.Timeline.Id, Guid.NewGuid(), false, 0, 2, 1));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Worker.EnqueueAsync(f.Project.Id, Guid.NewGuid(), f.Actor.Id, false, 0, 2, 1));
        var page = await f.Worker.EnqueueAsync(f.Project.Id, f.Timeline.Id, f.Actor.Id, false, 0, 2, 1);
        Assert.Equal(1, page.LastEntryNumber); Assert.Equal(0, page.Enqueued);
        page = await f.Worker.EnqueueAsync(f.Project.Id, f.Timeline.Id, f.Actor.Id, false, page.LastEntryNumber, 2, 1);
        Assert.Equal(2, page.LastEntryNumber); Assert.Equal(1, page.Enqueued);
        Assert.Equal(0, (await f.Worker.EnqueueAsync(f.Project.Id, f.Timeline.Id, f.Actor.Id, false, 0, 2, 100)).Enqueued);
        Assert.Equal(2, await f.Db.TimelineFactJobs.CountAsync());
    }

    /// <summary>Checks that adding an entry creates source-bound extraction work and that editing it supersedes that pending job.</summary>
    [Fact]
    public async Task Saving_entry_persists_work_and_pending_edits_supersede_it()
    {
        await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var actor = new User { Email = "processing@example.test", DisplayName = "Author", PasswordHash = "test" };
        var project = new Project { OwnerId = actor.Id, Code = "P", Name = "Project" };
        var timeline = new Timeline { ProjectId = project.Id, Code = "T", Name = "Timeline" };
        db.AddRange(actor, project, timeline); await db.SaveChangesAsync();
        Assert.Empty(await db.TimelineFactJobs.ToListAsync()); // No implicit scan of existing entries.
        var entry = await new TimelineService(db).AddEntryAsync(timeline.Id, actor.Id, "Title", "Alice owns delivery.", default);
        var job = Assert.Single(await db.TimelineFactJobs.ToListAsync());
        Assert.Equal(entry.Id, job.EntryId);
        Assert.Equal(TimelineFactEvidence.Fingerprint(entry), job.SourceFingerprint);
        Assert.Equal("Extraction", job.Kind);
        Assert.Empty(await db.TimelineFacts.ToListAsync());
        entry.Content = "Replacement";
        await db.SaveChangesAsync();
        Assert.Equal("Superseded", job.State);
        Assert.Empty(await db.TimelineFacts.ToListAsync());
    }
}
