using System.Text.Json;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>A connected set of competing historical targets and their proposed replacements.</summary>
/// <param name="TargetIds">Historical fact IDs linked by the competing intents.</param>
/// <param name="ReplacementIndices">Addition indices in the original assembled draft.</param>
/// <param name="InvalidationIndices">Invalidation indices in the original assembled draft.</param>
internal sealed record TimelineFactReviewConflictComponent(IReadOnlyList<Guid> TargetIds,
    IReadOnlyList<int> ReplacementIndices, IReadOnlyList<int> InvalidationIndices);

/// <summary>The draft after applying selections and turning unresolved alternatives into questions.</summary>
/// <param name="Draft">The filtered draft with its merged clarification questions.</param>
/// <param name="Assessments">Assessments aligned with the filtered invalidations.</param>
/// <param name="Components">The conflict components that remain unresolved.</param>
internal sealed record TimelineFactReviewDeferral(TimelineFactDraft Draft,
    IReadOnlyList<TimelineFactInvalidationAssessment> Assessments, IReadOnlyList<TimelineFactReviewConflictComponent> Components);

/// <summary>Groups and resolves known competing intents without inferring new semantic contradictions.</summary>
internal static class TimelineFactReviewConflictResolver
{
    /// <summary>Walks the target-to-replacement links from targets with more than one intent.</summary>
    internal static IReadOnlyList<TimelineFactReviewConflictComponent> FindComponents(TimelineFactReviewAssembly assembly)
    {
        ValidateBindings(assembly);
        var invalidations = assembly.Draft.Invalidations;
        var seeds = invalidations.GroupBy(x => x.FactId).Where(x => x.Count() > 1).Select(x => x.Key).Order().ToArray();
        var visited = new HashSet<Guid>();
        var components = new List<TimelineFactReviewConflictComponent>();
        foreach (var seed in seeds)
        {
            if (visited.Contains(seed)) continue;
            var targets = new HashSet<Guid> { seed };
            var replacements = new HashSet<int>();
            var intentions = new HashSet<int>();
            // Bipartite closure: target -> ALL alternatives -> EVERY invalidation using an alternative -> target.
            // EntityKey equality supplies no edge and cannot establish incompatibility or duplicate provenance.
            bool changed;
            do
            {
                changed = false;
                for (var i = 0; i < invalidations.Count; i++)
                {
                    var intent = invalidations[i];
                    var replacement = intent.InvalidatingAdditionIndex!.Value;
                    if (!targets.Contains(intent.FactId) && !replacements.Contains(replacement)) continue;
                    changed |= intentions.Add(i);
                    changed |= targets.Add(intent.FactId);
                    changed |= replacements.Add(replacement);
                }
            } while (changed);
            visited.UnionWith(targets);
            components.Add(new(Array.AsReadOnly(targets.Order().ToArray()), Array.AsReadOnly(replacements.Order().ToArray()),
                Array.AsReadOnly(intentions.Order().ToArray())));
        }
        return components.AsReadOnly();
    }

    /// <summary>Uses the normal selection path to defer every competing component.</summary>
    internal static TimelineFactReviewDeferral DeferUnresolved(TimelineFactReviewAssembly assembly,
        IReadOnlyList<TimelineFactQuestion> trustedPriorQuestions)
    {
        var catalogue = TimelineFactReviewSelectionCatalogue.Create(assembly);
        return ApplySelections(assembly, new(catalogue.Components.Select(x => x.Deferred()).ToArray()), trustedPriorQuestions);
    }

    /// <summary>Validates choices, retains selected and unaffected entries, and writes questions for unresolved intents.</summary>
    internal static TimelineFactReviewDeferral ApplySelections(TimelineFactReviewAssembly assembly,
        TimelineFactReviewSelectionResponse response, IReadOnlyList<TimelineFactQuestion> trustedPriorQuestions)
    {
        // Validate against the UNTOUCHED assembly first. Never fabricate a filtered assembly with stale bindings.
        var selection = TimelineFactReviewSelectionCatalogue.Create(assembly).Validate(response);
        var components = selection.Unresolved;
        var questions = MergeQuestions(assembly.Draft.Questions, trustedPriorQuestions);
        var disputed = components.SelectMany(x => x.ReplacementIndices).ToHashSet();
        // Questions retain literal alternatives and intentions, not a persisted assessment/origin ledger.
        // Complete original proofs and assigned durable inputs stay privately owned in assembly.Bindings.
        foreach (var original in assembly.Bindings.Additions.Where(x => disputed.Contains(x.GlobalIndex)))
            Pending(questions, "Unresolved replacement: " + JsonSerializer.Serialize(new
            { original.BatchId, original.LocalIndex, original.Addition }) + ". Which alternative should apply?");
        foreach (var item in assembly.Bindings.Invalidations.Select((original, index) => (original, index)).Where(x => disputed.Contains(x.original.GlobalAdditionIndex)))
            Pending(questions, "Unresolved invalidation: " + JsonSerializer.Serialize(new
            {
                Id = "i" + item.index, item.original.BatchId, LocalIndex = item.original.Invalidation.InvalidatingAdditionIndex, item.original.Invalidation.FactId,
                item.original.Assessment.HistoricalClaim, item.original.Assessment.ReplacementClaim, item.original.Invalidation.Reason
            }) + ". Should this intended replacement apply?");

        // Compact retained additions first so intents and assessments can share the same replacement remap.
        var additions = new List<TimelineFactCandidate>();
        var remap = new Dictionary<int, int>();
        for (var i = 0; i < assembly.Draft.Additions.Count; i++)
            if (!selection.Additions.TryGetValue(i, out var decision) || decision == TimelineFactReviewAlternativeDecision.Keep)
            {
                remap.Add(i, additions.Count);
                additions.Add(assembly.Draft.Additions[i]);
            }

        var invalidations = new List<TimelineFactRetraction>();
        var assessments = new List<TimelineFactInvalidationAssessment>();
        for (var i = 0; i < assembly.Draft.Invalidations.Count; i++)
        {
            if (selection.Intents.TryGetValue(i, out var decision) && decision != TimelineFactReviewIntentDecision.Apply) continue;
            var intent = assembly.Draft.Invalidations[i];
            if (!remap.TryGetValue(intent.InvalidatingAdditionIndex!.Value, out var replacement)) throw InvalidBinding();
            invalidations.Add(intent with { InvalidatingAdditionIndex = replacement });
            assessments.Add(assembly.Assessments[i] with { InvalidatingAdditionIndex = replacement });
        }
        ValidateQuestions(questions);
        return new(new(additions.AsReadOnly(), invalidations.AsReadOnly(), questions.AsReadOnly()), assessments.AsReadOnly(), components);
    }

    /// <summary>Checks that each original maps to the draft and that every draft addition and invalidation has original evidence.</summary>
    private static void ValidateBindings(TimelineFactReviewAssembly assembly)
    {
        var draft = assembly.Draft;
        var originals = assembly.Bindings.Additions;
        if (draft.Additions.Count > 200 || draft.Invalidations.Count > 50 || draft.Invalidations.Count != assembly.Assessments.Count
            || originals.Select(x => (x.BatchId, x.LocalIndex)).Distinct().Count() != originals.Count) throw InvalidBinding();
        foreach (var original in originals)
        {
            if (original.LocalIndex < 0 || original.GlobalIndex < 0 || original.GlobalIndex >= draft.Additions.Count
                || original.Origins.Count == 0
                || original.Addition with { SourceQuote = draft.Additions[original.GlobalIndex].SourceQuote } != draft.Additions[original.GlobalIndex])
                throw InvalidBinding();
        }
        if (Enumerable.Range(0, draft.Additions.Count).Any(i => !originals.Any(x => x.GlobalIndex == i))) throw InvalidBinding();
        foreach (var original in assembly.Bindings.Invalidations)
        {
            var addition = originals.SingleOrDefault(x => x.BatchId == original.BatchId && x.LocalIndex == original.Invalidation.InvalidatingAdditionIndex);
            if (addition is null || addition.GlobalIndex != original.GlobalAdditionIndex
                || original.Assessment.FactId != original.Invalidation.FactId
                || original.Assessment.InvalidatingAdditionIndex != addition.LocalIndex
                || original.Assessment.ReplacementClaim != addition.Addition.Claim
                || original.Assessment.ReplacementQuote != addition.Addition.SourceQuote
                || !Enumerable.Range(0, draft.Invalidations.Count).Any(i => Matches(original, i))) throw InvalidBinding();
        }
        for (var i = 0; i < draft.Invalidations.Count; i++)
        {
            var index = draft.Invalidations[i].InvalidatingAdditionIndex;
            if (index is null || index < 0 || index >= draft.Additions.Count
                || !assembly.Bindings.Invalidations.Any(x => Matches(x, i))) throw InvalidBinding();
        }

        // Normalize only the index before comparing the original intent and assessment to the assembled pair.
        bool Matches(TimelineFactReviewOriginalInvalidation original, int i)
            => original.Invalidation with { InvalidatingAdditionIndex = original.GlobalAdditionIndex } == draft.Invalidations[i]
                && original.Assessment with { InvalidatingAdditionIndex = original.GlobalAdditionIndex } == assembly.Assessments[i];
    }

    /// <summary>Merges trusted questions and answers without replacing existing answers or extraction lineage.</summary>
    private static List<TimelineFactQuestion> MergeQuestions(IReadOnlyList<TimelineFactQuestion> current,
        IReadOnlyList<TimelineFactQuestion> trusted)
    {
        ValidateQuestions(current);
        ValidateQuestions(trusted);

        var questions = current.ToList();
        foreach (var actual in trusted)
        {
            var index = questions.FindIndex(x => x.Question == actual.Question);
            if (index < 0) questions.Add(actual);
            else if (questions[index] != actual)
            {
                // Only explicitly supplied trusted answers can fill a previously unanswered question.
                if (questions[index].Answer is not null || actual.Answer is null) throw InvalidBinding();
                if (questions[index].ExtractionAnswerId is not null && questions[index].ExtractionAnswerId != actual.ExtractionAnswerId
                    || questions[index].ExtractionGenerationId is not null && questions[index].ExtractionGenerationId != actual.ExtractionGenerationId)
                    throw InvalidBinding();
                questions[index] = actual;
            }
        }
        ValidateQuestions(questions);
        return questions;
    }

    /// <summary>Reuses an unanswered question or finds a distinct bounded question when the original text is already answered.</summary>
    private static void Pending(List<TimelineFactQuestion> questions, string text)
    {
        // At most 100 existing texts can collide. Never treat an actual answer as resolution authority.
        for (var attempt = 0; attempt <= 100; attempt++)
        {
            var candidate = attempt == 0 ? text : text + " (still unresolved " + attempt + ")";
            if (candidate.Length > 2000) throw QuestionBounds();
            var existing = questions.SingleOrDefault(x => x.Question == candidate);
            if (existing is not null)
            {
                if (existing.Answer is null) return;
                continue;
            }
            questions.Add(new(candidate, null));
            ValidateQuestions(questions);
            return;
        }
        throw QuestionBounds();
    }

    /// <summary>Enforces unique question text and the field, count, and serialized length limits.</summary>
    private static void ValidateQuestions(IReadOnlyList<TimelineFactQuestion> questions)
    {
        if (questions.Count > 100 || questions.Any(x => x is null || string.IsNullOrWhiteSpace(x.Question) || x.Question.Length > 2000
                || x.Answer is not null && (string.IsNullOrWhiteSpace(x.Answer) || x.Answer.Length > 4000))
            || questions.Select(x => x.Question).Distinct(StringComparer.Ordinal).Count() != questions.Count
            || JsonSerializer.Serialize(questions).Length > 20000) throw QuestionBounds();
    }

    /// <summary>Creates the conflict for an inconsistent original-to-draft binding.</summary>
    private static TimelineFactConflictException InvalidBinding() => new("Missing or inconsistent original review binding.");

    /// <summary>Creates the conflict used when questions cannot represent all unresolved intent within bounds.</summary>
    private static TimelineFactConflictException QuestionBounds() => new("Unresolved review intent exceeds clarification bounds; no intent was truncated.");
}
