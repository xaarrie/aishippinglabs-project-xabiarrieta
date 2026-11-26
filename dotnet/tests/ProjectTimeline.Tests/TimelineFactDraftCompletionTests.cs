using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests what ordinary extraction may persist and when an entry can leave draft status.</summary>
public sealed class TimelineFactDraftCompletionTests
{
    /// <summary>Returns configurable extraction candidates or a failure, with embeddings disallowed.</summary>
    private sealed class Provider : ITimelineFactProvider
    {
        /// <summary>Identifies the offline extraction provider in the processing record.</summary>
        public string ExtractionModel => "offline";
        public IReadOnlyList<TimelineFactCandidate> Candidates = [new("Alice owns delivery", "alice", "Person", "Alice owns delivery.")];
        public bool Fail;

        /// <summary>Simulates extraction success or failure without a model call.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) =>
            Fail ? throw new InvalidOperationException("offline failure") : Task.FromResult(Candidates);

        /// <summary>Fails if the draft workflow attempts to embed a claim.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new InvalidOperationException("No embedding expected");
    }

    /// <summary>Provides one in-memory entry and its queued extraction job.</summary>
    private sealed class Fixture
    {
        private readonly DbContextOptions<ProjectTimelineDbContext> options = new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

        /// <summary>Opens a fresh tracked context over the same fixture database.</summary>
        public ProjectTimelineDbContext Db() => new(options);
        public User Actor = new() { Email = "draft@example.test", DisplayName = "Writer", PasswordHash = "test" };
        public Project Project = new() { Code = "P", Name = "Project" };
        public Timeline Timeline = new() { Code = "T", Name = "Timeline" };
        public TimelineEntry Entry = null!;

        /// <summary>Identifies the project, timeline, and entry under test.</summary>
        public TimelineFactScope Scope => new(Project.Id, Timeline.Id, Entry.Id);

        /// <summary>Creates an entry through the timeline service and returns its extraction job ID.</summary>
        public async Task<Guid> Initialize()
        {
            await using var db = Db();
            Project.OwnerId = Actor.Id;
            Timeline.ProjectId = Project.Id;
            db.AddRange(Actor, Project, Timeline);
            await db.SaveChangesAsync();
            Entry = await new TimelineService(db).AddEntryAsync(Timeline.Id, Actor.Id, "Delivery", "Alice owns delivery.", default);
            return await db.TimelineFactJobs.Select(x => x.Id).SingleAsync();
        }

        /// <summary>Matches the persisted draft to its job, proposal, and addition, and checks that it is not effective.</summary>
        public async Task AssertDraft(Guid jobId)
        {
            await using var db = Db();
            var job = await db.TimelineFactJobs.SingleAsync(x => x.Id == jobId);
            var proposal = await db.TimelineFactProposals.SingleAsync(x => x.Id == jobId);
            var addition = await db.TimelineFactAdditions.SingleAsync(x => x.ProposalId == jobId);
            var fact = await db.TimelineFacts.SingleAsync(x => x.Id == addition.Id);
            Assert.Equal("Completed", job.State);
            Assert.Equal("Generated", proposal.Status);
            Assert.Equal("Draft", fact.Status);
            Assert.True(fact.Valid);
            Assert.Equal(addition.Id, fact.AdditionId);
            Assert.Equal(jobId, fact.CreationReviewId);
            Assert.Equal(Entry.Id, fact.EntryId);
            Assert.Equal(addition.Claim, fact.Claim);
            Assert.Equal(addition.EntityKey, fact.EntityKey);
            Assert.Equal(addition.EntityType, fact.EntityType);
            Assert.Equal(addition.SourceQuote, fact.SourceQuote);
            Assert.Equal(addition.SourceKind, fact.SourceKind);
            Assert.Equal(proposal.SourceFingerprint, fact.SourceFingerprint);
            Assert.Equal(proposal.ClarificationEvidence, fact.ClarificationEvidence);
            Assert.Null(fact.ExtractionJobId);
            Assert.Null(fact.CandidateKey);
            Assert.Empty(await new TimelineFactService(db).EffectiveAsync(Scope, Actor.Id, false));
            Assert.Empty(await db.TimelineFactJobs.Where(x => x.Kind == "Embedding").ToListAsync());
        }
    }

    /// <summary>Requires a nonempty completion to create one attributable draft exposed only in pending state.</summary>
    [Fact]
    public async Task Ordinary_completion_persists_one_draft_with_generated_addition_identity()
    {
        var f = new Fixture(); var id = await f.Initialize();
        Assert.Equal("Completed", await new TimelineFactProcessing(f.Db, new Provider(), TimeProvider.System).ProcessAsync(id, "worker"));
        await f.AssertDraft(id);
        await using var db = f.Db();
        var state = await new TimelineFactApplication(db, () => throw new InvalidOperationException("No model expected"))
            .ReadAsync(f.Entry.Id, f.Actor.Id, false);
        Assert.Equal("Pending", state.LifecycleState);
        Assert.Equal("Draft", Assert.Single(state.PendingFacts!).Status);
        Assert.Empty(state.Facts);
        Assert.False(state.CanEdit); Assert.False(state.CanGenerate); Assert.False(state.CanRegenerate);
        Assert.False(state.RefreshRequired);
        Assert.All(state.Proposals, x => Assert.False(x.Ready));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => new TimelineFactService(db)
            .PrepareAsync(f.Scope, f.Actor.Id, false, f.Timeline.FactRevision, new([], [], [])));
    }

    /// <summary>Distinguishes successful empty extraction from failure and from attempts to accept the entry directly.</summary>
    [Fact]
    public async Task Only_successful_empty_completion_accepts_the_entry()
    {
        var f = new Fixture(); var id = await f.Initialize();
        await using (var before = f.Db())
        {
            var entry = await before.TimelineEntries.SingleAsync();
            Assert.Equal("Draft", entry.Status);
            entry.Status = "Accepted";
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => before.SaveChangesAsync());
        }
        var provider = new Provider { Fail = true };
        Assert.Equal("Retry", await new TimelineFactProcessing(f.Db, provider, TimeProvider.System).ProcessAsync(id, "worker"));
        await using (var failed = f.Db())
        {
            var entry = await failed.TimelineEntries.SingleAsync();
            Assert.Equal("Draft", entry.Status);
            Assert.Empty(await failed.TimelineFacts.ToListAsync());
            entry.Status = "Accepted";
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => failed.SaveChangesAsync());
        }
        var empty = new Fixture(); var emptyId = await empty.Initialize();
        Assert.Equal("Completed", await new TimelineFactProcessing(empty.Db, new Provider { Candidates = [] }, TimeProvider.System)
            .ProcessAsync(emptyId, "worker"));
        await using var db = empty.Db();
        Assert.Equal("Accepted", (await db.TimelineEntries.SingleAsync()).Status);
        Assert.Empty(await db.TimelineFacts.ToListAsync());
        var state = await new TimelineFactApplication(db, () => throw new InvalidOperationException("No model expected"))
            .ReadAsync(empty.Entry.Id, empty.Actor.Id, false);
        Assert.Equal("Empty", state.LifecycleState);
        Assert.False(state.CanEdit); Assert.False(state.CanGenerate); Assert.False(state.CanRegenerate);
        Assert.False(state.RefreshRequired);
    }

    /// <summary>Rejects inserting a draft outside the supported extraction completion path.</summary>
    [Fact]
    public async Task Arbitrary_draft_insertion_is_rejected()
    {
        var f = new Fixture(); await f.Initialize();
        await using var db = f.Db();
        db.TimelineFacts.Add(new TimelineFact { EntryId = f.Entry.Id, Claim = "Invented", EntityKey = "x", EntityType = "Person",
            SourceQuote = "Alice owns delivery.", SourceFingerprint = TimelineFactEvidence.Fingerprint(f.Entry), Status = "Draft" });
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.SaveChangesAsync());
        await using var verify = f.Db();
        Assert.Empty(await verify.TimelineFacts.ToListAsync());
    }

    /// <summary>Requires complete, correctly attributed draft rows when committing ordinary extraction.</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("claim")]
    [InlineData("identity")]
    [InlineData("support")]
    [InlineData("status")]
    [InlineData("lease")]
    [InlineData("source")]
    [InlineData("revision")]
    [InlineData("author")]
    public async Task Ordinary_completion_rejects_forged_or_incomplete_draft_sets(string attack)
    {
        var f = new Fixture(); var id = await f.Initialize();
        await using var db = f.Db();
        var job = await db.TimelineFactJobs.SingleAsync();
        job.State = "Running"; job.Model = "offline"; job.LeaseOwner = "worker";
        job.LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(5);
        job.ExtractionRevision = (await db.Timelines.SingleAsync()).FactRevision;
        await db.SaveChangesAsync();
        var snapshot = await db.ReadExtractionInputAsync(job, f.Entry);
        var span = Assert.Single(TimelineExtractionEvidence.Create(f.Entry.Title, f.Entry.Content, f.Entry.Id, snapshot.Input),
            x => x.Source == "Content");
        var proposal = new TimelineFactProposal { Id = id, EntryId = f.Entry.Id, Status = "Generated",
            SourceFingerprint = job.SourceFingerprint, ExpectedRevision = job.ExtractionRevision!.Value + 1 };
        var addition = new TimelineFactAddition { ProposalId = id, Claim = "Alice owns delivery", EntityKey = "alice",
            EntityType = "Person", SourceQuote = "Alice owns delivery.", SourceKind = "Entry" };
        proposal.Additions = [addition]; db.TimelineFactProposals.Add(proposal);
        var fact = TimelineFactDraftCompletion.Create(proposal, addition);
        db.TimelineFacts.Add(fact);
        job.ExtractionSupportJson = JsonSerializer.Serialize(new[] { new TimelineExtractionSupport(0, span.Id, [span], addition.Id) });
        job.ExtractionResultHash = TimelineFactEvidence.ResultHash([TimelineFactEvidence.CandidateEvidence(addition)]);
        job.State = "Completed"; job.LeaseOwner = null; job.LeaseExpiresAtUtc = null;
        switch (attack)
        {
            case "missing": db.Entry(fact).State = EntityState.Detached; break;
            case "extra": db.TimelineFacts.Add(new TimelineFact { EntryId = f.Entry.Id }); break;
            case "claim": fact.Claim = "Forged"; break;
            case "identity": fact.AdditionId = Guid.NewGuid(); break;
            case "support": job.ExtractionSupportJson = JsonSerializer.Serialize(new[] { new TimelineExtractionSupport(0, span.Id, [span], Guid.NewGuid()) }); break;
            case "status": fact.Status = "Accepted"; break;
        }
        if (attack is "lease" or "source" or "revision" or "author")
        {
            await using var concurrent = f.Db();
            if (attack == "lease") (await concurrent.TimelineFactJobs.SingleAsync(x => x.Id == id)).LeaseOwner = "other";
            if (attack == "source") (await concurrent.TimelineEntries.SingleAsync(x => x.Id == f.Entry.Id)).Content = "Changed";
            if (attack == "author") (await concurrent.Users.SingleAsync()).IsActive = false;
            if (attack == "revision") await new TimelineService(concurrent).AddEntryAsync(f.Timeline.Id, f.Actor.Id, "Later", "Later", default);
            else await concurrent.SaveChangesAsync();
        }
        if (attack == "valid")
        {
            await db.SaveChangesAsync();
            await f.AssertDraft(id);
            return;
        }
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.SaveChangesAsync());
        await using var verify = f.Db();
        Assert.NotEqual("Completed", (await verify.TimelineFactJobs.SingleAsync(x => x.Id == id)).State);
        Assert.Equal("Draft", (await verify.TimelineEntries.SingleAsync(x => x.Id == f.Entry.Id)).Status);
        Assert.Empty(await verify.TimelineFactProposals.ToListAsync());
        Assert.Empty(await verify.TimelineFactAdditions.ToListAsync());
        Assert.Empty(await verify.TimelineFacts.ToListAsync());
    }

    /// <summary>Requires a supported completion to retain its bound evidence with the resulting draft.</summary>
    [Fact]
    public async Task Supported_completion_persists_draft_and_retains_bound_support()
    {
        var f = new Fixture(); var predecessorId = await f.Initialize();
        Guid successor;
        await using (var db = f.Db())
        {
            var job = await db.TimelineFactJobs.SingleAsync();
            job.State = "Running"; job.Model = "offline"; job.LeaseOwner = "worker";
            job.LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(5);
            job.ExtractionRevision = (await db.Timelines.SingleAsync()).FactRevision;
            await db.SaveChangesAsync();
            var snapshot = await db.ReadExtractionInputAsync(job, f.Entry);
            var ids = TimelineExtractionEvidence.Create(f.Entry.Title, f.Entry.Content, f.Entry.Id, snapshot.Input)
                .Where(x => x.Source == "Content").Select(x => x.Id).ToArray();
            var findings = new[] { new TimelineExtractionFinding(0, "Alice owns delivery", "alice", "Person", "ignored", true, 1, [], ids),
                new TimelineExtractionFinding(1, "Unsupported", "other", "Person", "ignored", false, 0, ["Unsupported"], []) };
            var feedback = new TimelineExtractionFeedback(1, job.Id, f.Entry.Id, job.SourceFingerprint,
                job.EffectiveInputFingerprint!, "Rejected", findings, []);
            await db.StageExtractionFeedbackForLeaseAsync(job.Id, "worker", job.Version, feedback);
            await db.SaveChangesAsync();
            successor = await new TimelineFactService(db).ContinueSupportedAsync(f.Scope, f.Actor.Id, false, predecessorId);
        }
        await f.AssertDraft(successor);
        await using var verify = f.Db();
        var completed = await verify.TimelineFactJobs.SingleAsync(x => x.Id == successor);
        var support = Assert.Single(JsonSerializer.Deserialize<TimelineExtractionSupport[]>(completed.ExtractionSupportJson!)!);
        Assert.Equal((await verify.TimelineFactAdditions.SingleAsync()).Id, support.AdditionId);
        Assert.Contains($":{successor:N}:", support.PrimarySpanId);
    }
}
