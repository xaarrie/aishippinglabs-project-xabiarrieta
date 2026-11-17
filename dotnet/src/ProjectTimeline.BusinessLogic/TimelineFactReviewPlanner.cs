using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

public sealed record TimelineFactAnswer(int QuestionIndex, string Answer);
public sealed record TimelineFactReviewPlan(TimelineFactDraft Draft, long ExpectedRevision, string SourceFingerprint,
    TimelineFactCoverage Coverage, string Status, Guid? PreviousProposalId);

/// <summary>
/// Read-only planning over one frozen baseline. The application retains its single Prepare and manual atomic Accept.
/// Technical/stale work cannot publish; valid unresolved intent becomes questions that block manual acceptance.
/// </summary>
public sealed class TimelineFactReviewPlanner(ProjectTimelineDbContext db, TimelineFactScope scope, Guid actorId,
    bool administrator, TimelineFactOptimizationAgent? optimizationAgent = null, TimelineFactReviewOptions? options = null)
{
    private readonly TimelineFactSearch search = new(db, scope, actorId, administrator);
    private readonly TimelineFactOptimizationAgent agent = optimizationAgent ?? new();

    public async Task<TimelineFactReviewPlan> PlanAsync(Guid? previousProposalId = null,
        IReadOnlyList<TimelineFactAnswer>? answers = null, CancellationToken ct = default)
    {
        try { return await PlanCoreAsync(previousProposalId, answers, ct); }
        catch (AgentInputBudgetException error) when (error.Reason == AgentInputBudgetReason.InputLimit)
        { throw new TimelineFactBudgetExceededException(); }
    }

    private async Task<TimelineFactReviewPlan> PlanCoreAsync(Guid? previousProposalId,
        IReadOnlyList<TimelineFactAnswer>? answers, CancellationToken ct)
    {
        var counter = new TimelineFactReviewRequestCounter();
        using var budget = AgentExecutionBudget.Start(new(TimelineFactReviewOptions.MaximumProviderRequests,
            TimelineFactReviewOptions.OutputTokens, TimeSpan.FromMinutes(5))
        {
            InputBudget = new(TimelineFactReviewOptions.ContextTokens, TimelineFactReviewOptions.SafetyTokens) { Counter = counter }
        }, ct);
        var token = budget.Token;
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(db, search, previousProposalId, answers, options, token);
        var frozenSearch = search.Freeze(snapshot);
        var evidence = new TimelineFactReviewEvidence(frozenSearch, db, snapshot.Options, token);
        var batches = await new TimelineFactReviewBatchPlanner(snapshot, frozenSearch, evidence, counter).PlanAsync(token);
        var results = new List<TimelineFactReviewBatchResult>();
        var processed = new HashSet<Guid>();
        foreach (var batch in batches)
        {
            budget.ThrowIfStopped(); evidence.ThrowIfFailed(); batch.Conversation.ThrowIfFailed();
            await batch.Conversation.ActivateSeedsAsync();
            // Earlier tools may have spent shared reads. Refresh only the literal remaining-read instruction,
            // then remeasure locally using exactly the request that will execute; no paid resubmission exists.
            var request = TimelineFactOptimizationAgent.Prepare(batch.Envelope, batch.Conversation);
            var input = await TimelineFactOptimizationAgent.MeasureAsync(request, counter, token);
            if (!TimelineFactReviewBatchPlanner.Fits(input))
                throw new TimelineFactBudgetExceededException();
            batch.Conversation.SetContinuationAllowance(input);
            counter.Conversation = batch.Conversation;
            TimelineFactReviewResult result;
            try { result = await agent.RunPreparedAsync(request, token); }
            finally { batch.Conversation.ThrowIfFailed(); }
            budget.ThrowIfStopped();
            // Own the response lists; a reused injected typed agent must not mutate earlier batch results.
            results.Add(new(batch, new() { Additions = result.Additions?.ToList()!, Invalidations = result.Invalidations?.ToList()!,
                Questions = result.Questions?.ToList()!, InvalidationAssessments = result.InvalidationAssessments?.ToList()! }));
            foreach (var candidate in batch.Candidates)
                if (!processed.Add(candidate.Id)) throw new TimelineFactConflictException("Candidate processed twice.");
        }
        evidence.ThrowIfFailed(); budget.ThrowIfStopped();
        var assembly = await TimelineFactReviewAssembler.AssembleAsync(results, snapshot, frozenSearch, db, token);
        if (assembly.Conflicts.Count != 0)
        {
            // Keep original proof validation in the assembler, BEFORE canonical quotes or selections are substituted.
            // Adjudication shares this frozen baseline, terminal evidence state and operation-wide request/deadline budget.
            var adjudicated = await TimelineFactReviewConflictAdjudicator.AdjudicateAsync(assembly, snapshot, evidence,
                agent, counter, budget, snapshot.Questions, token);
            assembly = assembly with { Draft = adjudicated.Draft, Assessments = adjudicated.Assessments };
        }
        await evidence.RevalidateAsync(token);
        await snapshot.RevalidateAsync(db, search, token);
        await TimelineFactReconciliationEvidence.ValidateAsync(db, snapshot.Source.ToEntry(), assembly.Draft.Questions, token);
        evidence.ThrowIfFailed(); token.ThrowIfCancellationRequested(); budget.ThrowIfStopped();
        var draft = assembly.Draft;
        var status = draft.Questions.Any(x => string.IsNullOrWhiteSpace(x.Answer)) ? "NeedsClarification"
            : draft.Additions.Count + draft.Invalidations.Count == 0 ? "NoChangesProposed" : "DraftForReview";
        if (snapshot.Coverage.EntriesWithoutCompletedExtraction > 0 || snapshot.Coverage.CurrentExtractionState != "Completed")
            status = "IncompleteHistory:" + status;
        return new(draft, snapshot.ExpectedRevision, snapshot.SourceFingerprint, snapshot.Coverage, status, previousProposalId);
    }
}
