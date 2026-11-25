using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Identifies a historical fact with competing invalidation intents.</summary>
/// <param name="FactId">The target of the competing intents.</param>
/// <param name="ReplacementIndices">The replacement indices in the assembled additions.</param>
internal sealed record TimelineFactReviewConflict(Guid FactId, IReadOnlyList<int> ReplacementIndices);

/// <summary>Preserves a batch's original addition and evidence before canonicalization.</summary>
/// <param name="BatchId">The originating batch.</param>
/// <param name="LocalIndex">The addition's index in its original response.</param>
/// <param name="GlobalIndex">The corresponding index in the assembled additions.</param>
/// <param name="Addition">The original addition, including its literal quote.</param>
/// <param name="Origins">The original quote's origins in the conversation.</param>
/// <param name="Inputs">The candidates assigned to the batch, not an inferred semantic identity.</param>
internal sealed record TimelineFactReviewOriginalAddition(int BatchId, int LocalIndex, int GlobalIndex,
    TimelineFactCandidate Addition, IReadOnlyList<string> Origins, IReadOnlyList<TimelineFactReviewCandidate> Inputs);

/// <summary>Preserves an original invalidation intent and its semantic assessment before remapping.</summary>
/// <param name="BatchId">The originating batch.</param>
/// <param name="GlobalAdditionIndex">The replacement index in the assembled additions.</param>
/// <param name="Invalidation">The original intent with its batch-local replacement index.</param>
/// <param name="Assessment">The original assessment of the intent.</param>
internal sealed record TimelineFactReviewOriginalInvalidation(int BatchId, int GlobalAdditionIndex,
    TimelineFactRetraction Invalidation, TimelineFactInvalidationAssessment Assessment);

/// <summary>Retains the operation-local links between original responses and the assembled review.</summary>
/// <param name="Additions">All original additions, including coalesced ones.</param>
/// <param name="Invalidations">All original invalidations with their assessments.</param>
internal sealed record TimelineFactReviewBindings(IReadOnlyList<TimelineFactReviewOriginalAddition> Additions,
    IReadOnlyList<TimelineFactReviewOriginalInvalidation> Invalidations);

/// <summary>Collects the assembled review and the evidence needed to resolve competing intents.</summary>
/// <param name="Draft">The combined additions, invalidations, and questions.</param>
/// <param name="Assessments">The assessments in the same order as the draft invalidations.</param>
/// <param name="Conflicts">Historical targets with multiple distinct invalidation intents.</param>
/// <param name="Bindings">The original additions and invalidations underlying the draft.</param>
internal sealed record TimelineFactReviewAssembly(TimelineFactDraft Draft,
    IReadOnlyList<TimelineFactInvalidationAssessment> Assessments, IReadOnlyList<TimelineFactReviewConflict> Conflicts,
    TimelineFactReviewBindings Bindings);

/// <summary>Validates each ORIGINAL proof before canonicalization, provenance-aware deduplication or index remapping.</summary>
internal static class TimelineFactReviewAssembler
{
    /// <summary>Checks batch assignment and original evidence, then combines validated results in batch order.</summary>
    internal static async Task<TimelineFactReviewAssembly> AssembleAsync(IReadOnlyList<TimelineFactReviewBatchResult> batches,
        TimelineFactReviewSnapshot snapshot, TimelineFactSearch search, ProjectTimelineDbContext db, CancellationToken ct)
    {
        if (batches.Count == 0) throw new TimelineFactConflictException("Missing review batch results.");
        if (batches.Select(x => x.Batch.Id).Distinct().Count() != batches.Count)
            throw new TimelineFactConflictException("Duplicate batch result.");
        var expected = snapshot.Generation?.Candidates.Select(x => x.Id).Order().ToArray() ?? [];
        var actual = batches.SelectMany(x => x.Batch.Candidates).Select(x => x.Id).Order().ToArray();
        if (!expected.SequenceEqual(actual) || actual.Distinct().Count() != actual.Length)
            throw new TimelineFactConflictException("Missing or repeated processed review candidate.");

        // Validate every result before any competing intent can be deferred or merged.
        foreach (var batch in batches.OrderBy(x => x.Batch.Id))
        {
            batch.Batch.Conversation.ThrowIfFailed();
            await ValidateOriginalAsync(batch, snapshot, search, db, ct);
        }

        var additions = new List<TimelineFactCandidate>();
        var provenance = new List<string>();
        var map = new Dictionary<(int Batch, int Local), int>();
        var questions = snapshot.Questions.ToList();
        var invalidations = new List<TimelineFactRetraction>();
        var assessments = new List<TimelineFactInvalidationAssessment>();
        var originals = new List<TimelineFactReviewOriginalAddition>();
        var originalInvalidations = new List<TimelineFactReviewOriginalInvalidation>();
        foreach (var item in batches.OrderBy(x => x.Batch.Id))
        {
            var result = item.Result;
            var inputs = Array.AsReadOnly(item.Batch.Candidates.ToArray());
            for (var i = 0; i < result.Additions.Count; i++)
            {
                var original = result.Additions[i];
                var origins = item.Batch.Conversation.CurrentOrigins(original);
                var addition = Canonical(original, item.Batch.Candidates, item.Batch.Conversation);
                var canonicalOrigins = item.Batch.Conversation.CurrentOrigins(addition);
                // Ambiguous answer/source origins cannot establish identical provenance across batches.
                var identity = origins.Count == 1 && canonicalOrigins.Count == 1
                    ? JsonSerializer.Serialize(new { original.SourceQuote, Origin = origins[0], Canonical = canonicalOrigins[0] })
                    : $"ambiguous:{item.Batch.Id}:{i}";
                var index = Enumerable.Range(0, additions.Count).FirstOrDefault(n => additions[n] == addition && provenance[n] == identity, -1);
                if (index < 0)
                {
                    index = additions.Count;
                    additions.Add(addition);
                    provenance.Add(identity);
                }

                map.Add((item.Batch.Id, i), index);
                originals.Add(new(item.Batch.Id, i, index, original, Array.AsReadOnly(origins.ToArray()), inputs));
            }

            // New questions can be carried forward, but only the baseline supplies trusted answers.
            foreach (var question in result.Questions)
                if (!questions.Any(x => x.Question == question.Question)) questions.Add(new(question.Question, null));

            foreach (var invalidation in result.Invalidations)
            {
                if (!map.TryGetValue((item.Batch.Id, invalidation.InvalidatingAdditionIndex!.Value), out var index))
                    throw new TimelineFactConflictException("Missing original replacement binding.");
                var mapped = invalidation with { InvalidatingAdditionIndex = index };
                var originalAssessment = result.InvalidationAssessments.Single(x => x.FactId == invalidation.FactId);
                var assessment = originalAssessment with { InvalidatingAdditionIndex = index };
                originalInvalidations.Add(new(item.Batch.Id, index, invalidation, originalAssessment));
                // Coalesce only if both the mapped intent and its assessment agree; never use last-wins.
                if (invalidations.Zip(assessments).Any(x => x.First == mapped && x.Second == assessment)) continue;
                invalidations.Add(mapped);
                assessments.Add(assessment);
            }
        }
        if (additions.Count > 200 || invalidations.Count > 50 || questions.Count > 100
            || JsonSerializer.Serialize(questions).Length > 20000)
            throw new TimelineFactConflictException("Assembled fact review exceeds global bounds.");
        var conflicts = invalidations.GroupBy(x => x.FactId).Where(x => x.Count() > 1)
            .Select(x => new TimelineFactReviewConflict(x.Key, x.Select(y => y.InvalidatingAdditionIndex!.Value).ToArray())).ToArray();
        return new(new(additions.AsReadOnly(), invalidations.AsReadOnly(), questions.AsReadOnly()), assessments.AsReadOnly(),
            Array.AsReadOnly(conflicts.Select(x => x with { ReplacementIndices = Array.AsReadOnly(x.ReplacementIndices.ToArray()) }).ToArray()),
            new(originals.AsReadOnly(), originalInvalidations.AsReadOnly()));
    }

    /// <summary>Uses the unique matching candidate's quote only when both quotes have the same unambiguous field or answer origin.</summary>
    private static TimelineFactCandidate Canonical(TimelineFactCandidate addition,
        IReadOnlyList<TimelineFactReviewCandidate> candidates, Agents.Tools.TimelineFactReviewTools conversation)
    {
        var matches = candidates.Select(x => x.Candidate).Where(x => x.SourceKind == addition.SourceKind
            && x.Claim == addition.Claim && x.EntityKey == addition.EntityKey && x.EntityType == addition.EntityType).ToArray();
        if (matches.Length != 1) return addition;
        var canonical = addition with { SourceQuote = matches[0].SourceQuote };
        var originalOrigins = conversation.CurrentOrigins(addition);
        var canonicalOrigins = conversation.CurrentOrigins(canonical);

        // Strip the two trailing location components so attribution is compared separately from the quote span.
        static string Field(string origin) => origin[..origin.LastIndexOf(':', origin.LastIndexOf(':') - 1)];
        if (originalOrigins.Count != 1 || canonicalOrigins.Count != 1
            || Field(originalOrigins[0]) != Field(canonicalOrigins[0])) return addition;
        return canonical;
    }

    /// <summary>Checks schema bounds and evidence against the original batch, source snapshot, and authorized historical facts.</summary>
    private static async Task ValidateOriginalAsync(TimelineFactReviewBatchResult item, TimelineFactReviewSnapshot snapshot,
        TimelineFactSearch search, ProjectTimelineDbContext db, CancellationToken ct)
    {
        var result = item.Result;
        var source = snapshot.Source.ToEntry();
        var trusted = snapshot.Questions;
        if (result.Additions is null || result.Invalidations is null || result.Questions is null
            || result.Additions.Count > 200 || result.Invalidations.Count > 50 || result.Questions.Count > 100)
            throw new TimelineFactConflictException("Fact review exceeds bounded schema.");
        if (result.InvalidationAssessments is null || result.InvalidationAssessments.Count > 50
            || result.InvalidationAssessments.Any(x => x is null)
            || result.InvalidationAssessments.Count != result.Invalidations.Count
            || result.InvalidationAssessments.Select(x => x.FactId).Distinct().Count() != result.InvalidationAssessments.Count)
            throw new TimelineFactConflictException("Each invalidation requires exactly one semantic assessment.");

        // Preserve actual answers and extraction lineage; a model can propose only new question text.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var question in result.Questions)
        {
            if (question is null) throw new TimelineFactConflictException("Missing question.");
            Require(question.Question, 2000);
            if (!seen.Add(question.Question)) throw new TimelineFactConflictException("Duplicate question.");
            var stored = trusted.Where(x => x.Question == question.Question).ToArray();
            if ((question.ExtractionGenerationId is not null || question.ExtractionAnswerId is not null) && !stored.Contains(question))
                throw new TimelineFactConflictException("Model supplied extraction provenance.");
            if (question.Answer is not null && !stored.Any(x => x.Answer == question.Answer))
                throw new TimelineFactConflictException("Model supplied an answer without actual user evidence.");
        }
        foreach (var addition in result.Additions)
        {
            if (addition is null) throw new TimelineFactConflictException("Missing addition.");
            Require(addition.Claim, 4000);
            Require(addition.EntityKey, 300);
            Require(addition.EntityType, 100);
            Require(addition.SourceQuote, 20000);

            // A literal quote must exist in the trusted source and have been delivered to this batch.
            var supported = addition.SourceKind switch
            {
                "Entry" => source.Title.Contains(addition.SourceQuote, StringComparison.Ordinal)
                    || source.Content.Contains(addition.SourceQuote, StringComparison.Ordinal),
                "Clarification" => trusted.Any(x => x.Answer?.Contains(addition.SourceQuote, StringComparison.Ordinal) == true),
                _ => false
            };
            if (!supported) throw new TimelineFactConflictException("Addition quote is not in source or actual user answers.");
            if (item.Batch.Conversation.CurrentOrigins(addition).Count == 0)
                throw new TimelineFactConflictException("Original addition quote was not delivered in this conversation.");
        }
        foreach (var invalidation in result.Invalidations)
        {
            if (invalidation is null) throw new TimelineFactConflictException("Missing invalidation.");
            Require(invalidation.Reason, 4000);
            if (invalidation.InvalidatingAdditionIndex is not int index || index < 0 || index >= result.Additions.Count)
                throw new TimelineFactConflictException("Invalidation requires an explicit replacement addition index in this response.");
        }

        // Fetch targets through effective scope, then verify their source fingerprints before checking the proofs.
        var ids = result.Invalidations.Select(x => x.FactId).ToArray();
        if (ids.Distinct().Count() != ids.Length) throw new TimelineFactConflictException("Duplicate invalidation IDs.");
        var facts = await search.FetchAsync(ids, ct);
        if (facts.Count != ids.Length) throw new TimelineFactConflictException("Invalidation IDs are not in authorized effective scope.");
        var sourceIds = facts.Select(x => x.EntryId).Distinct().ToArray();
        var entries = await db.TimelineEntries.AsNoTracking().Where(x => sourceIds.Contains(x.Id)).ToListAsync(ct);
        if (facts.Any(x => entries.SingleOrDefault(e => e.Id == x.EntryId) is not { } entry
            || TimelineFactEvidence.Fingerprint(entry) != x.SourceFingerprint))
            throw new TimelineFactConflictException("Invalidation source fingerprint changed.");
        foreach (var invalidation in result.Invalidations)
        {
            var fact = facts.Single(x => x.Id == invalidation.FactId);
            var assessment = result.InvalidationAssessments.SingleOrDefault(x => x.FactId == fact.Id);
            var addition = result.Additions[invalidation.InvalidatingAdditionIndex!.Value];
            if (!item.Batch.Conversation.DeliveredContexts.TryGetValue(fact.Id, out var context)
                || context.Fact != fact || context.Scope != "Complete" || assessment is null
                || assessment.InvalidatingAdditionIndex != invalidation.InvalidatingAdditionIndex
                || assessment.HistoricalClaim != fact.Claim || assessment.HistoricalSourceFingerprint != fact.SourceFingerprint
                || assessment.ReplacementClaim != addition.Claim || assessment.ReplacementQuote != addition.SourceQuote
                || !assessment.SameScope || assessment.Relationship is not ("Contradiction" or "ExplicitSupersession"))
                throw new TimelineFactConflictException("Invalidation lacks a bound same-scope semantic assessment and delivered context.");
            Require(assessment.SharedScope, 2000);
            Require(assessment.Explanation, 4000);
            Require(assessment.HistoricalQuote, 20000);
            if (!Agents.Tools.TimelineFactReviewTools.HistoricalQuoteSupported(context, assessment.HistoricalQuote))
                throw new TimelineFactConflictException("Historical comparison quote is not in original context.");
        }
    }

    /// <summary>Rejects blank text and text longer than the field's character limit.</summary>
    private static void Require(string value, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > max)
            throw new TimelineFactConflictException("Invalid fact review text.");
    }
}
