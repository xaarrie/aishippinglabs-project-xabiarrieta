using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Project, timeline and source entry that bound a fact operation.</summary>
/// <param name="ProjectId">Project against which permissions are checked.</param>
/// <param name="TimelineId">Timeline within the project.</param>
/// <param name="EntryId">Source entry within the timeline.</param>
public sealed record TimelineFactScope(Guid ProjectId, Guid TimelineId, Guid EntryId);

/// <summary>A proposed fact and the evidence supporting its claim.</summary>
/// <param name="Claim">Statement proposed as a fact.</param>
/// <param name="EntityKey">Key used to identify the entity in the claim.</param>
/// <param name="EntityType">Classification of that entity.</param>
/// <param name="SourceQuote">Literal passage from the evidence.</param>
/// <param name="SourceKind">Evidence category, defaulting to the source entry.</param>
public sealed record TimelineFactCandidate(string Claim, string EntityKey, string EntityType, string SourceQuote, string SourceKind = "Entry");

/// <summary>Proposes replacing an effective fact with an explicit addition.</summary>
/// <param name="FactId">Identifier of the fact to invalidate.</param>
/// <param name="Reason">Justification for invalidating that fact.</param>
/// <param name="InvalidatingAdditionIndex">Zero-based index identifying the replacement; required when saving a proposal.</param>
public sealed record TimelineFactRetraction(Guid FactId, string Reason, int? InvalidatingAdditionIndex = null);

/// <summary>A review question, its answer and any link to extraction clarification evidence.</summary>
/// <param name="Question">Text of the question.</param>
/// <param name="Answer">Answer text, if available.</param>
/// <param name="ExtractionGenerationId">Extraction generation that the linked answer belongs to, if present.</param>
/// <param name="ExtractionAnswerId">Identifier of the linked extraction answer, if present.</param>
public sealed record TimelineFactQuestion(string Question, string? Answer,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? ExtractionGenerationId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? ExtractionAnswerId = null);

/// <summary>Trusted working set of fact changes and clarification evidence before persistence.</summary>
/// <param name="Additions">Facts proposed for creation.</param>
/// <param name="Invalidations">Existing facts proposed for replacement.</param>
/// <param name="Questions">Review questions and any answers used as evidence.</param>
public sealed record TimelineFactDraft(IReadOnlyList<TimelineFactCandidate> Additions,
    IReadOnlyList<TimelineFactRetraction> Invalidations, IReadOnlyList<TimelineFactQuestion> Questions);

/// <summary>Stages fact proposals, accepts stored changes and reads effective fact state.</summary>
/// <remarks>
/// Prepare from a trusted draft and its captured revision. Accept by persisted proposal ID, not client-supplied evidence.
/// Clarifications require a replacement proposal. Scope and authorization are rechecked on every call, including retries.
/// Use a scoped context with no unsaved changes and dispose it after a failed write. This service makes no provider calls.
/// </remarks>
public sealed partial class TimelineFactService(ProjectTimelineDbContext db)
{
    /// <summary>Validates a trusted draft against its source and revision and saves it as the current proposal.</summary>
    public async Task<TimelineFactProposal> PrepareAsync(TimelineFactScope scope, Guid actorId, bool administrator,
        long expectedRevision, TimelineFactDraft draft, CancellationToken ct = default)
    {
        EnsureClean();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var (timeline, source) = await LoadScopeAsync(scope, actorId, administrator, ct);
        await db.RequireUnreconciledFactSourceAsync(source.Id, ct);
        if (timeline.FactRevision != expectedRevision) throw Conflict("Timeline changed; regenerate the proposal.");
        ValidateDraft(draft, source);
        // Check the evidence and invalidation targets before superseding any older proposal.
        await TimelineFactReconciliationEvidence.ValidateAsync(db, source, draft.Questions, ct);
        await LoadInvalidationsAsync(draft.Invalidations.Select(x => x.FactId).ToArray(), source, ct);
        await db.SupersedeFactProposalsAsync(source.Id, includeGeneration: false, ct);
        var proposal = new TimelineFactProposal
        {
            EntryId = source.Id,
            ExpectedRevision = checked(expectedRevision + 1), // The save also reserves immutable source evidence by CASing the timeline.
            SourceFingerprint = TimelineFactEvidence.Fingerprint(source),
            QuestionsJson = JsonSerializer.Serialize(draft.Questions),
            ClarificationEvidence = JsonSerializer.Serialize(draft.Questions.Where(x => !string.IsNullOrWhiteSpace(x.Answer)))
        };
        proposal.Additions = draft.Additions.Select(x => new TimelineFactAddition
        {
            ProposalId = proposal.Id, Claim = x.Claim, EntityKey = x.EntityKey, EntityType = x.EntityType,
            SourceQuote = x.SourceQuote, SourceKind = x.SourceKind
        }).ToList();
        proposal.Invalidations = draft.Invalidations.Select(x => new TimelineFactInvalidation
        {
            ProposalId = proposal.Id, FactId = x.FactId, Reason = x.Reason,
            InvalidatingAdditionId = proposal.Additions.ElementAt(x.InvalidatingAdditionIndex!.Value).Id
        }).ToList();
        db.TimelineFactProposals.Add(proposal);
        await SaveAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return proposal;
    }

    /// <summary>Accepts a stored pending proposal and applies its additions and invalidations together.</summary>
    public async Task<TimelineFactProposal> AcceptAsync(TimelineFactScope scope, Guid proposalId, Guid actorId,
        bool administrator, CancellationToken ct = default)
    {
        EnsureClean();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var (timeline, source) = await LoadScopeAsync(scope, actorId, administrator, ct);
        var proposal = await db.TimelineFactProposals.SingleOrDefaultAsync(x => x.Id == proposalId && x.EntryId == source.Id, ct)
            ?? throw new KeyNotFoundException("Proposal not found in this scope.");
        await db.Entry(proposal).ReloadAsync(ct);
        if (TimelineFactEvidence.Fingerprint(source) != proposal.SourceFingerprint) throw Conflict("Proposal source changed.");
        if (proposal.Status == "Accepted") return proposal; // Idempotency key is the persisted proposal ID, not supplied content.
        await db.RequireUnreconciledFactSourceAsync(source.Id, ct);
        if (proposal.Status != "Pending" || await db.TimelineFactJobs.AnyAsync(x => x.Id == proposal.Id && x.Kind == "Extraction", ct))
            throw Conflict("Only a reconciled pending proposal can be accepted.");
        if (timeline.FactRevision != proposal.ExpectedRevision) throw Conflict("Timeline changed; regenerate the proposal.");

        // Rebuild from the persisted proposal; the caller cannot substitute facts or answers at acceptance.
        var additions = await db.TimelineFactAdditions.AsNoTracking().Where(x => x.ProposalId == proposalId).ToListAsync(ct);
        var invalidations = await db.TimelineFactInvalidations.AsNoTracking().Where(x => x.ProposalId == proposalId).ToListAsync(ct);
        var questions = JsonSerializer.Deserialize<TimelineFactQuestion[]>(proposal.QuestionsJson) ?? throw Conflict("Questions missing.");
        ValidateDraft(new(additions.Select(x => new TimelineFactCandidate(x.Claim, x.EntityKey, x.EntityType, x.SourceQuote, x.SourceKind)).ToArray(),
            invalidations.Select(x => new TimelineFactRetraction(x.FactId, x.Reason,
                x.InvalidatingAdditionId is null ? null : additions.FindIndex(a => a.Id == x.InvalidatingAdditionId))).ToArray(), questions), source, accepting: true);
        await TimelineFactReconciliationEvidence.ValidateAsync(db, source, questions, ct);
        if (questions.Any(x => string.IsNullOrWhiteSpace(x.Answer))) throw Conflict("Clarification questions must be answered before acceptance.");
        var facts = await LoadInvalidationsAsync(invalidations.Select(x => x.FactId).ToArray(), source, ct);
        var now = DateTime.UtcNow;
        // Addition IDs are durable proposal identities and also identify their new facts. Resolve every
        // cause before changing targets; neither collection enumeration nor arbitrary first additions select it.
        foreach (var addition in additions)
        {
            var fact = new TimelineFact
            {
                Id = addition.Id, EntryId = source.Id, CreationReviewId = proposal.Id, AdditionId = addition.Id,
                Claim = addition.Claim, EntityKey = addition.EntityKey, EntityType = addition.EntityType,
                SourceQuote = addition.SourceQuote, SourceKind = addition.SourceKind,
                SourceFingerprint = proposal.SourceFingerprint, ClarificationEvidence = proposal.ClarificationEvidence
            };
            db.TimelineFacts.Add(fact);
            // Persist embedding work beside the accepted fact instead of embedding inside this transaction.
            db.TimelineFactJobs.Add(new TimelineFactJob
            {
                EntryId = source.Id, FactId = fact.Id, Kind = "Embedding", WorkKey = $"embedding:{fact.Id:N}",
                SourceFingerprint = proposal.SourceFingerprint
            });
        }
        foreach (var fact in facts)
        {
            fact.Valid = false;
            fact.InvalidatedAtUtc = now;
            fact.InvalidationReviewId = proposal.Id;
            fact.InvalidatedByFactId = invalidations.Single(x => x.FactId == fact.Id).InvalidatingAdditionId;
        }
        proposal.Status = "Accepted";
        proposal.AcceptedAtUtc = now;
        proposal.AcceptedById = actorId;
        await SaveAsync(ct);
        if (tx is not null)
        {
            try { await tx.CommitAsync(ct); }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01") { throw Conflict("Concurrent timeline change; regenerate the proposal."); }
        }
        return proposal;
    }

    /// <summary>Reads effective direct-extraction and accepted-review facts through the authorized source entry.</summary>
    public async Task<IReadOnlyList<TimelineFact>> EffectiveAsync(TimelineFactScope scope, Guid actorId, bool administrator,
        CancellationToken ct = default)
    {
        if (!await new ProjectAuthorization(db).CanReadAsync(scope.ProjectId, actorId, administrator, ct)
            || !await db.Users.AnyAsync(x => x.Id == actorId && x.IsActive, ct)) throw new UnauthorizedAccessException();
        var source = await db.TimelineEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == scope.EntryId
            && x.TimelineId == scope.TimelineId && x.Timeline.ProjectId == scope.ProjectId, ct)
            ?? throw new KeyNotFoundException("Entry not found in this scope.");
        return await (from fact in TimelineFactEvidence.Effective(db, scope.TimelineId, source.EntryNumber).AsNoTracking()
                      join entry in db.TimelineEntries on fact.EntryId equals entry.Id
                      orderby entry.EntryNumber, fact.Id
                      select fact).ToListAsync(ct);
    }

    /// <summary>Checks write authorization, then loads the current tracked timeline and its source entry.</summary>
    private async Task<(Timeline, TimelineEntry)> LoadScopeAsync(TimelineFactScope scope, Guid actorId, bool administrator, CancellationToken ct)
    {
        if (!await new ProjectAuthorization(db).CanWriteAsync(scope.ProjectId, actorId, administrator, ct)
            || !await db.Users.AnyAsync(x => x.Id == actorId && x.IsActive, ct)) throw new UnauthorizedAccessException();
        var timeline = await db.Timelines.SingleOrDefaultAsync(x => x.Id == scope.TimelineId && x.ProjectId == scope.ProjectId, ct)
            ?? throw new KeyNotFoundException("Timeline not found in this scope.");
        // Use the current revision even if a prior operation already tracked this timeline.
        await db.Entry(timeline).ReloadAsync(ct);
        var source = await db.TimelineEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == scope.EntryId && x.TimelineId == timeline.Id, ct)
            ?? throw new KeyNotFoundException("Entry not found in this scope.");
        return (timeline, source);
    }

    /// <summary>Loads distinct, effective invalidation targets and verifies that their evidence is unchanged.</summary>
    private async Task<List<TimelineFact>> LoadInvalidationsAsync(Guid[] ids, TimelineEntry source, CancellationToken ct)
    {
        if (ids.Distinct().Count() != ids.Length) throw Conflict("Duplicate invalidation IDs.");
        var facts = await TimelineFactEvidence.Effective(db, source.TimelineId, source.EntryNumber)
            .Where(fact => ids.Contains(fact.Id)).ToListAsync(ct);
        foreach (var fact in facts)
        {
            await db.Entry(fact).ReloadAsync(ct);
            var evidence = await db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == fact.EntryId, ct);
            if (TimelineFactEvidence.Fingerprint(evidence) != fact.SourceFingerprint) throw Conflict("Invalidated fact source changed.");
        }
        if (facts.Count != ids.Length || facts.Any(x => !x.Valid)) throw Conflict("Invalidation contains unknown, foreign, future, or invalid facts.");
        return facts;
    }

    /// <summary>Completes a legacy extraction draft inside the caller's worker transaction.</summary>
    internal async Task CompleteExtractionAsync(TimelineFactJob job, TimelineFactDraft draft, CancellationToken ct)
        => await CompleteGeneratedAsync(job, draft, null, ct);

    /// <summary>Completes approved extraction with candidate support; nonapproved outcomes use the leased pause or rejection path.</summary>
    internal Task CompleteGeneratedExtractionAsync(TimelineFactJob job, TimelineFactExtractionOutcome outcome, CancellationToken ct)
    {
        if (outcome.Questions.Count != 0 || outcome.Feedback is not null || job.ExtractionFeedbackJson is not null)
            throw Conflict("Nonapproved extraction requires a leased pause or rejection, not completion.");
        return CompleteGeneratedAsync(job, new(outcome.Candidates, [], []), outcome.Evidence, ct);
    }

    /// <summary>Saves generated evidence, draft facts and job completion together without creating embeddings.</summary>
    private async Task CompleteGeneratedAsync(TimelineFactJob job, TimelineFactDraft draft,
        IReadOnlyList<TimelineFactCandidateEvidence>? support, CancellationToken ct)
    {
        var source = await db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == job.EntryId, ct);
        if (TimelineFactEvidence.Fingerprint(source) != job.SourceFingerprint) throw Conflict("Extraction source changed.");
        if (draft.Invalidations.Count != 0 || draft.Questions.Count != 0) throw Conflict("Extraction cannot propose review changes.");
        if (support is null) TimelineFactProcessing.ValidateCandidates(draft.Additions, new(source.Title, source.Content));
        else
        {
            // Validate cited spans against the stored generation input before persisting draft facts.
            var snapshot = await db.ReadExtractionInputAsync(job, source, ct);
            TimelineExtractionEvidence.Validate(source, snapshot.Input, draft.Additions.Select(x => new TimelineFact
                { Claim = x.Claim, EntityKey = x.EntityKey, EntityType = x.EntityType, SourceQuote = x.SourceQuote, SourceKind = x.SourceKind }).ToArray(),
                support.Select(x => new TimelineExtractionSupport(x.CandidateIndex, x.PrimarySpanId, x.Spans.Select(Agents.TimelineFactSourceEvidence.ToStored).ToArray())).ToArray());
        }
        var proposal = new TimelineFactProposal
        {
            Id = job.Id, EntryId = source.Id, Status = "Generated", SourceFingerprint = job.SourceFingerprint,
            ExpectedRevision = checked(job.ExtractionRevision!.Value + 1)
        };
        proposal.Additions = draft.Additions.Select(x => new TimelineFactAddition
        {
            ProposalId = proposal.Id, Claim = x.Claim, EntityKey = x.EntityKey, EntityType = x.EntityType,
            SourceQuote = x.SourceQuote, SourceKind = x.SourceKind
        }).ToList();
        db.TimelineFactProposals.Add(proposal);
        db.TimelineFacts.AddRange(proposal.Additions.Select(x => TimelineFactDraftCompletion.Create(proposal, x)));
        if (proposal.Additions.Count == 0)
            (await db.TimelineEntries.FindAsync([source.Id], ct))!.Status = "Accepted";
        if (support is not null)
        {
            // Bind each verified candidate index to its newly persisted addition identity.
            var additions = proposal.Additions.ToArray();
            job.ExtractionSupportJson = JsonSerializer.Serialize(support.Select(x => new TimelineExtractionSupport(
                x.CandidateIndex, x.PrimarySpanId, x.Spans.Select(Agents.TimelineFactSourceEvidence.ToStored).ToArray(), additions[x.CandidateIndex].Id)));
        }
        job.ExtractionResultHash = TimelineFactEvidence.ResultHash(proposal.Additions.Select(TimelineFactEvidence.CandidateEvidence));
        job.State = "Completed";
        job.LeaseOwner = null;
        job.LeaseExpiresAtUtc = null;
        job.LastErrorCode = null;
        await SaveAsync(ct);
    }

    /// <summary>Checks collection bounds, literal quote support and explicit replacement indices.</summary>
    private static void ValidateDraft(TimelineFactDraft draft, TimelineEntry source, bool accepting = false)
    {
        if (draft.Additions.Count > 200 || draft.Invalidations.Count > 200 || draft.Questions.Count > 100) throw Conflict("Proposal is too large.");
        foreach (var question in draft.Questions)
        {
            Require(question.Question, 2000);
            if (question.Answer is not null) Require(question.Answer, 4000);
        }
        foreach (var addition in draft.Additions)
        {
            Require(addition.Claim, 4000);
            Require(addition.EntityKey, 300);
            Require(addition.EntityType, 100);
            Require(addition.SourceQuote, 20000);

            var supported = addition.SourceKind switch
            {
                "Entry" => source.Content.Contains(addition.SourceQuote, StringComparison.Ordinal) || source.Title.Contains(addition.SourceQuote, StringComparison.Ordinal),
                "Clarification" => draft.Questions.Any(x => x.Answer?.Contains(addition.SourceQuote, StringComparison.Ordinal) == true),
                _ => false
            };
            if (!supported) throw Conflict("Claim quote is not present in its evidence.");
        }
        foreach (var invalidation in draft.Invalidations)
        {
            Require(invalidation.Reason, 4000);
            if (invalidation.InvalidatingAdditionIndex is not int index || index < 0 || index >= draft.Additions.Count)
                throw Conflict("Invalidation requires an explicit replacement addition index in this proposal.");
        }
        if (JsonSerializer.Serialize(draft.Questions).Length > 20000) throw Conflict("Clarification evidence is too large.");
    }

    /// <summary>Requires nonblank evidence text within the field's character limit.</summary>
    private static void Require(string value, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > max) throw Conflict("Invalid fact/proposal text.");
    }

    /// <summary>Prevents a fact write from saving unrelated tracked changes.</summary>
    private void EnsureClean()
    {
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("Fact operations require a context without unsaved changes.");
    }

    /// <summary>Saves changes and translates known concurrent writes into a refreshable conflict.</summary>
    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw Conflict("Concurrent timeline change; regenerate the proposal."); }
        catch (Exception ex) when (IsPostgresTransactionConflict(ex))
        { throw Conflict("Concurrent timeline change; regenerate the proposal."); }
    }

    /// <summary>Recognizes PostgreSQL serialization failures and deadlocks in the expected wrapper shape.</summary>
    private static bool IsPostgresTransactionConflict(Exception exception)
    {
        // Npgsql can wrap query/save failures in InvalidOperationException, with a further
        // DbUpdateException for saves. Accept only that bounded shape and a typed known state.
        if (exception is InvalidOperationException { InnerException: { } providerCause }) exception = providerCause;
        if (exception is DbUpdateException { InnerException: { } updateCause }) exception = updateCause;
        return exception is PostgresException
            { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected };
    }

    /// <summary>Constructs a fact conflict with a caller-safe explanation.</summary>
    private static TimelineFactConflictException Conflict(string message) => new(message);
}
