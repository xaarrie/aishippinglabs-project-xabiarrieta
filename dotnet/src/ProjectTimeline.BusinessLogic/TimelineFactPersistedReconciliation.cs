using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

public sealed record TimelineFactReconciliationResult(Guid FactId, string Status, string? Reason,
    IReadOnlyList<Guid> RelatedIds, TimelineFactCoverage Coverage);

/// <summary>Server-owned orchestration; semantic judgments never grant authorization or persistence authority.</summary>
public sealed class TimelineFactPersistedReconciliation
{
    private readonly ProjectTimelineDbContext db;
    private readonly Func<TimelineFactReconciliationAgent.Fact, IReadOnlyList<TimelineFactReconciliationAgent.Fact>, CancellationToken,
        Task<TimelineFactReconciliationAgent.Judgment>>? judge;
    private readonly Func<CustomOpenAIClient>? createClient;

    internal TimelineFactPersistedReconciliation(ProjectTimelineDbContext db,
        Func<TimelineFactReconciliationAgent.Fact, IReadOnlyList<TimelineFactReconciliationAgent.Fact>, CancellationToken,
            Task<TimelineFactReconciliationAgent.Judgment>> judge)
        => (this.db, this.judge) = (db, judge);

    public TimelineFactPersistedReconciliation(ProjectTimelineDbContext db, Func<CustomOpenAIClient> createClient)
        => (this.db, this.createClient) = (db, createClient);

    public async Task<TimelineFactReconciliationResult> ReconcileAsync(TimelineFactScope scope, Guid factId,
        Guid actor, bool administrator, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var verifiedAdmin = administrator && await db.Users.AsNoTracking().AnyAsync(x => x.Id == actor && x.IsActive
            && x.UserRole.RoleName == "Admin", ct);
        var search = new TimelineFactSearch(db, scope, actor, verifiedAdmin);
        var source = await search.AuthorizePlanningAsync(ct);
        var fact = await db.TimelineFacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == factId && x.EntryId == scope.EntryId, ct)
            ?? throw new KeyNotFoundException();
        if (fact.Status != "Draft" || !fact.Valid || fact.InvalidatedAtUtc is not null || fact.InvalidationReviewId is not null
            || fact.InvalidatedByFactId is not null || fact.ExtractionJobId is not null || fact.CandidateKey is not null
            || source.Status == "Accepted" || fact.CreationReviewId is not Guid generation)
            throw new TimelineFactConflictException("A current draft is required.");
        var fingerprint = TimelineFactEvidence.Fingerprint(source);
        var revision = await db.Timelines.AsNoTracking().Where(x => x.Id == scope.TimelineId).Select(x => x.FactRevision).SingleAsync(ct);
        var provenance = await ProvenanceAsync(source, fact, generation, ct);
        IReadOnlyList<TimelineFactSearchHit> hits = [];
        var historical = new Dictionary<Guid, string>();
        var tools = new TimelineFactIsolatedReconciliationTools(db, search);
        TimelineFactCoverage coverage;
        ReconciliationVerdict verdict;
        try
        {
            coverage = await search.CoverageAsync(ct);
            if (judge is not null)
            {
                // The injected historical-frame seam remains for existing guard tests only.
                var text = string.Join(' ', Regex.Matches((fact.EntityKey + " " + fact.Claim).ToLowerInvariant(), @"[\p{L}\p{N}_-]{2,}")
                    .Select(x => x.Value).Distinct().Take(12));
                if (text.Length > 300) text = text[..300];
                if (TimelineFactSearch.Terms(text).Length == 0) throw new TimelineFactProviderException("InvalidResponse", "SearchTerms");
                hits = await search.SearchAsync(text, 50, ct);
                foreach (var hit in hits)
                {
                    if (await search.ReadHistoricalSourceAsync(hit, ct) is null) throw Changed();
                    var stored = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == hit.Id, ct);
                    historical.Add(hit.Id, JsonSerializer.Serialize(stored));
                }
                var frame = hits.Select(x => new TimelineFactReconciliationAgent.Fact(x.Id, x.Claim, x.EntityKey, x.EntityType, x.SourceQuote)).ToArray();
                verdict = (await judge(ModelFact(fact), Array.AsReadOnly(frame), ct)).Verdict;
                if (verdict.RelatedIds.Any(id => !historical.ContainsKey(id))) throw new TimelineFactProviderException("InvalidResponse", "Reconciliation");
            }
            else
            {
                var candidate = new TimelineFactIsolatedReconciliationAgent.Fact(fact.Id, fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote, fact.SourceKind);
                var result = await new TimelineFactIsolatedReconciliationAgent(createClient!()).ReconcileAsync(candidate, false, tools, ct);
                verdict = result.Status == "Accepted" ? ReconciliationVerdict.Accepted() : ReconciliationVerdict.Conflict(result.Reason!, result.RelatedIds);
            }
        }
        catch (Exception ex) when (ex is not (UnauthorizedAccessException or KeyNotFoundException or TimelineFactConflictException or OperationCanceledException or TimelineFactProviderException))
        { throw new TimelineFactProviderException("Unavailable"); }
        ct.ThrowIfCancellationRequested();

        // The model runs before opening this transaction. Re-read every supplied historical input,
        // not only the IDs selected by the model. Unit A owns the exact write fence and CAS.
        IDbContextTransaction? transaction;
        try
        {
            transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        }
        catch (Exception ex) when (IsSerializationFailure(ex)) { throw Changed(); }
        await using (transaction)
        {
            try
            {
                var currentSource = await search.AuthorizePlanningAsync(ct);
                var currentFact = await db.TimelineFacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fact.Id && x.EntryId == scope.EntryId, ct);
                if (currentFact is null || JsonSerializer.Serialize(currentFact) != JsonSerializer.Serialize(fact)
                    || TimelineFactEvidence.Fingerprint(currentSource) != fingerprint || currentSource.Status != source.Status
                    || await ProvenanceAsync(currentSource, fact, generation, ct) != provenance) throw Changed();
                foreach (var hit in hits)
                {
                    if (await search.ReadHistoricalSourceAsync(hit, ct) is null) throw Changed();
                    var current = await db.TimelineFacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == hit.Id, ct);
                    if (current is null || JsonSerializer.Serialize(current) != historical[hit.Id]) throw Changed();
                }
                if (judge is null) await tools.RevalidateAsync(ct);
                await db.StageFactReconciliationAsync(fact.Id, actor, verifiedAdmin, fact.Version, revision, fingerprint, verdict, ct);
                await db.SaveChangesAsync(ct);
                if (transaction is not null) await transaction.CommitAsync(ct);
                return new(fact.Id, verdict.Status, verdict.Reason, verdict.RelatedIds.ToArray(), coverage);
            }
            catch (Exception ex) when (IsSerializationFailure(ex)) { throw Changed(); }
        }
    }

    private async Task<string> ProvenanceAsync(TimelineEntry source, TimelineFact fact, Guid generation, CancellationToken ct)
    {
        var (snapshot, additions) = await db.ReadReconciliationEvidenceAsync(source, generation, ct);
        var addition = additions.SingleOrDefault(x => x.Id == fact.Id);
        if (fact.AdditionId != fact.Id || addition is null || fact.SourceFingerprint != TimelineFactEvidence.Fingerprint(source)
            || addition.Claim != fact.Claim || addition.EntityKey != fact.EntityKey || addition.EntityType != fact.EntityType
            || addition.SourceQuote != fact.SourceQuote || addition.SourceKind != fact.SourceKind) throw Changed();
        var job = await db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id == generation, ct);
        var proposal = await db.TimelineFactProposals.AsNoTracking().SingleAsync(x => x.Id == generation, ct);
        return JsonSerializer.Serialize(new { job, proposal, snapshot, additions });
    }

    private static bool IsSerializationFailure(Exception error) => error switch
    {
        PostgresException { SqlState: "40001" } => true,
        DbUpdateException update when update.GetType() == typeof(DbUpdateException)
            && update.InnerException is PostgresException { SqlState: "40001" } => true,
        InvalidOperationException outer when outer.GetType() == typeof(InvalidOperationException)
            && outer.InnerException is DbUpdateException update && update.GetType() == typeof(DbUpdateException)
            && update.InnerException is PostgresException { SqlState: "40001" } => true,
        _ => false
    };

    private static TimelineFactReconciliationAgent.Fact ModelFact(TimelineFact fact) =>
        new(fact.Id, fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote);
    private static TimelineFactConflictException Changed() => new("Reconciliation evidence changed; refresh.");
}
