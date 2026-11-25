using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>A generated candidate paired with its durable addition identity.</summary>
/// <param name="Id">The stored addition ID.</param>
/// <param name="Candidate">The fact and literal evidence available for review.</param>
public sealed record TimelineFactReviewCandidate(Guid Id, TimelineFactCandidate Candidate);

/// <summary>The captured generation and its evidence, retained for exact revalidation.</summary>
/// <param name="Id">The generated proposal ID, also used to find its job.</param>
/// <param name="ExpectedRevision">The fact revision expected by the generated proposal.</param>
/// <param name="ExtractionRevision">The fact revision captured by the extraction job, if recorded.</param>
/// <param name="ResultHash">The stored extraction result hash, if recorded.</param>
/// <param name="EffectiveInputFingerprint">The fingerprint of the job's effective input, if recorded.</param>
/// <param name="InputJson">The stored extraction input, if present.</param>
/// <param name="SupportJson">The stored extraction support evidence, if present.</param>
/// <param name="Candidates">The durable additions available for review.</param>
public sealed record TimelineFactReviewGeneration(Guid Id, long ExpectedRevision, long? ExtractionRevision,
    string? ResultHash, string? EffectiveInputFingerprint, string? InputJson, string? SupportJson,
    IReadOnlyList<TimelineFactReviewCandidate> Candidates);

/// <summary>One immutable baseline per operation. Capture/revalidation use short sequential reads, not a transaction over model calls.</summary>
public sealed class TimelineFactReviewSnapshot
{
    /// <summary>The frozen current source entry used to plan the review.</summary>
    public TimelineExtractionSource Source { get; }

    /// <summary>The project ID captured from the source's timeline.</summary>
    internal Guid ProjectId { get; }

    /// <summary>The fingerprint of the source at capture time.</summary>
    public string SourceFingerprint { get; }

    /// <summary>The source entry's captured status.</summary>
    public string SourceStatus { get; }

    /// <summary>The source creation time used in freshness checks.</summary>
    public DateTime SourceCreatedAtUtc { get; }

    /// <summary>The captured timeline fact revision.</summary>
    public long ExpectedRevision { get; }

    /// <summary>The captured extraction coverage for the planning scope.</summary>
    public TimelineFactCoverage Coverage { get; }

    /// <summary>The validated generated proposal, if one was available.</summary>
    public TimelineFactReviewGeneration? Generation { get; }

    /// <summary>The generated candidates without their durable addition IDs.</summary>
    public IReadOnlyList<TimelineFactCandidate> Candidates { get; }

    /// <summary>The authorized effective facts captured for historical search.</summary>
    public IReadOnlyList<TimelineFactSearchHit> Facts { get; }

    /// <summary>The stored questions with submitted answers and imported extraction clarifications.</summary>
    public IReadOnlyList<TimelineFactQuestion> Questions { get; }

    /// <summary>The submitted answers, indexed into the previous proposal's questions.</summary>
    public IReadOnlyList<TimelineFactAnswer> Answers { get; }

    /// <summary>The previous pending proposal projected for review, if requested.</summary>
    public JsonElement? PreviousProposal { get; }

    /// <summary>The evidence limits used to capture and revalidate this baseline.</summary>
    public TimelineFactReviewOptions Options { get; }

    private readonly Guid? previousId;
    private readonly string previousIdentity;
    private readonly IReadOnlyList<SourceFact> sourceFacts;

    /// <summary>A physical fact row on the source entry, captured only to detect changes, not as effective or model-visible evidence.</summary>
    /// <param name="Id">The fact row ID.</param>
    /// <param name="CreationReviewId">The review or generation that created the fact.</param>
    /// <param name="AdditionId">The addition that gave rise to the fact.</param>
    /// <param name="ExtractionJobId">The extraction job link, when present on the row.</param>
    /// <param name="CandidateKey">The stored candidate key, when present.</param>
    /// <param name="Claim">The stored assertion.</param>
    /// <param name="EntityKey">The stored entity identifier.</param>
    /// <param name="EntityType">The stored entity classification.</param>
    /// <param name="SourceQuote">The stored supporting quote.</param>
    /// <param name="SourceKind">The kind of evidence that provided the quote.</param>
    /// <param name="SourceFingerprint">The fingerprint attached to the fact's source evidence.</param>
    /// <param name="ClarificationEvidence">The stored clarification evidence.</param>
    /// <param name="Status">The row's current fact status.</param>
    /// <param name="Version">The row version used to detect concurrent changes.</param>
    /// <param name="ConflictReason">The stored conflict explanation, when present.</param>
    /// <param name="Valid">The row's validity flag.</param>
    /// <param name="InvalidatedAtUtc">The invalidation time, when present.</param>
    /// <param name="InvalidationReviewId">The review responsible for invalidation, when recorded.</param>
    /// <param name="InvalidationClarificationRevisionId">The clarification revision responsible for invalidation, when recorded.</param>
    /// <param name="InvalidatedByFactId">The replacing fact, when recorded.</param>
    private sealed record SourceFact(Guid Id, Guid? CreationReviewId, Guid? AdditionId, Guid? ExtractionJobId,
        string? CandidateKey, string Claim, string EntityKey, string EntityType, string SourceQuote, string SourceKind,
        string SourceFingerprint, string ClarificationEvidence, string Status, Guid Version, string? ConflictReason,
        bool Valid, DateTime? InvalidatedAtUtc, Guid? InvalidationReviewId, Guid? InvalidationClarificationRevisionId,
        Guid? InvalidatedByFactId);

    /// <summary>Stores the captured identities and makes read-only copies of the question and answer lists.</summary>
    private TimelineFactReviewSnapshot(TimelineEntry source, long revision, TimelineFactCoverage coverage,
        TimelineFactReviewGeneration? generation, IReadOnlyList<TimelineFactSearchHit> facts, IReadOnlyList<SourceFact> sourceFacts,
        IReadOnlyList<TimelineFactQuestion> questions, IReadOnlyList<TimelineFactAnswer> answers,
        Guid? previousId, JsonElement? previous, string previousIdentity, TimelineFactReviewOptions options, Guid projectId)
    {
        ProjectId = projectId;
        Source = TimelineExtractionSource.From(source);
        SourceFingerprint = TimelineFactEvidence.Fingerprint(source);
        SourceStatus = source.Status;
        SourceCreatedAtUtc = source.CreatedAtUtc;
        ExpectedRevision = revision;
        Coverage = coverage;
        Generation = generation;
        Facts = facts;
        this.sourceFacts = sourceFacts;
        Candidates = Array.AsReadOnly(generation?.Candidates.Select(x => x.Candidate).ToArray() ?? []);
        Questions = Array.AsReadOnly(questions.ToArray());
        Answers = Array.AsReadOnly(answers.ToArray());
        this.previousId = previousId;
        PreviousProposal = previous;
        this.previousIdentity = previousIdentity;
        Options = options;
    }

    /// <summary>Captures a bounded planning baseline and verifies that its sequential reads still agree.</summary>
    public static async Task<TimelineFactReviewSnapshot> CaptureAsync(ProjectTimelineDbContext db, TimelineFactSearch search,
        Guid? previousProposalId = null, IReadOnlyList<TimelineFactAnswer>? answers = null,
        TimelineFactReviewOptions? options = null, CancellationToken ct = default)
    {
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("Planning requires a clean context.");
        options ??= new();
        options.Validate();
        var copiedAnswers = answers?.ToArray() ?? [];
        var source = await search.AuthorizePlanningAsync(ct);
        var projectId = await ProjectIdAsync(db, source, ct);
        var revision = await RevisionAsync(db, source, ct);
        var coverage = await search.CoverageAsync(ct);
        var (generation, imported) = await ReadGenerationAsync(db, source, options, ct);
        var (previous, questions, identity) = await ReadPreviousAsync(db, source, revision, previousProposalId, copiedAnswers, ct);

        // Merge imported answers by durable answer ID, so different lineage is not inferred from matching text.
        foreach (var question in imported)
        {
            var existing = questions.SingleOrDefault(x => x.ExtractionAnswerId == question.ExtractionAnswerId);
            if (existing is not null && existing != question) throw InvalidGeneration();
            if (existing is null) questions.Add(question);
        }
        await TimelineFactReconciliationEvidence.ValidateAsync(db, source, questions, ct);

        // Capture effective search results separately from source-local physical rows used only for revalidation.
        var facts = await search.CaptureFactsAsync(source.EntryNumber, options, ct);
        var sourceFacts = await CaptureSourceFactsAsync(db, source.Id, options, ct);
        var snapshot = new TimelineFactReviewSnapshot(source, revision, coverage, generation, facts, sourceFacts, questions,
            copiedAnswers, previousProposalId, previous, identity, options, projectId);
        options.RequireBytes(new { snapshot.Source, snapshot.Generation, snapshot.Facts, snapshot.sourceFacts, snapshot.Questions,
            snapshot.Answers, snapshot.PreviousProposal, snapshot.Coverage }, options.MaximumCaptureBytes);
        await snapshot.RevalidateAsync(db, search, ct); // Detect changes between the individual capture reads.
        return snapshot;
    }

    /// <summary>Reauthorizes the scope and rejects any drift in the captured source, facts, or evidence.</summary>
    public async Task RevalidateAsync(ProjectTimelineDbContext db, TimelineFactSearch search, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var current = await search.AuthorizePlanningAsync(ct);
        if (await ProjectIdAsync(db, current, ct) != ProjectId
            || TimelineExtractionSource.From(current) != Source || current.Status != SourceStatus
            || current.CreatedAtUtc != SourceCreatedAtUtc || await RevisionAsync(db, current, ct) != ExpectedRevision)
            throw Changed();
        var (generation, _) = await ReadGenerationAsync(db, current, Options, ct);
        // Includes absent/present transitions, durable row IDs, exact result content/hash and support/input JSON.
        if (JsonSerializer.Serialize(generation) != JsonSerializer.Serialize(Generation)) throw Changed();
        var facts = await search.CaptureFactsAsync(current.EntryNumber, Options, ct);
        if (!Facts.SequenceEqual(facts) || !sourceFacts.SequenceEqual(await CaptureSourceFactsAsync(db, current.Id, Options, ct))) throw Changed();
        var (_, _, identity) = await ReadPreviousAsync(db, current, ExpectedRevision, previousId, Answers, ct);
        if (identity != previousIdentity || await search.CoverageAsync(ct) != Coverage) throw Changed();
        await TimelineFactReconciliationEvidence.ValidateAsync(db, current, Questions, ct);
        // Bracket the recheck itself; no fresh baseline is ever installed in the snapshot.
        var last = await search.AuthorizePlanningAsync(ct);
        if (await ProjectIdAsync(db, last, ct) != ProjectId
            || TimelineExtractionSource.From(last) != Source || last.Status != SourceStatus || last.CreatedAtUtc != SourceCreatedAtUtc
            || await RevisionAsync(db, current, ct) != ExpectedRevision) throw Changed();
    }

    /// <summary>Reads source-local facts in stable ID order, rejecting overflow instead of returning a partial snapshot.</summary>
    private static async Task<IReadOnlyList<SourceFact>> CaptureSourceFactsAsync(ProjectTimelineDbContext db,
        Guid entryId, TimelineFactReviewOptions options, CancellationToken ct)
    {
        var result = new List<SourceFact>();
        var bytes = 2;

        // One extra row detects overflow; the byte check also bounds each streamed record before retention.
        await foreach (var fact in db.TimelineFacts.AsNoTracking().Where(x => x.EntryId == entryId).OrderBy(x => x.Id)
            .Select(x => new SourceFact(x.Id, x.CreationReviewId, x.AdditionId, x.ExtractionJobId, x.CandidateKey,
                x.Claim, x.EntityKey, x.EntityType, x.SourceQuote, x.SourceKind, x.SourceFingerprint, x.ClarificationEvidence,
                x.Status, x.Version, x.ConflictReason, x.Valid, x.InvalidatedAtUtc, x.InvalidationReviewId,
                x.InvalidationClarificationRevisionId, x.InvalidatedByFactId))
            .Take(options.MaximumFacts + 1).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (result.Count == options.MaximumFacts)
                throw new TimelineFactConflictException("Source fact snapshot exceeds capture bounds; state was not truncated.");
            bytes = checked(bytes + options.RequireBytes(fact, options.MaximumCaptureBytes) + 1);
            if (bytes > options.MaximumCaptureBytes)
                throw new TimelineFactConflictException("Source fact snapshot exceeds byte bounds.");
            result.Add(fact);
        }
        return result.AsReadOnly();
    }

    /// <summary>Reads the project owning the source's timeline.</summary>
    private static Task<Guid> ProjectIdAsync(ProjectTimelineDbContext db, TimelineEntry source, CancellationToken ct)
        => db.Timelines.AsNoTracking().Where(x => x.Id == source.TimelineId).Select(x => x.ProjectId).SingleAsync(ct);

    /// <summary>Reads the fact revision on the source's timeline.</summary>
    private static Task<long> RevisionAsync(ProjectTimelineDbContext db, TimelineEntry source, CancellationToken ct)
        => db.Timelines.AsNoTracking().Where(x => x.Id == source.TimelineId).Select(x => x.FactRevision).SingleAsync(ct);

    /// <summary>Reads an optional generated proposal, its validated candidates, and imported answers.</summary>
    private static async Task<(TimelineFactReviewGeneration?, List<TimelineFactQuestion>)> ReadGenerationAsync(
        ProjectTimelineDbContext db, TimelineEntry source, TimelineFactReviewOptions options, CancellationToken ct)
    {
        var fingerprint = TimelineFactEvidence.Fingerprint(source);
        var proposals = await db.TimelineFactProposals.AsNoTracking().Where(x => x.EntryId == source.Id
            && x.Status == "Generated" && x.SourceFingerprint == fingerprint).Take(2).ToListAsync(ct);
        if (proposals.Count == 0) return (null, []); // Ordinary review does not require extraction.
        if (proposals.Count != 1) throw InvalidGeneration();
        var proposal = proposals[0];
        // Preflight the durable envelope before the existing DAL validates all provenance and support.
        var job = await db.TimelineFactJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == proposal.Id, ct)
            ?? throw InvalidGeneration();
        options.RequireBytes(new { job.ExtractionInputJson, job.ExtractionSupportJson }, options.MaximumCaptureBytes);
        if (await db.TimelineFactAdditions.CountAsync(x => x.ProposalId == proposal.Id, ct) > 200) throw InvalidGeneration();
        var (input, additions) = await db.ReadReconciliationEvidenceAsync(source, proposal.Id, ct);
        var candidates = Array.AsReadOnly(additions.Select(x => new TimelineFactReviewCandidate(x.Id,
            new(x.Claim, x.EntityKey, x.EntityType, x.SourceQuote, x.SourceKind))).ToArray());
        return (new(proposal.Id, proposal.ExpectedRevision, job.ExtractionRevision, job.ExtractionResultHash,
            job.EffectiveInputFingerprint, job.ExtractionInputJson, job.ExtractionSupportJson, candidates),
            input?.Input.Answers.Select(x => new TimelineFactQuestion(x.Question, x.Answer, input.Input.JobId, x.Id)).ToList() ?? []);
    }

    /// <summary>Rebuilds the previous pending draft with submitted answers and a separate identity of the stored evidence.</summary>
    private static async Task<(JsonElement?, List<TimelineFactQuestion>, string)> ReadPreviousAsync(
        ProjectTimelineDbContext db, TimelineEntry source, long revision, Guid? id,
        IReadOnlyList<TimelineFactAnswer> answers, CancellationToken ct)
    {
        if (answers.Count > 100 || (id is null && answers.Count != 0))
            throw new TimelineFactConflictException("Answers require a stored proposal.");
        if (id is null) return (null, [], "");
        var previous = await db.TimelineFactProposals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id
            && x.EntryId == source.Id && x.Status == "Pending", ct)
            ?? throw new TimelineFactConflictException("Previous pending proposal not found in this scope.");
        if (previous.SourceFingerprint != TimelineFactEvidence.Fingerprint(source) || previous.ExpectedRevision != revision)
            throw new TimelineFactConflictException("Previous proposal is stale; regenerate.");
        var questions = (JsonSerializer.Deserialize<TimelineFactQuestion[]>(previous.QuestionsJson)
            ?? throw new TimelineFactConflictException("Stored questions missing.")).ToList();
        if (questions.Count > 100 || previous.QuestionsJson.Length > 20000 || questions.Any(x => x is null)
            || questions.Where(x => x.ExtractionAnswerId is null).Select(x => x.Question).Distinct(StringComparer.Ordinal).Count()
                != questions.Count(x => x.ExtractionAnswerId is null))
            throw new TimelineFactConflictException("Stored questions are invalid or ambiguous.");
        await TimelineFactReconciliationEvidence.ValidateAsync(db, source, questions, ct);
        foreach (var question in questions)
        {
            Require(question.Question, 2000);
            if (question.Answer is not null) Require(question.Answer, 4000);
        }

        // Apply answers to the in-memory draft only; an earlier answer cannot be replaced.
        if (answers.Select(x => x.QuestionIndex).Distinct().Count() != answers.Count)
            throw new TimelineFactConflictException("Duplicate answer index.");
        foreach (var answer in answers)
        {
            if (answer.QuestionIndex < 0 || answer.QuestionIndex >= questions.Count)
                throw new TimelineFactConflictException("Unknown question index.");
            Require(answer.Answer, 4000);
            var old = questions[answer.QuestionIndex];
            if (old.Answer is not null && old.Answer != answer.Answer)
                throw new TimelineFactConflictException("Cannot replace stored clarification evidence.");
            questions[answer.QuestionIndex] = old with { Answer = answer.Answer };
        }

        // Rebuild replacement indices from persistent addition IDs and retain row identities for revalidation.
        var rows = await db.TimelineFactAdditions.AsNoTracking().Where(x => x.ProposalId == id)
            .OrderBy(x => x.Id).Take(201).ToListAsync(ct);
        var retractions = await db.TimelineFactInvalidations.AsNoTracking().Where(x => x.ProposalId == id)
            .OrderBy(x => x.Id).Take(201).ToListAsync(ct);
        if (rows.Count > 200 || retractions.Count > 200) throw new TimelineFactConflictException("Stored proposal exceeds bounds.");
        var additions = rows.Select(x => new TimelineFactCandidate(x.Claim, x.EntityKey, x.EntityType, x.SourceQuote, x.SourceKind)).ToArray();
        var invalidations = retractions.Select(x => new TimelineFactRetraction(x.FactId, x.Reason,
            x.InvalidatingAdditionId is null ? null : rows.FindIndex(a => a.Id == x.InvalidatingAdditionId))).ToArray();
        if (invalidations.Any(x => x.InvalidatingAdditionIndex == -1))
            throw new TimelineFactConflictException("Stored invalidation cause is outside its proposal.");
        var identity = JsonSerializer.Serialize(new { previous.Id, previous.QuestionsJson, previous.ClarificationEvidence,
            rows = rows.Select(x => new { x.Id, x.ProposalId, x.Claim, x.EntityKey, x.EntityType, x.SourceQuote, x.SourceKind }),
            retractions = retractions.Select(x => new { x.Id, x.FactId, x.Reason, x.InvalidatingAdditionId }) });
        return (JsonSerializer.SerializeToElement(new { previous.Id, additions, invalidations, questions }), questions, identity);
    }

    /// <summary>Rejects blank clarification text or text longer than the field's character limit.</summary>
    private static void Require(string value, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > max) throw new TimelineFactConflictException("Invalid fact review text.");
    }

    /// <summary>Creates the conflict for invalid generation evidence.</summary>
    private static TimelineFactConflictException InvalidGeneration() => new("Generated extraction evidence is invalid.");

    /// <summary>Creates the conflict requiring a fresh planning baseline.</summary>
    private static TimelineFactConflictException Changed() => new("Timeline/source/evidence changed during planning; regenerate.");
}
