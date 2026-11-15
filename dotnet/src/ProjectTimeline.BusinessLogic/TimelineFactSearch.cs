using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

public sealed record TimelineFactSearchHit(Guid Id, Guid EntryId, int EntryNumber, string Claim,
    string EntityKey, string EntityType, string SourceQuote, string SourceKind, string SourceFingerprint,
    string ClarificationEvidence, Guid? CreationReviewId, Guid? ExtractionJobId = null,
    string? ClarificationEvidenceReference = null, Guid? AdditionId = null, string? CandidateKey = null);
public sealed record TimelineFactCoverage(int Entries, int EntriesWithoutCompletedExtraction,
    string CurrentExtractionState, string SearchStatus = "BoundedLexicalSearchNotExhaustive");

/// <summary>Read-only access with server-captured authorization and chronology. SQL filters before Take;
/// PostgreSQL simple full-text rank precedes stable chronology/ID ties, without entry-body search.</summary>
public sealed class TimelineFactSearch(ProjectTimelineDbContext db, TimelineFactScope scope, Guid actorId, bool administrator,
    TimelineFactReviewSnapshot? snapshot = null)
{
    public const int MaximumResults = 50;
    public async Task<IReadOnlyList<TimelineFactSearchHit>> SearchAsync(string terms, int limit = 20, CancellationToken ct = default)
    {
        var source = await AuthorizeAsync(ct);
        var tokens = Terms(terms);
        if (limit is < 1 or > MaximumResults) throw new ArgumentOutOfRangeException(nameof(limit));
        if (tokens.Length == 0) return [];
        if (snapshot is not null)
            return snapshot.Facts.Select(x => (Fact: x, Score: FrozenScore(x, tokens))).Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score).ThenByDescending(x => x.Fact.EntryNumber).ThenBy(x => x.Fact.Id)
                .Take(limit).Select(x => x.Fact).ToArray();
        return await SearchQuery(source.EntryNumber, tokens, limit).ToListAsync(ct);
    }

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

    internal async Task<TimelineEntry> AuthorizePlanningAsync(CancellationToken ct)
    {
        var source = await AuthorizeAsync(ct);
        if (!await new ProjectAuthorization(db).CanWriteAsync(scope.ProjectId, actorId, administrator, ct))
            throw new UnauthorizedAccessException();
        return source;
    }

    public TimelineFactSearch Freeze(TimelineFactReviewSnapshot frozen) => new(db, scope, actorId, administrator, frozen);

    internal async Task<IReadOnlyList<TimelineFactSearchHit>> CaptureFactsAsync(int through,
        TimelineFactReviewOptions options, CancellationToken ct)
    {
        var facts = new List<TimelineFactSearchHit>();
        var bytes = 2;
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

    private static int FrozenScore(TimelineFactSearchHit fact, string[] terms)
    {
        // Snapshot-local deterministic lexical rank, deliberately not PostgreSQL FTS rank or exhaustive recall.
        var words = System.Text.RegularExpressions.Regex.Matches((fact.Claim + " " + fact.EntityKey + " " + fact.EntityType)
            .ToLowerInvariant(), @"[\p{L}\p{N}][\p{L}\p{N}\p{M}]*").Select(x => x.Value).ToHashSet(StringComparer.Ordinal);
        return terms.Count(words.Contains);
    }

    internal static string[] Terms(string text) => TimelineFactFullTextSearch.Terms(text);

    private IQueryable<TimelineFactSearchHit> SearchQuery(int entryNumber, string[] tokens, int limit) =>
        TimelineFactFullTextSearch.Rank(db, Effective(entryNumber), x => x.Fact, tokens)
            .ThenByDescending(x => x.Entry.EntryNumber).ThenBy(x => x.Fact.Id).Take(limit).Select(Hit);
    private sealed class FactRow
    {
        public TimelineFact Fact { get; init; } = null!;
        public TimelineEntry Entry { get; init; } = null!;
    }
    private static readonly Expression<Func<FactRow, TimelineFactSearchHit>> Hit = x => new(
        x.Fact.Id, x.Fact.EntryId, x.Entry.EntryNumber, x.Fact.Claim, x.Fact.EntityKey, x.Fact.EntityType,
        x.Fact.SourceQuote, x.Fact.SourceKind, x.Fact.SourceFingerprint, x.Fact.ClarificationEvidence, x.Fact.CreationReviewId,
        x.Fact.ExtractionJobId, null, x.Fact.AdditionId, x.Fact.CandidateKey);

    private IQueryable<FactRow> Effective(int entryNumber) =>
        from fact in TimelineFactEvidence.Effective(db, scope.TimelineId, entryNumber).AsNoTracking()
        join entry in db.TimelineEntries on fact.EntryId equals entry.Id
        where entry.Timeline.ProjectId == scope.ProjectId
        select new FactRow { Fact = fact, Entry = entry };
}
