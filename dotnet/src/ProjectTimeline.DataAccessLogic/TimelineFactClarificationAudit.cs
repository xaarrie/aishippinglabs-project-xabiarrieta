using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace ProjectTimeline.DataAccessLogic;

/// <summary>Records an append-only version of a fact produced by a substantive clarification.</summary>
/// <remarks>Revisions refer back to the original generation and addition; they do not replace that extraction evidence.</remarks>
public sealed class TimelineFactClarificationRevision
{
    /// <summary>Gets or sets the audit revision identifier.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the fact being clarified.</summary>
    public Guid FactId { get; set; }

    /// <summary>Gets or sets the original extraction generation.</summary>
    public Guid GenerationId { get; set; }

    /// <summary>Gets or sets the addition that originally produced the fact.</summary>
    public Guid AdditionId { get; set; }

    /// <summary>Gets or sets the fact version before clarification.</summary>
    public Guid PriorVersion { get; set; }

    /// <summary>Gets or sets the fact version produced by clarification.</summary>
    public Guid Version { get; set; }

    /// <summary>Gets or sets the previous clarification revision, or null for the first revision.</summary>
    public Guid? PriorRevisionId { get; set; }

    /// <summary>Gets or sets the revised claim.</summary>
    public string Claim { get; set; } = "";

    /// <summary>Gets or sets the revised entity key.</summary>
    public string EntityKey { get; set; } = "";

    /// <summary>Gets or sets the revised entity classification.</summary>
    public string EntityType { get; set; } = "";

    /// <summary>Gets or sets the literal passage supporting the revised claim.</summary>
    public string SourceQuote { get; set; } = "";

    /// <summary>Gets or sets whether the supporting passage came from the entry or clarification evidence.</summary>
    public string SourceKind { get; set; } = "";

    /// <summary>Gets or sets the fact status resulting from clarification.</summary>
    public string Status { get; set; } = "";

    /// <summary>Gets or sets the reason for any remaining conflict.</summary>
    public string? Reason { get; set; }

    /// <summary>Gets or sets the serialized identifiers of related facts after clarification.</summary>
    public string RelatedJson { get; set; } = "[]";

    /// <summary>Gets or sets the serialized invalidation targets and reasons produced by this revision.</summary>
    public string InvalidationsJson { get; set; } = "[]";
}

/// <summary>Records an append-only clarification attempt, even when the fact does not change.</summary>
public sealed class TimelineFactClarificationAttempt
{
    /// <summary>Gets or sets the attempt identifier.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the fact the actor attempted to clarify.</summary>
    public Guid FactId { get; set; }

    /// <summary>Gets or sets the account that submitted the explanation.</summary>
    public Guid ActorId { get; set; }

    /// <summary>Gets or sets when the attempt was recorded, in UTC.</summary>
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Gets or sets the actor's explanation.</summary>
    public string Explanation { get; set; } = "";

    /// <summary>Gets or sets the fact version the actor clarified.</summary>
    public Guid InputVersion { get; set; }

    /// <summary>Gets or sets the resulting fact version, unchanged for a no-op attempt.</summary>
    public Guid OutputVersion { get; set; }

    /// <summary>Gets or sets the resulting or current revision, or null for a no-op against the original fact.</summary>
    public Guid? RevisionId { get; set; }

    /// <summary>Gets or sets the resulting workflow status.</summary>
    public string Outcome { get; set; } = "";

    /// <summary>Gets or sets whether the attempt produced a new revision.</summary>
    public bool Changed { get; set; }
}

/// <summary>Links an authenticated explanation to its exact durable provenance.</summary>
/// <param name="FactId">The clarified fact.</param>
/// <param name="GenerationId">The original extraction generation.</param>
/// <param name="AdditionId">The original generated addition.</param>
/// <param name="RevisionId">The revision the attempt belongs to, if any.</param>
/// <param name="AttemptId">The audited attempt identifier.</param>
/// <param name="Explanation">The actor's recorded explanation.</param>
internal sealed record ClarificationHistoryEvidence(
    Guid FactId, Guid GenerationId, Guid AdditionId, Guid? RevisionId, Guid AttemptId, string Explanation);

/// <summary>Describes a fact invalidation proposed by a clarification result.</summary>
/// <param name="FactId">The fact targeted by the invalidation.</param>
/// <param name="Reason">The proposed reason for invalidating the target.</param>
internal sealed record ClarificationInvalidation(Guid FactId, string Reason);

/// <summary>Describes the regenerated fact and the associated changes proposed for a clarification.</summary>
/// <param name="Claim">The regenerated assertion.</param>
/// <param name="EntityKey">The regenerated entity key.</param>
/// <param name="EntityType">The regenerated entity classification.</param>
/// <param name="SourceQuote">The proposed literal evidence for the regenerated assertion.</param>
/// <param name="SourceKind">The source of that evidence: the entry or clarification.</param>
/// <param name="Status">The proposed Accepted or Conflict status.</param>
/// <param name="Reason">The conflict explanation, when applicable.</param>
/// <param name="RelatedIds">The proposed related fact identifiers.</param>
/// <param name="Invalidations">The proposed invalidation targets and reasons.</param>
internal sealed record ClarificationRegeneration(
    string Claim, string EntityKey, string EntityType, string SourceQuote, string SourceKind,
    string Status, string? Reason, Guid[] RelatedIds, ClarificationInvalidation[] Invalidations);

/// <remarks>Fact clarification preserves authenticated audit history and checks changes against the staged result.</remarks>
public sealed partial class ProjectTimelineDbContext
{
    /// <summary>Captures the baseline and exact permissible writes for one staged clarification.</summary>
    /// <param name="Actor">The account submitting the explanation.</param>
    /// <param name="Administrator">Whether the caller claims administrator access for the actor.</param>
    /// <param name="FactId">The fact being clarified.</param>
    /// <param name="TimelineId">The containing timeline.</param>
    /// <param name="EntryId">The source entry.</param>
    /// <param name="Revision">The baseline timeline revision.</param>
    /// <param name="TransactionId">The transaction identity at staging, when present.</param>
    /// <param name="BeforeFact">The serialized persisted fact.</param>
    /// <param name="AfterFact">The serialized staged fact.</param>
    /// <param name="Source">The serialized source entry.</param>
    /// <param name="Evidence">The serialized baseline ledger, input snapshot and prior explanations.</param>
    /// <param name="RelatedBefore">The serialized baseline related fact identifiers.</param>
    /// <param name="TargetBefore">The serialized baseline facts for all proposed related or invalidated targets.</param>
    /// <param name="TargetIds">The identifiers of all proposed related or invalidated targets.</param>
    /// <param name="TargetAfter">The serialized staged facts for the targets being invalidated.</param>
    /// <param name="Attempt">The exact staged audit attempt.</param>
    /// <param name="AttemptJson">The serialized staged audit attempt.</param>
    /// <param name="Result">The exact staged revision when the attempt changes the fact, if any.</param>
    /// <param name="ResultJson">The serialized staged revision, if any.</param>
    /// <param name="Job">The exact staged embedding job, if any.</param>
    /// <param name="JobJson">The serialized staged embedding job, if any.</param>
    /// <param name="AcceptEntry">Whether the entry must be accepted with this result.</param>
    private sealed record ClarificationStage(
        Guid Actor, bool Administrator, Guid FactId, Guid TimelineId, Guid EntryId,
        long Revision, Guid? TransactionId, string BeforeFact, string AfterFact, string Source, string Evidence,
        string RelatedBefore, string[] TargetBefore, Guid[] TargetIds, string[] TargetAfter,
        TimelineFactClarificationAttempt Attempt, string AttemptJson,
        TimelineFactClarificationRevision? Result, string? ResultJson, TimelineFactJob? Job, string? JobJson,
        bool AcceptEntry);

    private ClarificationStage? stagedClarification;

    /// <summary>Reads only the explanations authenticated against the fact's current version and revision chain.</summary>
    internal async Task<string[]> ReadClarificationHistoryAsync(TimelineFact fact, CancellationToken ct) =>
        (await ReadClarificationHistoryEvidenceAsync(fact, ct)).Select(x => x.Explanation).ToArray();

    /// <summary>Walks and verifies the bounded clarification history, retaining each explanation's provenance.</summary>
    internal async Task<ClarificationHistoryEvidence[]> ReadClarificationHistoryEvidenceAsync(TimelineFact fact, CancellationToken ct)
    {
        if (fact.CreationReviewId is not Guid generation || fact.AdditionId != fact.Id)
            throw new TimelineFactConflictException("Clarification provenance changed.");

        // Anchor the current version to its original addition before walking the revision chain.
        var addition = await TimelineFactAdditions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == fact.Id && x.ProposalId == generation, ct)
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
                if (!FactText(attempt.Explanation, 4000))
                    throw new TimelineFactConflictException("Clarification history is invalid.");

                if (attempt.Changed)
                    changedAttempts++;

                serializedBytes += JsonSerializer.SerializeToUtf8Bytes(attempt.Explanation).Length + (explanations.Count == 0 ? 0 : 1);
                if (serializedBytes > 768 * 1024)
                    throw new TimelineFactConflictException("Clarification history exceeds the structured input budget.");

                explanations.Add(new(fact.Id, generation, addition.Id, revisionId, attempt.Id, attempt.Explanation));
            }

            if (revision is not null && changedAttempts != 1)
                throw new TimelineFactConflictException("Clarification history is invalid.");

            if (revision is null)
                break;

            version = revision.PriorVersion;
            revision = revision.PriorRevisionId is Guid priorId
                ? await Set<TimelineFactClarificationRevision>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == priorId, ct)
                    ?? throw new TimelineFactConflictException("Clarification revision chain changed.")
                : null; // Read no-op attempts bound to the original version as well.
        }

        return explanations.ToArray();
    }

    /// <summary>Stages an audited clarification and any grounded fact, relation, invalidation or embedding changes.</summary>
    internal async Task StageClarificationAsync(
        Guid factId, Guid actor, bool administrator, Guid version, long revision,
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

        // Start from persisted evidence rather than relying on previously tracked unchanged entities.
        ChangeTracker.Clear();
        var fact = await TimelineFacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == factId, ct)
            ?? throw new TimelineFactConflictException("Fact not found.");
        var source = await TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == fact.EntryId, ct);
        var timeline = await Timelines.AsNoTracking().SingleAsync(x => x.Id == source.TimelineId, ct);
        if (!await SupportedContinuationActorAsync(timeline.ProjectId, actor, administrator, ct))
            throw new UnauthorizedAccessException();

        if (fact.Status != "Conflict" || !fact.Valid || fact.Version != version || timeline.FactRevision != revision
            || source.Status == "Accepted" || fact.CreationReviewId is not Guid generation || fact.AdditionId != fact.Id
            || fact.SourceFingerprint != TimelineFactEvidence.Fingerprint(source) || fact.ExtractionJobId is not null
            || fact.CandidateKey is not null || fact.InvalidationReviewId is not null || fact.InvalidatedByFactId is not null
            || fact.InvalidationClarificationRevisionId is not null || fact.InvalidatedAtUtc is not null)
            throw new TimelineFactConflictException("Clarification source, scope or fact changed.");

        // Verify both the generation ledger and the history before accepting a regenerated quote.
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
        if (!grounded)
            throw new TimelineFactConflictException("Clarification quote is not authentic evidence.");

        // Relations and invalidations are limited to effective facts at this point in the same timeline.
        var relatedBefore = await Set<TimelineFactRelation>().AsNoTracking().Where(x => x.FactId == factId)
            .Select(x => x.RelatedFactId).Order().ToArrayAsync(ct);
        var ids = regenerated.RelatedIds.Concat(regenerated.Invalidations.Select(x => x.FactId)).Distinct().ToArray();
        var targets = await TimelineFactEvidence.Effective(this, source.TimelineId, source.EntryNumber).AsNoTracking()
            .Where(x => ids.Contains(x.Id)).OrderBy(x => x.Id).ToArrayAsync(ct);
        if (targets.Length != ids.Length)
            throw new TimelineFactConflictException("Clarification target is not effective or in scope.");

        var targetSources = await TimelineEntries.AsNoTracking().Where(x => targets.Select(t => t.EntryId).Contains(x.Id)).ToArrayAsync(ct);
        if (targets.Any(x => targetSources.All(s => s.Id != x.EntryId || TimelineFactEvidence.Fingerprint(s) != x.SourceFingerprint)))
            throw new TimelineFactConflictException("Clarification target source changed.");

        var invalidationIds = regenerated.Invalidations.Select(x => x.FactId).ToHashSet();
        var changed = fact.Claim != regenerated.Claim || fact.EntityKey != regenerated.EntityKey || fact.EntityType != regenerated.EntityType
            || fact.SourceQuote != regenerated.SourceQuote || fact.SourceKind != regenerated.SourceKind || fact.Status != regenerated.Status
            || fact.ConflictReason != regenerated.Reason || !relatedBefore.ToHashSet().SetEquals(regenerated.RelatedIds)
            || regenerated.Invalidations.Length != 0;

        // Record the attempt even when the fact, relations and invalidations do not change.
        var attempt = new TimelineFactClarificationAttempt
        {
            FactId = fact.Id,
            ActorId = actor,
            Explanation = explanation,
            InputVersion = fact.Version,
            OutputVersion = changed ? Guid.NewGuid() : fact.Version,
            Outcome = regenerated.Status,
            Changed = changed,
            RevisionId = currentRevision?.Id
        };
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

            result = new TimelineFactClarificationRevision
            {
                FactId = fact.Id,
                GenerationId = generation,
                AdditionId = addition.Id,
                PriorVersion = fact.Version,
                Version = attempt.OutputVersion,
                PriorRevisionId = currentRevision?.Id,
                Claim = regenerated.Claim,
                EntityKey = regenerated.EntityKey,
                EntityType = regenerated.EntityType,
                SourceQuote = regenerated.SourceQuote,
                SourceKind = regenerated.SourceKind,
                Status = regenerated.Status,
                Reason = regenerated.Reason,
                RelatedJson = JsonSerializer.Serialize(regenerated.RelatedIds.Order().ToArray()),
                InvalidationsJson = JsonSerializer.Serialize(regenerated.Invalidations.OrderBy(x => x.FactId).ToArray())
            };
            attempt.RevisionId = result.Id;
            after = await TimelineFacts.SingleAsync(x => x.Id == factId, ct);
            after.Claim = regenerated.Claim;
            after.EntityKey = regenerated.EntityKey;
            after.EntityType = regenerated.EntityType;
            after.SourceQuote = regenerated.SourceQuote;
            after.SourceKind = regenerated.SourceKind;
            after.Status = regenerated.Status;
            after.ConflictReason = regenerated.Reason;
            after.Version = attempt.OutputVersion;

            var old = await Set<TimelineFactRelation>().Where(x => x.FactId == factId).ToListAsync(ct);
            var wanted = regenerated.RelatedIds.ToHashSet();
            Set<TimelineFactRelation>().RemoveRange(old.Where(x => !wanted.Contains(x.RelatedFactId)));
            Set<TimelineFactRelation>().AddRange(wanted.Except(relatedBefore).Select(x => new TimelineFactRelation { FactId = factId, RelatedFactId = x }));

            // Record the current fact and revision as the direct cause of each invalidation.
            foreach (var target in targets.Where(x => invalidationIds.Contains(x.Id)))
            {
                var tracked = await TimelineFacts.SingleAsync(x => x.Id == target.Id, ct);
                tracked.Valid = false;
                tracked.Status = "Invalidated";
                tracked.InvalidatedAtUtc = attempt.AtUtc;
                tracked.InvalidatedByFactId = fact.Id;
                tracked.InvalidationClarificationRevisionId = result.Id;
            }

            if (acceptEntry)
                (await TimelineEntries.FindAsync([source.Id], ct))!.Status = "Accepted";

            if (regenerated.Status == "Accepted")
            {
                job = new TimelineFactJob
                {
                    EntryId = source.Id,
                    FactId = fact.Id,
                    Kind = "Embedding",
                    WorkKey = $"embedding:{fact.Id:N}",
                    SourceFingerprint = fact.SourceFingerprint
                };
                TimelineFactJobs.Add(job);
            }

            Set<TimelineFactClarificationRevision>().Add(result);
        }

        Set<TimelineFactClarificationAttempt>().Add(attempt);
        var trackedTimeline = await Timelines.FindAsync([timeline.Id], ct);
        if (Entry(trackedTimeline!).Property(x => x.FactRevision).OriginalValue != revision)
            throw new TimelineFactConflictException("Clarification timeline changed.");

        // Freeze the baseline and exact tracked result so the save guard can reject later edits.
        var targetAfter = targets.Where(x => invalidationIds.Contains(x.Id)).Select(x => JsonSerializer.Serialize(
            ChangeTracker.Entries<TimelineFact>().Single(e => e.Entity.Id == x.Id).Entity)).ToArray();
        stagedClarification = new(
            actor, administrator, factId, timeline.Id, source.Id, revision, Database.CurrentTransaction?.TransactionId,
            JsonSerializer.Serialize(fact), JsonSerializer.Serialize(after), JsonSerializer.Serialize(source),
            JsonSerializer.Serialize(new { additions, snapshot, priorExplanations }), JsonSerializer.Serialize(relatedBefore),
            targets.Select(x => JsonSerializer.Serialize(x)).ToArray(), targets.Select(x => x.Id).ToArray(),
            targetAfter, attempt, JsonSerializer.Serialize(attempt), result, result is null ? null : JsonSerializer.Serialize(result),
            job, job is null ? null : JsonSerializer.Serialize(job), acceptEntry);
    }

    /// <summary>Verifies the staged audit rows and all tracked writes against the current source and evidence.</summary>
    private async Task ValidateClarificationAsync(CancellationToken ct)
    {
        var attempts = ChangeTracker.Entries<TimelineFactClarificationAttempt>().Where(x => x.State != EntityState.Unchanged).ToArray();
        var revisions = ChangeTracker.Entries<TimelineFactClarificationRevision>().Where(x => x.State != EntityState.Unchanged).ToArray();
        var stage = stagedClarification;
        if (stage is null)
        {
            if (attempts.Length != 0 || revisions.Length != 0)
                throw new TimelineFactConflictException("Clarification evidence is immutable and server staged.");

            return;
        }

        RequireReconciliationTransaction();
        if (Database.CurrentTransaction?.TransactionId != stage.TransactionId || attempts.Length != 1
            || attempts[0].State != EntityState.Added || !ReferenceEquals(attempts[0].Entity, stage.Attempt)
            || JsonSerializer.Serialize(attempts[0].Entity) != stage.AttemptJson
            || (stage.Result is null ? revisions.Length != 0 : revisions.Length != 1 || revisions[0].State != EntityState.Added
                || !ReferenceEquals(revisions[0].Entity, stage.Result) || JsonSerializer.Serialize(revisions[0].Entity) != stage.ResultJson))
            throw new TimelineFactConflictException("Clarification evidence changed.");

        // Re-read the authorization and evidence that justified the staged writes.
        var source = await TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == stage.EntryId, ct);
        var timeline = await Timelines.AsNoTracking().SingleAsync(x => x.Id == stage.TimelineId, ct);
        var current = await TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == stage.FactId, ct);
        if (!await SupportedContinuationActorAsync(timeline.ProjectId, stage.Actor, stage.Administrator, ct))
            throw new UnauthorizedAccessException();

        var (snapshot, additions) = await ReadReconciliationEvidenceAsync(source, current.CreationReviewId!.Value, ct);
        var priorExplanations = await ReadClarificationHistoryAsync(current, ct);
        var related = await Set<TimelineFactRelation>().AsNoTracking().Where(x => x.FactId == stage.FactId)
            .Select(x => x.RelatedFactId).Order().ToArrayAsync(ct);
        var targets = await TimelineFactEvidence.Effective(this, source.TimelineId, source.EntryNumber).AsNoTracking()
            .Where(x => stage.TargetIds.Contains(x.Id)).OrderBy(x => x.Id).ToArrayAsync(ct);
        var sources = await TimelineEntries.AsNoTracking().Where(x => targets.Select(t => t.EntryId).Contains(x.Id)).ToArrayAsync(ct);
        var changedFacts = ChangeTracker.Entries<TimelineFact>().Where(x => x.State != EntityState.Unchanged).ToArray();
        var allowedTargetIds = stage.Result is null
            ? Array.Empty<Guid>()
            : JsonSerializer.Deserialize<ClarificationInvalidation[]>(stage.Result.InvalidationsJson)!.Select(x => x.FactId).ToArray();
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

        // Check the exact relation delta, not just the number of changed rows.
        var relationChanges = ChangeTracker.Entries<TimelineFactRelation>().Where(x => x.State != EntityState.Unchanged).ToArray();
        var wanted = stage.Result is null ? related : JsonSerializer.Deserialize<Guid[]>(stage.Result.RelatedJson)!;
        var added = wanted.Except(related).ToHashSet();
        var removed = related.Except(wanted).ToHashSet();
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

    /// <summary>Checks that tracked originals match the baseline and EF flags exactly the differing current values.</summary>
    private static bool ExactChanges<T>(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<T> change, T baseline)
        where T : class
    {
        foreach (var property in change.Properties)
        {
            var member = property.Metadata.PropertyInfo;
            if (member is null)
                return false;

            var original = member.GetValue(baseline);
            var comparer = property.Metadata.GetValueComparer();

            // Apply the same property equality semantics that EF uses to detect changes.
            bool Equal(object? a, object? b) => comparer is null ? Equals(a, b) : comparer.Equals(a, b);
            if (!Equal(property.OriginalValue, original) || property.IsModified != !Equal(property.CurrentValue, original))
                return false;
        }

        return true;
    }
}
