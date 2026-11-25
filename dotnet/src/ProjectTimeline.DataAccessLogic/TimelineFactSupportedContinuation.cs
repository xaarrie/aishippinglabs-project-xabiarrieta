using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ProjectTimeline.DataAccessLogic;

/// <summary>Rebuilds grounded candidates for preflight and the supported completion guard without writing data.</summary>
public static class TimelineSupportedContinuationEvidence
{
    /// <summary>Retains supported, issue-free findings and reconstructs their literal evidence for the successor input.</summary>
    public static IReadOnlyList<(TimelineFact Candidate, TimelineExtractionSupport Support)> Reconstruct(
        TimelineExtractionFeedback feedback, TimelineFactJob predecessor, TimelineEntry source,
        TimelineEntryExtractionInput original, TimelineEntryExtractionInput successor)
    {
        // Validate the whole batch, even discarded findings; diagnostic feedback quotes are not evidence.
        TimelineExtractionFeedbackCodec.Validate(feedback, predecessor, source, original);
        if (feedback.Disposition != "Rejected" || feedback.Questions.Count != 0
            || !original.Answers.SequenceEqual(successor.Answers)
            || original.EffectiveFingerprint != successor.EffectiveFingerprint
            || feedback.Findings.Select(x => (x.Claim, x.EntityKey, x.EntityType)).Distinct().Count() != feedback.Findings.Count)
            throw new TimelineFactConflictException("Only an unambiguous rejected batch without questions can continue.");

        // Span IDs include the job identity. Match the original spans to their successor equivalents.
        var oldSpans = TimelineExtractionEvidence.Create(source.Title, source.Content, source.Id, original)
            .ToDictionary(x => x.Id, StringComparer.Ordinal);
        var newSpans = TimelineExtractionEvidence.Create(source.Title, source.Content, source.Id, successor);
        var result = new List<(TimelineFact Candidate, TimelineExtractionSupport Support)>();
        foreach (var finding in feedback.Findings.OrderBy(x => x.CandidateIndex))
        {
            if (!finding.Supported || finding.Issues.Count != 0)
                continue;

            var spans = finding.EvidenceIds.Select(id => oldSpans[id]).Select(old => newSpans.Single(span =>
                span.Source == old.Source && span.Start == old.Start && span.Length == old.Length
                && span.SourceKind == old.SourceKind && span.AnswerId == old.AnswerId && span.Text == old.Text)).ToArray();
            var primary = TimelineExtractionEvidence.Primary(spans);
            var quote = TimelineExtractionEvidence.Reconstruct(source.Title, source.Content, successor,
                newSpans, spans.Select(x => x.Id).ToArray());
            result.Add((new TimelineFact
            {
                Claim = finding.Claim,
                EntityKey = finding.EntityKey,
                EntityType = finding.EntityType,
                SourceQuote = quote,
                SourceKind = primary.SourceKind
            }, new TimelineExtractionSupport(result.Count, primary.Id, spans)));
        }

        TimelineExtractionEvidence.Validate(source, successor, result.Select(x => x.Candidate).ToArray(),
            result.Select(x => x.Support).ToArray());
        return result;
    }
}

/// <remarks>Supported continuation completes an untouched successor using verified predecessor evidence.</remarks>
public sealed partial class ProjectTimelineDbContext
{
    /// <summary>Captures the actor, baseline and exact writes permitted for a supported completion.</summary>
    /// <param name="ActorId">The account requesting continuation.</param>
    /// <param name="Administrator">Whether the caller claims administrator access for the actor.</param>
    /// <param name="Version">The expected successor job version.</param>
    /// <param name="Revision">The expected timeline revision.</param>
    /// <param name="TransactionId">The transaction identity at staging, when present.</param>
    /// <param name="JobJson">The serialized staged successor job.</param>
    /// <param name="ProposalJson">The serialized staged generated proposal.</param>
    /// <param name="Additions">The serialized staged additions keyed by their durable identifiers.</param>
    private sealed record SupportedCompletion(
        Guid ActorId, bool Administrator, Guid Version, long Revision,
        Guid? TransactionId, string JobJson, string ProposalJson, IReadOnlyDictionary<Guid, string> Additions);

    private readonly Dictionary<Guid, SupportedCompletion> stagedSupportedCompletions = [];

    /// <summary>Stages a successor completion from persisted state. The caller supplies neither evidence nor a readiness decision.</summary>
    /// <remarks>The relational caller owns the serializable transaction for predecessor supersession and both successor saves.</remarks>
    public async Task StageSupportedExtractionCompletionAsync(
        Guid successorId, Guid actorId, bool administrator, CancellationToken ct = default)
    {
        if (ChangeTracker.HasChanges())
            throw new TimelineFactConflictException("Use a clean supported-continuation context.");

        RequireSupportedContinuationTransaction();
        var (stored, source, revision, retained) = await LoadSupportedCompletionAsync(successorId, actorId, administrator, ct);
        var job = await TimelineFactJobs.SingleAsync(x => x.Id == successorId, ct);
        await Entry(job).ReloadAsync(ct);
        if (job.Version != stored.Version)
            throw new TimelineFactConflictException("Successor changed.");

        var proposal = new TimelineFactProposal
        {
            Id = job.Id,
            EntryId = source.Id,
            Status = "Generated",
            SourceFingerprint = job.SourceFingerprint,
            ExpectedRevision = checked(revision + 1)
        };
        proposal.Additions = retained.Select(x => new TimelineFactAddition
        {
            ProposalId = job.Id,
            Claim = x.Candidate.Claim,
            EntityKey = x.Candidate.EntityKey,
            EntityType = x.Candidate.EntityType,
            SourceQuote = x.Candidate.SourceQuote,
            SourceKind = x.Candidate.SourceKind
        }).ToList();
        var additions = proposal.Additions.ToArray();
        job.ExtractionRevision = revision;

        // Link every item of support to its generated addition, not just its in-memory position.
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

    /// <summary>Loads an untouched successor and derives its retained findings from the superseded predecessor.</summary>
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

        // Use the exact predecessor recorded in the frozen input, not another job with similar output.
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

    /// <summary>Checks whether an active account may act as owner, project writer or verified administrator.</summary>
    private async Task<bool> SupportedContinuationActorAsync(Guid projectId, Guid actorId, bool administrator, CancellationToken ct) =>
        await Users.AnyAsync(x => x.Id == actorId && x.IsActive, ct)
        && await Projects.AnyAsync(x => x.Id == projectId && (x.OwnerId == actorId
            || x.Participants.Any(p => p.UserId == actorId && (p.ProjectRoleName == "Creator" || p.ProjectRoleName == "Contributor"))
            || administrator && Users.Any(u => u.Id == actorId && u.UserRole.RoleName == "Admin")), ct);

    /// <summary>Requires an active serializable transaction for continuation on relational providers.</summary>
    private void RequireSupportedContinuationTransaction()
    {
        if (Database.IsRelational() && (Database.CurrentTransaction is not { } transaction
            || transaction.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable))
            throw new TimelineFactConflictException("Supported continuation requires a serializable transaction.");
    }

    /// <summary>Recognizes a server-staged successor completion from the Pending state.</summary>
    private bool IsSupportedExtractionCompletion(TimelineFactJob job) => stagedSupportedCompletions.ContainsKey(job.Id)
        && Entry(job).Property(x => x.State).OriginalValue == "Pending";

    /// <summary>Rebuilds the expected evidence and checks that only the staged successor writes will be saved.</summary>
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
        if (proposal is not null)
            ValidateCompletionDrafts(proposal, additions, source);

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

        // Check both the saved candidate order and each durable addition's evidence identity.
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
