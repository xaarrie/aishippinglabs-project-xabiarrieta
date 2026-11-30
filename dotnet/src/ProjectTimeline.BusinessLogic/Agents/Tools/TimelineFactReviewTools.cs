using System.ComponentModel;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic.Agents.Tools;

/// <summary>Links one original query to its ranked hits.</summary>
/// <param name="Query">The caller's original query expression.</param>
/// <param name="Hits">The authorized, projected hits in relevance order.</param>
public sealed record TimelineFactSearchGroup(string Query, IReadOnlyList<TimelineFactSearchHit> Hits);

/// <summary>Historical context and its delivery state in one review conversation.</summary>
/// <param name="Fact">The historical fact to which the context belongs.</param>
/// <param name="Title">The original title when included inline or retained in the server view.</param>
/// <param name="Content">The original content when included inline or retained in the server view.</param>
/// <param name="Scope">Whether this conversation has complete, partial, or unavailable context.</param>
/// <param name="Delivery">Whether this reply supplied new text or referenced prior delivery.</param>
/// <param name="ContextId">The stable reference tying the context to the fact and source fingerprint.</param>
/// <param name="Passages">Literal passages or their references, when included.</param>
/// <param name="TotalPassages">The size of the complete passage catalogue.</param>
/// <param name="NextPassageStart">The first undelivered catalogue index, when one remains.</param>
public sealed record TimelineFactSourceContext(
    TimelineFactSearchHit Fact,
    string Title,
    string Content,
    string Scope = "Complete",
    string Delivery = "Delivered",
    string ContextId = "",
    IReadOnlyList<TimelineFactReviewPassage>? Passages = null,
    int TotalPassages = 0,
    int? NextPassageStart = null);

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
    private readonly AsyncLocal<bool> nativeSearchAdmitted = new();
    private readonly AsyncLocal<bool> nativeReviewInvocation = new();

    /// <summary>The cache, evidence, and read budget shared by the operation's conversations.</summary>
    internal TimelineFactReviewEvidence Operation => operation;

    /// <summary>Whether the native wrapper already charged the current search attempt.</summary>
    internal bool NativeSearchAdmitted
    {
        get => nativeSearchAdmitted.Value;
        set => nativeSearchAdmitted.Value = value;
    }

    /// <summary>Whether the active invocation uses the native review path.</summary>
    internal bool NativeReviewInvocation
    {
        get => nativeReviewInvocation.Value;
        set => nativeReviewInvocation.Value = value;
    }

    /// <summary>Derives the maximum continuation reply size from measured input and reserved capacity.</summary>
    internal void SetContinuationAllowance(long measuredInput)
    {
        var remaining = TimelineFactReviewOptions.AvailableInputTokens - measuredInput - TimelineFactReviewOptions.ContinuationReserveUnits;
        // The installed policy charges six units per serialized JSON byte (including its escaping allowance).
        // Assistant/function args/raw metadata have a SEPARATE reserve; the actual next leaf is always recounted.
        continuationReplyBytes = (int)Math.Min(operation.Options.MaximumToolReplyBytes, Math.Max(0, remaining / 6));
    }

    /// <summary>The tighter of the configured reply cap and the remaining continuation allowance.</summary>
    private int ReplyBytes => Math.Min(operation.Options.MaximumToolReplyBytes, continuationReplyBytes ?? int.MaxValue);

    /// <summary>Returns an evidence-free budget control if it fits; otherwise propagates the original exception.</summary>
    internal object BudgetControlOrThrow(TimelineFactBudgetExceededException error)
    {
        var control = System.Text.Json.JsonSerializer.SerializeToElement(new { Status = "BudgetExceeded" });
        int bytes;
        try { bytes = operation.Options.RequireBytes(control, ReplyBytes); }
        catch (TimelineFactConflictException) { throw error; }
        if (continuationReplyBytes is not null) continuationReplyBytes = Math.Max(0, continuationReplyBytes.Value - bytes);
        return control;
    }

    /// <summary>Enforces the effective reply cap and debits any active continuation allowance.</summary>
    private T BoundReply<T>(T value)
    {
        var reply = operation.BoundReply(value, ReplyBytes);
        if (continuationReplyBytes is not null)
            continuationReplyBytes = Math.Max(0, continuationReplyBytes.Value - operation.Options.RequireBudgetBytes(value, ReplyBytes));
        return reply;
    }

    /// <summary>Prepares selected literal current passages and tracks actual answers delivered in the initial envelope.</summary>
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

    /// <summary>Prepares adjudication evidence from recorded original origins, not canonical quotes or text equality alone.</summary>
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
                        related[input.Id] = input;
                        linked = true;
                        break;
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

    /// <summary>Creates the failure for missing original spans or missing literal input linkage.</summary>
    private static TimelineFactConflictException InvalidOrigin() => new("Missing original adjudication evidence or literal input linkage.");

    /// <summary>Finds ordinal quote occurrences fully covered by delivered passages in the matching source kind.</summary>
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

    /// <summary>Reads a page of the current source, committing delivery only after the reply fits.</summary>
    [Description("Expand CURRENT source only: start>=0, count 1..16, may be lowered. Follow NextPassageStart. Literal attributed UTF-16 passages; one shared read. Complete requires all current title, content and actual answers delivered in this conversation. UTF-8 byte bound, not tokens; no summaries or truncation.")]
    public Task<object> expand_current_source(int passageStart, int passageCount = 16) => ReadAsync<object>(() =>
    {
        if (passageStart < 0 || passageStart > currentPassages.Count || passageCount < 1 || passageCount > operation.Options.MaximumExpansionPassages)
            throw new ArgumentOutOfRangeException(nameof(passageStart));
        int? rejectedBytes = null;
        for (var count = Math.Min(passageCount, currentPassages.Count - passageStart); count >= 0; count--)
        {
            var selected = currentPassages.Skip(passageStart).Take(count).ToArray();
            var pending = deliveredCurrent.Concat(selected.Select(x => x.Id)).ToHashSet();
            var next = Enumerable.Range(0, currentPassages.Count).FirstOrDefault(i => !pending.Contains(currentPassages[i].Id), -1);
            var reply = new { Scope = next < 0 ? "Complete" : "Partial", TotalPassages = currentPassages.Count,
                NextPassageStart = next < 0 ? (int?)null : next,
                Passages = selected.Select(x => x with { Text = deliveredCurrent.Contains(x.Id) ? null : x.Text }).ToArray() };
            if (count == 0 && passageStart < currentPassages.Count) break;
            // Retry with fewer whole passages; never shorten the literal text of a passage.
            try
            {
                operation.Options.RequireBytes(reply, ReplyBytes);
            }
            catch (TimelineFactConflictException)
            {
                rejectedBytes = operation.Options.RequireBytes(reply, int.MaxValue);
                continue;
            }
            BoundReply(reply);
            deliveredCurrent.UnionWith(pending);
            return Task.FromResult<object>(reply);
        }
        throw new TimelineFactBudgetDiagnostic(TimelineFactBudgetKind.ReviewExpansionBytes, 0, rejectedBytes, ReplyBytes).Reject();
    });

    /// <summary>Builds complete initial historical contexts while avoiding repeated literal passages.</summary>
    internal async Task<IReadOnlyList<TimelineFactSourceContext>> PrepareSeedContextsAsync(IReadOnlyList<TimelineFactSearchHit> facts)
    {
        seedPending = true;
        var contexts = new List<TimelineFactSourceContext>();
        foreach (var fact in facts)
        {
            var catalogue = await operation.PrepareCatalogueAsync(fact, reviewBudget: true)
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

    /// <summary>Charges the shared read for the prepared seed contexts under the operation gate.</summary>
    internal Task ActivateSeedsAsync() => operation.ObserveAsync(async () =>
    {
        await operation.Gate.WaitAsync(operation.Cancellation);
        try
        {
            operation.ThrowIfFailed();
            operation.CountRead();
            seedPending = false;
            return true;
        }
        finally
        {
            operation.Gate.Release();
        }
    });

    /// <summary>Server-side historical context and delivery status for this conversation.</summary>
    internal IReadOnlyDictionary<Guid, TimelineFactSourceContext> DeliveredContexts => deliveredContexts;

    /// <summary>The shared review read ceiling.</summary>
    public const int MaximumCalls = 60;

    /// <summary>The maximum number of queries accepted in one batch request.</summary>
    public const int MaximumBatchQueries = 20;

    /// <summary>Remaining reads after reserving one for any pending seed delivery.</summary>
    public int RemainingReads => Math.Max(0, operation.RemainingReads - (seedPending ? 1 : 0));

    /// <summary>Creates a new operation and its first conversation view.</summary>
    public TimelineFactReviewTools(TimelineFactSearch search, CancellationToken cancellationToken = default,
        ProjectTimelineDbContext? db = null, TimelineFactReviewOptions? options = null)
        : this(new TimelineFactReviewEvidence(search, db, options, cancellationToken)) { }

    /// <summary>Creates a fresh delivery view backed by an existing operation.</summary>
    internal TimelineFactReviewTools(TimelineFactReviewEvidence operation) => this.operation = operation;

    /// <summary>Creates another conversation sharing the operation but none of this view's delivery flags.</summary>
    public TimelineFactReviewTools CreateConversation() => operation.CreateConversation();

    /// <summary>Revalidates the shared evidence against current source state.</summary>
    public Task RevalidateAsync(CancellationToken ct = default) => operation.RevalidateAsync(ct);

    /// <summary>Propagates the shared operation's recorded failure, if any.</summary>
    public void ThrowIfFailed() => operation.ThrowIfFailed();

    /// <summary>Returns a bounded, read-only projection without exposing full historical answer text.</summary>
    public IReadOnlyList<TimelineFactSearchHit> PublicFacts(IReadOnlyList<TimelineFactSearchHit> facts)
        => BoundReply(Array.AsReadOnly(facts.Select(TimelineFactReviewEvidence.PublicFact).ToArray()));

    /// <summary>The native batch search description, including its query, read, and response bounds.</summary>
    public static string SearchBatchDescription => $"Search authorized frozen accepted facts: 1..{MaximumBatchQueries} queries, <=300 characters, first 12 distinct terms; limit 1..{TimelineFactSearch.MaximumResults}. Groups retain order and rank. Four attempts total, including seed, invalid and cache; BudgetExceeded is terminal, no evidence. Lexical recall is not exhaustive. Cache hits spend no reads; uncached queries spend one. Historical answers are references. UTF-8 byte overflow fails, never truncates.";

    /// <summary>Runs a single query using the batch path's admission and cache.</summary>
    public async Task<IReadOnlyList<TimelineFactSearchHit>> search_facts(string terms, int limit = 20)
        => (await search_facts_batch([terms], limit))[0].Hits;

    /// <summary>Runs an ordered batch of queries through the shared operation failure boundary.</summary>
    public Task<IReadOnlyList<TimelineFactSearchGroup>> search_facts_batch(string[] queries, int limit = 20)
        => operation.ObserveAsync(() => SearchBatchAsync(queries, limit));

    /// <summary>Validates and charges the batch, reusing cached hits without charging another read.</summary>
    private async Task<IReadOnlyList<TimelineFactSearchGroup>> SearchBatchAsync(string[] queries, int limit)
    {
        await operation.Gate.WaitAsync(operation.Cancellation);
        try
        {
            operation.Cancellation.ThrowIfCancellationRequested();
            operation.ThrowIfBudgetExceeded();

            (string Query, (string, int) Key)[] requested;
            try
            {
                if (queries is null || queries.Length is < 1 or > MaximumBatchQueries)
                    throw new ArgumentException($"Provide 1..{MaximumBatchQueries} search queries.", nameof(queries));
                if (limit is < 1 or > TimelineFactSearch.MaximumResults) throw new ArgumentOutOfRangeException(nameof(limit));
                requested = queries.Select(query =>
                {
                    if (query is null || query.Length > 300) throw new ArgumentException("Search text must be at most 300 characters.", nameof(queries));
                    var normalized = string.Join(" ", query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
                    return (Query: query, Key: (normalized, limit));
                }).ToArray();
            }
            catch (ArgumentException)
            {
                operation.CountSearches(NativeSearchAdmitted ? 0 : 1);
                throw;
            }
            operation.CountSearches(requested.Length - (NativeSearchAdmitted ? 1 : 0));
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

    /// <summary>Reads eligible accepted facts by ID and bounds the projected reply.</summary>
    [Description("Read up to 50 distinct effective accepted fact IDs; exclude missing IDs. No raw history. Historical answers use references. UTF-8 byte overflow fails, never truncates.")]
    public Task<IReadOnlyList<TimelineFactSearchHit>> fetch_facts(Guid[] ids)
        => ReadAsync(async () => PublicFacts(await operation.Search.FetchAsync(ids, operation.Cancellation)));

    /// <summary>Reads historical context pages, keeping delivery local to this conversation.</summary>
    [Description("Historical context for <=50 effective fact IDs; one read. start=-1 selects quote neighbors; small bodies may be full. Explicit start/count 1..16 indexes each catalogue, count may be lowered. Follow NextPassageStart. Complete requires all original title, content and actual answers in this conversation; Partial/Unavailable cannot authorize invalidation. AlreadyDelivered refers only to this conversation. IDs bind source, fingerprint, field, answer and UTF-16 offset; TotalPassages is per fact. UTF-8 overflow fails; no token or completeness guarantee.")]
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
                var catalogue = await operation.CatalogueAsync(fact, reviewBudget: NativeReviewInvocation);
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
                var title = "";
                var content = "";
                var inlineBody = false;
                IEnumerable<TimelineFactReviewPassage> selected;
                if (small && passageStart < 0)
                {
                    // Prefer the full legacy body only when none of it was delivered before. Explicit
                    // expansion always respects its passage count, even for a small document.
                    inlineBody = !catalogue.Document.Passages.Any(x => pending.Contains(x.Id));
                    if (inlineBody)
                    {
                        title = source.Title;
                        content = source.Content;
                    }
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
                // Native review can omit repeated identifiers from its bounded conversation reply;
                // direct shared-tool callers retain the established passage-reference contract.
                IReadOnlyList<TimelineFactReviewPassage> outgoing = NativeReviewInvocation && !anyNew && scope == "Complete" && deliveredContexts.ContainsKey(fact.Id)
                    ? [] : supplied.AsReadOnly();
                contexts.Add(new(TimelineFactReviewEvidence.PublicFact(fact), title, content, scope,
                    anyNew ? "Delivered" : "AlreadyDelivered", contextId, outgoing, catalogue.Passages.Count, next < 0 ? null : next));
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

    /// <summary>Checks a literal historical quote only against complete context, never joining distinct answers.</summary>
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

    /// <summary>Finds the catalogue position before the fact's quote, or the beginning if no quote matches.</summary>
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

    /// <summary>Routes a tool read through the shared failure boundary.</summary>
    private Task<T> ReadAsync<T>(Func<Task<T>> read) => operation.ObserveAsync(() => ReadCoreAsync(read));

    /// <summary>Serializes a read, charging it before dispatch and checking cancellation before returning its result.</summary>
    private async Task<T> ReadCoreAsync<T>(Func<Task<T>> read)
    {
        await operation.Gate.WaitAsync(operation.Cancellation);
        try
        {
            operation.Cancellation.ThrowIfCancellationRequested();
            operation.ThrowIfBudgetExceeded();
            operation.CountRead();

            var result = await read();
            operation.Cancellation.ThrowIfCancellationRequested();
            return result;
        }
        finally { operation.Gate.Release(); }
    }
}
