using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Identifies the full lineage of a clarification used as review evidence.</summary>
/// <param name="Namespace">The evidence namespace.</param>
/// <param name="EntryId">The source entry.</param>
/// <param name="FactId">The fact addressed by the clarification.</param>
/// <param name="GenerationId">The extraction generation.</param>
/// <param name="AdditionId">The generated addition.</param>
/// <param name="RevisionId">The associated clarification revision, if any.</param>
/// <param name="AttemptId">The clarification attempt.</param>
public sealed record TimelineFactClarificationOrigin(string Namespace, Guid EntryId, Guid FactId,
    Guid GenerationId, Guid AdditionId, Guid? RevisionId, Guid AttemptId);

/// <summary>A literal review span or a reference to an already supplied span.</summary>
/// <param name="Id">The stable passage identifier within its evidence scope.</param>
/// <param name="Field">The source field, such as title, content, or answer.</param>
/// <param name="AnswerReference">The answer lineage for an answer passage, otherwise null.</param>
/// <param name="Start">The zero-based UTF-16 offset within the field.</param>
/// <param name="Length">The length in UTF-16 code units.</param>
/// <param name="Text">The literal span, or null when projected as a reference.</param>
public sealed record TimelineFactReviewPassage(string Id, string Field, string? AnswerReference,
    int Start, int Length, string? Text);

/// <summary>Operation-owned immutable catalogue/cache and shared read gate/budget. Delivery belongs to each conversation, never this cache.</summary>
public sealed class TimelineFactReviewEvidence
{
    internal readonly SemaphoreSlim Gate = new(1, 1);
    internal readonly Dictionary<(string Query, int Limit), IReadOnlyList<TimelineFactSearchHit>> SearchCache = new();
    internal readonly TimelineFactSearch Search;
    internal readonly CancellationToken Cancellation;
    internal readonly TimelineFactReviewOptions Options;
    private readonly ProjectTimelineDbContext? db;
    private readonly Dictionary<Guid, HistoricalDocument> documents = new();
    private readonly Dictionary<Guid, HistoricalCatalogue> catalogues = new();
    private int catalogueBytes;
    private TimelineFactReviewSnapshot? currentSnapshot;
    private IReadOnlyList<TimelineFactReviewPassage>? currentCatalogue;

    /// <summary>Builds and charges a current-source catalogue once for the operation's original snapshot.</summary>
    internal IReadOnlyList<TimelineFactReviewPassage> CurrentCatalogue(TimelineFactReviewSnapshot snapshot)
    {
        if (currentSnapshot is not null && !ReferenceEquals(currentSnapshot, snapshot))
            throw new TimelineFactConflictException("A review operation cannot replace its current-source baseline.");
        if (currentCatalogue is not null) return currentCatalogue;
        var passages = TimelineFactReviewCurrentSource.Catalogue(snapshot);
        ReserveCatalogue(passages, reviewBudget: true);
        currentSnapshot = snapshot;
        return currentCatalogue = passages;
    }

    private int reads;
    private int searches;
    private ExceptionDispatchInfo? failure;
    private ExceptionDispatchInfo? budgetFailure;

    /// <summary>Charges search attempts against the shared search allowance.</summary>
    internal void CountSearches(int count)
    {
        if (count > 4 - searches)
            throw new TimelineFactBudgetDiagnostic(TimelineFactBudgetKind.ReviewSearchAttempts, searches, count, 4).Reject();
        searches += count;
    }

    /// <summary>Charges and executes the seed search under the shared read gate.</summary>
    internal async Task<IReadOnlyList<TimelineFactSearchHit>> SearchSeedAsync(string terms, int limit, CancellationToken ct)
        => await ObserveAsync(async () =>
        {
            await Gate.WaitAsync(ct);
            try
            {
                ThrowIfFailed();
                CountSearches(1);
                return await Search.SearchAsync(terms, limit, ct);
            }
            finally
            {
                Gate.Release();
            }
        });

    /// <summary>Charges one native search attempt without performing the search itself.</summary>
    internal async Task AdmitNativeSearchAsync(CancellationToken ct)
        => await ObserveAsync(async () =>
        {
            await Gate.WaitAsync(ct);
            try
            {
                ThrowIfFailed();
                CountSearches(1);
                return true;
            }
            finally
            {
                Gate.Release();
            }
        });

    /// <summary>The non-negative number of tool reads still available across the operation.</summary>
    public int RemainingReads => Math.Max(0, TimelineFactReviewTools.MaximumCalls - Volatile.Read(ref reads));

    /// <summary>Creates a shared evidence scope with validated limits and optional historical database access.</summary>
    public TimelineFactReviewEvidence(TimelineFactSearch search, ProjectTimelineDbContext? db = null,
        TimelineFactReviewOptions? options = null, CancellationToken cancellationToken = default)
    {
        Search = search;
        this.db = db;
        Options = options ?? new();
        Options.Validate();
        Cancellation = cancellationToken;
    }

    /// <summary>Creates a fresh delivery view over the same evidence and counters.</summary>
    public TimelineFactReviewTools CreateConversation() => new(this);

    /// <summary>Rejects a read count that exceeds the remaining shared allowance.</summary>
    internal void RequireBudget(int count)
    {
        if (count > RemainingReads)
            throw new TimelineFactBudgetDiagnostic(TimelineFactBudgetKind.ReviewReads, reads, count, TimelineFactReviewTools.MaximumCalls).Reject();
    }

    /// <summary>Charges one tool read after checking the operation-wide allowance.</summary>
    internal void CountRead()
    {
        RequireBudget(1);
        reads++;
    }

    /// <summary>Returns a reply unchanged if it fits both the configured and caller-supplied byte limits.</summary>
    internal T BoundReply<T>(T reply, int? maximumBytes = null)
    {
        try
        {
            Options.RequireBudgetBytes(reply, Math.Min(Options.MaximumToolReplyBytes, maximumBytes ?? int.MaxValue));
            return reply;
        }
        catch (Exception error)
        {
            RememberFailure(error);
            throw;
        }
    }

    /// <summary>Records the first failure and the first budget failure independently of conversation history.</summary>
    internal void RememberFailure(Exception error)
    {
        // Tool dispatch can turn exceptions into messages, so keep the failure available to the orchestrator.
        var captured = ExceptionDispatchInfo.Capture(error);
        if (error is TimelineFactBudgetExceededException)
            Interlocked.CompareExchange(ref budgetFailure, captured, null);
        Interlocked.CompareExchange(ref failure, captured, null);
    }

    /// <summary>Runs an evidence operation and remembers any failure before rethrowing it.</summary>
    internal async Task<T> ObserveAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception error)
        {
            RememberFailure(error);
            throw;
        }
    }

    /// <summary>Rethrows the first observed budget failure, if any.</summary>
    internal void ThrowIfBudgetExceeded() => Volatile.Read(ref budgetFailure)?.Throw();

    /// <summary>Checks cancellation, then rethrows a remembered budget or evidence failure.</summary>
    public void ThrowIfFailed()
    {
        Cancellation.ThrowIfCancellationRequested();
        ThrowIfBudgetExceeded();
        Volatile.Read(ref failure)?.Throw();
    }

    /// <summary>Reuses a cached catalogue without generated questions during preparation; otherwise reads it again.</summary>
    internal Task<HistoricalCatalogue?> PrepareCatalogueAsync(TimelineFactSearchHit fact, bool reviewBudget = false)
        => catalogues.TryGetValue(fact.Id, out var cached) && cached.GeneratedQuestions is null
            ? Task.FromResult<HistoricalCatalogue?>(cached) : CatalogueAsync(fact, reviewBudget);

    /// <summary>Reads authorized historical evidence and caches passages only after checking their source and answer identities.</summary>
    internal async Task<HistoricalCatalogue?> CatalogueAsync(TimelineFactSearchHit fact, bool reviewBudget = false)
    {
        if (db is null) return null;
        // Even cached content is never substituted for a newly changed/unreadable historical source.
        var entry = await Search.ReadHistoricalSourceAsync(fact, Cancellation);
        if (entry is null) return null;
        var source = TimelineExtractionSource.From(entry);
        if (documents.TryGetValue(entry.Id, out var existing) && existing.Source != source)
            throw new TimelineFactConflictException("Historical source changed during planning.");

        // Answer evidence is fact-specific even when several facts share one source document.
        var generated = await TimelineFactGuidedHistoricalSourceDelivery.ReadGeneratedQuestionsAsync(db, source, fact, Cancellation);
        var clarifications = generated is null ? [] : await ReadClarificationsAsync(fact, Cancellation);
        if (catalogues.TryGetValue(fact.Id, out var cached))
        {
            if ((generated is null) != (cached.GeneratedQuestions is null)
                || generated is not null && !generated.SequenceEqual(cached.GeneratedQuestions!)
                || !clarifications.SequenceEqual(cached.Clarifications))
                throw new TimelineFactConflictException("Historical answer evidence changed during planning.");
            return cached;
        }
        if (existing is null)
        {
            if (reviewBudget) Options.RequireBudgetBytes(source, Options.MaximumHistoricalDocumentBytes);
            else Options.RequireBytes(source, Options.MaximumHistoricalDocumentBytes);
            var prefix = $"review:{entry.Id:N}:{fact.SourceFingerprint}";
            var spans = TimelineExtractionEvidence.Create(entry.Title, entry.Content, entry.Id, null)
                .Select(x => new TimelineFactReviewPassage($"{prefix}:{x.Id}", x.Source, null, x.Start, x.Length, x.Text)).ToArray();
            var document = new HistoricalDocument(source, Array.AsReadOnly(spans));
            ReserveCatalogue(new { source, spans }, reviewBudget);
            documents.Add(entry.Id, document);
            existing = document;
        }
        var answers = AnswerPassages(fact, generated, clarifications);
        ReserveCatalogue(answers, reviewBudget);
        var catalogue = new HistoricalCatalogue(fact, existing,
            Array.AsReadOnly(existing.Passages.Concat(answers).ToArray()),
            generated is null ? null : Array.AsReadOnly(generated), Array.AsReadOnly(clarifications));
        catalogues.Add(fact.Id, catalogue);
        return catalogue;
    }

    /// <summary>Loads clarification audit evidence for a fact still present on the expected source entry.</summary>
    private async Task<ClarificationHistoryEvidence[]> ReadClarificationsAsync(TimelineFactSearchHit fact, CancellationToken ct)
    {
        var current = await db!.TimelineFacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fact.Id && x.EntryId == fact.EntryId, ct)
            ?? throw new TimelineFactConflictException("Historical clarification evidence changed.");
        return await db.ReadClarificationHistoryEvidenceAsync(current, ct);
    }

    /// <summary>Builds literal passages from answered questions and the supplied clarification audit.</summary>
    private IReadOnlyList<TimelineFactReviewPassage> AnswerPassages(TimelineFactSearchHit fact, TimelineFactQuestion[]? generated,
        IReadOnlyList<ClarificationHistoryEvidence> clarifications)
    {
        // Prefer the generation's verified questions; direct review facts use their stored clarification JSON.
        TimelineFactQuestion[] questions;
        if (generated is not null) questions = generated;
        else if (string.IsNullOrEmpty(fact.ClarificationEvidence) || fact.ClarificationEvidence == "[]") questions = [];
        else
        {
            try { questions = JsonSerializer.Deserialize<TimelineFactQuestion[]>(fact.ClarificationEvidence) ?? throw new JsonException(); }
            catch (JsonException) { throw new TimelineFactConflictException("Historical clarification evidence is invalid."); }
        }
        var passages = new List<TimelineFactReviewPassage>();
        for (var i = 0; i < questions.Length; i++)
        {
            var question = questions[i] ?? throw new TimelineFactConflictException("Historical clarification evidence is invalid.");
            if (question.Answer is not { } answer) continue; // Questions alone are never answer evidence.
            var origin = generated is null ? $"review:{fact.CreationReviewId:N}" : $"generation:{fact.CreationReviewId:N}";
            var reference = $"{fact.EntryId:N}:{fact.SourceFingerprint}:{origin}:question:{i}:{Hash(question.Question)}:answer:{question.ExtractionAnswerId:N}:{Hash(answer)}";
            // Reuse the 256 UTF-16 surrogate-safe DAL codec, with review-only namespaces. Extraction IDs are unchanged.
            passages.AddRange(TimelineExtractionEvidence.Create("", answer, fact.EntryId, null)
                .Select(x => new TimelineFactReviewPassage($"review:{reference}:{x.Id}", "Answer", reference, x.Start, x.Length, x.Text)));
        }
        foreach (var item in clarifications)
        {
            var reference = ClarificationReference(item);
            // Attempt identity plus UTF-16 offset uniquely names this literal passage. Full lineage
            // remains model-visible in AnswerReference and is validated from the immutable audit.
            passages.AddRange(TimelineExtractionEvidence.Create("", item.Explanation, fact.EntryId, null)
                .Select(x => new TimelineFactReviewPassage($"review:clarification:{item.AttemptId:N}:{x.Start}",
                    "Answer", reference, x.Start, x.Length, x.Text)));
        }
        return passages.AsReadOnly();
    }

    /// <summary>Builds the review reference that encodes the clarification's fact, generation, addition, revision, and attempt.</summary>
    internal static string ClarificationReference(ClarificationHistoryEvidence item) =>
        $"clarification:fact:{item.FactId:N}:generation:{item.GenerationId:N}:addition:{item.AdditionId:N}:revision:{(item.RevisionId is Guid id ? id.ToString("N") : "none")}:attempt:{item.AttemptId:N}";

    /// <summary>Charges serialized bytes against the cumulative catalogue allowance.</summary>
    private void ReserveCatalogue<T>(T value, bool reviewBudget)
    {
        var bytes = reviewBudget ? Options.RequireBudgetBytes(value, Options.MaximumCatalogueBytes)
            : Options.RequireBytes(value, Options.MaximumCatalogueBytes);
        if ((long)catalogueBytes + bytes > Options.MaximumCatalogueBytes)
        {
            if (reviewBudget) throw new TimelineFactBudgetDiagnostic(TimelineFactBudgetKind.ReviewCatalogueBytes,
                catalogueBytes, bytes, Options.MaximumCatalogueBytes).Reject();
            throw new TimelineFactConflictException("Historical passage catalogue exceeds byte bounds.");
        }
        catalogueBytes += bytes;
    }

    /// <summary>Checks that all cached historical sources and answer evidence still match their original values.</summary>
    public async Task RevalidateAsync(CancellationToken ct = default)
        => await ObserveAsync(async () => { await RevalidateCoreAsync(ct); return true; });

    /// <summary>Revalidates the historical catalogues under the same gate as evidence reads.</summary>
    private async Task RevalidateCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfFailed();
        await Gate.WaitAsync(ct);
        try
        {
            // Recheck after waiting: an earlier gate holder may have recorded a terminal failure.
            ct.ThrowIfCancellationRequested();
            ThrowIfFailed();
            foreach (var catalogue in catalogues.Values)
            {
                ct.ThrowIfCancellationRequested();
                var current = await Search.ReadHistoricalSourceAsync(catalogue.Fact, ct);
                if (current is null || TimelineExtractionSource.From(current) != catalogue.Document.Source)
                    throw new TimelineFactConflictException("Historical context changed during planning; regenerate.");
                var generated = await TimelineFactGuidedHistoricalSourceDelivery.ReadGeneratedQuestionsAsync(db!, catalogue.Document.Source, catalogue.Fact, ct);
                var clarifications = generated is null ? [] : await ReadClarificationsAsync(catalogue.Fact, ct);
                if ((generated is null) != (catalogue.GeneratedQuestions is null)
                    || generated is not null && !generated.SequenceEqual(catalogue.GeneratedQuestions!)
                    || !clarifications.SequenceEqual(catalogue.Clarifications))
                    throw new TimelineFactConflictException("Historical answer evidence changed during planning; regenerate.");
            }
            ct.ThrowIfCancellationRequested();
            ThrowIfFailed();
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Replaces non-empty clarification evidence with a reference so fact metadata does not repeat answer bodies.</summary>
    internal static TimelineFactSearchHit PublicFact(TimelineFactSearchHit fact) =>
        string.IsNullOrEmpty(fact.ClarificationEvidence) || fact.ClarificationEvidence == "[]" ? fact
        : fact with { ClarificationEvidence = "", ClarificationEvidenceReference = $"review:{fact.EntryId:N}:{fact.SourceFingerprint}:fact:{fact.Id:N}" };

    /// <summary>Computes the hexadecimal SHA-256 hash of the UTF-8 text.</summary>
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The historical source and its shared title and content passages.</summary>
    /// <param name="Source">The captured historical entry.</param>
    /// <param name="Passages">Literal passages from the source document.</param>
    internal sealed record HistoricalDocument(TimelineExtractionSource Source, IReadOnlyList<TimelineFactReviewPassage> Passages);

    /// <summary>A fact-specific historical catalogue with the inputs needed to revalidate it.</summary>
    /// <param name="Fact">The authorized historical fact.</param>
    /// <param name="Document">The shared source document.</param>
    /// <param name="Passages">Document passages followed by answer passages.</param>
    /// <param name="GeneratedQuestions">The captured generation questions when available.</param>
    /// <param name="Clarifications">The captured clarification audit evidence.</param>
    internal sealed record HistoricalCatalogue(TimelineFactSearchHit Fact, HistoricalDocument Document,
        IReadOnlyList<TimelineFactReviewPassage> Passages, IReadOnlyList<TimelineFactQuestion>? GeneratedQuestions,
        IReadOnlyList<ClarificationHistoryEvidence> Clarifications);
}
