using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Requests a reconciliation plan, optionally continuing a prior proposal with answers.</summary>
/// <param name="PreviousProposalId">The prior proposal to continue, if any.</param>
/// <param name="Answers">Answers to questions from the earlier planning round.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimelineFactPlanRequest(Guid? PreviousProposalId, IReadOnlyList<TimelineFactAnswer>? Answers);

/// <summary>Requests initial fact extraction or regeneration.</summary>
/// <param name="Regenerate">Whether to request a new generation instead of initial extraction.</param>
/// <param name="ExpectedGenerationId">The generation the caller expects to replace, when supplied.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimelineFactGenerationRequest(bool Regenerate = false, Guid? ExpectedGenerationId = null);

/// <summary>Submits an answer for a question in the expected extraction generation.</summary>
/// <param name="ExpectedGenerationId">The generation to which the answer must apply.</param>
/// <param name="Answer">The actual answer text, not a proposed fact.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimelineEntryClarificationAnswerRequest(Guid ExpectedGenerationId, string Answer);

/// <summary>Requests extraction to resume after the required clarification answers are supplied.</summary>
/// <param name="ExpectedGenerationId">The waiting generation to resume from.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimelineEntryClarificationResumeRequest(Guid ExpectedGenerationId);

/// <summary>Requests continuation with only the supported candidates from an exact generation.</summary>
/// <param name="ExpectedGenerationId">The rejected generation containing the candidates under review.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimelineFactDiscardUnsupportedRequest(Guid ExpectedGenerationId);

/// <summary>Provides the user's explanation for clarification of a pending fact.</summary>
/// <param name="Explanation">The bounded user-supplied explanation.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TimelineFactClarificationRequest(string Explanation);

/// <summary>Describes a clarification question, its answer, and its relationship to the current generation.</summary>
/// <param name="Id">The stored clarification ID.</param>
/// <param name="GenerationId">The generation that recorded the clarification.</param>
/// <param name="QuestionKey">The stored key identifying the question.</param>
/// <param name="Question">The question text.</param>
/// <param name="Answer">The recorded answer, if present.</param>
/// <param name="AnsweredById">The user who supplied the answer, if recorded.</param>
/// <param name="AnsweredAtUtc">When the answer was recorded, if present.</param>
/// <param name="CreatedAtUtc">When the clarification was created.</param>
/// <param name="Binding">Whether the item is a current question, carried answer, or history.</param>
/// <param name="CanAnswer">Whether this caller can answer this unanswered question.</param>
public sealed record TimelineEntryClarificationDto(
    Guid Id, Guid GenerationId, string QuestionKey, string Question,
    string? Answer, Guid? AnsweredById, DateTime? AnsweredAtUtc, DateTime CreatedAtUtc, string Binding, bool CanAnswer);

/// <summary>Returns the current and historical clarification state for an entry.</summary>
/// <param name="EntryId">The parent entry ID.</param>
/// <param name="GenerationId">The current generation ID, if one exists.</param>
/// <param name="LifecycleState">The entry's displayed clarification or pending-fact state.</param>
/// <param name="Current">Questions and carried answers for the current generation.</param>
/// <param name="History">Earlier clarification records included in the response.</param>
/// <param name="Truncated">Whether the clarification read omitted records due to its bounds.</param>
/// <param name="CanAnswer">Whether the caller can answer current questions.</param>
/// <param name="CanResume">Whether the caller can resume extraction.</param>
/// <param name="RefreshRequired">Whether the client must refresh before acting on the state.</param>
public sealed record TimelineEntryClarificationStateDto(
    Guid EntryId, Guid? GenerationId, string LifecycleState,
    IReadOnlyList<TimelineEntryClarificationDto> Current, IReadOnlyList<TimelineEntryClarificationDto> History,
    bool Truncated, bool CanAnswer, bool CanResume, bool RefreshRequired = false);

/// <summary>Describes a proposed invalidation and the addition that supports it, if available.</summary>
/// <param name="FactId">The fact targeted for invalidation.</param>
/// <param name="Claim">The targeted fact's claim.</param>
/// <param name="SourceQuote">The targeted fact's stored source quote.</param>
/// <param name="SourceKind">The kind of source for the targeted fact.</param>
/// <param name="Reason">The proposed reason for invalidation.</param>
/// <param name="InvalidatingAdditionId">The persisted ID of the linked addition, if present.</param>
/// <param name="InvalidatingAdditionIndex">The linked addition's index in this response when resolved.</param>
/// <param name="InvalidatingClaim">The linked addition's claim when resolved.</param>
public sealed record TimelineFactInvalidationDto(
    Guid FactId, string Claim, string SourceQuote, string SourceKind, string Reason,
    Guid? InvalidatingAdditionId = null, int? InvalidatingAdditionIndex = null, string? InvalidatingClaim = null);

/// <summary>Returns a fact proposal with its evidence coverage, open questions, and review readiness.</summary>
/// <param name="ProposalId">The persisted proposal ID, if available.</param>
/// <param name="State">The proposal's stored lifecycle state.</param>
/// <param name="Status">The response status, which may indicate that regeneration is required.</param>
/// <param name="Ready">Whether the response presents the proposal as ready to accept.</param>
/// <param name="Additions">The candidate facts proposed for addition.</param>
/// <param name="Invalidations">The existing facts proposed for invalidation.</param>
/// <param name="Questions">The questions and recorded answers associated with the proposal.</param>
/// <param name="Coverage">The fact search coverage for the plan.</param>
/// <param name="Warnings">Limitations to disclose alongside coverage.</param>
/// <param name="SourceFingerprint">The fingerprint binding the proposal to its source version.</param>
public sealed record TimelineFactProposalDto(
    Guid? ProposalId, string State, string Status, bool Ready,
    IReadOnlyList<TimelineFactCandidate> Additions, IReadOnlyList<TimelineFactInvalidationDto> Invalidations,
    IReadOnlyList<TimelineFactQuestion> Questions, TimelineFactCoverage Coverage, IReadOnlyList<string> Warnings,
    string? SourceFingerprint = null);

/// <summary>Identifies a visible related fact for conflict review.</summary>
/// <param name="Id">The related fact ID.</param>
/// <param name="EntryId">The ID of its source entry.</param>
/// <param name="EntryNumber">The source entry's number in the timeline.</param>
/// <param name="Claim">The related fact's claim text.</param>
public sealed record TimelineFactRelatedDto(Guid Id, Guid EntryId, int EntryNumber, string Claim);

/// <summary>Projects a stored fact together with its provenance and available conflict details.</summary>
/// <param name="Id">The fact ID.</param>
/// <param name="EntryId">The source entry ID.</param>
/// <param name="Claim">The fact's claim text.</param>
/// <param name="SourceQuote">The stored quote supporting the claim.</param>
/// <param name="SourceKind">The category of the supporting source.</param>
/// <param name="Valid">The stored validity flag.</param>
/// <param name="CreationReviewId">The review that created the fact, if recorded.</param>
/// <param name="InvalidationReviewId">The review that invalidated the fact, if recorded.</param>
/// <param name="ExtractionJobId">The extraction job that produced the fact, if recorded.</param>
/// <param name="InvalidatedByFactId">The fact that superseded this one, if recorded.</param>
/// <param name="Status">The fact's stored lifecycle status.</param>
/// <param name="ConflictReason">The conflict explanation when included.</param>
/// <param name="RelatedFacts">The visible related facts when conflict details are available.</param>
/// <param name="RelatedFactsIncomplete">Whether stored relations outnumber the returned related facts, when checked.</param>
public sealed record TimelineFactDto(
    Guid Id, Guid EntryId, string Claim, string SourceQuote, string SourceKind,
    bool Valid, Guid? CreationReviewId, Guid? InvalidationReviewId, Guid? ExtractionJobId = null, Guid? InvalidatedByFactId = null,
    string Status = "Accepted", string? ConflictReason = null, IReadOnlyList<TimelineFactRelatedDto>? RelatedFacts = null,
    bool? RelatedFactsIncomplete = null);

/// <summary>Returns the processing status of a fact job without raw provider error details.</summary>
/// <param name="Id">The job ID.</param>
/// <param name="Kind">The job category.</param>
/// <param name="State">The job's current processing state.</param>
/// <param name="Attempts">The recorded number of attempts.</param>
/// <param name="NextAttemptAtUtc">The next retry time, if scheduled.</param>
/// <param name="ErrorCode">The normalized error code, if present.</param>
public sealed record TimelineFactJobDto(Guid Id, string Kind, string State, int Attempts, DateTime? NextAttemptAtUtc, string? ErrorCode);

/// <summary>Returns the authorized entry source used to display fact state.</summary>
/// <param name="EntryId">The source entry ID.</param>
/// <param name="TimelineId">The entry's parent timeline ID.</param>
/// <param name="Title">The entry title.</param>
/// <param name="Content">The entry body.</param>
/// <param name="Status">The entry's stored status.</param>
/// <param name="Fingerprint">The source version fingerprint.</param>
public sealed record TimelineFactSourceDto(Guid EntryId, Guid TimelineId, string Title, string Content, string Status, string Fingerprint);

/// <summary>Projects a validated evidence span for an extraction finding.</summary>
/// <param name="Source">The source identifier used to locate the span.</param>
/// <param name="SourceKind">The kind of source holding the span.</param>
/// <param name="Start">The span's starting offset in its source.</param>
/// <param name="Length">The span's length.</param>
/// <param name="Text">The canonical text from the source span.</param>
public sealed record TimelineFactFindingEvidenceDto(string Source, string SourceKind, int Start, int Length, string Text);

/// <summary>Describes the support finding for one extracted candidate.</summary>
/// <param name="CandidateIndex">The candidate's index in the extraction feedback.</param>
/// <param name="Claim">The candidate's proposed claim.</param>
/// <param name="EntityKey">The candidate's entity key.</param>
/// <param name="EntityType">The candidate's entity type.</param>
/// <param name="ClaimedSourceQuote">The candidate's claimed quote, not independently validated evidence.</param>
/// <param name="FullySupported">Whether support was confirmed and no issues were reported.</param>
/// <param name="Issues">The issues reported or shown for the candidate.</param>
/// <param name="Evidence">Validated source spans referenced by the finding.</param>
public sealed record TimelineFactFindingDto(
    int CandidateIndex, string Claim, string EntityKey, string EntityType, string ClaimedSourceQuote,
    bool FullySupported, IReadOnlyList<string> Issues, IReadOnlyList<TimelineFactFindingEvidenceDto> Evidence);

/// <summary>Summarizes extraction feedback that was validated against the stored generation and source.</summary>
/// <param name="GenerationId">The generation evaluated by the feedback.</param>
/// <param name="Disposition">The feedback outcome.</param>
/// <param name="CandidateCount">The number of candidate findings.</param>
/// <param name="UnsupportedCount">The number of findings lacking support or containing issues.</param>
/// <param name="Issues">Distinct issues reported in the stored findings.</param>
/// <param name="QuestionCount">The number of associated clarification questions.</param>
/// <param name="Findings">Individual candidate findings, when included.</param>
public sealed record TimelineFactFeedbackDto(
    Guid GenerationId, string Disposition, int CandidateCount, int UnsupportedCount,
    IReadOnlyList<string> Issues, int QuestionCount, IReadOnlyList<TimelineFactFindingDto>? Findings = null);

/// <summary>Returns bounded fact, proposal, and job state with action hints for the entry.</summary>
/// <param name="Facts">Accepted and invalidated facts, kept separate from pending facts.</param>
/// <param name="Proposals">The bounded proposal list, with current actionable proposals prioritized for inclusion.</param>
/// <param name="Processing">The bounded processing job list.</param>
/// <param name="Coverage">The coverage of the fact search.</param>
/// <param name="Truncated">Whether a bounded fact, pending fact, proposal, or job list omitted rows.</param>
/// <param name="LifecycleState">The displayed lifecycle state for the entry.</param>
/// <param name="GenerationId">The current extraction job ID, if present.</param>
/// <param name="CanEdit">Whether the caller may edit the unlocked entry according to this read.</param>
/// <param name="CanGenerate">Whether this read permits requesting extraction.</param>
/// <param name="CanRegenerate">Whether this read permits requesting extraction again.</param>
/// <param name="Source">The entry details used to display this state, when included.</param>
/// <param name="RefreshRequired">Whether concurrent changes or evidence mismatches require another read.</param>
/// <param name="ExtractionFeedback">Validated feedback, omitted when the read needs a refresh.</param>
/// <param name="CanDiscardUnsupported">A read-only hint that supported continuation may be available.</param>
/// <param name="PendingFacts">Draft and conflicting facts, returned separately from accepted facts.</param>
public sealed record TimelineFactStateDto(
    IReadOnlyList<TimelineFactDto> Facts, IReadOnlyList<TimelineFactProposalDto> Proposals,
    IReadOnlyList<TimelineFactJobDto> Processing, TimelineFactCoverage Coverage, bool Truncated,
    string LifecycleState = "NotGenerated", Guid? GenerationId = null,
    bool CanEdit = false, bool CanGenerate = false, bool CanRegenerate = false,
    TimelineFactSourceDto? Source = null, bool RefreshRequired = false, TimelineFactFeedbackDto? ExtractionFeedback = null,
    bool CanDiscardUnsupported = false, IReadOnlyList<TimelineFactDto>? PendingFacts = null);

/// <summary>Coordinates entry fact operations for authenticated server identities.</summary>
/// <remarks>Agent construction is lazy and follows write authorization.</remarks>
/// <param name="db">The database context holding entry scope and fact state.</param>
/// <param name="createAgent">The factory for the proposal planning agent.</param>
/// <param name="processing">The optional extraction job processor.</param>
/// <param name="createReconciliationClient">The optional provider factory for persisted reconciliation and clarification.</param>
public sealed class TimelineFactApplication(
    ProjectTimelineDbContext db, Func<ICustomAgent> createAgent,
    TimelineFactProcessing? processing = null, Func<CustomOpenAIClient>? createReconciliationClient = null)
{
    /// <summary>Reconciles a persisted fact after resolving write access to its entry.</summary>
    public async Task<TimelineFactReconciliationResult> ReconcileFactAsync(
        Guid entryId, Guid factId, Guid actor, bool admin, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(entryId, actor, admin, true, ct);
        var factory = createReconciliationClient ?? throw new TimelineFactProviderException("Unavailable");
        return await new TimelineFactPersistedReconciliation(db, factory).ReconcileAsync(scope, factId, actor, admin, ct);
    }

    /// <summary>Validates a bounded explanation and sends it to persisted fact clarification.</summary>
    public async Task<TimelineFactClarificationResult> ClarifyFactAsync(
        Guid entryId, Guid factId, Guid actor, bool admin, TimelineFactClarificationRequest request, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(entryId, actor, admin, true, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Explanation) || request.Explanation.Length > 4000)
            throw new ArgumentException("A bounded explanation is required.");
        var factory = createReconciliationClient ?? throw new TimelineFactProviderException("Unavailable");
        return await new TimelineFactClarificationService(db, factory).ClarifyAsync(scope, factId, actor, admin, request.Explanation, ct);
    }

    /// <summary>Requests and processes extraction unless the current generation must resume through clarification.</summary>
    public async Task<TimelineFactStateDto> GenerateAsync(
        Guid entryId, Guid actor, bool admin, TimelineFactGenerationRequest request, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(entryId, actor, admin, true, ct);
        if (await db.TimelineFactJobs.AnyAsync(x => x.EntryId == entryId && x.Kind == "Extraction" && x.State == "AwaitingClarification", ct))
            throw new TimelineFactConflictException("Use explicit clarification resume.");
        var worker = processing ?? throw new TimelineFactProviderException("Unavailable");
        var jobId = await worker.RequestGenerationAsync(scope, actor, admin, request.Regenerate, request.ExpectedGenerationId, ct);
        // Request owns the await and worker contexts; no fire-and-forget scoped DbContext work.
        await worker.ProcessAsync(jobId, "fact-request:" + Guid.NewGuid().ToString("N"), ct);
        return await ReadAsync(entryId, actor, admin, ct);
    }

    /// <summary>Continues the exact failed generation with its validated supported candidates.</summary>
    public async Task<TimelineFactStateDto> DiscardUnsupportedAsync(
        Guid entryId, Guid actor, bool admin, TimelineFactDiscardUnsupportedRequest request, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(entryId, actor, admin, true, ct);
        if (request.ExpectedGenerationId == Guid.Empty)
            throw new ArgumentException("An exact generation is required.");
        await new TimelineFactService(db).ContinueSupportedAsync(scope, actor, admin, request.ExpectedGenerationId, ct);
        return await ReadAsync(entryId, actor, admin, ct);
    }

    /// <summary>Reads clarification history and identifies actionable questions in the current generation.</summary>
    public async Task<TimelineEntryClarificationStateDto> ReadClarificationsAsync(
        Guid entryId, Guid actor, bool admin, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(entryId, actor, admin, false, ct);
        var state = await new TimelineEntryClarificationService(db).ReadStateAsync(scope, actor, admin, ct);

        // Map each row with its current or historical binding; answered rows are never actionable.
        TimelineEntryClarificationDto Map(TimelineEntryClarification row, string binding, bool canAnswer) =>
            new(row.Id, row.GenerationId, row.QuestionKey, row.Question, row.Answer, row.AnsweredById, row.AnsweredAtUtc,
                row.CreatedAtUtc, binding, canAnswer && row.Answer is null);

        var pending = await db.TimelineFacts.AnyAsync(x => x.EntryId == entryId && (x.Status == "Draft" || x.Status == "Conflict"), ct);
        return new(
            entryId, state.GenerationId, pending ? "Pending" : state.State,
            state.Current.Select(x => Map(x, state.CarriedIds.Contains(x.Id) ? "CarriedAnswer" : "CurrentQuestion", state.CanAnswer)).ToArray(),
            state.History.Select(x => Map(x, "History", false)).ToArray(),
            state.Truncated, state.CanAnswer, state.CanResume);
    }

    /// <summary>Records a bounded answer only for the current generation while answers are allowed.</summary>
    public async Task<TimelineEntryClarificationStateDto> AnswerClarificationAsync(
        Guid entryId, Guid questionId, Guid actor, bool admin, TimelineEntryClarificationAnswerRequest request,
        CancellationToken ct = default)
    {
        var scope = await ScopeAsync(entryId, actor, admin, true, ct);
        if (request.ExpectedGenerationId == Guid.Empty || string.IsNullOrWhiteSpace(request.Answer) || request.Answer.Length > 4000)
            throw new ArgumentException("A generation and bounded actual answer are required.");
        var state = await new TimelineEntryClarificationService(db).ReadStateAsync(scope, actor, admin, ct);
        if (state.GenerationId != request.ExpectedGenerationId || !state.CanAnswer)
            throw new TimelineFactConflictException("Generation changed or is not waiting.");
        await new TimelineEntryClarificationService(db).AnswerAsync(scope, request.ExpectedGenerationId, questionId, actor, admin, request.Answer, ct);
        return await ReadClarificationsAsync(entryId, actor, admin, ct);
    }

    /// <summary>Regenerates from the expected waiting generation once the required answers are present.</summary>
    public async Task<TimelineFactStateDto> ResumeClarificationsAsync(
        Guid entryId, Guid actor, bool admin, TimelineEntryClarificationResumeRequest request, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(entryId, actor, admin, true, ct);
        var state = await new TimelineEntryClarificationService(db).ReadStateAsync(scope, actor, admin, ct);
        if (request.ExpectedGenerationId == Guid.Empty || state.GenerationId != request.ExpectedGenerationId || !state.CanResume)
            throw new TimelineFactConflictException("Generation changed or required answers are missing.");
        var worker = processing ?? throw new TimelineFactProviderException("Unavailable");
        var id = await worker.RequestGenerationAsync(
            scope, actor, admin, regenerate: true, expectedGenerationId: request.ExpectedGenerationId, ct: ct);
        await worker.ProcessAsync(id, "clarification-resume:" + Guid.NewGuid().ToString("N"), ct);
        return await ReadAsync(entryId, actor, admin, ct);
    }

    /// <summary>Plans and stores a reconciliation proposal for current, unlocked extraction evidence.</summary>
    public async Task<TimelineFactProposalDto> PlanAsync(
        Guid entryId, Guid actor, bool admin, TimelineFactPlanRequest request, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(entryId, actor, admin, true, ct);
        if (await db.TimelineFactJobs.AnyAsync(x => x.EntryId == entryId && x.Kind == "Extraction" && x.State == "AwaitingClarification", ct))
            throw new TimelineFactConflictException("Resolve extraction questions before reconciliation.");
        if (await db.TimelineFactProposals.AnyAsync(x => x.EntryId == entryId && x.Status == "Accepted", ct)
            || await db.TimelineFacts.AnyAsync(x => x.EntryId == entryId, ct)
            || await db.TimelineEntries.AnyAsync(x => x.Id == entryId && x.Status == "Accepted", ct))
            throw new TimelineFactConflictException("Accepted reconciliation locks this entry; corrections require a new entry.");
        // Require a generated draft tied to the completed extraction and its source fingerprint.
        if (!await (from job in db.TimelineFactJobs
                    join draft in db.TimelineFactProposals on job.Id equals draft.Id
                    where job.EntryId == entryId && job.Kind == "Extraction" && job.State == "Completed"
                        && draft.EntryId == entryId && draft.Status == "Generated" && draft.SourceFingerprint == job.SourceFingerprint
                    select job.Id).AnyAsync(ct))
            throw new TimelineFactConflictException("Generate current candidates before reconciliation.");
        if (request.Answers is { Count: > 100 }
            || request.Answers?.Any(x => x is null || string.IsNullOrWhiteSpace(x.Answer) || x.Answer.Length > 4000) == true)
            throw new ArgumentException("At most 100 bounded, nonempty answers are allowed.");

        TimelineFactReviewPlan plan;
        try
        {
            plan = await new TimelineFactReviewPlanner(
                db, scope, actor, admin, new TimelineFactOptimizationAgent(CreateAgentSafely()))
                .PlanAsync(request.PreviousProposalId, request.Answers, ct);
        }
        catch (Exception ex) when (ex is not (UnauthorizedAccessException or KeyNotFoundException
            or TimelineFactConflictException or TimelineFactBudgetExceededException or OperationCanceledException))
        {
            throw new TimelineFactProviderException("Unavailable");
        }

        // Recheck the source after the planning call so a stale result is not prepared for review.
        var source = await db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == entryId, ct);
        if (TimelineFactEvidence.Fingerprint(source) != plan.SourceFingerprint)
            throw new TimelineFactConflictException("Source changed; regenerate.");
        var proposal = await new TimelineFactService(db).PrepareAsync(scope, actor, admin, plan.ExpectedRevision, plan.Draft, ct);
        return await ProposalAsync(proposal, plan.Coverage, plan.Status, ct);
    }

    /// <summary>Accepts a persisted proposal if extraction clarification is not pending.</summary>
    public async Task<TimelineFactProposalDto> AcceptAsync(
        Guid entryId, Guid proposalId, Guid actor, bool admin, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(entryId, actor, admin, true, ct);
        if (await db.TimelineFactJobs.AnyAsync(x => x.EntryId == entryId && x.Kind == "Extraction" && x.State == "AwaitingClarification", ct))
            throw new TimelineFactConflictException("Resolve extraction questions before acceptance.");
        var accepted = await new TimelineFactService(db).AcceptAsync(scope, proposalId, actor, admin, ct);
        return await ProposalAsync(accepted, await new TimelineFactSearch(db, scope, actor, admin).CoverageAsync(ct), "Accepted", ct);
    }

    /// <summary>Reads bounded fact state and rechecks its source and generation before returning action hints.</summary>
    public async Task<TimelineFactStateDto> ReadAsync(Guid entryId, Guid actor, bool admin, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(entryId, actor, admin, false, ct);
        var before = await ReadSourceAsync(scope, ct);
        var revision = await db.Timelines.AsNoTracking().Where(x => x.Id == scope.TimelineId).Select(x => x.FactRevision).SingleAsync(ct);
        var coverage = await new TimelineFactSearch(db, scope, actor, admin).CoverageAsync(ct);
        // Existing clients label every item in Facts active or invalidated. Keep pending
        // rows separate so an older client cannot label a Draft as active.
        // Fetch one extra row per list so the response can report truncation.
        var facts = await db.TimelineFacts.AsNoTracking()
            .Where(x => x.EntryId == entryId && (x.Status == "Accepted" || x.Status == "Invalidated"))
            .OrderBy(x => x.Id).Take(501)
            .Select(x => new TimelineFactDto(
                x.Id, x.EntryId, x.Claim, x.SourceQuote, x.SourceKind, x.Valid, x.CreationReviewId, x.InvalidationReviewId,
                x.ExtractionJobId, x.InvalidatedByFactId, x.Status))
            .ToListAsync(ct);
        var pendingFacts = await db.TimelineFacts.AsNoTracking()
            .Where(x => x.EntryId == entryId && (x.Status == "Draft" || x.Status == "Conflict"))
            .OrderBy(x => x.Id).Take(501)
            .Select(x => new TimelineFactDto(
                x.Id, x.EntryId, x.Claim, x.SourceQuote, x.SourceKind, x.Valid, x.CreationReviewId, x.InvalidationReviewId,
                x.ExtractionJobId, x.InvalidatedByFactId, x.Status, x.Status == "Conflict" ? x.ConflictReason : null))
            .ToListAsync(ct);
        var conflictDetails = await ReadConflictDetailsAsync(pendingFacts.Take(500), scope, actor, admin, ct);

        var proposals = await db.TimelineFactProposals.AsNoTracking()
            .Where(x => x.EntryId == entryId)
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).Take(51)
            .ToListAsync(ct);
        var jobs = await db.TimelineFactJobs.AsNoTracking().Where(x => x.EntryId == entryId).OrderBy(x => x.Id).Take(101)
            .Select(x => new TimelineFactJobDto(
                x.Id, x.Kind, x.State, x.Attempts, x.NextAttemptAtUtc,
                x.LastErrorCode == null
                    ? null
                    : x.LastErrorCode == "Timeout" || x.LastErrorCode == "RateLimited"
                        || x.LastErrorCode == "InvalidResponse" || x.LastErrorCode == "Cancelled"
                        ? x.LastErrorCode
                        : "Unavailable"))
            .ToListAsync(ct);
        var current = await db.TimelineFactJobs.AsNoTracking().SingleOrDefaultAsync(
            x => x.EntryId == entryId && x.Kind == "Extraction" && x.State != "Superseded", ct);

        // Reserve bounded slots for actionable evidence, even after many clarification
        // rounds. Never replace the current generation with a historical Generated draft.
        var generated = current is { State: "Completed", ExtractionResultHash: not null }
            ? await db.TimelineFactProposals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == current.Id && x.EntryId == entryId
                && x.Status == "Generated" && x.SourceFingerprint == current.SourceFingerprint, ct) : null;
        var reconciliation = await db.TimelineFactProposals.AsNoTracking().Where(x => x.EntryId == entryId && (x.Status == "Pending" || x.Status == "Accepted"))
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        var pinned = new[] { generated, reconciliation }.OfType<TimelineFactProposal>();
        var bounded = pinned.Concat(proposals).DistinctBy(x => x.Id).Take(50)
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id);
        var acceptedReview = await db.TimelineFactProposals.AnyAsync(x => x.EntryId == entryId && x.Status == "Accepted", ct);
        var locked = acceptedReview || await db.TimelineFacts.AnyAsync(x => x.EntryId == entryId, ct)
            || generated is not null && before.Status == "Accepted";
        var dtos = new List<TimelineFactProposalDto>();
        foreach (var proposal in bounded)
        {
            var dto = await ProposalAsync(proposal, coverage, proposal.Status, ct);
            dtos.Add(locked ? dto with { Ready = false } : dto);
        }
        var empty = current is not null && !await db.TimelineFactAdditions.AnyAsync(x => x.ProposalId == current.Id, ct);
        // Pending facts or a completed reconciliation can take precedence over the extraction job's state.
        var state = pendingFacts.Count > 0
            ? "Pending"
            : locked && (acceptedReview || !(generated is not null && before.Status == "Accepted" && empty))
                ? "Reconciled"
                : current?.State switch
                {
                    "AwaitingClarification" => "AwaitingClarification",
                    "Running" => "Loading",
                    "Pending" => "Loading",
                    "Retry" => "Retry",
                    "Failed" => current.ExtractionFeedbackJson is not null ? "NeedsCorrection" : "Failed",
                    "Completed" => empty ? "Empty" : "Pending",
                    _ => "NotGenerated"
                };
        var writable = await new ProjectAuthorization(db).CanWriteAsync(scope.ProjectId, actor, admin, ct);
        // This is a bounded multi-query read, not a transaction snapshot. Re-read the
        // authorized source and revision; mixed reads explicitly require a refresh.
        // The scope predicate prevents a concurrent cross-project move exposing text.
        var source = await ReadSourceAsync(scope, ct);
        var fingerprint = TimelineFactEvidence.Fingerprint(source);
        var finalRevision = await db.Timelines.AsNoTracking().Where(x => x.Id == scope.TimelineId).Select(x => x.FactRevision).SingleAsync(ct);
        var refresh = revision != finalRevision || TimelineFactEvidence.Fingerprint(before) != fingerprint || before.Status != source.Status
            || current is not null && current.SourceFingerprint != fingerprint
            || current?.State == "Completed" && generated is null;
        var waiting = current?.State == "AwaitingClarification";
        if (current is not null && (waiting || current.ExtractionInputJson is not null || current.EffectiveInputFingerprint is not null))
        {
            try
            {
                await new TimelineEntryClarificationService(db).ReadStateAsync(scope, actor, admin, ct);
            }
            catch (TimelineFactConflictException)
            {
                refresh = true;
            }
        }
        TimelineFactFeedbackDto? summary = null;
        if (current?.ExtractionFeedbackJson is not null)
        {
            try
            {
                var snapshot = await db.ReadExtractionInputAsync(current, source, ct);
                var feedback = TimelineExtractionFeedbackCodec.Decode(current.ExtractionFeedbackJson);
                TimelineExtractionFeedbackCodec.Validate(feedback, current, source, snapshot.Input);
                if (current.State != (feedback.Disposition == "Rejected" ? "Failed" : "AwaitingClarification"))
                    throw new TimelineFactConflictException("Feedback state changed.");
                if (feedback.Disposition == "Rejected")
                    TimelineSupportedContinuationEvidence.Reconstruct(feedback, current, source, snapshot.Input, snapshot.Input);
                var spans = TimelineExtractionEvidence.Create(source.Title, source.Content, source.Id, snapshot.Input)
                    .ToDictionary(x => x.Id, StringComparer.Ordinal);
                // The claimed quote is an assertion under review. Only validated canonical spans
                // become referenced source/actual-answer text, never model-written evidence.
                var findings = feedback.Findings.OrderBy(x => x.CandidateIndex)
                    .Select(x => new TimelineFactFindingDto(
                        x.CandidateIndex, x.Claim, x.EntityKey, x.EntityType, x.SourceQuote, x.Supported && x.Issues.Count == 0,
                        !x.Supported && x.Issues.Count == 0 ? ["Unsupported"] : x.Issues,
                        x.EvidenceIds.Select(id => spans[id])
                            .Select(span => new TimelineFactFindingEvidenceDto(span.Source, span.SourceKind, span.Start, span.Length, span.Text))
                            .ToArray()))
                    .ToArray();
                summary = new(
                    current.Id, feedback.Disposition, feedback.Findings.Count,
                    feedback.Findings.Count(x => !x.Supported || x.Issues.Count > 0),
                    feedback.Findings.SelectMany(x => x.Issues).Distinct().Order(StringComparer.Ordinal).ToArray(),
                    feedback.Questions.Count, findings);
            }
            catch (TimelineFactConflictException)
            {
                refresh = true;
            }
        }

        var canDiscard = !refresh && !locked && writable && current is not null
            && summary is { Disposition: "Rejected", QuestionCount: 0, UnsupportedCount: > 0 }
            && await CanDiscardUnsupportedAsync(scope, current, source, actor, admin, finalRevision, ct);
        var finalSource = await ReadSourceAsync(scope, ct);
        var finalJob = await db.TimelineFactJobs.AsNoTracking().SingleOrDefaultAsync(x => x.EntryId == entryId
            && x.Kind == "Extraction" && x.State != "Superseded", ct);
        refresh |= fingerprint != TimelineFactEvidence.Fingerprint(finalSource) || source.Status != finalSource.Status
            || finalRevision != await db.Timelines.AsNoTracking().Where(x => x.Id == scope.TimelineId).Select(x => x.FactRevision).SingleAsync(ct)
            || current?.Id != finalJob?.Id || current?.Version != finalJob?.Version;
        // Do not expose generation-dependent feedback or conflict details after a mixed read.
        return new(
            facts.Take(500).ToArray(), dtos, jobs.Take(100).ToArray(), coverage,
            facts.Count > 500 || pendingFacts.Count > 500 || proposals.Count > 50 || jobs.Count > 100,
            state, current?.Id,
            writable && !locked,
            writable && !locked && !waiting && !refresh,
            writable && !locked && !waiting && !refresh && current is not null,
            new(source.Id, source.TimelineId, source.Title, source.Content, source.Status, fingerprint),
            refresh, refresh ? null : summary, canDiscard && !refresh,
            pendingFacts.Take(500)
                .Select(x => !refresh && conflictDetails.TryGetValue(x.Id, out var detail)
                    ? x with { RelatedFacts = detail.Facts, RelatedFactsIncomplete = detail.Incomplete }
                    : x with { ConflictReason = null })
                .ToArray());
    }

    /// <summary>Loads bounded, authorized related facts and marks incomplete conflict relation lists.</summary>
    private async Task<Dictionary<Guid, (IReadOnlyList<TimelineFactRelatedDto> Facts, bool Incomplete)>> ReadConflictDetailsAsync(
        IEnumerable<TimelineFactDto> pending, TimelineFactScope scope, Guid actor, bool admin, CancellationToken ct)
    {
        var conflicts = pending.Where(x => x.Status == "Conflict").Select(x => x.Id).ToArray();
        if (conflicts.Length == 0)
            return [];

        // Bound materialization even for malformed or exceptionally large relation sets.
        // Counts distinguish a genuinely empty set from one omitted by either cap.
        var relations = db.Set<TimelineFactRelation>().AsNoTracking().Where(x => conflicts.Contains(x.FactId));
        var counts = await relations.GroupBy(x => x.FactId)
            .Select(x => new { FactId = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.FactId, x => x.Count, ct);
        var rows = await relations.OrderBy(x => x.FactId).ThenBy(x => x.RelatedFactId)
            .Take(500 * (TimelineFactSearch.MaximumResults + 1))
            .Select(x => new { x.FactId, x.RelatedFactId }).ToListAsync(ct);
        var selected = rows.GroupBy(x => x.FactId).ToDictionary(x => x.Key,
            x => x.Take(TimelineFactSearch.MaximumResults).Select(y => y.RelatedFactId).ToArray());
        var ids = selected.Values.SelectMany(x => x).Distinct().Order().ToArray();
        var hits = new Dictionary<Guid, TimelineFactSearchHit>();
        var search = new TimelineFactSearch(db, scope, actor, admin);
        // Resolve related facts through scoped search rather than exposing relation targets directly.
        foreach (var batch in ids.Chunk(TimelineFactSearch.MaximumResults))
            foreach (var hit in await search.FetchAsync(batch, ct))
                hits[hit.Id] = hit;

        return conflicts.ToDictionary(id => id, id =>
        {
            var requested = selected.GetValueOrDefault(id) ?? [];
            var visible = requested.Where(hits.ContainsKey).Select(x => hits[x])
                .OrderBy(x => x.EntryNumber).ThenBy(x => x.Id)
                .Select(x => new TimelineFactRelatedDto(x.Id, x.EntryId, x.EntryNumber, x.Claim)).ToArray();
            return ((IReadOnlyList<TimelineFactRelatedDto>)visible, counts.GetValueOrDefault(id) != visible.Length);
        });
    }

    /// <summary>Estimates continuation eligibility without granting write authority.</summary>
    /// <remarks>The service rechecks the stored guards in its serializable write transaction.</remarks>
    private async Task<bool> CanDiscardUnsupportedAsync(
        TimelineFactScope scope, TimelineFactJob current, TimelineEntry source, Guid actor, bool admin,
        long revision, CancellationToken ct)
    {
        if (current.State != "Failed" || current.ExtractionRevision is null || current.ExtractionRevision != revision - 1
            || current.FactId is not null || current.LastErrorCode is not null || current.NextAttemptAtUtc is not null
            || current.LeaseOwner is not null || current.LeaseExpiresAtUtc is not null
            || current.ExtractionResultHash is not null || current.ExtractionSupportJson is not null
            || !TimelineFactEvidence.ExtractionKey(current)
            || await db.TimelineEntryClarifications.AnyAsync(x => x.GenerationId == current.Id, ct)
            || await db.TimelineFactProposals.AnyAsync(x => x.EntryId == source.Id && x.Status != "Superseded", ct))
            return false;

        // Recheck current actor and author access before presenting the continuation hint.
        var auth = new ProjectAuthorization(db);
        var actorAdmin = admin && await db.Users.AnyAsync(x => x.Id == actor && x.UserRole.RoleName == "Admin", ct);
        var authorAdmin = await db.Users.AnyAsync(x => x.Id == source.AuthorId && x.UserRole.RoleName == "Admin", ct);
        return await db.Users.AnyAsync(x => x.Id == actor && x.IsActive, ct)
            && await auth.CanWriteAsync(scope.ProjectId, actor, actorAdmin, ct)
            && await db.Users.AnyAsync(x => x.Id == source.AuthorId && x.IsActive, ct)
            && await auth.CanWriteAsync(scope.ProjectId, source.AuthorId, authorAdmin, ct);
    }

    /// <summary>Reloads the source only while it still matches the authorized entry, timeline, and project.</summary>
    private async Task<TimelineEntry> ReadSourceAsync(TimelineFactScope scope, CancellationToken ct) =>
        await db.TimelineEntries.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == scope.EntryId && x.TimelineId == scope.TimelineId && x.Timeline.ProjectId == scope.ProjectId, ct)
        ?? throw new TimelineFactConflictException("Source scope changed during read; refresh.");

    /// <summary>Derives scope from the stored entry and checks the active user's required project access.</summary>
    public async Task<TimelineFactScope> ScopeAsync(
        Guid entryId, Guid actor, bool admin, bool write, CancellationToken ct = default)
    {
        if (!await db.Users.AnyAsync(x => x.Id == actor && x.IsActive, ct))
            throw new UnauthorizedAccessException();

        var entry = await db.TimelineEntries.AsNoTracking().Where(x => x.Id == entryId)
            .Select(x => new { x.TimelineId, x.Timeline.ProjectId })
            .SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
        var auth = new ProjectAuthorization(db);
        if (!(write
            ? await auth.CanWriteAsync(entry.ProjectId, actor, admin, ct)
            : await auth.CanReadAsync(entry.ProjectId, actor, admin, ct)))
            throw new UnauthorizedAccessException();
        return new(entry.ProjectId, entry.TimelineId, entryId);
    }

    /// <summary>Projects a stored proposal and checks its readiness against revision and answers.</summary>
    private async Task<TimelineFactProposalDto> ProposalAsync(
        TimelineFactProposal proposal, TimelineFactCoverage coverage, string status, CancellationToken ct)
    {
        var storedAdditions = await db.TimelineFactAdditions.AsNoTracking()
            .Where(x => x.ProposalId == proposal.Id).OrderBy(x => x.Id).ToListAsync(ct);
        var additions = storedAdditions
            .Select(x => new TimelineFactCandidate(x.Claim, x.EntityKey, x.EntityType, x.SourceQuote, x.SourceKind))
            .ToArray();
        var storedInvalidations = await (from i in db.TimelineFactInvalidations.AsNoTracking()
                                        join f in db.TimelineFacts on i.FactId equals f.Id
                                        where i.ProposalId == proposal.Id orderby i.Id
                                        select new { f.Id, f.Claim, f.SourceQuote, f.SourceKind, i.Reason, i.InvalidatingAdditionId }).ToListAsync(ct);
        var invalidations = storedInvalidations.Select(x =>
        {
            // As in planner clarification remapping, resolve the durable ID against the returned
            // addition order. The original draft index is not the persisted/ordered index.
            var index = x.InvalidatingAdditionId is Guid id ? storedAdditions.FindIndex(a => a.Id == id) : -1;
            return new TimelineFactInvalidationDto(x.Id, x.Claim, x.SourceQuote, x.SourceKind, x.Reason,
                x.InvalidatingAdditionId, index < 0 ? null : index, index < 0 ? null : storedAdditions[index].Claim);
        }).ToArray();
        var questions = JsonSerializer.Deserialize<TimelineFactQuestion[]>(proposal.QuestionsJson) ?? [];
        var currentRevision = await db.TimelineEntries.Where(x => x.Id == proposal.EntryId).Select(x => x.Timeline.FactRevision).SingleAsync(ct);
        var stale = proposal.Status == "Pending" && proposal.ExpectedRevision != currentRevision;
        return new(proposal.Id, proposal.Status, stale ? "Stale:Regenerate" : status,
            proposal.Status == "Pending" && !stale && questions.All(x => !string.IsNullOrWhiteSpace(x.Answer)),
            additions, invalidations, questions, coverage, Warnings(coverage), proposal.SourceFingerprint);
    }

    /// <summary>Creates the planner agent without exposing factory errors through the API.</summary>
    private ICustomAgent CreateAgentSafely()
    {
        try
        {
            return createAgent();
        }
        catch
        {
            throw new TimelineFactProviderException("Unavailable");
        }
    }

    /// <summary>Supplies recall-limit and, when needed, incomplete-history warnings for a proposal.</summary>
    private static string[] Warnings(TimelineFactCoverage coverage) =>
        [
            .. (coverage.EntriesWithoutCompletedExtraction > 0 || coverage.CurrentExtractionState != "Completed"
                ? new[] { "Incomplete history: extraction/backfill is absent, pending or failed. No claim of exhaustive conflict detection." }
                : Array.Empty<string>()),
            "Search is bounded lexical/entity recall, not exhaustive; candidate and result limits may truncate context."
        ];
}
