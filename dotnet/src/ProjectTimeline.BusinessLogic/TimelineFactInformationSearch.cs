using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Server-captured project and timeline scope with no source-entry cutoff.</summary>
/// <param name="ProjectId">Project containing the timeline.</param>
/// <param name="TimelineId">Timeline to search across.</param>
public sealed record TimelineFactInformationScope(Guid ProjectId, Guid TimelineId);

/// <summary>Counts and caveats that explain how much of the timeline the search can represent.</summary>
/// <param name="Entries">Total number of timeline entries.</param>
/// <param name="EntriesWithoutCompletedExtraction">Entries whose latest extraction is absent or not completed.</param>
/// <param name="PendingReviews">Pending proposals excluded from effective evidence.</param>
/// <param name="AcceptedValidFacts">Effective valid facts, including directly extracted facts.</param>
/// <param name="Truncated">Whether retrieval omitted matches or candidates because of a limit.</param>
/// <param name="Warnings">Explanations of coverage gaps and retrieval limits.</param>
public sealed record TimelineFactInformationCoverage(
    int Entries,
    int EntriesWithoutCompletedExtraction,
    int PendingReviews,
    int AcceptedValidFacts,
    bool Truncated,
    IReadOnlyList<string> Warnings);

/// <summary>A timeline-wide evidence response tied to the fact revision it was read against.</summary>
/// <param name="Facts">Ranked fact hits, or an empty list for coverage-only reads.</param>
/// <param name="Coverage">Timeline coverage and any retrieval caveats.</param>
/// <param name="Revision">Fact revision checked before returning the response.</param>
public sealed record TimelineFactInformationEvidence(
    IReadOnlyList<TimelineFactSearchHit> Facts,
    TimelineFactInformationCoverage Coverage,
    long Revision);

/// <summary>Latest valid extracted or accepted-review state across the timeline. Fact-only lexical full-text search.</summary>
public sealed partial class TimelineFactInformationSearch(ProjectTimelineDbContext db, TimelineFactInformationScope scope,
    Guid actorId, bool administrator)
{
    /// <summary>Largest permitted result count for an information search.</summary>
    public const int MaximumResults = 50;

    /// <summary>Requires bounded question text containing at least one searchable term.</summary>
    public static void ValidateQuestion(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || TimelineFactSearch.Terms(text).Length == 0)
            throw new ArgumentException("Provide searchable text of at most 300 characters.");
    }

    /// <summary>Returns lexical fact hits with coverage from the same checked timeline revision.</summary>
    public async Task<TimelineFactInformationEvidence> SearchAsync(string question, int limit = 20, CancellationToken ct = default)
    {
        var revision = await AuthorizeAsync(ct);
        ValidateQuestion(question);
        if (limit is < 1 or > MaximumResults) throw new ArgumentOutOfRangeException(nameof(limit));
        // Read one extra hit so coverage can report truncation without fetching all matches.
        var rows = await SearchQuery(TimelineFactSearch.Terms(question), limit + 1).ToListAsync(ct);
        var coverage = await CoverageAsync(rows.Count > limit, ct);
        await EnsureRevisionAsync(revision, ct);
        return new(rows.Take(limit).ToArray(), coverage, revision);
    }

    /// <summary>Coverage only: no lexical search outside the operation's counted tools.</summary>
    public async Task<TimelineFactInformationEvidence> CaptureCoverageAsync(string question, CancellationToken ct = default, bool hybrid = false)
    {
        var revision = await AuthorizeAsync(ct);
        ValidateQuestion(question);
        var coverage = await CoverageAsync(false, ct, hybrid);
        await EnsureRevisionAsync(revision, ct);
        return new([], coverage, revision);
    }

    /// <summary>Counts entries, pending proposals and effective facts, and explains search limits.</summary>
    private async Task<TimelineFactInformationCoverage> CoverageAsync(bool truncated, CancellationToken ct, bool hybrid = false)
    {
        var entries = db.TimelineEntries.AsNoTracking().Where(x => x.TimelineId == scope.TimelineId);
        // Latest extraction job, not any historical completion, determines coverage.
        var missing = await entries.CountAsync(x => db.TimelineFactJobs.Where(j => j.EntryId == x.Id && j.Kind == "Extraction")
            .OrderByDescending(j => j.CreatedAtUtc).ThenByDescending(j => j.Id).Select(j => j.State).FirstOrDefault() != "Completed", ct);
        var pending = await (from review in db.TimelineFactProposals.AsNoTracking()
            join entry in entries on review.EntryId equals entry.Id
            where review.Status == "Pending" select review.Id).CountAsync(ct);
        var warnings = new List<string>
        {
            hybrid ? "Timeline-wide latest-valid extracted or accepted-review facts only; hybrid matching is not exhaustive or contradiction detection."
                : "Timeline-wide latest-valid extracted or accepted-review facts only; lexical/entity matching is not exhaustive or contradiction detection.",
            hybrid ? "Hybrid retrieval combines up to 100 lexical and 100 compatible cosine-ranked candidates with equal-weight reciprocal rank fusion; semantic similarity is not fact proof."
                : "Matching uses PostgreSQL simple whole lexemes from any of the first 12 distinct searchable terms (at least two characters each), ranked by relevance; no stemming, typo tolerance, synonyms or accent folding.",
            "Grounded direct extraction is effective immediately. Pending reviews are excluded. Fact search is facts-only; separately verified source-entry context is not fact proof."
        };
        if (missing > 0) warnings.Add("Extraction is absent, pending or failed for some entries; explicit processing/backfill may be required.");
        if (pending > 0) warnings.Add("Pending reviews are excluded until accepted.");
        if (truncated) warnings.Add("Matching facts were truncated to the result limit.");
        return new TimelineFactInformationCoverage(await entries.CountAsync(ct), missing, pending,
            await Effective().CountAsync(ct), truncated, warnings);
    }

    /// <summary>Rechecks read access and rejects evidence captured at a different fact revision.</summary>
    public async Task EnsureRevisionAsync(long revision, CancellationToken ct = default)
    {
        if (await AuthorizeAsync(ct) != revision)
            throw new TimelineFactConflictException("Fact state changed during information search.");
    }

    /// <summary>Verifies the actor's current read access and returns the timeline fact revision.</summary>
    internal async Task<long> AuthorizeAsync(CancellationToken ct)
    {
        // Re-read persisted identity on every check: the captured flag is only an upper bound,
        // never authority to retain administrative access after demotion or deactivation.
        var actor = await db.Users.AsNoTracking().Where(x => x.Id == actorId && x.IsActive)
            .Select(x => new { Administrator = db.UserRoles.Any(r => r.Id == x.IDUserRole && r.RoleName == "Admin") })
            .SingleOrDefaultAsync(ct);
        if (actor is null
            || !await new ProjectAuthorization(db).CanReadAsync(scope.ProjectId, actorId, administrator && actor.Administrator, ct))
            throw new UnauthorizedAccessException();
        return await db.Timelines.AsNoTracking().Where(x => x.Id == scope.TimelineId && x.ProjectId == scope.ProjectId)
            .Select(x => (long?)x.FactRevision).SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
    }

    /// <summary>Pairs an effective fact with the entry used for scoping and result ordering.</summary>
    private sealed class Row
    {
        /// <summary>The effective fact that matched the query.</summary>
        public TimelineFact Fact { get; init; } = null!;

        /// <summary>The source entry supplying chronology and scope.</summary>
        public TimelineEntry Entry { get; init; } = null!;
    }

    /// <summary>Queries effective facts and their entries within the authenticated scope.</summary>
    private IQueryable<Row> Effective() =>
        from fact in TimelineFactEvidence.Effective(db, scope.TimelineId).AsNoTracking()
        join entry in db.TimelineEntries on fact.EntryId equals entry.Id
        where entry.Timeline.ProjectId == scope.ProjectId
        select new Row { Fact = fact, Entry = entry };

    /// <summary>Applies lexical rank and stable chronology and fact-ID tie-breaks before limiting hits.</summary>
    private IQueryable<TimelineFactSearchHit> SearchQuery(string[] tokens, int take) =>
        TimelineFactFullTextSearch.Rank(db, Effective(), x => x.Fact, tokens)
            .ThenByDescending(x => x.Entry.EntryNumber).ThenBy(x => x.Fact.Id).Take(take).Select(ResearchHit);

    /// <summary>Uses the same lexical ranking and tie-breaks for the counted research tool.</summary>
    private IQueryable<TimelineFactSearchHit> ResearchQuery(string[] tokens, int take) => SearchQuery(tokens, take);

    /// <summary>Shared projection of fact evidence and provenance into a search hit.</summary>
    private static readonly Expression<Func<Row, TimelineFactSearchHit>> ResearchHit = x => new(
        x.Fact.Id, x.Entry.Id, x.Entry.EntryNumber, x.Fact.Claim, x.Fact.EntityKey, x.Fact.EntityType,
        x.Fact.SourceQuote, x.Fact.SourceKind, x.Fact.SourceFingerprint, x.Fact.ClarificationEvidence,
        x.Fact.CreationReviewId, x.Fact.ExtractionJobId);

    /// <summary>Executes the lexical query for an already scoped research operation.</summary>
    internal Task<List<TimelineFactSearchHit>> ResearchSearchAsync(string query, int take, CancellationToken ct)
        => ResearchQuery(TimelineFactSearch.Terms(query), take).ToListAsync(ct);

    /// <summary>Fetches still-effective hits by ID with deterministic ordering.</summary>
    internal Task<List<TimelineFactSearchHit>> ResearchFetchAsync(Guid[] ids, CancellationToken ct)
        => Effective().Where(x => ids.Contains(x.Fact.Id)).OrderBy(x => x.Fact.Id).Select(ResearchHit).ToListAsync(ct);

    /// <summary>Reads entry context in scope after the tool resolves a previously returned effective fact.</summary>
    internal Task<TimelineEntry?> ResearchSourceAsync(Guid entryId, CancellationToken ct)
        => db.TimelineEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == entryId
            && x.TimelineId == scope.TimelineId && x.Timeline.ProjectId == scope.ProjectId, ct);
}
