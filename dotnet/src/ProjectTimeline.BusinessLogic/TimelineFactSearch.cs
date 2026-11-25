using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Fact text, chronology and provenance returned by a bounded search or evidence lookup.</summary>
/// <param name="Id">Identifier of the matched fact.</param>
/// <param name="EntryId">Identifier of its source entry.</param>
/// <param name="EntryNumber">Source entry's position in the timeline.</param>
/// <param name="Claim">Claim represented by the fact.</param>
/// <param name="EntityKey">Key used to identify the claim's entity.</param>
/// <param name="EntityType">Classification of the claim's entity.</param>
/// <param name="SourceQuote">Literal text supporting the claim.</param>
/// <param name="SourceKind">Kind of evidence supplying the quote.</param>
/// <param name="SourceFingerprint">Fingerprint of the source used as evidence.</param>
/// <param name="ClarificationEvidence">Serialized clarification evidence associated with the fact.</param>
/// <param name="CreationReviewId">Identifier of the review or generated extraction proposal that created the fact, when applicable.</param>
/// <param name="ExtractionJobId">Extraction job that produced the fact, when available.</param>
/// <param name="ClarificationEvidenceReference">Optional reference to separately stored clarification evidence.</param>
/// <param name="AdditionId">Proposal addition that supplied the fact, when applicable.</param>
/// <param name="CandidateKey">Optional key identifying the originating candidate.</param>
public sealed record TimelineFactSearchHit(
    Guid Id, Guid EntryId, int EntryNumber, string Claim,
    string EntityKey, string EntityType, string SourceQuote, string SourceKind, string SourceFingerprint,
    string ClarificationEvidence, Guid? CreationReviewId, Guid? ExtractionJobId = null,
    string? ClarificationEvidenceReference = null, Guid? AdditionId = null, string? CandidateKey = null);

/// <summary>Extraction coverage up to the search's source entry.</summary>
/// <param name="Entries">Number of entries through the source entry.</param>
/// <param name="EntriesWithoutCompletedExtraction">Entries for which no extraction job has completed.</param>
/// <param name="CurrentExtractionState">Latest extraction state for the source, or its explicit-backfill status.</param>
/// <param name="SearchStatus">Label describing the limits of the search.</param>
public sealed record TimelineFactCoverage(
    int Entries, int EntriesWithoutCompletedExtraction,
    string CurrentExtractionState, string SearchStatus = "BoundedLexicalSearchNotExhaustive");

/// <summary>Read-only access with server-captured authorization and chronology. SQL filters before Take;
/// PostgreSQL simple full-text rank precedes stable chronology/ID ties, without entry-body search.</summary>
public sealed class TimelineFactSearch(ProjectTimelineDbContext db, TimelineFactScope scope, Guid actorId, bool administrator,
    TimelineFactReviewSnapshot? snapshot = null)
{
    /// <summary>Maximum number of search results or distinct IDs in a fetch.</summary>
    public const int MaximumResults = 50;

    /// <summary>Returns ranked facts without reading evidence later than the authorized source entry.</summary>
    public async Task<IReadOnlyList<TimelineFactSearchHit>> SearchAsync(string terms, int limit = 20, CancellationToken ct = default)
    {
        var source = await AuthorizeAsync(ct);
        var tokens = Terms(terms);
        if (limit is < 1 or > MaximumResults) throw new ArgumentOutOfRangeException(nameof(limit));
        if (tokens.Length == 0) return [];

        // Planning reads use the frozen fact set instead of a live full-text query.
        if (snapshot is not null)
            return snapshot.Facts.Select(x => (Fact: x, Score: FrozenScore(x, tokens))).Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score).ThenByDescending(x => x.Fact.EntryNumber).ThenBy(x => x.Fact.Id)
                .Take(limit).Select(x => x.Fact).ToArray();
        return await SearchQuery(source.EntryNumber, tokens, limit).ToListAsync(ct);
    }

    /// <summary>Looks up distinct fact IDs in the bounded evidence set in chronological order.</summary>
    public async Task<IReadOnlyList<TimelineFactSearchHit>> FetchAsync(IReadOnlyList<Guid> ids, CancellationToken ct = default)
    {
        var source = await AuthorizeAsync(ct);
        if (ids.Count > MaximumResults || ids.Distinct().Count() != ids.Count)
            throw new ArgumentException("Provide at most 50 distinct fact IDs.", nameof(ids));
        if (snapshot is not null) return snapshot.Facts.Where(x => ids.Contains(x.Id))
            .OrderBy(x => x.EntryNumber).ThenBy(x => x.Id).ToArray();
        return await Effective(source.EntryNumber).Where(x => ids.Contains(x.Fact.Id))
            .OrderBy(x => x.Entry.EntryNumber).ThenBy(x => x.Fact.Id).Select(Hit).ToListAsync(ct);
    }

    /// <summary>Counts completed extraction coverage and reads the source entry's latest job state.</summary>
    public async Task<TimelineFactCoverage> CoverageAsync(CancellationToken ct = default)
    {
        var source = await AuthorizeAsync(ct);
        var entries = db.TimelineEntries.AsNoTracking().Where(x => x.TimelineId == scope.TimelineId
            && x.EntryNumber <= source.EntryNumber);
        var missing = await entries.CountAsync(x => !db.TimelineFactJobs.Any(j => j.EntryId == x.Id
            && j.Kind == "Extraction" && j.State == "Completed"), ct);
        var state = await db.TimelineFactJobs.AsNoTracking().Where(x => x.EntryId == source.Id && x.Kind == "Extraction")
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).Select(x => x.State).FirstOrDefaultAsync(ct);
        return new(await entries.CountAsync(ct), missing, state ?? "AbsentRequiresExplicitBackfill");
    }

    /// <summary>Verifies active read access and checks that the source still matches any frozen snapshot.</summary>
    internal async Task<TimelineEntry> AuthorizeAsync(CancellationToken ct)
    {
        if (!await new ProjectAuthorization(db).CanReadAsync(scope.ProjectId, actorId, administrator, ct)
            || !await db.Users.AnyAsync(x => x.Id == actorId && x.IsActive, ct)) throw new UnauthorizedAccessException();
        var source = await db.TimelineEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == scope.EntryId
            && x.TimelineId == scope.TimelineId && x.Timeline.ProjectId == scope.ProjectId, ct)
            ?? throw new KeyNotFoundException("Entry not found in this scope.");
        if (snapshot is not null && TimelineExtractionSource.From(source) != snapshot.Source)
            throw new TimelineFactConflictException("Source changed during planning; regenerate.");
        return source;
    }

    /// <summary>Requires project write access in addition to ordinary evidence read access.</summary>
    internal async Task<TimelineEntry> AuthorizePlanningAsync(CancellationToken ct)
    {
        var source = await AuthorizeAsync(ct);
        if (!await new ProjectAuthorization(db).CanWriteAsync(scope.ProjectId, actorId, administrator, ct))
            throw new UnauthorizedAccessException();
        return source;
    }

    /// <summary>Creates a search using captured evidence while retaining the same scope and identity.</summary>
    public TimelineFactSearch Freeze(TimelineFactReviewSnapshot frozen) => new(db, scope, actorId, administrator, frozen);

    /// <summary>Captures the full effective evidence set or rejects it if it exceeds count or byte bounds.</summary>
    internal async Task<IReadOnlyList<TimelineFactSearchHit>> CaptureFactsAsync(int through,
        TimelineFactReviewOptions options, CancellationToken ct)
    {
        var facts = new List<TimelineFactSearchHit>();
        var bytes = 2;
        // The extra row detects overflow; planning must never use a silently truncated snapshot.
        await foreach (var fact in Effective(through).OrderBy(x => x.Fact.Id).Select(Hit)
            .Take(options.MaximumFacts + 1).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (facts.Count == options.MaximumFacts)
                throw new TimelineFactConflictException("Effective fact snapshot exceeds capture bounds; history was not truncated.");
            bytes = checked(bytes + options.RequireBytes(fact, options.MaximumCaptureBytes) + 1);
            if (bytes > options.MaximumCaptureBytes) throw new TimelineFactConflictException("Effective fact snapshot exceeds byte bounds.");
            facts.Add(fact);
        }
        return facts.AsReadOnly();
    }

    /// <summary>Returns historical entry context only if the fact is still effective and its source matches.</summary>
    internal async Task<TimelineEntry?> ReadHistoricalSourceAsync(TimelineFactSearchHit fact, CancellationToken ct)
    {
        var source = await AuthorizeAsync(ct);
        var current = await Effective(source.EntryNumber).Where(x => x.Fact.Id == fact.Id).Select(Hit).SingleOrDefaultAsync(ct);
        if (current != fact) return null;
        var entry = await db.TimelineEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fact.EntryId
            && x.TimelineId == scope.TimelineId && x.Timeline.ProjectId == scope.ProjectId
            && x.EntryNumber <= source.EntryNumber, ct);
        return entry is not null && TimelineFactEvidence.Fingerprint(entry) == fact.SourceFingerprint ? entry : null;
    }

    /// <summary>Counts exact term matches in the captured fact; this is not PostgreSQL full-text rank.</summary>
    private static int FrozenScore(TimelineFactSearchHit fact, string[] terms)
    {
        var words = System.Text.RegularExpressions.Regex.Matches((fact.Claim + " " + fact.EntityKey + " " + fact.EntityType)
            .ToLowerInvariant(), @"[\p{L}\p{N}][\p{L}\p{N}\p{M}]*").Select(x => x.Value).ToHashSet(StringComparer.Ordinal);
        return terms.Count(words.Contains);
    }

    /// <summary>Uses the shared fact-search tokenizer to normalize and bound search terms.</summary>
    internal static string[] Terms(string text) => TimelineFactFullTextSearch.Terms(text);

    /// <summary>Applies full-text rank, newest-entry and fact-ID tie-breaks, then the requested cap.</summary>
    private IQueryable<TimelineFactSearchHit> SearchQuery(int entryNumber, string[] tokens, int limit) =>
        TimelineFactFullTextSearch.Rank(db, Effective(entryNumber), x => x.Fact, tokens)
            .ThenByDescending(x => x.Entry.EntryNumber).ThenBy(x => x.Fact.Id).Take(limit).Select(Hit);

    /// <summary>Pairs a fact with its entry for filtering, chronology and projection.</summary>
    private sealed class FactRow
    {
        /// <summary>Effective fact eligible for retrieval.</summary>
        public TimelineFact Fact { get; init; } = null!;

        /// <summary>Entry supplying the fact's position in the timeline.</summary>
        public TimelineEntry Entry { get; init; } = null!;
    }

    /// <summary>Server-side projection of the fact and its provenance into a hit.</summary>
    private static readonly Expression<Func<FactRow, TimelineFactSearchHit>> Hit = x => new(
        x.Fact.Id, x.Fact.EntryId, x.Entry.EntryNumber, x.Fact.Claim, x.Fact.EntityKey, x.Fact.EntityType,
        x.Fact.SourceQuote, x.Fact.SourceKind, x.Fact.SourceFingerprint, x.Fact.ClarificationEvidence, x.Fact.CreationReviewId,
        x.Fact.ExtractionJobId, null, x.Fact.AdditionId, x.Fact.CandidateKey);

    /// <summary>Queries project-scoped effective facts through the given entry number.</summary>
    private IQueryable<FactRow> Effective(int entryNumber) =>
        from fact in TimelineFactEvidence.Effective(db, scope.TimelineId, entryNumber).AsNoTracking()
        join entry in db.TimelineEntries on fact.EntryId equals entry.Id
        where entry.Timeline.ProjectId == scope.ProjectId
        select new FactRow { Fact = fact, Entry = entry };
}
