using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace ProjectTimeline.DataAccessLogic;

// These are append-only evidence. Neither record is a replacement extraction lease or addition.
public sealed class TimelineFactClarificationRevision
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FactId { get; set; }
    public Guid GenerationId { get; set; }
    public Guid AdditionId { get; set; }
    public Guid PriorVersion { get; set; }
    public Guid Version { get; set; }
    public Guid? PriorRevisionId { get; set; }
    public string Claim { get; set; } = "";
    public string EntityKey { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string SourceQuote { get; set; } = "";
    public string SourceKind { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Reason { get; set; }
    public string RelatedJson { get; set; } = "[]";
    public string InvalidationsJson { get; set; } = "[]";
}

public sealed class TimelineFactClarificationAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FactId { get; set; }
    public Guid ActorId { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string Explanation { get; set; } = "";
    public Guid InputVersion { get; set; }
    public Guid OutputVersion { get; set; }
    public Guid? RevisionId { get; set; }
    public string Outcome { get; set; } = "";
    public bool Changed { get; set; }
}

internal sealed record ClarificationHistoryEvidence(Guid FactId, Guid GenerationId, Guid AdditionId,
    Guid? RevisionId, Guid AttemptId, string Explanation);
internal sealed record ClarificationInvalidation(Guid FactId, string Reason);
internal sealed record ClarificationRegeneration(string Claim, string EntityKey, string EntityType,
    string SourceQuote, string SourceKind, string Status, string? Reason, Guid[] RelatedIds,
    ClarificationInvalidation[] Invalidations);

public sealed partial class ProjectTimelineDbContext
{
    private sealed record ClarificationStage(Guid Actor, bool Administrator, Guid FactId, Guid TimelineId, Guid EntryId,
        long Revision, Guid? TransactionId, string BeforeFact, string AfterFact, string Source, string Evidence,
        string RelatedBefore, string[] TargetBefore, Guid[] TargetIds, string[] TargetAfter,
        TimelineFactClarificationAttempt Attempt, string AttemptJson,
        TimelineFactClarificationRevision? Result, string? ResultJson, TimelineFactJob? Job, string? JobJson,
        bool AcceptEntry);
    private ClarificationStage? stagedClarification;

    // Only explanations attached to the exact current version and its authenticated revision
    // chain are delivered or accepted as evidence. A fact merely having audit rows is insufficient.
    internal async Task<string[]> ReadClarificationHistoryAsync(TimelineFact fact, CancellationToken ct)
        => (await ReadClarificationHistoryEvidenceAsync(fact, ct)).Select(x => x.Explanation).ToArray();

    internal async Task<ClarificationHistoryEvidence[]> ReadClarificationHistoryEvidenceAsync(TimelineFact fact, CancellationToken ct)
    {
        if (fact.CreationReviewId is not Guid generation || fact.AdditionId != fact.Id)
            throw new TimelineFactConflictException("Clarification provenance changed.");
        var addition = await TimelineFactAdditions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fact.Id && x.ProposalId == generation, ct)
            ?? throw new TimelineFactConflictException("Original addition missing.");
        var revision = await Set<TimelineFactClarificationRevision>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.FactId == fact.Id && x.Version == fact.Version, ct);
        if (revision is null ? addition.Claim != fact.Claim || addition.EntityKey != fact.EntityKey
                || addition.EntityType != fact.EntityType || addition.SourceQuote != fact.SourceQuote || addition.SourceKind != fact.SourceKind
            : revision.GenerationId != generation || revision.AdditionId != addition.Id || revision.Claim != fact.Claim
                || revision.EntityKey != fact.EntityKey || revision.EntityType != fact.EntityType || revision.SourceQuote != fact.SourceQuote
                || revision.SourceKind != fact.SourceKind || revision.Status != fact.Status || revision.Reason != fact.ConflictReason)
            throw new TimelineFactConflictException("Clarification provenance changed.");
        var explanations = new List<ClarificationHistoryEvidence>();
        var seen = new HashSet<Guid>();
        var version = fact.Version;
        // The serialized explanation array alone cannot exceed the existing 768 KiB structured
        // request limit. Stream records so the lower-bound check runs before unbounded capture;
        // final admission still uses the existing whole-request and provider-token budgets.
        long serializedBytes = 2; // Array brackets.
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (revision is not null && (!seen.Add(revision.Id) || revision.FactId != fact.Id || revision.GenerationId != generation
                || revision.AdditionId != addition.Id || revision.Version != version))
                throw new TimelineFactConflictException("Clarification revision chain changed.");
            var revisionId = revision?.Id;
            var currentVersion = version;
            var priorVersion = revision?.PriorVersion;
            var changedAttempts = 0;
            var attempts = Set<TimelineFactClarificationAttempt>().AsNoTracking()
                .Where(x => x.FactId == fact.Id && x.RevisionId == revisionId
                    && ((!x.Changed && x.InputVersion == currentVersion && x.OutputVersion == currentVersion)
                        || (x.Changed && priorVersion != null && x.InputVersion == priorVersion && x.OutputVersion == currentVersion)))
                .OrderBy(x => x.AtUtc).ThenBy(x => x.Id).AsAsyncEnumerable();
            await foreach (var attempt in attempts.WithCancellation(ct))
            {
                if (!FactText(attempt.Explanation, 4000)) throw new TimelineFactConflictException("Clarification history is invalid.");
                if (attempt.Changed) changedAttempts++;
                serializedBytes += JsonSerializer.SerializeToUtf8Bytes(attempt.Explanation).Length + (explanations.Count == 0 ? 0 : 1);
                if (serializedBytes > 768 * 1024) throw new TimelineFactConflictException("Clarification history exceeds the structured input budget.");
                explanations.Add(new(fact.Id, generation, addition.Id, revisionId, attempt.Id, attempt.Explanation));
            }
            if (revision is not null && changedAttempts != 1) throw new TimelineFactConflictException("Clarification history is invalid.");
            if (revision is null) break;
            version = revision.PriorVersion;
            revision = revision.PriorRevisionId is Guid priorId
                ? await Set<TimelineFactClarificationRevision>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == priorId, ct)
                    ?? throw new TimelineFactConflictException("Clarification revision chain changed.")
                : null; // Read no-op attempts bound to the original version as well.
        }
        return explanations.ToArray();
    }

    internal async Task StageClarificationAsync(Guid factId, Guid actor, bool administrator, Guid version, long revision,
        string explanation, ClarificationRegeneration regenerated, CancellationToken ct)
    {
        if (stagedClarification is not null || stagedReconciliation is not null || ChangeTracker.HasChanges())
            throw new TimelineFactConflictException("Clarification requires a clean context.");
        RequireReconciliationTransaction();
        if (!FactText(explanation, 4000) || regenerated is null || !FactText(regenerated.Claim, 4000)
            || !FactText(regenerated.EntityKey, 300) || !FactText(regenerated.EntityType, 100)
            || !FactText(regenerated.SourceQuote, 20000) || regenerated.SourceKind is not ("Entry" or "Clarification")
            || regenerated.Status is not ("Accepted" or "Conflict") || regenerated.RelatedIds is null
            || regenerated.Invalidations is null || regenerated.RelatedIds.Length > 200 || regenerated.Invalidations.Length > 200
            || regenerated.RelatedIds.Distinct().Count() != regenerated.RelatedIds.Length
            || regenerated.Invalidations.Any(x => x is null || !FactText(x.Reason, 4000))
            || regenerated.Invalidations.Select(x => x.FactId).Distinct().Count() != regenerated.Invalidations.Length
            || regenerated.RelatedIds.Contains(factId) || regenerated.Invalidations.Any(x => x.FactId == factId)
            || regenerated.Status == "Accepted" && (regenerated.Reason is not null || regenerated.RelatedIds.Length != 0)
            || regenerated.Status == "Conflict" && (!FactText(regenerated.Reason, 4000) || regenerated.Invalidations.Length != 0))
            throw new TimelineFactConflictException("Invalid clarification result.");
        ChangeTracker.Clear();
        var fact = await TimelineFacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == factId, ct)
            ?? throw new TimelineFactConflictException("Fact not found.");
        var source = await TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == fact.EntryId, ct);
        var timeline = await Timelines.AsNoTracking().SingleAsync(x => x.Id == source.TimelineId, ct);
        if (!await SupportedContinuationActorAsync(timeline.ProjectId, actor, administrator, ct)) throw new UnauthorizedAccessException();
        if (fact.Status != "Conflict" || !fact.Valid || fact.Version != version || timeline.FactRevision != revision
            || source.Status == "Accepted" || fact.CreationReviewId is not Guid generation || fact.AdditionId != fact.Id
            || fact.SourceFingerprint != TimelineFactEvidence.Fingerprint(source) || fact.ExtractionJobId is not null
            || fact.CandidateKey is not null || fact.InvalidationReviewId is not null || fact.InvalidatedByFactId is not null
            || fact.InvalidationClarificationRevisionId is not null || fact.InvalidatedAtUtc is not null)
            throw new TimelineFactConflictException("Clarification source, scope or fact changed.");
        var (snapshot, additions) = await ReadReconciliationEvidenceAsync(source, generation, ct);
        var priorExplanations = await ReadClarificationHistoryAsync(fact, ct);
        var addition = additions.SingleOrDefault(x => x.Id == fact.AdditionId)
            ?? throw new TimelineFactConflictException("Original addition missing.");
        var currentRevision = await Set<TimelineFactClarificationRevision>().AsNoTracking().SingleOrDefaultAsync(x => x.FactId == fact.Id && x.Version == fact.Version, ct);
        if (currentRevision is null ? addition.Claim != fact.Claim || addition.EntityKey != fact.EntityKey
                || addition.EntityType != fact.EntityType || addition.SourceQuote != fact.SourceQuote || addition.SourceKind != fact.SourceKind
            : currentRevision.GenerationId != generation || currentRevision.AdditionId != addition.Id
                || currentRevision.Claim != fact.Claim || currentRevision.EntityKey != fact.EntityKey
                || currentRevision.EntityType != fact.EntityType || currentRevision.SourceQuote != fact.SourceQuote
                || currentRevision.SourceKind != fact.SourceKind || currentRevision.Status != fact.Status || currentRevision.Reason != fact.ConflictReason)
            throw new TimelineFactConflictException("Clarification provenance changed.");
        var grounded = regenerated.SourceKind == "Entry"
            ? source.Title.Contains(regenerated.SourceQuote, StringComparison.Ordinal) || source.Content.Contains(regenerated.SourceQuote, StringComparison.Ordinal)
            : explanation.Contains(regenerated.SourceQuote, StringComparison.Ordinal)
                || priorExplanations.Any(x => x.Contains(regenerated.SourceQuote, StringComparison.Ordinal))
                || snapshot?.Input.Answers.Any(x => x.Answer.Contains(regenerated.SourceQuote, StringComparison.Ordinal)) == true;
        if (!grounded) throw new TimelineFactConflictException("Clarification quote is not authentic evidence.");
        var relatedBefore = await Set<TimelineFactRelation>().AsNoTracking().Where(x => x.FactId == factId)
            .Select(x => x.RelatedFactId).Order().ToArrayAsync(ct);
        var ids = regenerated.RelatedIds.Concat(regenerated.Invalidations.Select(x => x.FactId)).Distinct().ToArray();
        var targets = await TimelineFactEvidence.Effective(this, source.TimelineId, source.EntryNumber).AsNoTracking()
            .Where(x => ids.Contains(x.Id)).OrderBy(x => x.Id).ToArrayAsync(ct);
        if (targets.Length != ids.Length) throw new TimelineFactConflictException("Clarification target is not effective or in scope.");
        var targetSources = await TimelineEntries.AsNoTracking().Where(x => targets.Select(t => t.EntryId).Contains(x.Id)).ToArrayAsync(ct);
        if (targets.Any(x => targetSources.All(s => s.Id != x.EntryId || TimelineFactEvidence.Fingerprint(s) != x.SourceFingerprint)))
            throw new TimelineFactConflictException("Clarification target source changed.");
        var invalidationIds = regenerated.Invalidations.Select(x => x.FactId).ToHashSet();
        var changed = fact.Claim != regenerated.Claim || fact.EntityKey != regenerated.EntityKey || fact.EntityType != regenerated.EntityType
            || fact.SourceQuote != regenerated.SourceQuote || fact.SourceKind != regenerated.SourceKind || fact.Status != regenerated.Status
            || fact.ConflictReason != regenerated.Reason || !relatedBefore.ToHashSet().SetEquals(regenerated.RelatedIds)
            || regenerated.Invalidations.Length != 0;
        var attempt = new TimelineFactClarificationAttempt { FactId = fact.Id, ActorId = actor, Explanation = explanation,
            InputVersion = fact.Version, OutputVersion = changed ? Guid.NewGuid() : fact.Version, Outcome = regenerated.Status,
            Changed = changed, RevisionId = currentRevision?.Id };
        TimelineFactClarificationRevision? result = null;
        TimelineFactJob? job = null;
        var acceptEntry = changed && regenerated.Status == "Accepted" && !await TimelineFacts.AnyAsync(x => x.EntryId == source.Id
            && x.Id != factId && (x.Status == "Draft" || x.Status == "Conflict"), ct);
        var after = fact;
        if (changed)
        {
            if (regenerated.Status == "Accepted" && (fact.Embedding is not null || fact.EmbeddedAtUtc is not null
                || fact.EmbeddingModel != "text-embedding-3-small" || await TimelineFactJobs.AnyAsync(x => x.FactId == fact.Id || x.WorkKey == $"embedding:{fact.Id:N}", ct)))
                throw new TimelineFactConflictException("Clarification cannot replace existing embedding evidence.");
            result = new TimelineFactClarificationRevision { FactId = fact.Id, GenerationId = generation, AdditionId = addition.Id,
                PriorVersion = fact.Version, Version = attempt.OutputVersion, PriorRevisionId = currentRevision?.Id,
                Claim = regenerated.Claim, EntityKey = regenerated.EntityKey, EntityType = regenerated.EntityType,
                SourceQuote = regenerated.SourceQuote, SourceKind = regenerated.SourceKind, Status = regenerated.Status,
                Reason = regenerated.Reason, RelatedJson = JsonSerializer.Serialize(regenerated.RelatedIds.Order().ToArray()),
                InvalidationsJson = JsonSerializer.Serialize(regenerated.Invalidations.OrderBy(x => x.FactId).ToArray()) };
            attempt.RevisionId = result.Id;
            after = await TimelineFacts.SingleAsync(x => x.Id == factId, ct);
            after.Claim = regenerated.Claim; after.EntityKey = regenerated.EntityKey; after.EntityType = regenerated.EntityType;
            after.SourceQuote = regenerated.SourceQuote; after.SourceKind = regenerated.SourceKind; after.Status = regenerated.Status;
            after.ConflictReason = regenerated.Reason; after.Version = attempt.OutputVersion;
            var old = await Set<TimelineFactRelation>().Where(x => x.FactId == factId).ToListAsync(ct);
            var wanted = regenerated.RelatedIds.ToHashSet();
            Set<TimelineFactRelation>().RemoveRange(old.Where(x => !wanted.Contains(x.RelatedFactId)));
            Set<TimelineFactRelation>().AddRange(wanted.Except(relatedBefore).Select(x => new TimelineFactRelation { FactId = factId, RelatedFactId = x }));
            foreach (var target in targets.Where(x => invalidationIds.Contains(x.Id)))
            {
                var tracked = await TimelineFacts.SingleAsync(x => x.Id == target.Id, ct);
                tracked.Valid = false; tracked.Status = "Invalidated"; tracked.InvalidatedAtUtc = attempt.AtUtc;
                tracked.InvalidatedByFactId = fact.Id; tracked.InvalidationClarificationRevisionId = result.Id;
            }
            if (acceptEntry) (await TimelineEntries.FindAsync([source.Id], ct))!.Status = "Accepted";
            if (regenerated.Status == "Accepted")
            {
                job = new TimelineFactJob { EntryId = source.Id, FactId = fact.Id, Kind = "Embedding",
                    WorkKey = $"embedding:{fact.Id:N}", SourceFingerprint = fact.SourceFingerprint };
                TimelineFactJobs.Add(job);
            }
            Set<TimelineFactClarificationRevision>().Add(result);
        }
        Set<TimelineFactClarificationAttempt>().Add(attempt);
        var trackedTimeline = await Timelines.FindAsync([timeline.Id], ct);
        if (Entry(trackedTimeline!).Property(x => x.FactRevision).OriginalValue != revision)
            throw new TimelineFactConflictException("Clarification timeline changed.");
        var targetAfter = targets.Where(x => invalidationIds.Contains(x.Id)).Select(x => JsonSerializer.Serialize(
            ChangeTracker.Entries<TimelineFact>().Single(e => e.Entity.Id == x.Id).Entity)).ToArray();
        stagedClarification = new(actor, administrator, factId, timeline.Id, source.Id, revision, Database.CurrentTransaction?.TransactionId,
            JsonSerializer.Serialize(fact), JsonSerializer.Serialize(after), JsonSerializer.Serialize(source),
            JsonSerializer.Serialize(new { additions, snapshot, priorExplanations }), JsonSerializer.Serialize(relatedBefore), targets.Select(x => JsonSerializer.Serialize(x)).ToArray(),
            targets.Select(x => x.Id).ToArray(), targetAfter, attempt, JsonSerializer.Serialize(attempt), result,
            result is null ? null : JsonSerializer.Serialize(result), job, job is null ? null : JsonSerializer.Serialize(job), acceptEntry);
    }

    private async Task ValidateClarificationAsync(CancellationToken ct)
    {
        var attempts = ChangeTracker.Entries<TimelineFactClarificationAttempt>().Where(x => x.State != EntityState.Unchanged).ToArray();
        var revisions = ChangeTracker.Entries<TimelineFactClarificationRevision>().Where(x => x.State != EntityState.Unchanged).ToArray();
        var stage = stagedClarification;
        if (stage is null)
        {
            if (attempts.Length != 0 || revisions.Length != 0) throw new TimelineFactConflictException("Clarification evidence is immutable and server staged.");
            return;
        }
        RequireReconciliationTransaction();
        if (Database.CurrentTransaction?.TransactionId != stage.TransactionId || attempts.Length != 1
            || attempts[0].State != EntityState.Added || !ReferenceEquals(attempts[0].Entity, stage.Attempt)
            || JsonSerializer.Serialize(attempts[0].Entity) != stage.AttemptJson
            || (stage.Result is null ? revisions.Length != 0 : revisions.Length != 1 || revisions[0].State != EntityState.Added
                || !ReferenceEquals(revisions[0].Entity, stage.Result) || JsonSerializer.Serialize(revisions[0].Entity) != stage.ResultJson))
            throw new TimelineFactConflictException("Clarification evidence changed.");
        var source = await TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == stage.EntryId, ct);
        var timeline = await Timelines.AsNoTracking().SingleAsync(x => x.Id == stage.TimelineId, ct);
        var current = await TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == stage.FactId, ct);
        if (!await SupportedContinuationActorAsync(timeline.ProjectId, stage.Actor, stage.Administrator, ct)) throw new UnauthorizedAccessException();
        var (snapshot, additions) = await ReadReconciliationEvidenceAsync(source, current.CreationReviewId!.Value, ct);
        var priorExplanations = await ReadClarificationHistoryAsync(current, ct);
        var related = await Set<TimelineFactRelation>().AsNoTracking().Where(x => x.FactId == stage.FactId)
            .Select(x => x.RelatedFactId).Order().ToArrayAsync(ct);
        var targets = await TimelineFactEvidence.Effective(this, source.TimelineId, source.EntryNumber).AsNoTracking()
            .Where(x => stage.TargetIds.Contains(x.Id)).OrderBy(x => x.Id).ToArrayAsync(ct);
        var sources = await TimelineEntries.AsNoTracking().Where(x => targets.Select(t => t.EntryId).Contains(x.Id)).ToArrayAsync(ct);
        var changedFacts = ChangeTracker.Entries<TimelineFact>().Where(x => x.State != EntityState.Unchanged).ToArray();
        var allowedTargetIds = stage.Result is null ? Array.Empty<Guid>() : JsonSerializer.Deserialize<ClarificationInvalidation[]>(stage.Result.InvalidationsJson)!.Select(x => x.FactId).ToArray();
        var changedTargets = changedFacts.Where(x => x.Entity.Id != stage.FactId).OrderBy(x => x.Entity.Id).ToArray();
        var factChange = changedFacts.SingleOrDefault(x => x.Entity.Id == stage.FactId);
        var jobs = ChangeTracker.Entries<TimelineFactJob>().Where(x => x.State != EntityState.Unchanged).ToArray();
        if (JsonSerializer.Serialize(source) != stage.Source || timeline.FactRevision != stage.Revision
            || JsonSerializer.Serialize(current) != stage.BeforeFact || JsonSerializer.Serialize(new { additions, snapshot, priorExplanations }) != stage.Evidence
            || JsonSerializer.Serialize(related) != stage.RelatedBefore || !targets.Select(x => JsonSerializer.Serialize(x)).SequenceEqual(stage.TargetBefore)
            || targets.Any(x => sources.All(s => s.Id != x.EntryId || TimelineFactEvidence.Fingerprint(s) != x.SourceFingerprint))
            || !changedTargets.Select(x => x.Entity.Id).ToHashSet().SetEquals(allowedTargetIds)
            || !changedTargets.Select(x => JsonSerializer.Serialize(x.Entity)).SequenceEqual(stage.TargetAfter)
            || changedTargets.Any(x => x.State != EntityState.Modified || !ExactChanges(x, targets.Single(t => t.Id == x.Entity.Id)))
            || (stage.Result is null ? factChange is not null : factChange is null || factChange.State != EntityState.Modified
                || JsonSerializer.Serialize(factChange.Entity) != stage.AfterFact || !ExactChanges(factChange, current))
            || (stage.Job is null ? jobs.Length != 0 : jobs.Length != 1 || jobs[0].State != EntityState.Added
                || !ReferenceEquals(jobs[0].Entity, stage.Job) || JsonSerializer.Serialize(jobs[0].Entity) != stage.JobJson))
            throw new TimelineFactConflictException("Clarification evidence changed; refresh.");
        var relationChanges = ChangeTracker.Entries<TimelineFactRelation>().Where(x => x.State != EntityState.Unchanged).ToArray();
        var wanted = stage.Result is null ? related : JsonSerializer.Deserialize<Guid[]>(stage.Result.RelatedJson)!;
        var added = wanted.Except(related).ToHashSet(); var removed = related.Except(wanted).ToHashSet();
        if (relationChanges.Length != added.Count + removed.Count || relationChanges.Any(x => x.Entity.FactId != stage.FactId
            || !(x.State == EntityState.Added && added.Contains(x.Entity.RelatedFactId)
                || x.State == EntityState.Deleted && removed.Contains(x.Entity.RelatedFactId))))
            throw new TimelineFactConflictException("Clarification relations changed.");
        var entryChange = ChangeTracker.Entries<TimelineEntry>().SingleOrDefault(x => x.Entity.Id == stage.EntryId);
        if (stage.AcceptEntry && (entryChange is null || entryChange.State != EntityState.Modified || !ExactChanges(entryChange, source)))
            throw new TimelineFactConflictException("Clarification entry transition changed.");
        if (stage.AcceptEntry != (stage.Result?.Status == "Accepted" && !await TimelineFacts.AnyAsync(x => x.EntryId == stage.EntryId
            && x.Id != stage.FactId && (x.Status == "Draft" || x.Status == "Conflict"), ct)))
            throw new TimelineFactConflictException("Clarification pending state changed.");
        if (ChangeTracker.Entries().Any(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
            && !(x.Entity is TimelineFactClarificationAttempt a && ReferenceEquals(a, stage.Attempt)
                || x.Entity is TimelineFactClarificationRevision r && ReferenceEquals(r, stage.Result)
                || x.Entity is TimelineFact f && (f.Id == stage.FactId || allowedTargetIds.Contains(f.Id))
                || x.Entity is TimelineFactRelation || x.Entity is TimelineFactJob j && ReferenceEquals(j, stage.Job)
                || x.Entity is TimelineEntry e && e.Id == stage.EntryId && stage.AcceptEntry && x.State == EntityState.Modified
                    && e.Status == "Accepted" && x.Properties.All(p => !p.IsModified || p.Metadata.Name == "Status"))))
            throw new TimelineFactConflictException("Clarification contains unrelated changes.");
    }

    // Check both current values and the original-value/change flags EF will actually persist.
    private static bool ExactChanges<T>(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<T> change, T baseline) where T : class
    {
        foreach (var property in change.Properties)
        {
            var member = property.Metadata.PropertyInfo;
            if (member is null) return false;
            var original = member.GetValue(baseline);
            var comparer = property.Metadata.GetValueComparer();
            bool Equal(object? a, object? b) => comparer is null ? Equals(a, b) : comparer.Equals(a, b);
            if (!Equal(property.OriginalValue, original) || property.IsModified != !Equal(property.CurrentValue, original)) return false;
        }
        return true;
    }
}
