using System.ComponentModel;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic.Agents.Tools;

public sealed record TimelineFactSearchGroup(string Query, IReadOnlyList<TimelineFactSearchHit> Hits);
public sealed record TimelineFactSourceContext(TimelineFactSearchHit Fact, string Title, string Content,
    string Scope = "Complete", string Delivery = "Delivered", string ContextId = "",
    IReadOnlyList<TimelineFactReviewPassage>? Passages = null, int TotalPassages = 0, int? NextPassageStart = null);

/// <summary>One delivery view per conversation. Independent views share an operation cache/read budget, never delivered flags.</summary>
public sealed class TimelineFactReviewTools
{
    private readonly TimelineFactReviewEvidence operation;
    private readonly HashSet<string> deliveredPassages = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, TimelineFactSourceContext> deliveredContexts = new();
    private IReadOnlyList<TimelineFactReviewPassage> currentPassages = [];
    private readonly HashSet<string> deliveredCurrent = new(StringComparer.Ordinal);
    private int? continuationReplyBytes;
    private bool seedPending;

    internal void SetContinuationAllowance(long measuredInput)
    {
        var remaining = TimelineFactReviewOptions.ContextTokens - TimelineFactReviewOptions.OutputTokens
            - TimelineFactReviewOptions.SafetyTokens - measuredInput - TimelineFactReviewOptions.ContinuationReserveUnits;
        // The installed policy charges six units per serialized JSON byte (including its escaping allowance).
        // Assistant/function args/raw metadata have a SEPARATE reserve; the actual next leaf is always recounted.
        continuationReplyBytes = (int)Math.Min(operation.Options.MaximumToolReplyBytes, Math.Max(0, remaining / 6));
    }
    private int ReplyBytes => Math.Min(operation.Options.MaximumToolReplyBytes, continuationReplyBytes ?? int.MaxValue);
    private T BoundReply<T>(T value)
    {
        var reply = operation.BoundReply(value, ReplyBytes);
        if (continuationReplyBytes is not null)
            continuationReplyBytes = Math.Max(0, continuationReplyBytes.Value - operation.Options.RequireBytes(value, ReplyBytes));
        return reply;
    }

    internal object PrepareCurrentSource(TimelineFactReviewSnapshot snapshot, IReadOnlyList<TimelineFactReviewCandidate> candidates)
    {
        currentPassages = operation.CurrentCatalogue(snapshot);
        var selected = TimelineFactReviewCurrentSource.Select(snapshot, candidates, catalogue: currentPassages);
        deliveredCurrent.UnionWith(selected.Select(x => x.Id));
        // All actual answers are also delivered verbatim in clarification_evidence, even when not candidate passages.
        deliveredCurrent.UnionWith(currentPassages.Where(x => x.Field == "Answer").Select(x => x.Id));
        return new { fingerprint = snapshot.SourceFingerprint, complete = selected.Count == currentPassages.Count,
            total_passages = currentPassages.Count, passages = selected };
    }

    // B1-only preparation: recorded ORIGINAL origins select evidence, never canonical quotes or all equal occurrences.
    internal object PrepareAdjudicationCurrentSource(TimelineFactReviewSnapshot snapshot,
        IReadOnlyList<TimelineFactReviewOriginalAddition> originals)
    {
        operation.ThrowIfFailed();
        if (originals is null || originals.Count is < 1 or > 200) throw InvalidOrigin();
        var catalogue = operation.CurrentCatalogue(snapshot);
        var fields = catalogue.GroupBy(x => (x.Field, x.AnswerReference)).Select(group =>
            (Spans: group.ToArray(), Text: string.Concat(group.Select(x => x.Text)))).ToArray();
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var related = new Dictionary<Guid, TimelineFactReviewCandidate>();
        foreach (var original in originals)
        {
            var addition = original.Addition;
            if (addition.SourceKind is not ("Entry" or "Clarification") || string.IsNullOrEmpty(addition.SourceQuote)
                || original.Origins.Count == 0 || original.Origins.Distinct(StringComparer.Ordinal).Count() != original.Origins.Count) throw InvalidOrigin();
            var linked = false;
            foreach (var origin in original.Origins)
            {
                var last = origin.LastIndexOf(':');
                var previous = last > 0 ? origin.LastIndexOf(':', last - 1) : -1;
                if (previous < 0 || !int.TryParse(origin.AsSpan(previous + 1, last - previous - 1),
                        System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var offset)
                    || !int.TryParse(origin.AsSpan(last + 1), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var length)) throw InvalidOrigin();
                var field = fields.SingleOrDefault(x => x.Spans[0].Id == origin[..previous]);
                if (field.Spans is null || (addition.SourceKind == "Clarification") != (field.Spans[0].Field == "Answer")
                    || length != addition.SourceQuote.Length || offset < 0 || offset > field.Text.Length - length
                    || !field.Text.AsSpan(offset, length).SequenceEqual(addition.SourceQuote)) throw InvalidOrigin();
                foreach (var span in field.Spans.Where(x => x.Start < offset + length && x.Start + x.Length > offset)) selected.Add(span.Id);
                // Inputs are WHOLE-BATCH assignment, not a proven addition -> durable candidate mapping.
                // Only literal overlapping intervals in this very field/answer establish scope-relatedness.
                foreach (var input in original.Inputs)
                {
                    var candidate = input.Candidate;
                    if (candidate.SourceKind != addition.SourceKind || string.IsNullOrEmpty(candidate.SourceQuote)) continue;
                    for (var start = field.Text.IndexOf(candidate.SourceQuote, StringComparison.Ordinal); start >= 0;
                        start = field.Text.IndexOf(candidate.SourceQuote, start + 1, StringComparison.Ordinal))
                    {
                        if (start >= offset + length || start + candidate.SourceQuote.Length <= offset) continue;
                        if (input.Id == Guid.Empty || related.TryGetValue(input.Id, out var existing) && existing != input) throw InvalidOrigin();
                        related[input.Id] = input; linked = true; break;
                    }
                }
            }
            if (original.Inputs.Count > 0 && !linked) throw InvalidOrigin(); // Required linkage cannot be guessed from claim/entity equality.
        }
        var passages = Array.AsReadOnly(catalogue.Where(x => selected.Contains(x.Id)).ToArray());
        var references = passages.Where(x => x.Field == "Answer").Select(x => x.AnswerReference).ToHashSet(StringComparer.Ordinal);
        var questions = snapshot.Questions.Select((question, index) => new
        {
            index, answer_reference = TimelineFactReviewCurrentSource.AnswerReference(snapshot, index),
            question = new { question.Question, question.ExtractionGenerationId, question.ExtractionAnswerId }
        }).Where(x => references.Contains(x.answer_reference)).ToArray();
        var reply = new
        {
            fingerprint = snapshot.SourceFingerprint, complete = passages.Count == catalogue.Count,
            total_passages = catalogue.Count, passages, clarification_evidence = Array.AsReadOnly(questions),
            answer_text = "Only supplied literal Answer passages; Q&A identities are not full-answer delivery.",
            originals = Array.AsReadOnly(originals.Select(x => new { x.BatchId, x.LocalIndex, x.Addition,
                Origins = Array.AsReadOnly(x.Origins.ToArray()) }).ToArray()),
            scope_related_inputs = Array.AsReadOnly(related.Values.OrderBy(x => x.Id).Select(input => new
                { input, relationship = "LiteralEvidenceOverlapOnly" }).ToArray())
        };
        // The prepared request's native admission owns the bound; commit no proof until the whole preparation succeeds.
        currentPassages = catalogue;
        deliveredCurrent.UnionWith(selected);
        return reply;
    }
    private static TimelineFactConflictException InvalidOrigin() => new("Missing original adjudication evidence or literal input linkage.");

    internal IReadOnlyList<string> CurrentOrigins(TimelineFactCandidate candidate)
    {
        var origins = new List<string>();
        foreach (var field in currentPassages.GroupBy(x => (x.Field, x.AnswerReference)))
        {
            if ((candidate.SourceKind == "Clarification") != (field.Key.Field == "Answer")) continue;
            var spans = field.ToArray();
            var text = string.Concat(spans.Select(x => x.Text));
            for (var offset = text.IndexOf(candidate.SourceQuote, StringComparison.Ordinal); offset >= 0;
                offset = text.IndexOf(candidate.SourceQuote, offset + 1, StringComparison.Ordinal))
            {
                var quoted = spans.Where(x => x.Start < offset + candidate.SourceQuote.Length && x.Start + x.Length > offset).ToArray();
                if (quoted.Length > 0 && quoted.All(x => deliveredCurrent.Contains(x.Id)))
                    origins.Add($"{spans[0].Id}:{offset}:{candidate.SourceQuote.Length}");
            }
        }
        return origins.Order(StringComparer.Ordinal).ToArray();
    }

    [Description("Expand frozen CURRENT source only, not history. start>=0/count 1..16; allowance may lower count. Follow NextPassageStart. Literal attributed UTF-16 passages, one shared read. Complete=ALL current title/content/actual answers delivered in THIS conversation. Hard UTF-8 byte bound, NOT tokens; no summaries/truncation.")]
    public Task<object> expand_current_source(int passageStart, int passageCount = 16) => ReadAsync<object>(() =>
    {
        if (passageStart < 0 || passageStart > currentPassages.Count || passageCount < 1 || passageCount > operation.Options.MaximumExpansionPassages)
            throw new ArgumentOutOfRangeException(nameof(passageStart));
        for (var count = Math.Min(passageCount, currentPassages.Count - passageStart); count >= 0; count--)
        {
            var selected = currentPassages.Skip(passageStart).Take(count).ToArray();
            var pending = deliveredCurrent.Concat(selected.Select(x => x.Id)).ToHashSet();
            var next = Enumerable.Range(0, currentPassages.Count).FirstOrDefault(i => !pending.Contains(currentPassages[i].Id), -1);
            var reply = new { Scope = next < 0 ? "Complete" : "Partial", TotalPassages = currentPassages.Count,
                NextPassageStart = next < 0 ? (int?)null : next,
                Passages = selected.Select(x => x with { Text = deliveredCurrent.Contains(x.Id) ? null : x.Text }).ToArray() };
            if (count == 0 && passageStart < currentPassages.Count) break;
            try { operation.Options.RequireBytes(reply, ReplyBytes); }
            catch (TimelineFactConflictException) { continue; }
            BoundReply(reply);
            deliveredCurrent.UnionWith(pending);
            return Task.FromResult<object>(reply);
        }
        throw new TimelineFactConflictException("Current-source expansion cannot fit remaining conversation allowance.");
    });

    internal async Task<IReadOnlyList<TimelineFactSourceContext>> PrepareSeedContextsAsync(IReadOnlyList<TimelineFactSearchHit> facts)
    {
        seedPending = true;
        var contexts = new List<TimelineFactSourceContext>();
        foreach (var fact in facts)
        {
            var catalogue = await operation.PrepareCatalogueAsync(fact)
                ?? throw new TimelineFactConflictException("Required historical context is unavailable.");
            var spans = catalogue.Passages.Select(x => x with { Text = deliveredPassages.Contains(x.Id) ? null : x.Text }).ToArray();
            deliveredPassages.UnionWith(spans.Select(x => x.Id));
            // Literal passages avoid repeating complete bodies for multiple facts from the same source.
            var context = new TimelineFactSourceContext(TimelineFactReviewEvidence.PublicFact(fact), "", "", "Complete", "Delivered",
                $"review:{fact.EntryId:N}:{fact.SourceFingerprint}:fact:{fact.Id:N}", spans, catalogue.Passages.Count);
            contexts.Add(context);
            deliveredContexts.Add(fact.Id, new(fact, catalogue.Document.Source.Title, catalogue.Document.Source.Content, "Complete",
                Passages: catalogue.Passages));
        }
        return contexts.AsReadOnly(); // Initial-envelope admission owns this bound, not a tool-reply cap.
    }

    internal Task ActivateSeedsAsync() => operation.ObserveAsync(async () =>
    {
        await operation.Gate.WaitAsync(operation.Cancellation);
        try { operation.ThrowIfFailed(); operation.CountRead(); seedPending = false; return true; }
        finally { operation.Gate.Release(); }
    });
    internal IReadOnlyDictionary<Guid, TimelineFactSourceContext> DeliveredContexts => deliveredContexts;
    public const int MaximumCalls = 60;
    public const int MaximumBatchQueries = 20;
    public int RemainingReads => Math.Max(0, operation.RemainingReads - (seedPending ? 1 : 0));
    public TimelineFactReviewTools(TimelineFactSearch search, CancellationToken cancellationToken = default,
        ProjectTimelineDbContext? db = null, TimelineFactReviewOptions? options = null)
        : this(new TimelineFactReviewEvidence(search, db, options, cancellationToken)) { }
    internal TimelineFactReviewTools(TimelineFactReviewEvidence operation) => this.operation = operation;
    public TimelineFactReviewTools CreateConversation() => operation.CreateConversation();
    public Task RevalidateAsync(CancellationToken ct = default) => operation.RevalidateAsync(ct);
    public void ThrowIfFailed() => operation.ThrowIfFailed();
    public IReadOnlyList<TimelineFactSearchHit> PublicFacts(IReadOnlyList<TimelineFactSearchHit> facts)
        => BoundReply(Array.AsReadOnly(facts.Select(TimelineFactReviewEvidence.PublicFact).ToArray()));
    public static string SearchBatchDescription => $"Search frozen accepted valid facts in authorized effective scope. Provide 1..{MaximumBatchQueries} query strings, <=300 characters each; first 12 distinct terms used. Limit 1..{TimelineFactSearch.MaximumResults} per query. Groups retain input order and rank. Lexical recall is NOT exhaustive. Cache hits spend no reads; each uncached query spends one shared read. Hits reference historical answers, not their bodies. Hard serialized UTF-8 byte overflow fails, never truncates.";

    public async Task<IReadOnlyList<TimelineFactSearchHit>> search_facts(string terms, int limit = 20)
        => (await search_facts_batch([terms], limit))[0].Hits;

    public Task<IReadOnlyList<TimelineFactSearchGroup>> search_facts_batch(string[] queries, int limit = 20)
        => operation.ObserveAsync(() => SearchBatchAsync(queries, limit));

    private async Task<IReadOnlyList<TimelineFactSearchGroup>> SearchBatchAsync(string[] queries, int limit)
    {
        if (queries is null || queries.Length is < 1 or > MaximumBatchQueries)
            throw new ArgumentException($"Provide 1..{MaximumBatchQueries} search queries.", nameof(queries));
        if (limit is < 1 or > TimelineFactSearch.MaximumResults) throw new ArgumentOutOfRangeException(nameof(limit));
        var requested = queries.Select(query =>
        {
            if (query is null || query.Length > 300) throw new ArgumentException("Search text must be at most 300 characters.", nameof(queries));
            var normalized = string.Join(" ", query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            return (Query: query, Key: (normalized, limit));
        }).ToArray();
        await operation.Gate.WaitAsync(operation.Cancellation);
        try
        {
            operation.Cancellation.ThrowIfCancellationRequested();
            operation.RequireBudget(requested.Select(x => x.Key).Distinct().Count(key => !operation.SearchCache.ContainsKey(key)));
            var groups = new List<TimelineFactSearchGroup>(requested.Length);
            foreach (var request in requested)
            {
                operation.Cancellation.ThrowIfCancellationRequested();
                if (!operation.SearchCache.TryGetValue(request.Key, out var hits))
                {
                    operation.CountRead(); // Failed attempts still consume budget, never cache a failed result.
                    var result = await operation.Search.SearchAsync(request.Query, limit, operation.Cancellation);
                    operation.Cancellation.ThrowIfCancellationRequested();
                    hits = Array.AsReadOnly(result.Select(TimelineFactReviewEvidence.PublicFact).ToArray());
                    operation.BoundReply(hits); // Cache validation is not a second conversation delivery.
                    operation.SearchCache.Add(request.Key, hits);
                }
                groups.Add(new(request.Query, hits));
            }
            return BoundReply(groups.AsReadOnly());
        }
        finally { operation.Gate.Release(); }
    }

    [Description("Read accepted valid facts by up to 50 distinct IDs in the authorized effective scope. Missing IDs are excluded. Does not read raw entry history. Historical answer bodies use catalogue references. Serialized UTF-8 byte overflow fails, never truncates.")]
    public Task<IReadOnlyList<TimelineFactSearchHit>> fetch_facts(Guid[] ids)
        => ReadAsync(async () => PublicFacts(await operation.Search.FetchAsync(ids, operation.Cancellation)));

    [Description("Historical context for <=50 distinct effective fact IDs; one shared read. passageStart=-1 selects quote neighbors (small bodies may be full). Explicit start>=0/count 1..16 indexes each fact catalogue; remaining byte allowance may lower count. Follow NextPassageStart. Complete=ALL original title/content/actual answers delivered in THIS conversation; Partial/Unavailable cannot authorize invalidation. AlreadyDelivered references ONLY earlier conversation passages. Literal IDs bind source/fingerprint/field/answer/UTF-16 offset. TotalPassages is per fact. Hard UTF-8 byte overflow fails; NOT a token or retrieval-completeness guarantee.")]
    public Task<IReadOnlyList<TimelineFactSourceContext>> fetch_fact_contexts(Guid[] ids, int passageStart = -1, int passageCount = 16)
        => ReadAsync<IReadOnlyList<TimelineFactSourceContext>>(async () =>
        {
            if (passageStart < -1 || passageCount < 1 || passageCount > operation.Options.MaximumExpansionPassages)
                throw new ArgumentOutOfRangeException(nameof(passageStart));
            var facts = await operation.Search.FetchAsync(ids, operation.Cancellation);
            var pending = new HashSet<string>(deliveredPassages, StringComparer.Ordinal);
            var contexts = new List<TimelineFactSourceContext>();
            var verified = new List<(TimelineFactReviewEvidence.HistoricalCatalogue Catalogue, string Scope)>();
            foreach (var fact in facts)
            {
                var catalogue = await operation.CatalogueAsync(fact);
                var contextId = $"review:{fact.EntryId:N}:{fact.SourceFingerprint}:fact:{fact.Id:N}";
                if (catalogue is null)
                {
                    contexts.Add(new(TimelineFactReviewEvidence.PublicFact(fact), "", "", "Unavailable", "Unavailable", contextId));
                    continue;
                }
                if (passageStart > catalogue.Passages.Count) throw new ArgumentOutOfRangeException(nameof(passageStart));
                var source = catalogue.Document.Source;
                passageCount = Math.Min(passageCount, Math.Max(1, ReplyBytes / 4096));
                var small = source.Title.Length + source.Content.Length
                    + catalogue.Passages.Where(x => x.Field == "Answer").Sum(x => x.Length) <= Math.Min(operation.Options.SmallDocumentCharacters, ReplyBytes / 8);
                var title = ""; var content = "";
                var inlineBody = false;
                IEnumerable<TimelineFactReviewPassage> selected;
                if (small && passageStart < 0)
                {
                    // Prefer the full legacy body only when none of it was delivered before. Explicit
                    // expansion always respects its passage count, even for a small document.
                    inlineBody = !catalogue.Document.Passages.Any(x => pending.Contains(x.Id));
                    if (inlineBody) { title = source.Title; content = source.Content; }
                    selected = catalogue.Passages;
                }
                else
                {
                    var start = passageStart < 0 ? QuoteNeighborStart(catalogue) : passageStart;
                    selected = catalogue.Passages.Skip(start).Take(passageCount);
                }
                var supplied = new List<TimelineFactReviewPassage>();
                var anyNew = false;
                foreach (var passage in selected)
                {
                    var isNew = pending.Add(passage.Id);
                    anyNew |= isNew;
                    // Small title/content already appear verbatim above; the catalogue only references their offsets.
                    supplied.Add(passage with { Text = isNew && (!inlineBody || passage.Field == "Answer") ? passage.Text : null });
                }
                var next = Enumerable.Range(0, catalogue.Passages.Count).FirstOrDefault(i => !pending.Contains(catalogue.Passages[i].Id), -1);
                var scope = next < 0 ? "Complete" : "Partial";
                contexts.Add(new(TimelineFactReviewEvidence.PublicFact(fact), title, content, scope,
                    anyNew ? "Delivered" : "AlreadyDelivered", contextId, supplied.AsReadOnly(), catalogue.Passages.Count, next < 0 ? null : next));
                verified.Add((catalogue, scope));
            }
            operation.Cancellation.ThrowIfCancellationRequested();
            var reply = BoundReply(contexts.AsReadOnly()); // Commit delivery ONLY after the entire reply fits.
            deliveredPassages.UnionWith(pending);
            foreach (var (catalogue, scope) in verified)
                deliveredContexts[catalogue.Fact.Id] = new(catalogue.Fact, catalogue.Document.Source.Title,
                    catalogue.Document.Source.Content, scope, Passages: scope == "Complete" ? catalogue.Passages : null);
            return reply;
        });

    // Internal view is populated only after every passage was delivered in this conversation.
    // Group by authenticated answer identity so text from distinct attempts is never concatenated.
    internal static bool HistoricalQuoteSupported(TimelineFactSourceContext context, string quote)
    {
        if (context.Scope != "Complete" || string.IsNullOrWhiteSpace(quote)) return false;
        return context.Fact.SourceKind switch
        {
            "Entry" => context.Title.Contains(quote, StringComparison.Ordinal) || context.Content.Contains(quote, StringComparison.Ordinal),
            "Clarification" => context.Passages?.Where(x => x.Field == "Answer" && x.AnswerReference is not null)
                .GroupBy(x => x.AnswerReference, StringComparer.Ordinal)
                .Any(group => string.Concat(group.OrderBy(x => x.Start).Select(x => x.Text)).Contains(quote, StringComparison.Ordinal)) == true,
            _ => false
        };
    }

    private static int QuoteNeighborStart(TimelineFactReviewEvidence.HistoricalCatalogue catalogue)
    {
        var fact = catalogue.Fact;
        foreach (var field in catalogue.Passages.GroupBy(x => (x.Field, x.AnswerReference)))
        {
            if ((fact.SourceKind == "Clarification") != (field.Key.Field == "Answer")) continue;
            var text = string.Concat(field.Select(x => x.Text));
            var offset = text.IndexOf(fact.SourceQuote, StringComparison.Ordinal);
            if (offset < 0) continue;
            var passage = field.First(x => x.Start + x.Length > offset);
            var index = catalogue.Passages.ToList().FindIndex(x => x.Id == passage.Id);
            return Math.Max(0, index - 1);
        }
        return 0;
    }

    private Task<T> ReadAsync<T>(Func<Task<T>> read) => operation.ObserveAsync(() => ReadCoreAsync(read));

    private async Task<T> ReadCoreAsync<T>(Func<Task<T>> read)
    {
        await operation.Gate.WaitAsync(operation.Cancellation);
        try
        {
            operation.Cancellation.ThrowIfCancellationRequested(); operation.CountRead();
            var result = await read();
            operation.Cancellation.ThrowIfCancellationRequested();
            return result;
        }
        finally { operation.Gate.Release(); }
    }
}
