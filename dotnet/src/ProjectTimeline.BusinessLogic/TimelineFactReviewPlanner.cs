using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>A caller-supplied answer to a question on the previous proposal.</summary>
/// <param name="QuestionIndex">The zero-based position in the stored questions.</param>
/// <param name="Answer">The submitted clarification text.</param>
public sealed record TimelineFactAnswer(int QuestionIndex, string Answer);

/// <summary>A read-only planning result with the baseline needed for subsequent publication checks.</summary>
/// <param name="Draft">Proposed additions, invalidations, and clarification questions.</param>
/// <param name="ExpectedRevision">The timeline fact revision captured for planning.</param>
/// <param name="SourceFingerprint">The fingerprint of the source used for the draft.</param>
/// <param name="Coverage">The captured extraction coverage.</param>
/// <param name="Status">The draft outcome, optionally qualified by incomplete history.</param>
/// <param name="PreviousProposalId">The pending proposal used as a starting point, if supplied.</param>
public sealed record TimelineFactReviewPlan(TimelineFactDraft Draft, long ExpectedRevision, string SourceFingerprint,
    TimelineFactCoverage Coverage, string Status, Guid? PreviousProposalId);

/// <summary>
/// Read-only planning over one frozen baseline. The application retains its single Prepare and manual atomic Accept.
/// Technical/stale work cannot publish; valid unresolved intent becomes questions that block manual acceptance.
/// </summary>
/// <param name="db">The context used to capture and revalidate evidence.</param>
/// <param name="scope">The scoped project, timeline, and source entry.</param>
/// <param name="actorId">The actor requesting review.</param>
/// <param name="administrator">The administrator flag supplied to scoped search.</param>
/// <param name="optimizationAgent">An optional agent for review and adjudication.</param>
/// <param name="options">Optional evidence limits for the operation.</param>
public sealed class TimelineFactReviewPlanner(ProjectTimelineDbContext db, TimelineFactScope scope, Guid actorId,
    bool administrator, TimelineFactOptimizationAgent? optimizationAgent = null, TimelineFactReviewOptions? options = null)
{
    private readonly TimelineFactSearch search = new(db, scope, actorId, administrator);
    private readonly TimelineFactOptimizationAgent agent = optimizationAgent ?? new();

    /// <summary>Builds a draft from the current baseline and optional answers to a previous proposal, without persisting it.</summary>
    public async Task<TimelineFactReviewPlan> PlanAsync(Guid? previousProposalId = null,
        IReadOnlyList<TimelineFactAnswer>? answers = null, CancellationToken ct = default)
    {
        try
        {
            return await PlanCoreAsync(previousProposalId, answers, ct);
        }
        catch (AgentInputBudgetException error) when (error.Reason == AgentInputBudgetReason.InputLimit)
        {
            throw new TimelineFactBudgetDiagnostic(TimelineFactBudgetKind.ReviewInputLimitUnknown, null, null, null).Reject();
        }
    }

    /// <summary>Runs bounded review and any adjudication against one revalidated baseline.</summary>
    private async Task<TimelineFactReviewPlan> PlanCoreAsync(Guid? previousProposalId,
        IReadOnlyList<TimelineFactAnswer>? answers, CancellationToken ct)
    {
        var counter = new TimelineFactReviewRequestCounter();
        using var budget = AgentExecutionBudget.Start(new(TimelineFactReviewOptions.MaximumProviderRequests,
            TimelineFactReviewOptions.OutputTokens, TimeSpan.FromMinutes(5))
        {
            InputBudget = AgentModelPolicy.InputBudget() with { Counter = counter }
        }, ct);
        var token = budget.Token;

        // Freeze effective facts once so every batch searches the same authorized baseline.
        var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(db, search, previousProposalId, answers, options, token);
        var frozenSearch = search.Freeze(snapshot);
        var evidence = new TimelineFactReviewEvidence(frozenSearch, db, snapshot.Options, token);
        var batches = await new TimelineFactReviewBatchPlanner(snapshot, frozenSearch, evidence, counter).PlanAsync(token);
        var results = new List<TimelineFactReviewBatchResult>();
        var processed = new HashSet<Guid>();
        foreach (var batch in batches)
        {
            budget.ThrowIfStopped();
            evidence.ThrowIfFailed();
            batch.Conversation.ThrowIfFailed();
            await batch.Conversation.ActivateSeedsAsync();

            // Earlier tools may have spent shared reads. Refresh only the literal remaining-read instruction,
            // then remeasure locally using exactly the request that will execute; no paid resubmission exists.
            var request = TimelineFactOptimizationAgent.Prepare(batch.Envelope, batch.Conversation);
            var input = await TimelineFactOptimizationAgent.MeasureAsync(request, counter, token);
            if (!TimelineFactReviewBatchPlanner.Fits(input))
                throw TimelineFactReviewBatchPlanner.Oversized(input);
            batch.Conversation.SetContinuationAllowance(input);
            counter.Conversation = batch.Conversation;
            TimelineFactReviewResult result;
            try
            {
                result = await agent.RunPreparedAsync(request, token);
            }
            finally
            {
                // A provider response cannot hide a terminal failure observed by a tool.
                batch.Conversation.ThrowIfFailed();
            }
            budget.ThrowIfStopped();

            // Own the response lists; a reused injected typed agent must not mutate earlier batch results.
            results.Add(new(batch, new()
            {
                Additions = result.Additions?.ToList()!,
                Invalidations = result.Invalidations?.ToList()!,
                Questions = result.Questions?.ToList()!,
                InvalidationAssessments = result.InvalidationAssessments?.ToList()!
            }));
            foreach (var candidate in batch.Candidates)
                if (!processed.Add(candidate.Id)) throw new TimelineFactConflictException("Candidate processed twice.");
        }

        evidence.ThrowIfFailed();
        budget.ThrowIfStopped();
        var assembly = await TimelineFactReviewAssembler.AssembleAsync(results, snapshot, frozenSearch, db, token);
        if (assembly.Conflicts.Count != 0)
        {
            // Keep original proof validation in the assembler, BEFORE canonical quotes or selections are substituted.
            // Adjudication shares this frozen baseline, terminal evidence state and operation-wide request/deadline budget.
            var adjudicated = await TimelineFactReviewConflictAdjudicator.AdjudicateAsync(assembly, snapshot, evidence,
                agent, counter, budget, snapshot.Questions, token);
            assembly = assembly with { Draft = adjudicated.Draft, Assessments = adjudicated.Assessments };
        }

        // Recheck both historical inputs and the planning baseline, then verify the draft's extraction references.
        await evidence.RevalidateAsync(token);
        await snapshot.RevalidateAsync(db, search, token);
        await TimelineFactReconciliationEvidence.ValidateAsync(db, snapshot.Source.ToEntry(), assembly.Draft.Questions, token);
        evidence.ThrowIfFailed();
        token.ThrowIfCancellationRequested();
        budget.ThrowIfStopped();

        var draft = assembly.Draft;
        var status = draft.Questions.Any(x => string.IsNullOrWhiteSpace(x.Answer)) ? "NeedsClarification"
            : draft.Additions.Count + draft.Invalidations.Count == 0 ? "NoChangesProposed" : "DraftForReview";
        if (snapshot.Coverage.EntriesWithoutCompletedExtraction > 0 || snapshot.Coverage.CurrentExtractionState != "Completed")
            status = "IncompleteHistory:" + status;
        return new(draft, snapshot.ExpectedRevision, snapshot.SourceFingerprint, snapshot.Coverage, status, previousProposalId);
    }
}
