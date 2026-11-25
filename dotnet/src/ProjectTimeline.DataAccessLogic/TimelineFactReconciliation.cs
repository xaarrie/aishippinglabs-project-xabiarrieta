using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ProjectTimeline.DataAccessLogic;

/// <summary>Represents the application verdict for a draft or conflicted fact.</summary>
/// <remarks>Trusted application code constructs this after semantic evaluation; the verdict is not proof of a model call.</remarks>
internal sealed record ReconciliationVerdict
{
    /// <summary>Stores the target workflow status and any conflict evidence.</summary>
    private ReconciliationVerdict(string status, string? reason, IReadOnlyList<Guid> relatedIds) =>
        (Status, Reason, RelatedIds) = (status, reason, relatedIds);

    /// <summary>Gets the fact status to persist.</summary>
    internal string Status { get; }

    /// <summary>Gets the conflict explanation, if any.</summary>
    internal string? Reason { get; }

    /// <summary>Gets the set of related fact identifiers supplied for the verdict.</summary>
    internal IReadOnlyList<Guid> RelatedIds { get; }

    /// <summary>Creates an acceptance with no conflict explanation or relations.</summary>
    internal static ReconciliationVerdict Accepted() => new("Accepted", null, Array.Empty<Guid>());

    /// <summary>Creates a conflict verdict and captures its related identifiers in a read-only list.</summary>
    internal static ReconciliationVerdict Conflict(string reason, IEnumerable<Guid> relatedIds) =>
        new("Conflict", reason, Array.AsReadOnly(relatedIds.ToArray()));
}

/// <remarks>Reconciliation stages a single verdict against a persisted baseline.</remarks>
public sealed partial class ProjectTimelineDbContext
{
    /// <summary>Captures the baseline and permitted writes for one staged reconciliation.</summary>
    /// <param name="FactId">The fact under review.</param>
    /// <param name="ActorId">The account applying the verdict.</param>
    /// <param name="Administrator">Whether the caller claims administrator access for the actor.</param>
    /// <param name="Version">The expected persisted fact version.</param>
    /// <param name="Revision">The expected timeline revision.</param>
    /// <param name="Fingerprint">The expected source fingerprint.</param>
    /// <param name="Verdict">The trusted application verdict.</param>
    /// <param name="TransactionId">The transaction identity at staging, when present.</param>
    /// <param name="BeforeJson">The serialized baseline fact.</param>
    /// <param name="AfterJson">The serialized staged fact.</param>
    /// <param name="ResultVersion">The version assigned to the staged fact.</param>
    /// <param name="TimelineId">The containing timeline.</param>
    /// <param name="EntryId">The source entry.</param>
    /// <param name="AcceptEntry">Whether the entry must be accepted with the fact.</param>
    /// <param name="BeforeRelations">The sorted baseline related fact identifiers.</param>
    /// <param name="EmbeddingJob">The exact staged embedding job, if any.</param>
    /// <param name="EmbeddingJobJson">The serialized staged embedding job, if any.</param>
    private sealed record ReconciliationStage(
        Guid FactId, Guid ActorId, bool Administrator, Guid Version,
        long Revision, string Fingerprint, ReconciliationVerdict Verdict, Guid? TransactionId,
        string BeforeJson, string AfterJson, Guid ResultVersion, Guid TimelineId, Guid EntryId, bool AcceptEntry,
        Guid[] BeforeRelations, TimelineFactJob? EmbeddingJob, string? EmbeddingJobJson);

    private ReconciliationStage? stagedReconciliation;

    /// <summary>Requires an active serializable transaction when the provider is relational.</summary>
    private void RequireReconciliationTransaction()
    {
        if (Database.IsRelational() && (Database.CurrentTransaction is not { } transaction
            || transaction.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable))
            throw new TimelineFactConflictException("Reconciliation requires a serializable transaction.");
    }

    /// <summary>Stages a verdict and its dependent writes against the expected source and fact versions.</summary>
    internal async Task StageFactReconciliationAsync(
        Guid factId, Guid actorId, bool administrator,
        Guid expectedFactVersion, long expectedTimelineRevision, string expectedSourceFingerprint,
        ReconciliationVerdict verdict, CancellationToken ct = default)
    {
        if (stagedReconciliation is { } prior && await ReconciliationResultVisibleAsync(prior, ct))
            stagedReconciliation = null;
        if (stagedReconciliation is not null || ChangeTracker.HasChanges())
            throw new TimelineFactConflictException("Reconciliation requires a clean context.");
        RequireReconciliationTransaction();
        if (verdict is null || verdict.Status is not ("Accepted" or "Conflict")
            || verdict.Status == "Accepted" && (verdict.Reason is not null || verdict.RelatedIds.Count != 0)
            || verdict.Status == "Conflict" && (!FactText(verdict.Reason, 4000) || verdict.RelatedIds.Count > 200
                || verdict.RelatedIds.Distinct().Count() != verdict.RelatedIds.Count || verdict.RelatedIds.Contains(factId)))
            throw new TimelineFactConflictException("Invalid reconciliation verdict.");
        // Previously tracked unchanged entities may be stale; never use them as the persisted snapshot.
        ChangeTracker.Clear();
        var baseline = await LoadReconciliationAsync(factId, actorId, administrator, expectedFactVersion,
            expectedTimelineRevision, expectedSourceFingerprint, verdict, ct);
        var fact = await TimelineFacts.SingleAsync(x => x.Id == factId, ct);
        var timeline = await Timelines.FindAsync([baseline.Source.TimelineId], ct);
        if (timeline is null || Entry(timeline).Property(x => x.FactRevision).OriginalValue != expectedTimelineRevision
            || JsonSerializer.Serialize(fact) != JsonSerializer.Serialize(baseline.Fact))
            throw new TimelineFactConflictException("Reconciliation snapshot changed.");

        // Stage only the relation delta; keep links shared by the old and new sets.
        var oldRelations = await Set<TimelineFactRelation>().Where(x => x.FactId == factId).ToListAsync(ct);
        var before = oldRelations.Select(x => x.RelatedFactId).Order().ToArray();
        var desired = verdict.RelatedIds.ToHashSet();
        Set<TimelineFactRelation>().RemoveRange(oldRelations.Where(x => !desired.Contains(x.RelatedFactId)));
        Set<TimelineFactRelation>().AddRange(desired.Except(before).Select(x => new TimelineFactRelation { FactId = factId, RelatedFactId = x }));

        fact.Status = verdict.Status;
        fact.ConflictReason = verdict.Reason;
        fact.Version = Guid.NewGuid();
        if (baseline.AcceptEntry)
            (await TimelineEntries.FindAsync([baseline.Source.Id], ct))!.Status = "Accepted";

        // Acceptance queues embedding in the same save as the verdict.
        TimelineFactJob? embedding = null;
        if (verdict.Status == "Accepted")
        {
            embedding = new TimelineFactJob
            {
                EntryId = baseline.Source.Id,
                FactId = fact.Id,
                Kind = "Embedding",
                WorkKey = $"embedding:{fact.Id:N}",
                SourceFingerprint = fact.SourceFingerprint
            };
            TimelineFactJobs.Add(embedding);
        }

        stagedReconciliation = new(factId, actorId, administrator, expectedFactVersion, expectedTimelineRevision,
            expectedSourceFingerprint, verdict, Database.CurrentTransaction?.TransactionId,
            JsonSerializer.Serialize(baseline.Fact), JsonSerializer.Serialize(fact), fact.Version, baseline.Source.TimelineId,
            baseline.Source.Id, baseline.AcceptEntry, before, embedding, embedding is null ? null : JsonSerializer.Serialize(embedding));
    }

    /// <summary>Loads and validates persisted provenance, scope, permissions and entry readiness for a verdict.</summary>
    private async Task<(TimelineFact Fact, TimelineEntry Source, bool AcceptEntry)> LoadReconciliationAsync(
        Guid factId, Guid actorId, bool administrator, Guid version, long revision, string fingerprint,
        ReconciliationVerdict verdict, CancellationToken ct)
    {
        var fact = await TimelineFacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == factId, ct)
            ?? throw new TimelineFactConflictException("Fact not found.");
        var source = await TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == fact.EntryId, ct);
        var timeline = await Timelines.AsNoTracking().SingleAsync(x => x.Id == source.TimelineId, ct);
        if (!await SupportedContinuationActorAsync(timeline.ProjectId, actorId, administrator, ct))
            throw new UnauthorizedAccessException();
        if (fact.Version != version || timeline.FactRevision != revision || source.Status == "Accepted"
            || TimelineFactEvidence.Fingerprint(source) != fingerprint || fact.SourceFingerprint != fingerprint
            || fact.Status is not ("Draft" or "Conflict") || !fact.Valid || fact.InvalidatedAtUtc is not null
            || fact.InvalidationReviewId is not null || fact.InvalidatedByFactId is not null
            || fact.ExtractionJobId is not null || fact.CandidateKey is not null
            || fact.CreationReviewId is null || fact.AdditionId != fact.Id)
            throw new TimelineFactConflictException("Reconciliation source, scope or fact changed.");
        var embeddingKey = $"embedding:{fact.Id:N}";
        if (verdict.Status == "Accepted" && (fact.Embedding is not null || fact.EmbeddedAtUtc is not null
            || fact.EmbeddingModel != "text-embedding-3-small"
            || await TimelineFactJobs.AnyAsync(x => x.FactId == fact.Id || x.WorkKey == embeddingKey, ct)))
            throw new TimelineFactConflictException("Reconciliation cannot replace existing embedding evidence.");
        var proposal = await TimelineFactProposals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fact.CreationReviewId, ct);
        var job = await TimelineFactJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fact.CreationReviewId, ct);
        var addition = await TimelineFactAdditions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fact.AdditionId, ct);
        if (proposal is null || proposal.Status != "Generated" || proposal.EntryId != source.Id
            || proposal.SourceFingerprint != fingerprint || proposal.ClarificationEvidence != fact.ClarificationEvidence
            || job is null || job.Kind != "Extraction" || job.State != "Completed" || job.EntryId != source.Id
            || job.FactId is not null || job.SourceFingerprint != fingerprint
            || job.ExtractionResultHash is null || addition is null || addition.ProposalId != proposal.Id
            || addition.Claim != fact.Claim || addition.EntityKey != fact.EntityKey || addition.EntityType != fact.EntityType
            || addition.SourceKind != fact.SourceKind || addition.SourceQuote != fact.SourceQuote
            || await TimelineFactJobs.AnyAsync(x => x.EntryId == source.Id && x.Kind == "Extraction"
                && x.Id != job.Id && x.State != "Superseded", ct))
            throw new TimelineFactConflictException("Completed current extraction provenance is required.");
        // Validate the complete durable ledger on both staging and save. The shared reader retains
        // nullable legacy input/support and admits only the guard's unique legacy work-key exception.
        var (_, additions) = await ReadFactReconciliationEvidenceAsync(source, proposal.Id, ct);
        if (!additions.Any(x => x.Id == fact.AdditionId))
            throw new TimelineFactConflictException("Completed current extraction provenance is required.");
        if (verdict.RelatedIds.Count != 0)
        {
            var ids = verdict.RelatedIds.ToArray();
            var related = await TimelineFactEvidence.Effective(this, source.TimelineId, source.EntryNumber)
                .AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct);
            if (related.Count != ids.Length)
                throw new TimelineFactConflictException("Related facts must be effective and in scope.");

            var sourceIds = related.Select(f => f.EntryId).Distinct().ToArray();
            var sources = await TimelineEntries.AsNoTracking().Where(x => sourceIds.Contains(x.Id)).ToListAsync(ct);
            if (related.Any(f => sources.All(s => s.Id != f.EntryId || TimelineFactEvidence.Fingerprint(s) != f.SourceFingerprint)))
                throw new TimelineFactConflictException("Related fact source changed.");
        }
        var acceptEntry = verdict.Status == "Accepted" && !await TimelineFacts.AnyAsync(x => x.EntryId == source.Id
            && x.Id != factId && (x.Status == "Draft" || x.Status == "Conflict"), ct);
        return (fact, source, acceptEntry);
    }

    /// <summary>Tests whether the staged result and a newer timeline revision are visible to this context.</summary>
    /// <remarks>Visibility may be inside the caller's transaction and does not prove an external commit.</remarks>
    private async Task<bool> ReconciliationResultVisibleAsync(ReconciliationStage stage, CancellationToken ct) =>
        await TimelineFacts.AsNoTracking().AnyAsync(x => x.Id == stage.FactId && x.Version == stage.ResultVersion
            && x.Status == stage.Verdict.Status, ct)
        && await Timelines.AsNoTracking().AnyAsync(x => x.Id == stage.TimelineId && x.FactRevision > stage.Revision, ct);

    /// <summary>Checks that the current transaction, baseline and tracked writes match the staged verdict.</summary>
    private async Task ValidateFactReconciliationAsync(CancellationToken ct)
    {
        if (stagedReconciliation is { } prior && await ReconciliationResultVisibleAsync(prior, ct))
            stagedReconciliation = null;
        var changes = ChangeTracker.Entries<TimelineFactRelation>().Where(x => x.State != EntityState.Unchanged).ToArray();
        var staged = stagedReconciliation;
        if (staged is null)
        {
            if (changes.Length != 0 && stagedClarification is null)
                throw new TimelineFactConflictException("Relations require staged reconciliation.");
            return;
        }
        RequireReconciliationTransaction();
        if (Database.CurrentTransaction?.TransactionId != staged.TransactionId)
            throw new TimelineFactConflictException("Reconciliation transaction changed.");

        // Re-read durable evidence before checking the precise tracked change set.
        var baseline = await LoadReconciliationAsync(staged.FactId, staged.ActorId, staged.Administrator,
            staged.Version, staged.Revision, staged.Fingerprint, staged.Verdict, ct);
        var fact = ChangeTracker.Entries<TimelineFact>().SingleOrDefault(x => x.Entity.Id == staged.FactId);
        var timeline = ChangeTracker.Entries<Timeline>().SingleOrDefault(x => x.Entity.Id == staged.TimelineId);
        var currentRelations = await Set<TimelineFactRelation>().AsNoTracking().Where(x => x.FactId == staged.FactId)
            .Select(x => x.RelatedFactId).ToArrayAsync(ct);
        var removed = staged.BeforeRelations.Except(staged.Verdict.RelatedIds).ToHashSet();
        var added = staged.Verdict.RelatedIds.Except(staged.BeforeRelations).ToHashSet();
        var jobs = ChangeTracker.Entries<TimelineFactJob>().Where(x => x.State != EntityState.Unchanged).ToArray();
        if (staged.EmbeddingJob is null ? jobs.Length != 0 : jobs.Length != 1 || jobs[0].State != EntityState.Added
            || !ReferenceEquals(jobs[0].Entity, staged.EmbeddingJob) || JsonSerializer.Serialize(jobs[0].Entity) != staged.EmbeddingJobJson)
            throw new TimelineFactConflictException("Reconciliation embedding work changed.");
        if (JsonSerializer.Serialize(baseline.Fact) != staged.BeforeJson || baseline.Source.Id != staged.EntryId
            || baseline.Source.TimelineId != staged.TimelineId || baseline.AcceptEntry != staged.AcceptEntry
            || !currentRelations.Order().SequenceEqual(staged.BeforeRelations)
            || fact is null || fact.State != EntityState.Modified || JsonSerializer.Serialize(fact.Entity) != staged.AfterJson
            || fact.Property(x => x.Version).OriginalValue != staged.Version || !fact.Property(x => x.Version).IsModified
            || fact.Property(x => x.Status).OriginalValue != baseline.Fact.Status
            || fact.Property(x => x.ConflictReason).OriginalValue != baseline.Fact.ConflictReason
            || fact.Property(x => x.Status).IsModified != (baseline.Fact.Status != staged.Verdict.Status)
            || fact.Property(x => x.ConflictReason).IsModified != (baseline.Fact.ConflictReason != staged.Verdict.Reason)
            || fact.Properties.Any(x => x.IsModified && x.Metadata.Name is not ("Status" or "Version" or "ConflictReason"))
            || timeline is null || timeline.Property(x => x.FactRevision).OriginalValue != staged.Revision
            || changes.Length != added.Count + removed.Count
            || changes.Any(x => x.Entity.FactId != staged.FactId
                || !(x.State == EntityState.Added && added.Contains(x.Entity.RelatedFactId)
                    || x.State == EntityState.Deleted && removed.Contains(x.Entity.RelatedFactId)))
            || ChangeTracker.Entries().Any(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                && !(x.Entity is TimelineFact f && f.Id == staged.FactId && x.State == EntityState.Modified
                    || x.Entity is TimelineFactRelation
                    || x.Entity is TimelineFactJob j && x.State == EntityState.Added && ReferenceEquals(j, staged.EmbeddingJob)
                    || x.Entity is TimelineEntry e && e.Id == staged.EntryId && staged.AcceptEntry
                        && x.State == EntityState.Modified && Entry(e).Property(p => p.Status).OriginalValue == baseline.Source.Status
                        && e.Status == "Accepted" && x.Properties.All(p => !p.IsModified || p.Metadata.Name == "Status"))))
            throw new TimelineFactConflictException("Reconciliation contains stale or unrelated changes.");
        if (staged.AcceptEntry && !ChangeTracker.Entries<TimelineEntry>().Any(x => x.Entity.Id == staged.EntryId
            && x.State == EntityState.Modified && x.Entity.Status == "Accepted"))
            throw new TimelineFactConflictException("Last pending fact must accept its entry atomically.");
    }
}
