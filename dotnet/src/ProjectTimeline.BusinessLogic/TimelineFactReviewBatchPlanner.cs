using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Describes transient work prepared for one review batch.</summary>
/// <param name="Id">The zero-based batch ordinal.</param>
/// <param name="Candidates">The durable candidates assigned to this batch.</param>
/// <param name="Conversation">The batch's own evidence delivery view.</param>
/// <param name="Envelope">The source and evidence projected for review.</param>
/// <param name="Request">The request prepared during fitting.</param>
/// <param name="InputCost">The measured input tokens for that request.</param>
internal sealed record TimelineFactReviewBatch(int Id, IReadOnlyList<TimelineFactReviewCandidate> Candidates,
    TimelineFactReviewTools Conversation, object Envelope, TimelineFactOptimizationAgent.PreparedRequest Request, long InputCost);

/// <summary>Links a batch response to the conversation and candidates that produced it.</summary>
/// <param name="Batch">The originating batch.</param>
/// <param name="Result">The review response awaiting original-evidence validation.</param>
internal sealed record TimelineFactReviewBatchResult(TimelineFactReviewBatch Batch, Agents.AgentModels.TimelineFactReviewResult Result);

/// <summary>Counts tokens for the whole operation and stops measurement runs before provider reservation or accounting.</summary>
internal sealed class TimelineFactReviewRequestCounter : IAgentRequestTokenCounter
{
    private readonly AgentRequestTokenCounter counter = new();
    private bool measuring;

    /// <summary>The count captured by measurement, or null before the counter sees the request.</summary>
    internal long? Measurement { get; private set; }

    /// <summary>The most recent input token count in either mode.</summary>
    internal long LastInputCost { get; private set; }

    /// <summary>The conversation whose continuation allowance is updated during normal counting.</summary>
    internal TimelineFactReviewTools? Conversation { get; set; }

    /// <summary>An optional observer for requests counted outside measurement mode.</summary>
    internal Action<IReadOnlyList<ChatMessage>, ChatOptions, long, CancellationToken>? ActualRequest { get; set; }

    /// <summary>Starts measurement with no prior result and rejects a nested measurement.</summary>
    internal void BeginMeasurement()
    {
        if (measuring) throw new InvalidOperationException();
        measuring = true;
        Measurement = null;
    }

    /// <summary>Restores normal request counting without clearing the captured measurement.</summary>
    internal void EndMeasurement() => measuring = false;

    /// <summary>Counts the supplied request and either records a dry-run measurement or updates the active conversation.</summary>
    public long CountTokens(IReadOnlyList<ChatMessage> messages, ChatOptions options, CancellationToken ct)
    {
        var count = counter.CountTokens(messages, options, ct);
        LastInputCost = count;
        if (measuring)
        {
            Measurement = count;
            throw new AgentInputBudgetException(AgentInputBudgetReason.InputLimit);
        }
        // Includes accumulated assistant/function arguments, results, attribution and raw completion metadata.
        Conversation?.SetContinuationAllowance(count);
        ActualRequest?.Invoke(messages, options, count, ct);
        return count;
    }
}

/// <summary>Packs connected candidate groups into review requests without dropping candidates or required evidence.</summary>
/// <param name="snapshot">The fixed review baseline.</param>
/// <param name="search">The retained search construction seam; evidence owns the actual search.</param>
/// <param name="evidence">The shared source catalogues and gated search.</param>
/// <param name="counter">The operation-wide request counter used for dry-run fitting.</param>
internal sealed class TimelineFactReviewBatchPlanner(TimelineFactReviewSnapshot snapshot, TimelineFactSearch search,
    TimelineFactReviewEvidence evidence, TimelineFactReviewRequestCounter counter)
{
    /// <summary>Omits null properties in outgoing evidence projections.</summary>
    private static readonly JsonSerializerOptions ProjectionJson = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Measures candidate packings and returns batches only if every group fits within shared limits.</summary>
    internal async Task<IReadOnlyList<TimelineFactReviewBatch>> PlanAsync(CancellationToken ct)
    {
        _ = search; // Retain the existing construction seam; evidence owns the gated search.
        var candidates = snapshot.Generation?.Candidates ?? [];
        if (candidates.Select(x => x.Id).Distinct().Count() != candidates.Count)
            throw new TimelineFactConflictException("Duplicate durable review candidate identity.");
        var components = Components(candidates);
        // A bounded no-candidate legacy review still examines the FULL source, or explicitly refuses before any send.
        if (components.Count == 0) components.Add([]);
        // All fitting trials share one real operation-wide seed search. Measuring a different
        // candidate packing never repeats or disguises a backend search attempt.
        var terms = Seed(candidates);
        var seeds = await evidence.SearchSeedAsync(terms, 50, ct);
        var batches = new List<TimelineFactReviewBatch>();
        List<TimelineFactReviewCandidate> pending = [];
        TimelineFactReviewBatch? admitted = null;
        foreach (var component in components)
        {
            ct.ThrowIfCancellationRequested();
            evidence.ThrowIfFailed();

            // Measure the actual combined request; token cost is not the sum of separate candidate costs.
            var combined = pending.Concat(component).OrderBy(x => x.Id).ToArray();
            var trial = await PrepareAsync(batches.Count, combined, terms, seeds, ct);
            if (Fits(trial.InputCost))
            {
                pending = combined.ToList();
                admitted = trial;
                continue;
            }

            // Keep the last fitting batch, then try the new group alone without splitting it.
            if (admitted is null) throw Oversized(trial.InputCost);
            batches.Add(admitted);
            pending = component.ToList();
            admitted = await PrepareAsync(batches.Count, component, terms, seeds, ct);
            if (!Fits(admitted.InputCost)) throw Oversized(admitted.InputCost);
        }
        if (admitted is not null) batches.Add(admitted);
        // Assignment is not a promise of exhaustive historical semantic coverage.
        var assigned = batches.SelectMany(x => x.Candidates).Select(x => x.Id).ToArray();
        if (assigned.Length != candidates.Count || !assigned.Order().SequenceEqual(candidates.Select(x => x.Id).Order())
            || assigned.Distinct().Count() != assigned.Length) throw new TimelineFactConflictException("Incomplete review input assignment.");
        if (batches.Count > TimelineFactReviewOptions.MaximumProviderRequests)
            throw new TimelineFactConflictException("Review requires more initial calls than the shared operation permits.");
        return batches.AsReadOnly();
    }

    /// <summary>Projects one trial's evidence and measures the prepared request without sending it.</summary>
    private async Task<TimelineFactReviewBatch> PrepareAsync(int id, IReadOnlyList<TimelineFactReviewCandidate> candidates,
        string terms, IReadOnlyList<TimelineFactSearchHit> seeds, CancellationToken ct)
    {
        var tools = evidence.CreateConversation();
        var current = tools.PrepareCurrentSource(snapshot, candidates);
        // Local preparation never marks another conversation as delivered and never spends a provider reservation.
        // Known required historical scopes are included COMPLETELY, not a token-unbounded later obligation.
        var contexts = await tools.PrepareSeedContextsAsync(seeds);

        var envelope = new
        {
            batch_id = id,
            original_entry = new { snapshot.Source.Id },
            current_source = ProjectCurrentSource(current),
            coverage = snapshot.Coverage,
            generation_id = snapshot.Generation?.Id,
            pending_extraction_candidates = candidates,
            pending_candidates_truncated = false,
            previous_proposal = ProjectPreviousProposal(),
            user_answers = snapshot.Answers,
            clarification_evidence = ProjectQuestions(),
            seed_terms = terms,
            seed_facts = seeds.Select(ProjectSeedFact).ToArray(),
            seed_contexts = ProjectSeedContexts(contexts)
        };
        var request = TimelineFactOptimizationAgent.Prepare(envelope, tools);
        var cost = await TimelineFactOptimizationAgent.MeasureAsync(request, counter, ct);
        return new(id, candidates, tools, envelope, request, cost);
    }

    /// <summary>Projects the previous proposal with question indices instead of duplicating the evidence catalogue.</summary>
    private JsonObject? ProjectPreviousProposal()
    {
        if (snapshot.PreviousProposal is not { } previous) return null;
        var projected = JsonNode.Parse(previous.GetRawText())!.AsObject();
        projected["questions"] = JsonSerializer.SerializeToNode(new { catalogue = "clarification_evidence",
            indices = Enumerable.Range(0, previous.GetProperty("questions").GetArrayLength()).ToArray() });
        return projected;
    }

    /// <summary>Builds a compact question table with shared answer-text references and optional extraction lineage.</summary>
    private object ProjectQuestions()
    {
        if (snapshot.Questions.Count == 0) return Array.Empty<object>();
        var submitted = snapshot.Answers.Select((answer, index) => (Text: answer.Answer, Index: index))
            .GroupBy(x => x.Text, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.First().Index, StringComparer.Ordinal);
        // A labelled table avoids repeating object-property names for every distinct historical Q&A record.
        // Optional lineage columns are absent only when ALL their values are null, as on the original question records.
        var lineage = snapshot.Questions.Any(x => x.ExtractionGenerationId is not null || x.ExtractionAnswerId is not null);
        var texts = snapshot.Questions.Where(x => x.Answer is not null).Select(x => x.Answer!).Distinct(StringComparer.Ordinal).ToArray();
        return new
        {
            columns = lineage ? new[] { "Question", "Answer", "ExtractionGenerationId", "ExtractionAnswerId" }
                : new[] { "Question", "Answer" },
            // Reference a submitted literal rather than repeat it, even when prior distinct records share that answer text.
            // A text reference does not change a row's question index or immutable extraction provenance.
            answer_texts = texts.Select(text => submitted.TryGetValue(text, out var submission)
                ? (object)new { SubmittedAnswerIndex = submission } : text).ToArray(),
            rows = snapshot.Questions.Select(question =>
            {
                object? answer = question.Answer is null ? null : Array.IndexOf(texts, question.Answer);
                return lineage ? new object?[] { question.Question, answer, question.ExtractionGenerationId, question.ExtractionAnswerId }
                    : new object?[] { question.Question, answer };
            }).ToArray()
        };
    }

    /// <summary>Projects answer spans as UTF-16 slices of the clarification table instead of repeating their text.</summary>
    private JsonObject ProjectCurrentSource(object current)
    {
        var projected = JsonSerializer.SerializeToNode(current, ProjectionJson)!.AsObject();
        var answers = snapshot.Questions.Select((question, index) => (question, index)).Where(x => x.question.Answer is not null)
            .ToDictionary(x => TimelineFactReviewCurrentSource.AnswerReference(snapshot, x.index), x => x.index);
        foreach (var passage in projected["passages"]!.AsArray().Select(x => x!.AsObject()))
        {
            if (passage["Field"]!.GetValue<string>() != "Answer") continue;
            passage["ClarificationIndex"] = answers[passage["AnswerReference"]!.GetValue<string>()];
            passage.Remove("Text"); // The exact UTF-16 Start/Length slice resolves through the trusted Q&A catalogue.
        }
        return projected;
    }

    /// <summary>Projects seed fact metadata without answer bodies, retaining the explicit creation review marker.</summary>
    private static Dictionary<string, object?> ProjectSeedFact(TimelineFactSearchHit fact)
    {
        var projected = JsonSerializer.SerializeToElement(TimelineFactReviewEvidence.PublicFact(fact), ProjectionJson)
            .EnumerateObject().ToDictionary(x => x.Name, x => (object?)x.Value.Clone());
        // Dictionary null values are explicit even with WhenWritingNull: restore ONLY this direct-origin marker.
        projected["CreationReviewId"] = fact.CreationReviewId;
        return projected;
    }

    /// <summary>Shares repeated seed passages by index while preserving each fact's ordered source scope.</summary>
    private static object[] ProjectSeedContexts(IReadOnlyList<TimelineFactSourceContext> contexts)
    {
        // First-occurrence Passages across contexts form a single catalogue; each fact keeps its own ordered scope.
        var catalogue = new Dictionary<string, (int Index, TimelineFactReviewPassage Passage)>(StringComparer.Ordinal);
        return contexts.Select((context, factIndex) =>
        {
            var added = new List<TimelineFactReviewPassage>();
            var indices = new List<int>();
            foreach (var passage in context.Passages ?? [])
            {
                if (catalogue.TryGetValue(passage.Id, out var existing))
                {
                    if ((existing.Passage with { Text = passage.Text }) != passage
                        || passage.Text is not null && passage.Text != existing.Passage.Text)
                        throw new TimelineFactConflictException("Inconsistent shared seed passage identity.");
                    indices.Add(existing.Index);
                }
                else
                {
                    if (passage.Text is null) throw new TimelineFactConflictException("Seed passage reference lacks literal text.");
                    indices.Add(catalogue.Count);
                    catalogue.Add(passage.Id, (catalogue.Count, passage));
                    added.Add(passage);
                }
            }
            return (object)new { FactIndex = factIndex, context.Scope, context.Delivery, context.ContextId,
                Passages = added, PassageIndices = indices, context.TotalPassages, context.NextPassageStart };
        }).ToArray();
    }

    /// <summary>Checks whether an initial request leaves the configured continuation reserve.</summary>
    internal static bool Fits(long cost) => cost <= TimelineFactReviewOptions.AvailableInputTokens
        - TimelineFactReviewOptions.ContinuationReserveUnits;

    /// <summary>Creates the budget failure used when a candidate group cannot fit on its own.</summary>
    internal static TimelineFactBudgetExceededException Oversized(long cost) =>
        new TimelineFactBudgetDiagnostic(TimelineFactBudgetKind.ReviewInputEstimate, 0, cost,
            TimelineFactReviewOptions.AvailableInputTokens - TimelineFactReviewOptions.ContinuationReserveUnits).Reject();

    /// <summary>Derives a bounded lexical seed query from candidate claims and keys, or from the source if none exist.</summary>
    private string Seed(IReadOnlyList<TimelineFactReviewCandidate> candidates)
    {
        var text = candidates.Count == 0 ? snapshot.Source.Title + " " + snapshot.Source.Content
            : string.Join(' ', candidates.Select(x => x.Candidate.EntityKey + " " + x.Candidate.Claim));
        var terms = string.Join(' ', Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}_-]{2,}")
            .Select(x => x.Value).Distinct().Take(12));
        return terms.Length <= 300 ? terms : terms[..300]; // Lexical query cap, never candidate coverage truncation.
    }

    /// <summary>Groups candidates connected by claim similarity, current passages, or shared historical targets.</summary>
    private List<IReadOnlyList<TimelineFactReviewCandidate>> Components(IReadOnlyList<TimelineFactReviewCandidate> candidates)
    {
        var ordered = candidates.OrderBy(x => x.Id).ToArray();
        var parents = Enumerable.Range(0, ordered.Length).ToArray();

        // Follow the union links to the current representative of this candidate's group.
        int Root(int i)
        {
            while (parents[i] != i) i = parents[i];
            return i;
        }

        var catalogue = evidence.CurrentCatalogue(snapshot);
        var passages = ordered.Select(x => TimelineFactReviewCurrentSource.Select(snapshot, [x], includeTitle: false, catalogue).Select(p => p.Id).ToHashSet()).ToArray();
        var targets = ordered.Select(x => snapshot.Facts.Where(f => RelatedClaim(x.Candidate.Claim, f.Claim))
            .Select(f => f.Id).ToHashSet()).ToArray();

        // Shared evidence links are transitive; keep each connected group in one batch.
        for (var i = 0; i < ordered.Length; i++)
            for (var j = i + 1; j < ordered.Length; j++)
                if (RelatedClaim(ordered[i].Candidate.Claim, ordered[j].Candidate.Claim)
                    || passages[i].Overlaps(passages[j]) || targets[i].Overlaps(targets[j])) parents[Root(j)] = Root(i);

        return ordered.Select((x, i) => (Candidate: x, Root: Root(i))).GroupBy(x => x.Root)
            .Select(x => (IReadOnlyList<TimelineFactReviewCandidate>)x.Select(y => y.Candidate).ToArray()).ToList();
    }

    /// <summary>Common words excluded from the lexical grouping heuristic.</summary>
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
        { "the", "and", "for", "with", "that", "this", "from", "has", "have", "are", "was", "will", "not", "instead", "now" };

    /// <summary>Tests for equal claims or at least two shared significant words as a conservative grouping heuristic.</summary>
    private static bool RelatedClaim(string first, string second)
    {
        if (first.Equals(second, StringComparison.OrdinalIgnoreCase)) return true;

        // Ignore short and common words before comparing the two distinct term sets.
        HashSet<string> Terms(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}_-]{3,}")
            .Select(x => x.Value).Where(x => !StopWords.Contains(x)).ToHashSet();
        var a = Terms(first);
        var b = Terms(second);
        // Conservative lexical affinity, not an assertion of semantic independence. Entity-key equality alone is insufficient.
        return a.Intersect(b).Take(2).Count() >= 2;
    }
}

/// <summary>Builds and selects literal current-entry and clarification passages for review.</summary>
internal static class TimelineFactReviewCurrentSource
{
    /// <summary>Derives a current-passage ID from its UTF-8 evidence binding.</summary>
    private static string Id(string binding) => "current:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(binding)));

    /// <summary>Binds an answer reference to the source version, question index, and extraction lineage.</summary>
    internal static string AnswerReference(TimelineFactReviewSnapshot snapshot, int index)
    {
        var question = snapshot.Questions[index];
        return $"current:{snapshot.Source.Id:N}:{snapshot.SourceFingerprint}:question:{index}:generation:{question.ExtractionGenerationId:N}:answer:{question.ExtractionAnswerId:N}";
    }

    /// <summary>Builds the complete ordered catalogue from the source fields and actual answers.</summary>
    internal static IReadOnlyList<TimelineFactReviewPassage> Catalogue(TimelineFactReviewSnapshot snapshot)
    {
        var prefix = $"current:{snapshot.Source.Id:N}:{snapshot.SourceFingerprint}";
        var passages = TimelineExtractionEvidence.Create(snapshot.Source.Title, snapshot.Source.Content, snapshot.Source.Id, null)
            .Select(x => new TimelineFactReviewPassage(Id($"{prefix}:{x.Id}"), x.Source, null, x.Start, x.Length, x.Text)).ToList();
        for (var i = 0; i < snapshot.Questions.Count; i++)
        {
            var question = snapshot.Questions[i];
            if (question.Answer is not { } answer) continue;
            var reference = AnswerReference(snapshot, i);
            passages.AddRange(TimelineExtractionEvidence.Create("", answer, snapshot.Source.Id, null)
                .Select(x => new TimelineFactReviewPassage(Id($"{reference}:{x.Id}"), "Answer", reference, x.Start, x.Length, x.Text)));
        }
        return passages.AsReadOnly();
    }

    /// <summary>Selects passages around each candidate's literal quote, or the full catalogue for a no-candidate review.</summary>
    internal static IReadOnlyList<TimelineFactReviewPassage> Select(TimelineFactReviewSnapshot snapshot,
        IReadOnlyList<TimelineFactReviewCandidate> candidates, bool includeTitle = true, IReadOnlyList<TimelineFactReviewPassage>? catalogue = null)
    {
        catalogue ??= Catalogue(snapshot);
        if (candidates.Count == 0) return catalogue;
        var selected = catalogue.Where(x => includeTitle && x.Field == "Title").Take(1).Select(x => x.Id).ToHashSet();
        foreach (var candidate in candidates)
        {
            var found = false;
            foreach (var field in catalogue.GroupBy(x => (x.Field, x.AnswerReference)))
            {
                if ((candidate.Candidate.SourceKind == "Clarification") != (field.Key.Field == "Answer")) continue;
                var spans = field.ToArray();
                var text = string.Concat(spans.Select(x => x.Text));
                var offset = text.IndexOf(candidate.Candidate.SourceQuote, StringComparison.Ordinal);
                if (offset < 0) continue;
                found = true;

                // Keep the spans covering the first literal match plus one neighbor on each available side.
                var first = Array.FindIndex(spans, x => x.Start + x.Length > offset);
                var last = Array.FindLastIndex(spans, x => x.Start < offset + candidate.Candidate.SourceQuote.Length);
                for (var i = Math.Max(0, first - 1); i <= Math.Min(spans.Length - 1, last + 1); i++) selected.Add(spans[i].Id);
            }
            if (!found) throw new TimelineFactConflictException("Candidate has no literal current-source passage binding.");
        }
        return catalogue.Where(x => selected.Contains(x.Id)).ToArray();
    }
}
