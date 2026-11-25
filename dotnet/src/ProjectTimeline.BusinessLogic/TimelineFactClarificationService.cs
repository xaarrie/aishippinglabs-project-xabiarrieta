using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Reports the outcome and persisted identities of a fact clarification attempt.</summary>
/// <param name="FactId">Identifier of the fact that was clarified.</param>
/// <param name="Status">Reconciliation status returned for the regenerated candidate.</param>
/// <param name="Reason">Optional explanation of the decision.</param>
/// <param name="RelatedIds">Facts identified as related by the decision.</param>
/// <param name="AttemptId">Identifier of the saved clarification attempt.</param>
/// <param name="RevisionId">Identifier of the fact revision, when one was created.</param>
/// <param name="Changed">Whether the saved attempt changed the fact state.</param>
/// <param name="FactVersion">Fact version recorded as the output of this attempt.</param>
/// <param name="TimelineRevision">Timeline fact revision after accounting for the attempt.</param>
public sealed record TimelineFactClarificationResult(
    Guid FactId,
    string Status,
    string? Reason,
    IReadOnlyList<Guid> RelatedIds,
    Guid AttemptId,
    Guid? RevisionId,
    bool Changed,
    Guid FactVersion,
    long TimelineRevision);

/// <summary>Regenerates and reconciles a current conflicting fact from a bounded explanation.</summary>
public sealed class TimelineFactClarificationService(ProjectTimelineDbContext db, Func<CustomOpenAIClient> createClient)
{
    /// <summary>Runs isolated reconciliation, then records the attempt only if its inputs remain current.</summary>
    public async Task<TimelineFactClarificationResult> ClarifyAsync(TimelineFactScope scope, Guid factId, Guid actor,
        bool administrator, string explanation, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(explanation) || explanation.Length > 4000) throw new ArgumentException("A bounded explanation is required.");
        ct.ThrowIfCancellationRequested();

        // A captured admin flag does not override persisted account status or role.
        var admin = administrator && await db.Users.AsNoTracking().AnyAsync(x => x.Id == actor && x.IsActive && x.UserRole.RoleName == "Admin", ct);
        var search = new TimelineFactSearch(db, scope, actor, admin);
        var source = await search.AuthorizePlanningAsync(ct);
        var fact = await db.TimelineFacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == factId && x.EntryId == scope.EntryId, ct)
            ?? throw new KeyNotFoundException();
        if (fact.Status != "Conflict" || !fact.Valid || fact.CreationReviewId is not Guid generation || source.Status == "Accepted")
            throw new TimelineFactConflictException("A current conflict is required.");
        var fingerprint = TimelineFactEvidence.Fingerprint(source);
        var revision = await db.Timelines.AsNoTracking().Where(x => x.Id == scope.TimelineId).Select(x => x.FactRevision).SingleAsync(ct);
        var evidence = await db.ReadReconciliationEvidenceAsync(source, generation, ct);
        var proof = JsonSerializer.Serialize(evidence);
        // Audit is used only to authenticate and recheck the current fact; it is never model input.
        var priorExplanations = await db.ReadClarificationHistoryAsync(fact, ct);
        var tools = new TimelineFactIsolatedReconciliationTools(db, search);
        ClarificationRegeneration decision;
        try
        {
            var agent = new TimelineFactIsolatedReconciliationAgent(createClient());
            // Regenerate from the current fact and explanation before looking for related evidence.
            var candidate = await agent.RegenerateAsync(ToAgent(fact), source.Title, source.Content, explanation, ct);
            var verdict = await agent.ReconcileAsync(candidate, true, tools, ct);
            decision = new(candidate.Claim, candidate.EntityKey, candidate.EntityType, candidate.SourceQuote, candidate.SourceKind,
                verdict.Status, verdict.Reason, verdict.RelatedIds, verdict.Invalidations);
        }
        catch (Exception ex) when (ex is not (UnauthorizedAccessException or KeyNotFoundException or TimelineFactConflictException or OperationCanceledException or TimelineFactProviderException))
        {
            throw new TimelineFactProviderException("Unavailable");
        }

        ct.ThrowIfCancellationRequested();
        // Re-read source, fact and evidence under the write transaction, after the provider calls.
        IDbContextTransaction? transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
            : null;
        await using (transaction)
        {
            var freshSource = await search.AuthorizePlanningAsync(ct);
            var freshFact = await db.TimelineFacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fact.Id && x.EntryId == scope.EntryId, ct);
            var freshPrior = freshFact is null ? null : await db.ReadClarificationHistoryAsync(freshFact, ct);
            if (freshFact is null || JsonSerializer.Serialize(freshFact) != JsonSerializer.Serialize(fact)
                || TimelineFactEvidence.Fingerprint(freshSource) != fingerprint || freshSource.Status != source.Status
                || JsonSerializer.Serialize(await db.ReadReconciliationEvidenceAsync(freshSource, generation, ct)) != proof
                || freshPrior is null || !priorExplanations.SequenceEqual(freshPrior)) throw Changed();

            // Also recheck evidence read by the reconciliation tools before staging the decision.
            await tools.RevalidateAsync(ct);
            await db.StageClarificationAsync(fact.Id, actor, admin, fact.Version, revision, explanation, decision, ct);
            var attempt = db.ChangeTracker.Entries<TimelineFactClarificationAttempt>().Single(x => x.State == EntityState.Added).Entity;
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return new(fact.Id, decision.Status, decision.Reason, decision.RelatedIds, attempt.Id, attempt.RevisionId,
                attempt.Changed, attempt.OutputVersion, revision + (attempt.Changed ? 1 : 0));
        }
    }

    /// <summary>Projects only the fact fields needed by the reconciliation agent.</summary>
    private static TimelineFactIsolatedReconciliationAgent.Fact ToAgent(TimelineFact fact) =>
        new(fact.Id, fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote, fact.SourceKind);

    /// <summary>Reports stale clarification evidence as a refreshable conflict.</summary>
    private static TimelineFactConflictException Changed() => new("Clarification evidence changed; refresh.");
}
