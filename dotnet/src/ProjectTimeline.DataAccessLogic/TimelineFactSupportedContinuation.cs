using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ProjectTimeline.DataAccessLogic;

// Pure reconstruction shared by preflight and the trusted completion guard. Feedback quotes are
// diagnostic model output, not evidence. Validate even findings that the user will discard.
public static class TimelineSupportedContinuationEvidence
{
    public static IReadOnlyList<(TimelineFact Candidate, TimelineExtractionSupport Support)> Reconstruct(
        TimelineExtractionFeedback feedback, TimelineFactJob predecessor, TimelineEntry source,
        TimelineEntryExtractionInput original, TimelineEntryExtractionInput successor)
    {
        TimelineExtractionFeedbackCodec.Validate(feedback, predecessor, source, original);
        if (feedback.Disposition != "Rejected" || feedback.Questions.Count != 0
            || !original.Answers.SequenceEqual(successor.Answers)
            || original.EffectiveFingerprint != successor.EffectiveFingerprint
            || feedback.Findings.Select(x => (x.Claim, x.EntityKey, x.EntityType)).Distinct().Count() != feedback.Findings.Count)
            throw new TimelineFactConflictException("Only an unambiguous rejected batch without questions can continue.");
        var oldSpans = TimelineExtractionEvidence.Create(source.Title, source.Content, source.Id, original)
            .ToDictionary(x => x.Id, StringComparer.Ordinal);
        var newSpans = TimelineExtractionEvidence.Create(source.Title, source.Content, source.Id, successor);
        var result = new List<(TimelineFact Candidate, TimelineExtractionSupport Support)>();
        foreach (var finding in feedback.Findings.OrderBy(x => x.CandidateIndex))
        {
            if (!finding.Supported || finding.Issues.Count != 0) continue;
            var spans = finding.EvidenceIds.Select(id => oldSpans[id]).Select(old => newSpans.Single(span =>
                span.Source == old.Source && span.Start == old.Start && span.Length == old.Length
                && span.SourceKind == old.SourceKind && span.AnswerId == old.AnswerId && span.Text == old.Text)).ToArray();
            var primary = TimelineExtractionEvidence.Primary(spans);
            var quote = TimelineExtractionEvidence.Reconstruct(source.Title, source.Content, successor,
                newSpans, spans.Select(x => x.Id).ToArray());
            result.Add((new TimelineFact
            {
                Claim = finding.Claim, EntityKey = finding.EntityKey, EntityType = finding.EntityType,
                SourceQuote = quote, SourceKind = primary.SourceKind
            }, new TimelineExtractionSupport(result.Count, primary.Id, spans)));
        }
        TimelineExtractionEvidence.Validate(source, successor, result.Select(x => x.Candidate).ToArray(),
            result.Select(x => x.Support).ToArray());
        return result;
    }
}

public sealed partial class ProjectTimelineDbContext
{
    private sealed record SupportedCompletion(Guid ActorId, bool Administrator, Guid Version, long Revision,
        Guid? TransactionId, string JobJson, string ProposalJson, IReadOnlyDictionary<Guid, string> Additions);
    private readonly Dictionary<Guid, SupportedCompletion> stagedSupportedCompletions = [];

    // No caller-supplied candidates, evidence, readiness or lease. The relational caller owns the
    // serializable transaction containing predecessor supersession AND both successor saves.
    public async Task StageSupportedExtractionCompletionAsync(Guid successorId, Guid actorId, bool administrator,
        CancellationToken ct = default)
    {
        if (ChangeTracker.HasChanges()) throw new TimelineFactConflictException("Use a clean supported-continuation context.");
        RequireSupportedContinuationTransaction();
        var (stored, source, revision, retained) = await LoadSupportedCompletionAsync(successorId, actorId, administrator, ct);
        var job = await TimelineFactJobs.SingleAsync(x => x.Id == successorId, ct);
        await Entry(job).ReloadAsync(ct);
        if (job.Version != stored.Version) throw new TimelineFactConflictException("Successor changed.");
        var proposal = new TimelineFactProposal
        {
            Id = job.Id, EntryId = source.Id, Status = "Generated", SourceFingerprint = job.SourceFingerprint,
            ExpectedRevision = checked(revision + 1)
        };
        proposal.Additions = retained.Select(x => new TimelineFactAddition
        {
            ProposalId = job.Id, Claim = x.Candidate.Claim, EntityKey = x.Candidate.EntityKey,
            EntityType = x.Candidate.EntityType, SourceQuote = x.Candidate.SourceQuote, SourceKind = x.Candidate.SourceKind
        }).ToList();
        var additions = proposal.Additions.ToArray();
        job.ExtractionRevision = revision;
        job.ExtractionSupportJson = JsonSerializer.Serialize(retained.Select((x, i) => x.Support with { AdditionId = additions[i].Id }));
        job.ExtractionResultHash = TimelineFactEvidence.ResultHash(retained.Select(x => x.Candidate));
        job.State = "Completed";
        TimelineFactProposals.Add(proposal);
        TimelineFacts.AddRange(additions.Select(x => TimelineFactDraftCompletion.Create(proposal, x)));
        if (additions.Length == 0)
            (await TimelineEntries.FindAsync([source.Id], ct))!.Status = "Accepted";
        stagedSupportedCompletions.Add(job.Id, new(actorId, administrator, stored.Version, revision,
            Database.CurrentTransaction?.TransactionId, JsonSerializer.Serialize(job), JsonSerializer.Serialize(proposal),
            additions.ToDictionary(x => x.Id, x => JsonSerializer.Serialize(x))));
    }

    private async Task<(TimelineFactJob Job, TimelineEntry Source, long Revision,
        IReadOnlyList<(TimelineFact Candidate, TimelineExtractionSupport Support)> Retained)> LoadSupportedCompletionAsync(
        Guid successorId, Guid actorId, bool administrator, CancellationToken ct)
    {
        var job = await TimelineFactJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == successorId, ct)
            ?? throw new TimelineFactConflictException("Successor not found.");
        var source = await TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == job.EntryId, ct);
        var timeline = await Timelines.AsNoTracking().SingleAsync(x => x.Id == source.TimelineId, ct);
        if (!await SupportedContinuationActorAsync(timeline.ProjectId, actorId, administrator, ct))
            throw new UnauthorizedAccessException();
        if (!await ClarificationWriterAsync(timeline.ProjectId, source.AuthorId, ct))
            throw new TimelineFactConflictException("Source author cannot write this project.");
        await RequireUnreconciledFactSourceAsync(source.Id, ct);
        if (job.Kind != "Extraction" || job.State != "Pending" || job.FactId is not null
            || !TimelineFactEvidence.ExtractionKey(job) || job.Model != "unassigned" || job.Attempts != 0
            || job.LeaseOwner is not null || job.LeaseExpiresAtUtc is not null || job.NextAttemptAtUtc is not null
            || job.LastErrorCode is not null || job.ExtractionFeedbackJson is not null || job.ExtractionRevision is not null
            || job.ExtractionResultHash is not null || job.ExtractionSupportJson is not null
            || await TimelineFactJobs.AnyAsync(x => x.EntryId == source.Id && x.Kind == "Extraction"
                && x.Id != job.Id && x.State != "Superseded", ct)
            || await TimelineFactProposals.AnyAsync(x => x.EntryId == source.Id && x.Status != "Superseded", ct))
            throw new TimelineFactConflictException("Successor is not an untouched current pending extraction.");
        var snapshot = await ReadExtractionInputAsync(job, source, ct);
        var predecessor = await TimelineFactJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == snapshot.PredecessorId, ct);
        if (predecessor is null || predecessor.State != "Superseded" || predecessor.ExtractionFeedbackJson is null
            || predecessor.ExtractionRevision is null || checked(predecessor.ExtractionRevision.Value + 2) != timeline.FactRevision
            || predecessor.LastErrorCode is not null || predecessor.NextAttemptAtUtc is not null
            || predecessor.LeaseOwner is not null || predecessor.LeaseExpiresAtUtc is not null
            || predecessor.ExtractionResultHash is not null || predecessor.ExtractionSupportJson is not null
            || !TimelineFactEvidence.ExtractionKey(predecessor)
            || await TimelineEntryClarifications.AnyAsync(x => x.GenerationId == predecessor.Id, ct))
            throw new TimelineFactConflictException("Rejected predecessor or timeline changed.");
        var prior = DecodeExtractionInput(predecessor, source);
        var feedback = TimelineExtractionFeedbackCodec.Decode(predecessor.ExtractionFeedbackJson);
        var retained = TimelineSupportedContinuationEvidence.Reconstruct(feedback, predecessor, source, prior.Input, snapshot.Input);
        return (job, source, timeline.FactRevision, retained);
    }

    private async Task<bool> SupportedContinuationActorAsync(Guid projectId, Guid actorId, bool administrator, CancellationToken ct) =>
        await Users.AnyAsync(x => x.Id == actorId && x.IsActive, ct)
        && await Projects.AnyAsync(x => x.Id == projectId && (x.OwnerId == actorId
            || x.Participants.Any(p => p.UserId == actorId && (p.ProjectRoleName == "Creator" || p.ProjectRoleName == "Contributor"))
            || administrator && Users.Any(u => u.Id == actorId && u.UserRole.RoleName == "Admin")), ct);

    private void RequireSupportedContinuationTransaction()
    {
        if (Database.IsRelational() && (Database.CurrentTransaction is not { } transaction
            || transaction.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable))
            throw new TimelineFactConflictException("Supported continuation requires a serializable transaction.");
    }

    private bool IsSupportedExtractionCompletion(TimelineFactJob job) => stagedSupportedCompletions.ContainsKey(job.Id)
        && Entry(job).Property(x => x.State).OriginalValue == "Pending";

    private async Task ValidateSupportedExtractionCompletionAsync(TimelineFactJob job, CancellationToken ct)
    {
        var staged = stagedSupportedCompletions[job.Id];
        RequireSupportedContinuationTransaction();
        if (Database.CurrentTransaction?.TransactionId != staged.TransactionId)
            throw new TimelineFactConflictException("Supported completion transaction changed.");
        var (stored, source, revision, retained) = await LoadSupportedCompletionAsync(job.Id, staged.ActorId, staged.Administrator, ct);
        var timeline = await Timelines.FindAsync([source.TimelineId], ct);
        var proposal = ChangeTracker.Entries<TimelineFactProposal>().SingleOrDefault(x => x.State == EntityState.Added
            && x.Entity.Id == job.Id)?.Entity;
        var additions = ChangeTracker.Entries<TimelineFactAddition>().Where(x => x.State == EntityState.Added)
            .Select(x => x.Entity).ToArray();
        if (proposal is not null) ValidateCompletionDrafts(proposal, additions, source);
        if (stored.Version != staged.Version || Entry(job).Property(x => x.Version).OriginalValue != staged.Version
            || revision != staged.Revision || Entry(timeline!).Property(x => x.FactRevision).OriginalValue != revision
            || JsonSerializer.Serialize(job) != staged.JobJson || proposal is null
            || JsonSerializer.Serialize(proposal) != staged.ProposalJson || additions.Length != staged.Additions.Count
            || additions.Any(x => !staged.Additions.TryGetValue(x.Id, out var json) || JsonSerializer.Serialize(x) != json)
            || ChangeTracker.Entries().Any(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                && !(x.Entity is TimelineFactJob j && j.Id == job.Id && x.State == EntityState.Modified
                    || x.Entity is TimelineFactProposal p && p.Id == job.Id && x.State == EntityState.Added
                    || x.Entity is TimelineFactAddition a && staged.Additions.ContainsKey(a.Id) && x.State == EntityState.Added
                    || x.Entity is TimelineFact f && staged.Additions.ContainsKey(f.Id) && x.State == EntityState.Added
                    || x.Entity is TimelineEntry e && e.Id == source.Id && additions.Length == 0 && x.State == EntityState.Modified)))
            throw new TimelineFactConflictException("Supported completion cannot include forged or unrelated writes.");
        var support = JsonSerializer.Deserialize<TimelineExtractionSupport[]>(job.ExtractionSupportJson!)!;
        var byId = additions.ToDictionary(x => x.Id);
        if (support.Length != retained.Count || support.Where((s, i) => s.CandidateIndex != i
                || !byId.ContainsKey(s.AdditionId!.Value)
                || JsonSerializer.Serialize(s with { AdditionId = null }) != JsonSerializer.Serialize(retained[i].Support)
                || TimelineFactEvidence.CandidateKey(TimelineFactEvidence.CandidateEvidence(byId[s.AdditionId.Value]))
                    != TimelineFactEvidence.CandidateKey(retained[i].Candidate)).Any())
            throw new TimelineFactConflictException("Supported completion identity changed.");
    }
}
