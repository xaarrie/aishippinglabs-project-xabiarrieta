using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

public sealed record TimelineFactClarificationOrigin(string Namespace, Guid EntryId, Guid FactId,
    Guid GenerationId, Guid AdditionId, Guid? RevisionId, Guid AttemptId);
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
    internal void CountSearches(int count)
    {
        if (count > 4 - searches) throw new TimelineFactBudgetExceededException();
        searches += count;
    }

    internal async Task<IReadOnlyList<TimelineFactSearchHit>> SearchSeedAsync(string terms, int limit, CancellationToken ct)
        => await ObserveAsync(async () =>
        {
            await Gate.WaitAsync(ct);
            try { ThrowIfFailed(); CountSearches(1); return await Search.SearchAsync(terms, limit, ct); }
            finally { Gate.Release(); }
        });

    internal async Task AdmitNativeSearchAsync(CancellationToken ct)
        => await ObserveAsync(async () =>
        {
            await Gate.WaitAsync(ct);
            try { ThrowIfFailed(); CountSearches(1); return true; }
            finally { Gate.Release(); }
        });
    public int RemainingReads => Math.Max(0, TimelineFactReviewTools.MaximumCalls - Volatile.Read(ref reads));

    public TimelineFactReviewEvidence(TimelineFactSearch search, ProjectTimelineDbContext? db = null,
        TimelineFactReviewOptions? options = null, CancellationToken cancellationToken = default)
    {
        Search = search; this.db = db; Options = options ?? new(); Options.Validate(); Cancellation = cancellationToken;
    }

    public TimelineFactReviewTools CreateConversation() => new(this);
    internal void RequireBudget(int count)
    {
        if (count > RemainingReads) throw new TimelineFactBudgetExceededException();
    }
    internal void CountRead() { RequireBudget(1); reads++; }
    internal T BoundReply<T>(T reply, int? maximumBytes = null)
    {
        try { Options.RequireBudgetBytes(reply, Math.Min(Options.MaximumToolReplyBytes, maximumBytes ?? int.MaxValue)); return reply; }
        catch (Exception error) { RememberFailure(error); throw; }
    }

    // Tool dispatch may turn an exception into a tool-result message. Keep the first failure outside
    // conversation history so neither a swallowed error nor a new delivery view can authorize publication.
    internal void RememberFailure(Exception error)
    {
        var captured = ExceptionDispatchInfo.Capture(error);
        if (error is TimelineFactBudgetExceededException)
            Interlocked.CompareExchange(ref budgetFailure, captured, null);
        Interlocked.CompareExchange(ref failure, captured, null);
    }

    internal async Task<T> ObserveAsync<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (Exception error) { RememberFailure(error); throw; }
    }

    internal void ThrowIfBudgetExceeded() => Volatile.Read(ref budgetFailure)?.Throw();

    public void ThrowIfFailed()
    {
        Cancellation.ThrowIfCancellationRequested();
        ThrowIfBudgetExceeded();
        Volatile.Read(ref failure)?.Throw();
    }

    internal Task<HistoricalCatalogue?> PrepareCatalogueAsync(TimelineFactSearchHit fact, bool reviewBudget = false)
        => catalogues.TryGetValue(fact.Id, out var cached) && cached.GeneratedQuestions is null
            ? Task.FromResult<HistoricalCatalogue?>(cached) : CatalogueAsync(fact, reviewBudget);

    internal async Task<HistoricalCatalogue?> CatalogueAsync(TimelineFactSearchHit fact, bool reviewBudget = false)
    {
        if (db is null) return null;
        // Even cached content is never substituted for a newly changed/unreadable historical source.
        var entry = await Search.ReadHistoricalSourceAsync(fact, Cancellation);
        if (entry is null) return null;
        var source = TimelineExtractionSource.From(entry);
        if (documents.TryGetValue(entry.Id, out var existing) && existing.Source != source)
            throw new TimelineFactConflictException("Historical source changed during planning.");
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
            documents.Add(entry.Id, document); existing = document;
        }
        var answers = AnswerPassages(fact, generated, clarifications);
        ReserveCatalogue(answers, reviewBudget);
        var catalogue = new HistoricalCatalogue(fact, existing,
            Array.AsReadOnly(existing.Passages.Concat(answers).ToArray()),
            generated is null ? null : Array.AsReadOnly(generated), Array.AsReadOnly(clarifications));
        catalogues.Add(fact.Id, catalogue);
        return catalogue;
    }

    private async Task<ClarificationHistoryEvidence[]> ReadClarificationsAsync(TimelineFactSearchHit fact, CancellationToken ct)
    {
        var current = await db!.TimelineFacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == fact.Id && x.EntryId == fact.EntryId, ct)
            ?? throw new TimelineFactConflictException("Historical clarification evidence changed.");
        return await db.ReadClarificationHistoryEvidenceAsync(current, ct);
    }

    private IReadOnlyList<TimelineFactReviewPassage> AnswerPassages(TimelineFactSearchHit fact, TimelineFactQuestion[]? generated,
        IReadOnlyList<ClarificationHistoryEvidence> clarifications)
    {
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

    internal static string ClarificationReference(ClarificationHistoryEvidence item) =>
        $"clarification:fact:{item.FactId:N}:generation:{item.GenerationId:N}:addition:{item.AdditionId:N}:revision:{(item.RevisionId is Guid id ? id.ToString("N") : "none")}:attempt:{item.AttemptId:N}";

    private void ReserveCatalogue<T>(T value, bool reviewBudget)
    {
        var bytes = reviewBudget ? Options.RequireBudgetBytes(value, Options.MaximumCatalogueBytes)
            : Options.RequireBytes(value, Options.MaximumCatalogueBytes);
        if ((long)catalogueBytes + bytes > Options.MaximumCatalogueBytes)
        {
            if (reviewBudget) throw new TimelineFactBudgetExceededException();
            throw new TimelineFactConflictException("Historical passage catalogue exceeds byte bounds.");
        }
        catalogueBytes += bytes;
    }

    public async Task RevalidateAsync(CancellationToken ct = default)
        => await ObserveAsync(async () => { await RevalidateCoreAsync(ct); return true; });

    private async Task RevalidateCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); ThrowIfFailed();
        await Gate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested(); ThrowIfFailed();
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
            ct.ThrowIfCancellationRequested(); ThrowIfFailed();
        }
        finally { Gate.Release(); }
    }

    // Fact metadata must not repeat complete answered bodies on every search or context reply.
    internal static TimelineFactSearchHit PublicFact(TimelineFactSearchHit fact) =>
        string.IsNullOrEmpty(fact.ClarificationEvidence) || fact.ClarificationEvidence == "[]" ? fact
        : fact with { ClarificationEvidence = "", ClarificationEvidenceReference = $"review:{fact.EntryId:N}:{fact.SourceFingerprint}:fact:{fact.Id:N}" };
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal sealed record HistoricalDocument(TimelineExtractionSource Source, IReadOnlyList<TimelineFactReviewPassage> Passages);
    internal sealed record HistoricalCatalogue(TimelineFactSearchHit Fact, HistoricalDocument Document,
        IReadOnlyList<TimelineFactReviewPassage> Passages, IReadOnlyList<TimelineFactQuestion>? GeneratedQuestions,
        IReadOnlyList<ClarificationHistoryEvidence> Clarifications);
}
