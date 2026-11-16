using System.Data;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

public sealed partial class TimelineFactService
{
    // Explicit discard of unsupported findings, not regeneration or acceptance. Authentication
    // supplies actor/admin; the request supplies only scope and the exact observed generation.
    public async Task<Guid> ContinueSupportedAsync(TimelineFactScope scope, Guid actorId, bool administrator,
        Guid expectedGenerationId, CancellationToken ct = default)
    {
        EnsureClean();
        await using var tx = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        try
        {
            var isAdmin = administrator && await db.Users.AnyAsync(x => x.Id == actorId && x.UserRole.RoleName == "Admin", ct);
            var (timeline, source) = await LoadScopeAsync(scope, actorId, isAdmin, ct);
            var authorAdmin = await db.Users.AnyAsync(x => x.Id == source.AuthorId && x.UserRole.RoleName == "Admin", ct);
            if (!await db.Users.AnyAsync(x => x.Id == source.AuthorId && x.IsActive, ct)
                || !await new ProjectAuthorization(db).CanWriteAsync(scope.ProjectId, source.AuthorId, authorAdmin, ct))
                throw Conflict("Source author cannot write this project.");
            await db.RequireUnreconciledFactSourceAsync(source.Id, ct);
            var current = await db.TimelineFactJobs.Where(x => x.EntryId == source.Id && x.Kind == "Extraction"
                && x.State != "Superseded").ToListAsync(ct);
            if (current.Count != 1 || current[0].Id != expectedGenerationId)
                throw Conflict("Generation changed; refresh before continuing.");
            var predecessor = current[0];
            await db.Entry(predecessor).ReloadAsync(ct);
            if (predecessor.State != "Failed" || predecessor.ExtractionFeedbackJson is null
                || predecessor.SourceFingerprint != TimelineFactEvidence.Fingerprint(source)
                || predecessor.ExtractionRevision is null || checked(predecessor.ExtractionRevision.Value + 1) != timeline.FactRevision
                || predecessor.LastErrorCode is not null || predecessor.NextAttemptAtUtc is not null
                || predecessor.LeaseOwner is not null || predecessor.LeaseExpiresAtUtc is not null
                || predecessor.ExtractionResultHash is not null || predecessor.ExtractionSupportJson is not null
                || !TimelineFactEvidence.ExtractionKey(predecessor)
                || await db.TimelineEntryClarifications.AnyAsync(x => x.GenerationId == predecessor.Id, ct)
                || await db.TimelineFactProposals.AnyAsync(x => x.EntryId == source.Id && x.Status != "Superseded", ct))
                throw Conflict("Only the unchanged rejected generation can continue.");
            var snapshot = await db.ReadExtractionInputAsync(predecessor, source, ct);
            var feedback = TimelineExtractionFeedbackCodec.Decode(predecessor.ExtractionFeedbackJson);
            // Validate the entire original envelope before superseding anything, including excluded evidence.
            TimelineSupportedContinuationEvidence.Reconstruct(feedback, predecessor, source, snapshot.Input, snapshot.Input);
            var successor = TimelineFactProcessing.NewExtractionJob(source);
            successor.WorkKey = $"extraction:{source.Id:N}:{successor.Id:N}";
            await db.StageExtractionInputAsync(successor, source, predecessor.Id, ct);
            await db.SupersedeFactProposalsAsync(source.Id, includeGeneration: true, ct);
            db.TimelineFactJobs.Add(successor);
            await SaveAsync(ct);
            // This save's baseline is post-supersession. No Running state or synthetic lease is used.
            await db.StageSupportedExtractionCompletionAsync(successor.Id, actorId, isAdmin, ct);
            await SaveAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return successor.Id;
        }
        catch (Exception ex) when (IsPostgresTransactionConflict(ex))
        {
            throw Conflict("Concurrent timeline change; refresh before continuing.");
        }
    }
}
