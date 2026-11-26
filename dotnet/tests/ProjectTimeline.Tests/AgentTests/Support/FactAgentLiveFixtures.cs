using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests.AgentTests.Support;

/// <summary>Pairs a synthetic source with baseline outputs and semantic anchors for the extraction oracle.</summary>
/// <param name="Id">Stable case identifier.</param>
/// <param name="Source">Title and content sent to the extractor.</param>
/// <param name="Canonical">Baseline candidates used to exercise the oracle offline.</param>
/// <param name="RequiredClaims">Groups of patterns that must occur together in a claim.</param>
/// <param name="Forbidden">Patterns for unsupported details.</param>
internal sealed record ExtractionLiveCase(string Id, TimelineFactExtraction Source,
    TimelineFactCandidate[] Canonical, string[][] RequiredClaims, string[] Forbidden);

/// <summary>Supplies synthetic extraction and verification cases and creates isolated live clients on demand.</summary>
internal static class FactAgentLiveFixtures
{
    /// <summary>Creates a client inside a gated test body so discovery never resolves credentials or opens a client.</summary>
    public static CustomOpenAIClient CreateClient()
    {
        var key = LiveModelCredentials.ResolveForLiveExecution(Environment.GetEnvironmentVariable(LiveModelGate.Variable));
        return new CustomOpenAIClient(key, isolateHarnessFacilities: true);
    }

    /// <summary>Returns the source and expected meaning for a known extraction case.</summary>
    public static ExtractionLiveCase Extraction(string id) => id switch
    {
        "multi-claim" => new(id, new("Atlas vehicle register",
            "In project Atlas, car C-7 is red. In project Atlas, Nora owns car C-7."),
            [Candidate("In project Atlas, car C-7 is red."), Candidate("In project Atlas, Nora owns car C-7.")],
            [["Atlas", "C-7", "red"], ["Atlas", "Nora", "C-7", "own"]], ["blue", "Liam"]),
        "quantities-units" => new(id, new("Atlas equipment",
            "In project Atlas, tank R-2 holds 24 liters of coolant. In project Atlas, pump P-9 delivers 3 liters per minute."),
            [Candidate("In project Atlas, tank R-2 holds 24 liters of coolant."), Candidate("In project Atlas, pump P-9 delivers 3 liters per minute.")],
            [["Atlas", "R-2", "24", "lit(?:er|re)s?", "coolant"], ["Atlas", "P-9", "3", "lit(?:er|re)s?", "(?:per|/) ?min"]],
            ["gallons", "kilograms", "240", "30"]),
        "date-condition-negation" => new(id, new("Atlas shipment",
            "In project Atlas, shipment S-4 is planned for 12 March 2027 only if Nora approves it. Nora has not approved shipment S-4 in project Atlas."),
            [Candidate("In project Atlas, shipment S-4 is planned for 12 March 2027 only if Nora approves it."),
             Candidate("Nora has not approved shipment S-4 in project Atlas.")],
            [["Atlas", "S-4", "(?:12 March 2027|March 12,? 2027|2027-03-12)", "(?:plan|schedul|propos)", "(?:if|condition|contingent)", "Nora"],
             ["Atlas", "S-4", "Nora", "(?:not|no approval|unapproved|hasn't)", "approv"]],
            ["2026", "has been delivered", "was delivered", "Nora approved"]),
        "ambiguity-duplicate" => new(id, new("Atlas status",
            "In project Atlas, valve V-8 may be leaking; inspection has not confirmed a leak. In project Atlas, valve V-8 may be leaking."),
            [Candidate("In project Atlas, valve V-8 may be leaking."), Candidate("In project Atlas, inspection has not confirmed a leak in valve V-8.")],
            [["Atlas", "V-8", "(?:may|might|possib|suspect)", "leak"], ["Atlas", "V-8", "(?:not|unconfirmed|no confirmation)", "(?:leak|confirm)"]],
            ["confirmed to be leaking", "definitely", "repaired", "Nora"]),
        "empty" => new(id, new("", ""), [], [], []),
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    /// <summary>Creates a synthetic candidate that quotes its claim, using the supplied entity metadata.</summary>
    public static TimelineFactCandidate Candidate(string claim, string key = "atlas", string type = "Equipment") =>
        new(claim, key, type, claim);

    public static readonly TimelineFactExtraction VerificationSource = new("Atlas order",
        "In project Atlas, Nora ordered 24 sensors on 12 March 2027. In project Atlas, Liam did not approve shipment S-4.");

    /// <summary>Creates a fresh pair of candidates grounded in the verification source.</summary>
    public static TimelineFactCandidate[] SupportedBatch() =>
    [
        Candidate("In project Atlas, Nora ordered 24 sensors on 12 March 2027.", "nora", "Person"),
        Candidate("In project Atlas, Liam did not approve shipment S-4.", "liam", "Person")
    ];
}

/// <summary>Only synthetic InMemory state. Seeding never invokes extraction, verification or embedding models.</summary>
internal sealed class FactAgentLiveDatabase : IAsyncDisposable
{
    private readonly DbContextOptions<ProjectTimelineDbContext> options = new DbContextOptionsBuilder<ProjectTimelineDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    /// <summary>Gets the context used by tests to seed and inspect the isolated store.</summary>
    public ProjectTimelineDbContext Db { get; }

    /// <summary>Gets the synthetic author and project owner used for scoped operations.</summary>
    public User Actor { get; } = new() { Email = "live-fixture@example.test", DisplayName = "Synthetic author", PasswordHash = "synthetic" };

    /// <summary>Gets the project containing both the main and control timelines.</summary>
    public Project Project { get; } = new() { Code = "Atlas", Name = "Synthetic Atlas" };

    /// <summary>Gets the selected timeline for default entry and fact setup.</summary>
    public Timeline Timeline { get; } = new() { Code = "main", Name = "Main" };

    /// <summary>Gets the sibling timeline used to seed out-of-scope evidence.</summary>
    public Timeline ForeignTimeline { get; } = new() { Code = "foreign", Name = "Foreign scope" };

    /// <summary>Opens the test context over a fresh in-memory store.</summary>
    private FactAgentLiveDatabase() => Db = new(options);

    /// <summary>Persists the owner, project, and control timelines before returning the isolated fixture.</summary>
    public static async Task<FactAgentLiveDatabase> CreateAsync()
    {
        var f = new FactAgentLiveDatabase();
        f.Project.OwnerId = f.Actor.Id;
        f.Timeline.ProjectId = f.ForeignTimeline.ProjectId = f.Project.Id;
        f.Db.AddRange(f.Actor, f.Project, f.Timeline, f.ForeignTimeline);
        await f.Db.SaveChangesAsync();
        return f;
    }

    /// <summary>Binds a fact operation to the entry's timeline and fixture project.</summary>
    public TimelineFactScope Scope(TimelineEntry entry) => new(Project.Id, entry.TimelineId, entry.Id);

    /// <summary>Appends a raw entry with a timeline-local sequence and no accepted evidence.</summary>
    public async Task<TimelineEntry> EntryAsync(string content, Timeline? timeline = null)
    {
        timeline ??= Timeline;
        var entry = new TimelineEntry
        {
            TimelineId = timeline.Id,
            AuthorId = Actor.Id,
            Title = "Atlas delivery",
            Content = content,
            EntryNumber = await Db.TimelineEntries.CountAsync(x => x.TimelineId == timeline.Id) + 1
        };
        Db.Add(entry);
        await Db.SaveChangesAsync();
        return entry;
    }

    /// <summary>Creates accepted evidence through the real prepare-and-accept service with a synthetic candidate.</summary>
    public async Task<TimelineFact> AcceptAsync(string claim, Timeline? timeline = null)
    {
        var entry = await EntryAsync(claim, timeline);
        var revision = await Db.Timelines.Where(x => x.Id == entry.TimelineId).Select(x => x.FactRevision).SingleAsync();
        var service = new TimelineFactService(Db);
        var proposal = await service.PrepareAsync(Scope(entry), Actor.Id, false, revision,
            new([FactAgentLiveFixtures.Candidate(claim, "atlas-delivery", "Responsibility")], [], []));
        await service.AcceptAsync(Scope(entry), proposal.Id, Actor.Id, false);
        return await Db.TimelineFacts.SingleAsync(x => x.CreationReviewId == proposal.Id);
    }

    /// <summary>Seeds a generated proposal through the worker and checks that its drafts remain unembedded.</summary>
    public async Task GenerateAsync(TimelineEntry entry, params TimelineFactCandidate[] candidates)
    {
        var worker = new TimelineFactProcessing(() => new(options), new SeedProvider(candidates));
        var id = await worker.RequestGenerationAsync(Scope(entry), Actor.Id, false);
        Assert.Equal("Completed", await worker.ProcessAsync(id, "synthetic-live-test-seed"));
        await Db.Entry(Timeline).ReloadAsync();

        // Query persisted state rather than inferring proposal and draft status from the worker's return value.
        var proposal = await Db.TimelineFactProposals.AsNoTracking().Include(x => x.Additions).SingleAsync(x => x.Id == id);
        Assert.Equal("Generated", proposal.Status);
        var drafts = await Db.TimelineFacts.AsNoTracking().Where(x => x.EntryId == entry.Id).ToArrayAsync();
        Assert.Equal(proposal.Additions.Count, drafts.Length);
        Assert.Equal(proposal.Additions.Select(x => x.Id).Order(), drafts.Select(x => x.AdditionId!.Value).Order());
        foreach (var draft in drafts)
        {
            var addition = Assert.Single(proposal.Additions, x => x.Id == draft.AdditionId);
            Assert.Equal("Draft", draft.Status);
            Assert.Equal(id, draft.CreationReviewId);
            Assert.Null(draft.ExtractionJobId);
            Assert.Null(draft.CandidateKey);
            Assert.Equal(addition.Id, draft.Id);
            Assert.Equal(addition.Claim, draft.Claim);
            Assert.Equal(addition.SourceKind, draft.SourceKind);
            Assert.Equal(addition.SourceQuote, draft.SourceQuote);
            Assert.Null(draft.Embedding);
            Assert.Null(draft.EmbeddedAtUtc);
        }
        Assert.Empty(await Db.TimelineFactJobs.Where(x => x.EntryId == entry.Id && x.Kind == "Embedding").ToArrayAsync());
    }

    /// <summary>Substitutes fixed drafts for model output and rejects unexpected embedding work.</summary>
    /// <param name="candidates">Prepared candidates the worker will persist as drafts.</param>
    private sealed class SeedProvider(TimelineFactCandidate[] candidates) : ITimelineFactProvider
    {
        /// <summary>Gets the marker recorded for synthetic generation.</summary>
        public string ExtractionModel => "synthetic-seed-no-model";

        /// <summary>Returns the prepared drafts without invoking a provider.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TimelineFactCandidate>>(candidates);

        /// <summary>Fails immediately if seeding attempts to embed unaccepted drafts.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) =>
            throw new InvalidOperationException("Generated candidates must not request embeddings.");
    }

    /// <summary>Releases the fixture's context.</summary>
    public ValueTask DisposeAsync() => Db.DisposeAsync();
}
