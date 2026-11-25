using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Prepared historical result; only its payload is a wire value.</summary>
/// <param name="Payload">The projected source page and preparation progress.</param>
/// <param name="SerializedBytes">The measured payload size in UTF-8 bytes.</param>
internal sealed record TimelineFactGuidedHistoricalReturn(
    TimelineFactGuidedHistoricalPayload Payload,
    int SerializedBytes);

/// <summary>A page of original historical passages and conversation-local preparation progress.</summary>
/// <param name="Kind">The wire discriminator.</param>
/// <param name="ReturnId">The identity of this preparation.</param>
/// <param name="RequestingCandidate">The durable candidate requesting historical evidence.</param>
/// <param name="FactId">The fact whose source was read.</param>
/// <param name="SourceId">The original entry identity.</param>
/// <param name="SourceFingerprint">The historical fact's original source fingerprint.</param>
/// <param name="Scope">Whether preparation of this operation's source is partial or complete.</param>
/// <param name="TotalPassages">The number of passages in the original catalogue.</param>
/// <param name="PreparedPassages">The number of distinct passages prepared for this operation and fact.</param>
/// <param name="NextUnpreparedPassage">The first unprepared index, or null when none remains.</param>
/// <param name="Passages">The literal passages in this page.</param>
internal sealed record TimelineFactGuidedHistoricalPayload(
    string Kind,
    Guid ReturnId,
    TimelineFactGuidedCandidateId RequestingCandidate,
    TimelineFactHistoricalId FactId,
    Guid SourceId,
    string SourceFingerprint,
    string Scope,
    int TotalPassages,
    int PreparedPassages,
    int? NextUnpreparedPassage,
    IReadOnlyList<TimelineFactGuidedHistoricalPassage> Passages);

/// <summary>A literal slice of an original historical source field.</summary>
/// <param name="Id">The passage identifier in the retained catalogue.</param>
/// <param name="Field">The source field containing the slice.</param>
/// <param name="AnswerReference">The opaque answer reference, when this is an answer field.</param>
/// <param name="Start">The zero-based UTF-16 offset in the field.</param>
/// <param name="Length">The number of UTF-16 code units in the slice.</param>
/// <param name="Text">The exact field text at that location.</param>
/// <param name="AnswerOrigin">The original review or extraction answer attribution, if applicable.</param>
internal sealed record TimelineFactGuidedHistoricalPassage(
    string Id,
    string Field,
    string? AnswerReference,
    int Start,
    int Length,
    string Text,
    TimelineFactGuidedHistoricalAnswerOrigin? AnswerOrigin)
{
    /// <summary>Gets the persisted clarification attribution, when the answer comes from that audit chain.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimelineFactClarificationOrigin? ClarificationOrigin { get; init; }
}

/// <summary>Identifies the original review or extraction answer associated with a passage.</summary>
/// <param name="Namespace">Distinguishes review from imported extraction evidence.</param>
/// <param name="EntryId">The historical source entry.</param>
/// <param name="ReviewId">The original accepted review, if applicable.</param>
/// <param name="ExtractionGenerationId">The originating extraction generation, if applicable.</param>
/// <param name="ExtractionAnswerId">The original extraction answer identity, if applicable.</param>
/// <param name="QuestionIndex">The zero-based position in the original question list.</param>
/// <param name="Question">The original question text, not the answer.</param>
internal sealed record TimelineFactGuidedHistoricalAnswerOrigin(
    string Namespace,
    Guid EntryId,
    Guid? ReviewId,
    Guid? ExtractionGenerationId,
    Guid? ExtractionAnswerId,
    int QuestionIndex,
    string Question);

/// <summary>
/// Conversation-local ORIGINAL historical literal preparation, not provider receipt, native retention,
/// semantic validation or write authority. CompletePrepared means every original passage was prepared
/// for this operation here, not that a model received or understood the source. No lease is consumed.
/// </summary>
internal sealed class TimelineFactGuidedHistoricalSourceDelivery
{
    private readonly object _gate = new();
    private readonly TimelineFactGuidedReviewInput _input;
    private readonly TimelineFactGuidedSessionStore _store;
    private readonly TimelineFactGuidedSessionHandle _handle;
    private readonly TimelineFactGuidedAnchor _anchor;
    private readonly TimelineFactReviewOptions _options;
    private Preparation _preparation = new([], [], []);

    /// <summary>Immutable source and provenance values; fresh readers are composed per call.</summary>
    /// <param name="Fact">The historical fact used to resolve the source.</param>
    /// <param name="Source">The captured historical entry values.</param>
    /// <param name="Questions">The original question and answer values.</param>
    /// <param name="Passages">The materialized literal passages in catalogue order.</param>
    private sealed record Catalogue(
        TimelineFactSearchHit Fact,
        TimelineExtractionSource Source,
        IReadOnlyList<TimelineFactQuestion> Questions,
        IReadOnlyList<TimelineFactGuidedHistoricalPassage> Passages);

    /// <summary>Tracks passage preparation separately for each operation and fact.</summary>
    /// <param name="OperationId">The operation for which the passages were prepared.</param>
    /// <param name="FactId">The fact being expanded.</param>
    /// <param name="PassageIds">The distinct passage IDs prepared so far.</param>
    private sealed record Progress(Guid OperationId, Guid FactId, IReadOnlyList<string> PassageIds);

    /// <summary>Groups the immutable state replaced by each successful preparation.</summary>
    /// <param name="Catalogues">The original retained catalogue per requested fact.</param>
    /// <param name="Progress">The current per-operation and per-fact progress.</param>
    /// <param name="Returns">The payloads prepared successfully so far.</param>
    private sealed record Preparation(
        IReadOnlyList<Catalogue> Catalogues,
        IReadOnlyList<Progress> Progress,
        IReadOnlyList<TimelineFactGuidedHistoricalPayload> Returns);

    /// <summary>Binds historical preparation to the original input, store, session and anchor.</summary>
    internal TimelineFactGuidedHistoricalSourceDelivery(
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedAnchor anchor,
        TimelineFactReviewOptions? options = null)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _handle = handle ?? throw new ArgumentNullException(nameof(handle));
        _anchor = anchor ?? throw new ArgumentNullException(nameof(anchor));
        _options = options ?? new();
        _options.Validate();
    }

    /// <summary>Gets a snapshot of prepared pages, not a ledger of provider receipts.</summary>
    internal IReadOnlyList<TimelineFactGuidedHistoricalPayload> PreparedReturns
    {
        get
        {
            lock (_gate)
                return Array.AsReadOnly(_preparation.Returns.ToArray());
        }
    }

    /// <summary>Authenticates the original historical source and prepares a bounded page of literal passages.</summary>
    internal async Task<TimelineFactGuidedHistoricalReturn> PrepareReturnAsync(
        ProjectTimelineDbContext freshContext,
        TimelineFactScope scope,
        Guid actorId,
        bool administrator,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedAnswerCatalogue issued,
        TimelineFactGuidedEffectiveState state,
        TimelineFactGuidedReference reference,
        TimelineFactSearchHit expectedHistorical,
        int passageStart,
        int passageCount,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(freshContext);
        ArgumentNullException.ThrowIfNull(operation);
        ct.ThrowIfCancellationRequested();
        if (scope != _input.Baseline.Identity.Scope || actorId != _input.Baseline.Identity.OwnerId)
            throw new UnauthorizedAccessException();
        RequireIssued(operation, issued);
        if (!ReferenceEquals(_anchor.Baseline, _input.Baseline) || _anchor.SessionId != _handle.Id
            || !_anchor.OriginalFacts.SequenceEqual(_input.Original.Facts)
            || expectedHistorical is null || reference is not TimelineFactGuidedReference.Historical
            || TimelineFactGuidedContextResolver.Resolve(state, _anchor, reference, expectedHistorical)
                is not TimelineFactGuidedContext.HistoricalContextRequired historical)
            throw InvalidAuthority();
        var fact = historical.Fact;
        if (passageStart < 0 || passageCount < 1 || passageCount > _options.MaximumExpansionPassages)
            throw new ArgumentOutOfRangeException(nameof(passageCount));

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, operation.Lifetime);
        var token = cancellation.Token;
        await _input.RevalidateAsync(freshContext, scope, actorId, administrator, token);
        RequireIssued(operation, issued);
        var search = new TimelineFactSearch(freshContext, scope, actorId, administrator);
        var evidence = new TimelineFactReviewEvidence(search, freshContext, _options, token);
        // Fixed per-call work: one fact catalogue, two authorized historical source reads, two
        // provenance checks and two ORIGINAL input revalidations. No entry-wide workflow budget.
        evidence.CountRead();
        var captured = await evidence.PrepareCatalogueAsync(fact) ?? throw Changed();
        RequireIssued(operation, issued);
        var questions = await ReadQuestionsAsync(freshContext, captured.Document.Source, fact, token);
        RequireIssued(operation, issued);
        _options.RequireBytes(new { captured.Document.Source, Questions = questions }, _options.MaximumHistoricalDocumentBytes);
        var fresh = Materialize(captured, questions);
        _options.RequireBytes(fresh, _options.MaximumCaptureBytes);
        _options.RequireBytes(fresh, _options.MaximumCatalogueBytes);
        if (passageStart >= fresh.Passages.Count) throw new ArgumentOutOfRangeException(nameof(passageStart));

        // Recheck current and historical evidence independently before storing the captured values.
        await _input.RevalidateAsync(freshContext, scope, actorId, administrator, token);
        RequireIssued(operation, issued);
        evidence.CountRead();
        await evidence.RevalidateAsync(token);
        RequireIssued(operation, issued);
        var checkedQuestions = await ReadQuestionsAsync(freshContext, fresh.Source, fact, token);
        if (!questions.SequenceEqual(checkedQuestions)) throw Changed();
        RequireIssued(operation, issued);
        token.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var prior = _preparation;
            var original = prior.Catalogues.SingleOrDefault(x => x.Fact.Id == fact.Id);
            if (original is not null) RequireSameSource(original, fresh);
            // A new method-local catalogue may reissue passage IDs. Preserve the ORIGINAL immutable
            // mapping after comparing source/provenance/field/offset/literal, never recapture authority.
            var catalogue = original ?? fresh;
            var page = Array.AsReadOnly(catalogue.Passages.Skip(passageStart).Take(passageCount).ToArray());
            var progress = prior.Progress.SingleOrDefault(x => x.OperationId == operation.Id && x.FactId == fact.Id);
            var ids = (progress?.PassageIds ?? []).Concat(page.Select(x => x.Id)).ToHashSet(StringComparer.Ordinal);
            var required = catalogue.Passages.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            if (!ids.IsSubsetOf(required)) throw Changed();
            // Find the earliest gap, even if pages were requested out of order.
            var next = Enumerable.Range(0, catalogue.Passages.Count)
                .Where(index => !ids.Contains(catalogue.Passages[index].Id))
                .Select(index => (int?)index)
                .FirstOrDefault();
            var payload = new TimelineFactGuidedHistoricalPayload(
                "OriginalHistoricalPassages",
                Guid.NewGuid(),
                operation.Candidate,
                new(fact.Id),
                fact.EntryId,
                fact.SourceFingerprint,
                ids.SetEquals(required) ? "CompletePrepared" : "PartialPrepared",
                catalogue.Passages.Count,
                ids.Count,
                next,
                page);
            var bytes = _options.RequireBytes(payload, _options.MaximumToolReplyBytes);
            var updated = new Progress(operation.Id, fact.Id, Array.AsReadOnly(ids.Order(StringComparer.Ordinal).ToArray()));
            var catalogues = Array.AsReadOnly(original is null ? prior.Catalogues.Append(catalogue).ToArray() : prior.Catalogues.ToArray());
            var progresses = Array.AsReadOnly(prior.Progress.Where(x => x != progress).Append(updated).ToArray());
            _options.RequireBytes(new { Catalogues = catalogues, Progress = progresses }, _options.MaximumCatalogueBytes);
            var result = new TimelineFactGuidedHistoricalReturn(payload, bytes);
            var prepared = new Preparation(catalogues, progresses, Array.AsReadOnly(prior.Returns.Append(payload).ToArray()));
            // All materialization, consistency and default+Web byte checks precede ONE atomic update.
            RequireIssued(operation, issued);
            ct.ThrowIfCancellationRequested();
            if (!operation.IsLive) throw InvalidAuthority();
            _preparation = prepared;
            return result;
        }
    }

    /// <summary>Attaches the original answer or clarification provenance to each historical passage.</summary>
    private static Catalogue Materialize(
        TimelineFactReviewEvidence.HistoricalCatalogue captured,
        IReadOnlyList<TimelineFactQuestion> questions)
    {
        var answered = questions.Select((question, index) => (question, index))
            .Where(x => x.question.Answer is not null)
            .ToArray();
        var clarificationOrigins = captured.Clarifications.ToDictionary(TimelineFactReviewEvidence.ClarificationReference,
            x => new TimelineFactClarificationOrigin("Clarification", captured.Fact.EntryId, x.FactId,
                x.GenerationId, x.AdditionId, x.RevisionId, x.AttemptId), StringComparer.Ordinal);
        var references = captured.Passages.Where(x => x.Field == "Answer" && !clarificationOrigins.ContainsKey(x.AnswerReference ?? ""))
            .Select(x => x.AnswerReference).Distinct().ToArray();
        if (references.Length != answered.Length) throw Changed();
        var origins = references.Select((reference, index) =>
        {
            if (reference is null) throw Changed();
            var (question, questionIndex) = answered[index];
            return (reference, origin: new TimelineFactGuidedHistoricalAnswerOrigin(
                question.ExtractionAnswerId is null ? "Review" : "ImportedExtraction", captured.Fact.EntryId,
                captured.GeneratedQuestions is null ? captured.Fact.CreationReviewId : null,
                question.ExtractionGenerationId, question.ExtractionAnswerId, questionIndex, question.Question));
        }).ToDictionary(x => x.reference, x => x.origin, StringComparer.Ordinal);
        // Clarifications and review/extraction answers use different attribution records.
        var passages = Array.AsReadOnly(captured.Passages.Select(x => new TimelineFactGuidedHistoricalPassage(
            x.Id,
            x.Field,
            x.AnswerReference,
            x.Start,
            x.Length,
            x.Text ?? throw Changed(),
            x.Field == "Answer" && !clarificationOrigins.ContainsKey(x.AnswerReference ?? "")
                ? origins[x.AnswerReference!]
                : null)
            {
                ClarificationOrigin = x.Field == "Answer" && clarificationOrigins.TryGetValue(x.AnswerReference ?? "", out var origin)
                    ? origin
                    : null
            }).ToArray());
        if (passages.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != passages.Count) throw Changed();
        foreach (var group in passages.Where(x => x.Field == "Answer").GroupBy(x => x.AnswerReference))
        {
            var first = group.First();
            var expected = first.ClarificationOrigin is { } clarification
                ? captured.Clarifications.Single(x => x.AttemptId == clarification.AttemptId).Explanation
                : questions[origins[group.Key!].QuestionIndex].Answer;
            if (group.Any(x => x.ClarificationOrigin != first.ClarificationOrigin)
                || string.Concat(group.OrderBy(x => x.Start).Select(x => x.Text)) != expected) throw Changed();
        }
        return new(captured.Fact with { }, captured.Document.Source with { },
            Array.AsReadOnly(questions.Select(x => x with { }).ToArray()), passages);
    }

    /// <summary>Reads the original completed extraction answers for a fact backed by a Generated proposal.</summary>
    /// <remarks>The proposal is extraction evidence, not an Accepted review.</remarks>
    internal static async Task<TimelineFactQuestion[]?> ReadGeneratedQuestionsAsync(
        ProjectTimelineDbContext db,
        TimelineExtractionSource source,
        TimelineFactSearchHit fact,
        CancellationToken ct)
    {
        if (fact.CreationReviewId is not Guid generation || fact.ExtractionJobId is not null) return null;
        var proposal = await db.TimelineFactProposals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == generation && x.EntryId == source.Id, ct);
        if (proposal?.Status != "Generated") return null;
        var current = await TimelineFactEvidence.Effective(db, source.TimelineId, source.EntryNumber).AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == fact.Id && x.EntryId == source.Id, ct);
        if (current is null || fact.AdditionId != fact.Id || current.AdditionId != fact.Id || current.CreationReviewId != generation
            || current.ExtractionJobId is not null || current.CandidateKey is not null || fact.CandidateKey is not null
            || current.Claim != fact.Claim || current.EntityKey != fact.EntityKey || current.EntityType != fact.EntityType
            || current.SourceQuote != fact.SourceQuote || current.SourceKind != fact.SourceKind
            || current.SourceFingerprint != fact.SourceFingerprint || current.ClarificationEvidence != fact.ClarificationEvidence
            || fact.ClarificationEvidence != proposal.ClarificationEvidence)
            throw Changed();
        var (snapshot, additions) = await db.ReadReconciliationEvidenceAsync(source.ToEntry(), generation, ct);
        if (!additions.Any(x => x.Id == fact.Id && x.ProposalId == generation)) throw Changed();
        return snapshot?.Input.Answers.Select(x => new TimelineFactQuestion(x.Question, x.Answer, generation, x.Id)).ToArray() ?? [];
    }

    /// <summary>Resolves and verifies original questions according to the fact's persisted producer.</summary>
    private async Task<IReadOnlyList<TimelineFactQuestion>> ReadQuestionsAsync(
        ProjectTimelineDbContext db,
        TimelineExtractionSource source,
        TimelineFactSearchHit fact,
        CancellationToken ct)
    {
        var generated = await ReadGeneratedQuestionsAsync(db, source, fact, ct);
        if (generated is not null)
        {
            await TimelineFactReconciliationEvidence.ValidateAsync(db, source.ToEntry(), generated, ct);
            return generated;
        }
        var questions = ParseQuestions(fact.ClarificationEvidence);
        if (fact.CreationReviewId is { } reviewId && fact.ExtractionJobId is null)
        {
            var review = await db.TimelineFactProposals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reviewId
                && x.EntryId == source.Id && x.Status == "Accepted", ct) ?? throw Changed();
            if (review.SourceFingerprint != fact.SourceFingerprint || review.ClarificationEvidence != fact.ClarificationEvidence
                || !ParseQuestions(review.QuestionsJson).Where(x => !string.IsNullOrWhiteSpace(x.Answer)).SequenceEqual(questions))
                throw Changed();
        }
        else if (fact.ExtractionJobId is { } generation && fact.CreationReviewId is null)
        {
            // Presence, not validity/status, selects the strict Generated reader. Malformed
            // modern evidence must never fall back to legacy title/body-only preparation.
            if (await db.TimelineFactProposals.AnyAsync(x => x.Id == generation, ct))
            {
                var (snapshot, _) = await db.ReadReconciliationEvidenceAsync(source.ToEntry(), generation, ct);
                var actual = snapshot?.Input.Answers.Select(x => new TimelineFactQuestion(x.Question, x.Answer, generation, x.Id)).ToArray() ?? [];
                if (!questions.SequenceEqual(actual)) throw Changed();
            }
            else
            {
                // Pre-cleanup Completed direct facts legitimately have no proposal. The authorized
                // source reader still proves exact effective fact equality and source fingerprint.
                // Admit only the answerless legacy shape; declared but unverifiable inputs, answers
                // or support are errors, not permission to invent or discard answer provenance.
                var job = await db.TimelineFactJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == generation, ct);
                if (job is null || job.EntryId != source.Id || job.Kind != "Extraction" || job.State != "Completed"
                    || job.FactId is not null || !TimelineFactEvidence.ExtractionKey(job)
                    || job.SourceFingerprint != fact.SourceFingerprint || job.ExtractionResultHash is null
                    || job.LeaseOwner is not null || job.LeaseExpiresAtUtc is not null
                    || questions.Length != 0 || fact.SourceKind != "Entry"
                    || job.ExtractionInputJson is not null || job.EffectiveInputFingerprint is not null
                    || job.ExtractionSupportJson is not null || job.ExtractionFeedbackJson is not null
                    || await db.TimelineEntryClarifications.AnyAsync(x => x.GenerationId == generation, ct)) throw Changed();
            }
        }
        else throw Changed();
        await TimelineFactReconciliationEvidence.ValidateAsync(db, source.ToEntry(), questions, ct);
        return questions;
    }

    /// <summary>Decodes persisted questions and rejects malformed text or incomplete extraction answer identities.</summary>
    private static TimelineFactQuestion[] ParseQuestions(string json)
    {
        TimelineFactQuestion[] questions;
        try
        {
            questions = string.IsNullOrEmpty(json)
                ? []
                : JsonSerializer.Deserialize<TimelineFactQuestion[]>(json) ?? throw Changed();
        }
        catch (JsonException)
        {
            throw Changed();
        }
        if (questions.Length > 100 || questions.Any(x => x is null || string.IsNullOrWhiteSpace(x.Question)
            || x.Answer is not null && string.IsNullOrWhiteSpace(x.Answer)
            || (x.ExtractionGenerationId is null) != (x.ExtractionAnswerId is null))) throw Changed();
        return questions;
    }

    /// <summary>Requires exact source and passage equality, allowing a fresh read to issue different passage IDs.</summary>
    private static void RequireSameSource(Catalogue original, Catalogue fresh)
    {
        if (original.Fact != fresh.Fact || original.Source != fresh.Source || !original.Questions.SequenceEqual(fresh.Questions)
            || original.Passages.Count != fresh.Passages.Count) throw Changed();
        for (var i = 0; i < original.Passages.Count; i++)
            if (original.Passages[i] != fresh.Passages[i] with { Id = original.Passages[i].Id }) throw Changed();
    }

    /// <summary>Requires the exact issued catalogue bound to the original baseline and current operation.</summary>
    private void RequireIssued(TimelineFactGuidedOperation operation, TimelineFactGuidedAnswerCatalogue catalogue)
    {
        var issued = _store.IssueAnswerCatalogue(_handle, _input.Baseline, operation.Version, operation.Candidate, operation);
        if (issued is null || !ReferenceEquals(issued, catalogue) || !ReferenceEquals(issued.Baseline, _input.Baseline)
            || !ReferenceEquals(issued.Operation, operation) || issued.SessionId != _handle.Id
            || issued.Version != operation.Version || issued.RequestingCandidate != operation.Candidate) throw InvalidAuthority();
    }

    /// <summary>Creates the conflict reported when the historical request does not match the live binding.</summary>
    private static TimelineFactConflictException InvalidAuthority()
        => new("Historical preparation requires original guided input/anchor, typed membership and exact issued live operation.");

    /// <summary>Creates the conflict reported when the original source or answer provenance cannot be verified.</summary>
    private static TimelineFactConflictException Changed()
        => new("Original historical source or answer provenance is unavailable or changed.");
}
