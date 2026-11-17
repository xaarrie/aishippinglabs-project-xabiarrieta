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

// Internal, transient work descriptions, not a persisted resolution ledger or public result schema.
internal sealed record TimelineFactReviewBatch(int Id, IReadOnlyList<TimelineFactReviewCandidate> Candidates,
    TimelineFactReviewTools Conversation, object Envelope, TimelineFactOptimizationAgent.PreparedRequest Request, long InputCost);
internal sealed record TimelineFactReviewBatchResult(TimelineFactReviewBatch Batch, Agents.AgentModels.TimelineFactReviewResult Result);

/// <summary>One trusted counter for the entire operation. Measuring ALWAYS rejects before reservation/accounting.</summary>
internal sealed class TimelineFactReviewRequestCounter : IAgentRequestTokenCounter
{
    private readonly AgentRequestTokenCounter counter = new();
    private bool measuring;
    internal long? Measurement { get; private set; }
    internal long LastInputCost { get; private set; }
    internal TimelineFactReviewTools? Conversation { get; set; }
    internal Action<IReadOnlyList<ChatMessage>, ChatOptions, long, CancellationToken>? ActualRequest { get; set; }
    internal void BeginMeasurement() { if (measuring) throw new InvalidOperationException(); measuring = true; Measurement = null; }
    internal void EndMeasurement() => measuring = false;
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

internal sealed class TimelineFactReviewBatchPlanner(TimelineFactReviewSnapshot snapshot, TimelineFactSearch search,
    TimelineFactReviewEvidence evidence, TimelineFactReviewRequestCounter counter)
{
    private static readonly JsonSerializerOptions ProjectionJson = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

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
            ct.ThrowIfCancellationRequested(); evidence.ThrowIfFailed();
            var combined = pending.Concat(component).OrderBy(x => x.Id).ToArray();
            var trial = await PrepareAsync(batches.Count, combined, terms, seeds, ct);
            if (Fits(trial.InputCost)) { pending = combined.ToList(); admitted = trial; continue; }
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
            batch_id = id, original_entry = new { snapshot.Source.Id }, current_source = ProjectCurrentSource(current),
            coverage = snapshot.Coverage, generation_id = snapshot.Generation?.Id,
            pending_extraction_candidates = candidates, pending_candidates_truncated = false,
            previous_proposal = ProjectPreviousProposal(), user_answers = snapshot.Answers,
            clarification_evidence = ProjectQuestions(), seed_terms = terms,
            seed_facts = seeds.Select(ProjectSeedFact).ToArray(), seed_contexts = ProjectSeedContexts(contexts)
        };
        var request = TimelineFactOptimizationAgent.Prepare(envelope, tools);
        var cost = await TimelineFactOptimizationAgent.MeasureAsync(request, counter, ct);
        return new(id, candidates, tools, envelope, request, cost);
    }

    // Outgoing-only references. The immutable snapshot and server-owned delivery/proof ledgers stay intact.
    private JsonObject? ProjectPreviousProposal()
    {
        if (snapshot.PreviousProposal is not { } previous) return null;
        var projected = JsonNode.Parse(previous.GetRawText())!.AsObject();
        projected["questions"] = JsonSerializer.SerializeToNode(new { catalogue = "clarification_evidence",
            indices = Enumerable.Range(0, previous.GetProperty("questions").GetArrayLength()).ToArray() });
        return projected;
    }

    private object ProjectQuestions()
    {
        if (snapshot.Questions.Count == 0) return Array.Empty<object>();
        var submitted = snapshot.Answers.Select((answer, index) => (Text: answer.Answer, Index: index))
            .GroupBy(x => x.Text, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.First().Index, StringComparer.Ordinal);
        // A labelled table avoids repeating object-property names for every distinct historical Q&A record.
        // Optional lineage columns are absent only when ALL their values are null, as on the original question records.
        var lineage = snapshot.Questions.Any(x => x.ExtractionGenerationId is not null || x.ExtractionAnswerId is not null);
        var texts = snapshot.Questions.Where(x => x.Answer is not null).Select(x => x.Answer!).Distinct(StringComparer.Ordinal).ToArray();
        return new { columns = lineage ? new[] { "Question", "Answer", "ExtractionGenerationId", "ExtractionAnswerId" }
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
            }).ToArray() };
    }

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

    private static Dictionary<string, object?> ProjectSeedFact(TimelineFactSearchHit fact)
    {
        var projected = JsonSerializer.SerializeToElement(TimelineFactReviewEvidence.PublicFact(fact), ProjectionJson)
            .EnumerateObject().ToDictionary(x => x.Name, x => (object?)x.Value.Clone());
        // Dictionary null values are explicit even with WhenWritingNull: restore ONLY this direct-origin marker.
        projected["CreationReviewId"] = fact.CreationReviewId;
        return projected;
    }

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

    internal static bool Fits(long cost) => cost + TimelineFactReviewOptions.OutputTokens
        + TimelineFactReviewOptions.SafetyTokens + TimelineFactReviewOptions.ContinuationReserveUnits <= TimelineFactReviewOptions.ContextTokens;
    private static TimelineFactBudgetExceededException Oversized(long cost) => new();

    private string Seed(IReadOnlyList<TimelineFactReviewCandidate> candidates)
    {
        var text = candidates.Count == 0 ? snapshot.Source.Title + " " + snapshot.Source.Content
            : string.Join(' ', candidates.Select(x => x.Candidate.EntityKey + " " + x.Candidate.Claim));
        var terms = string.Join(' ', Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}_-]{2,}")
            .Select(x => x.Value).Distinct().Take(12));
        return terms.Length <= 300 ? terms : terms[..300]; // Lexical query cap, never candidate coverage truncation.
    }

    private List<IReadOnlyList<TimelineFactReviewCandidate>> Components(IReadOnlyList<TimelineFactReviewCandidate> candidates)
    {
        var ordered = candidates.OrderBy(x => x.Id).ToArray();
        var parents = Enumerable.Range(0, ordered.Length).ToArray();
        int Root(int i) { while (parents[i] != i) i = parents[i]; return i; }
        var catalogue = evidence.CurrentCatalogue(snapshot);
        var passages = ordered.Select(x => TimelineFactReviewCurrentSource.Select(snapshot, [x], includeTitle: false, catalogue).Select(p => p.Id).ToHashSet()).ToArray();
        var targets = ordered.Select(x => snapshot.Facts.Where(f => RelatedClaim(x.Candidate.Claim, f.Claim))
            .Select(f => f.Id).ToHashSet()).ToArray();
        for (var i = 0; i < ordered.Length; i++)
        for (var j = i + 1; j < ordered.Length; j++)
            if (RelatedClaim(ordered[i].Candidate.Claim, ordered[j].Candidate.Claim)
                || passages[i].Overlaps(passages[j]) || targets[i].Overlaps(targets[j])) parents[Root(j)] = Root(i);
        return ordered.Select((x, i) => (Candidate: x, Root: Root(i))).GroupBy(x => x.Root)
            .Select(x => (IReadOnlyList<TimelineFactReviewCandidate>)x.Select(y => y.Candidate).ToArray()).ToList();
    }

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
        { "the", "and", "for", "with", "that", "this", "from", "has", "have", "are", "was", "will", "not", "instead", "now" };
    private static bool RelatedClaim(string first, string second)
    {
        if (first.Equals(second, StringComparison.OrdinalIgnoreCase)) return true;
        HashSet<string> Terms(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}_-]{3,}")
            .Select(x => x.Value).Where(x => !StopWords.Contains(x)).ToHashSet();
        var a = Terms(first); var b = Terms(second);
        // Conservative lexical affinity, not an assertion of semantic independence. Entity-key equality alone is insufficient.
        return a.Intersect(b).Take(2).Count() >= 2;
    }
}

internal static class TimelineFactReviewCurrentSource
{
    private static string Id(string binding) => "current:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(binding)));
    internal static string AnswerReference(TimelineFactReviewSnapshot snapshot, int index)
    {
        var question = snapshot.Questions[index];
        return $"current:{snapshot.Source.Id:N}:{snapshot.SourceFingerprint}:question:{index}:generation:{question.ExtractionGenerationId:N}:answer:{question.ExtractionAnswerId:N}";
    }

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
                var first = Array.FindIndex(spans, x => x.Start + x.Length > offset);
                var last = Array.FindLastIndex(spans, x => x.Start < offset + candidate.Candidate.SourceQuote.Length);
                for (var i = Math.Max(0, first - 1); i <= Math.Min(spans.Length - 1, last + 1); i++) selected.Add(spans[i].Id);
            }
            if (!found) throw new TimelineFactConflictException("Candidate has no literal current-source passage binding.");
        }
        return catalogue.Where(x => selected.Contains(x.Id)).ToArray();
    }
}
