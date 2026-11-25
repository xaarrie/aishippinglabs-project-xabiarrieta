using System.Data;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;
using Pgvector;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Source text and optional trusted server evidence for fact extraction.</summary>
/// <param name="Title">Source entry title.</param>
/// <param name="Content">Source entry body.</param>
[method: System.Text.Json.Serialization.JsonConstructor]
public sealed record TimelineFactExtraction(string Title, string Content)
{
    /// <summary>Trusted source entry ID, set only when constructed from persisted evidence.</summary>
    public Guid EntryId { get; private init; }

    /// <summary>Server-validated extraction input and answer snapshot; never bind it from a request.</summary>
    public TimelineEntryExtractionInput? Input { get; private init; }

    private readonly string? feedbackJson;

    /// <summary>Returns prior extraction feedback as JSON, without including it in ordinary serialization.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Text.Json.JsonElement? ExtractionFeedback => feedbackJson is null ? null
        : System.Text.Json.JsonSerializer.SerializeToElement(TimelineExtractionFeedbackCodec.Decode(feedbackJson), Agents.TimelineFactStructuredResponse.Json);

    // Value-only source identity: retained by record copies, never serialized into model context.
    private readonly Guid timelineId;
    private readonly int entryNumber;
    private readonly Guid authorId;

    /// <summary>Captures a validated source, answer snapshot and optional feedback from an earlier generation.</summary>
    public TimelineFactExtraction(TimelineEntry entry, TimelineEntryExtractionInput input,
        TimelineExtractionFeedback? extractionFeedback = null) : this(entry.Title, entry.Content)
    {
        if (entry.Id == Guid.Empty || input is null || input.JobId == Guid.Empty || input.Answers is null)
            throw new TimelineFactProviderException("InvalidResponse", "InvalidEvidence");
        try
        {
            // Verify both the original entry and the effective input after snapshotting actual answers.
            var answers = TimelineEntryClarificationEvidence.Snapshot(entry, input.Answers);
            if (input.SourceFingerprint != TimelineFactEvidence.Fingerprint(entry)
                || input.EffectiveFingerprint != TimelineEntryClarificationEvidence.EffectiveFingerprint(entry, answers))
                throw new TimelineFactConflictException("Input identity changed.");
            EntryId = entry.Id;
            timelineId = entry.TimelineId;
            entryNumber = entry.EntryNumber;
            authorId = entry.AuthorId;
            Input = input with { Answers = answers };
            if (extractionFeedback is not null)
            {
                if (extractionFeedback.SourceFingerprint != input.SourceFingerprint || extractionFeedback.EntryId != entry.Id
                    || extractionFeedback.GenerationId == input.JobId)
                    throw new TimelineFactConflictException("Feedback source identity changed.");
                feedbackJson = TimelineExtractionFeedbackCodec.Encode(extractionFeedback);
            }
        }
        catch (TimelineFactConflictException) { throw new TimelineFactProviderException("InvalidResponse", "InvalidEvidence"); }
    }

    /// <summary>Reconstructs the source values needed for evidence validation without loading the database.</summary>
    internal TimelineEntry ToEntry() => new()
    {
        Id = EntryId, TimelineId = timelineId, EntryNumber = entryNumber,
        AuthorId = authorId, Title = Title, Content = Content
    };

    /// <summary>Revalidates and copies trusted inputs, or returns the text-only source as-is.</summary>
    public TimelineFactExtraction Freeze() => Input is null ? this : new(ToEntry(), Input,
        feedbackJson is null ? null : TimelineExtractionFeedbackCodec.Decode(feedbackJson));
}

/// <summary>Verified source spans supporting one extraction candidate.</summary>
/// <param name="CandidateIndex">Zero-based index in the candidate list.</param>
/// <param name="PrimarySpanId">Span selected to supply the candidate's evidence kind and anchor its literal quote.</param>
/// <param name="Spans">All verified supporting spans with their source identities.</param>
public sealed record TimelineFactCandidateEvidence(int CandidateIndex, string PrimarySpanId,
    IReadOnlyList<Agents.TimelineFactSourceSpan> Spans);

/// <summary>Extraction result for callers that must distinguish completion, questions and verifier feedback.</summary>
/// <param name="Candidates">Fact candidates when extraction completed.</param>
/// <param name="Questions">Clarification questions to present before completion, when available.</param>
/// <param name="Evidence">Verified spans linked to candidates.</param>
/// <param name="Feedback">Optional verification findings for an extraction that did not complete.</param>
public sealed record TimelineFactExtractionOutcome(IReadOnlyList<TimelineFactCandidate> Candidates,
    IReadOnlyList<TimelineEntryQuestion> Questions, IReadOnlyList<TimelineFactCandidateEvidence> Evidence,
    TimelineExtractionFeedback? Feedback = null);

/// <summary>Signals that the list-only API cannot return a clarification outcome.</summary>
public sealed class TimelineFactClarificationRequiredException(TimelineFactExtractionOutcome outcome)
    : Exception("Extraction requires clarification; consume ExtractOutcomeAsync.")
{
    /// <summary>Outcome containing the questions that prevented list-only extraction.</summary>
    public TimelineFactExtractionOutcome Outcome { get; } = outcome;
}

/// <summary>Provider contract for extracting fact candidates and embedding claims.</summary>
public interface ITimelineFactProvider
{
    /// <summary>Identifier of the provider's current extraction model.</summary>
    string ExtractionModel { get; }

    /// <summary>Returns candidates through the legacy list-only interface.</summary>
    Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct);

    /// <summary>Requests a vector representation of a claim.</summary>
    Task<float[]> EmbedAsync(string claim, CancellationToken ct);

    /// <summary>Adapts list-only providers to outcomes only when no answers or prior feedback are supplied.</summary>
    async Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        source = source.Freeze();
        // The legacy method cannot honor additional clarification inputs or prior verifier feedback.
        if (source.Input?.Answers.Count > 0 || source.ExtractionFeedback is not null)
            throw new TimelineFactProviderException("InvalidResponse", "ClarificationInputUnsupported");
        return new(await ExtractAsync(source, ct), [], []);
    }
}
/// <summary>Provider failure normalized to a non-sensitive code and optional validation diagnostic.</summary>
public class TimelineFactProviderException : Exception
{
    /// <summary>Stable error code, with unknown codes mapped to Unavailable.</summary>
    public string Code { get; }

    /// <summary>Recognized validation category, or null when none applies.</summary>
    public string? DiagnosticCode { get; }

    /// <summary>Creates a provider failure and retains only allowlisted codes.</summary>
    public TimelineFactProviderException(string code, string? diagnosticCode = null) : base("Fact provider failed.")
    {
        Code = code is "Timeout" or "RateLimited" or "InvalidResponse" or "Unavailable" or "BudgetExceeded" ? code : "Unavailable";
        // Closed vocabulary only: never attach a provider message, source fragment, entity key or inner exception.
        DiagnosticCode = diagnosticCode is "InputLimit" or "ResponseLimit" or "ResponseEnvelope" or "ResponseSchema"
            or "ResponseTruncated" or "ResponseRefused" or "CandidateLimit" or "CandidateShape"
            or "UnsupportedQuote" or "DuplicateCandidate" or "SemanticUnsupported" or "MalformedAssessment"
            or "InvalidEvidence" or "ClarificationInputUnsupported" or "InvalidQuestions" ? diagnosticCode : null;
        if (DiagnosticCode is not null) Data["DiagnosticCode"] = DiagnosticCode;
    }
}
/// <summary>Progress from one explicitly requested backfill page.</summary>
/// <param name="LastEntryNumber">Cursor for the next page, or the upper bound when no entries were read.</param>
/// <param name="Examined">Number of entries examined in this page.</param>
/// <param name="Enqueued">Number of new jobs saved for those entries.</param>
public sealed record TimelineFactBackfillPage(int LastEntryNumber, int Examined, int Enqueued);

/// <summary>Enqueues and processes explicit, durable extraction and embedding jobs.</summary>
/// <remarks>
/// Each call owns its contexts. Construction starts no hosted loop, scan or provider call.
/// Expired running leases can be reclaimed; cancellation attempts to release the current lease.
/// </remarks>
public sealed class TimelineFactProcessing(Func<ProjectTimelineDbContext> createContext, ITimelineFactProvider provider,
    TimeProvider? clock = null, Action<string>? validationDiagnostic = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    /// <summary>Current UTC time from the worker's configured clock.</summary>
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>Creates an unassigned extraction job keyed by entry ID and stores the current source fingerprint separately.</summary>
    public static TimelineFactJob NewExtractionJob(TimelineEntry entry) => new()
    {
        EntryId = entry.Id, Kind = "Extraction", WorkKey = $"extraction:{entry.Id:N}",
        SourceFingerprint = TimelineFactEvidence.Fingerprint(entry), Model = "unassigned"
    };

    /// <summary>Queues missing work for one authorized legacy backfill page and returns the caller's resume cursor.</summary>
    public async Task<TimelineFactBackfillPage> EnqueueAsync(Guid projectId, Guid timelineId, Guid actorId,
        bool administrator, int afterEntryNumber, int throughEntryNumber, int pageSize, CancellationToken ct = default)
    {
        if (pageSize is < 1 or > 100 || afterEntryNumber < 0 || throughEntryNumber < afterEntryNumber)
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        await using var db = createContext();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        if (!await new ProjectAuthorization(db).CanWriteAsync(projectId, actorId, administrator, ct)
            || !await db.Users.AnyAsync(x => x.Id == actorId && x.IsActive, ct)) throw new UnauthorizedAccessException();
        if (!await db.Timelines.AnyAsync(x => x.Id == timelineId && x.ProjectId == projectId, ct)) throw new KeyNotFoundException();
        var entries = await db.TimelineEntries.Where(x => x.TimelineId == timelineId && x.EntryNumber > afterEntryNumber
            && x.EntryNumber <= throughEntryNumber).OrderBy(x => x.EntryNumber).Take(pageSize).ToListAsync(ct);
        var count = 0;
        foreach (var entry in entries)
        {
            var key = $"extraction:{entry.Id:N}";
            // Existing manually prepared evidence must not be silently replaced by backfill.
            if (await db.TimelineFactJobs.AnyAsync(x => x.WorkKey == key, ct)
                || await db.TimelineFactProposals.AnyAsync(x => x.EntryId == entry.Id, ct)) continue;
            db.TimelineFactJobs.Add(NewExtractionJob(entry));
            count++;
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return new(entries.LastOrDefault()?.EntryNumber ?? throughEntryNumber, entries.Count, count);
    }

    /// <summary>Requests a generation or explicitly replaces the generation observed by the caller.</summary>
    public async Task<Guid> RequestGenerationAsync(TimelineFactScope scope, Guid actorId, bool administrator,
        bool regenerate = false, Guid? expectedGenerationId = null, CancellationToken ct = default)
    {
        await using var db = createContext();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        if (!await db.Users.AnyAsync(x => x.Id == actorId && x.IsActive, ct)
            || !await new ProjectAuthorization(db).CanWriteAsync(scope.ProjectId, actorId, administrator, ct)) throw new UnauthorizedAccessException();
        var entry = await db.TimelineEntries.Include(x => x.Timeline).SingleOrDefaultAsync(x => x.Id == scope.EntryId && x.TimelineId == scope.TimelineId
            && x.Timeline.ProjectId == scope.ProjectId, ct) ?? throw new KeyNotFoundException();
        if (await db.TimelineFacts.AnyAsync(x => x.EntryId == entry.Id, ct)
            || await db.TimelineFactProposals.AnyAsync(x => x.EntryId == entry.Id && x.Status == "Accepted", ct))
            throw new TimelineFactConflictException("Accepted reconciliation locks generation; create a new entry for corrections.");
        var current = await db.TimelineFactJobs.SingleOrDefaultAsync(x => x.EntryId == entry.Id && x.Kind == "Extraction" && x.State != "Superseded", ct);
        if (!regenerate && current is not null) return current.Id;
        if (regenerate && (expectedGenerationId is null || !await db.TimelineFactJobs.AnyAsync(x => x.Id == expectedGenerationId
            && x.EntryId == entry.Id && x.Kind == "Extraction", ct) || current is not null && current.Id != expectedGenerationId))
            throw new TimelineFactConflictException("Generation changed; refresh before regenerating.");

        // Preserve the effective input before superseding the previous generation and its proposals.
        var job = NewExtractionJob(entry);
        await db.StageExtractionInputAsync(job, entry, current?.Id, ct);
        await db.SupersedeFactProposalsAsync(entry.Id, includeGeneration: true, ct);
        job.WorkKey = $"extraction:{entry.Id:N}:{job.Id:N}";
        db.TimelineFactJobs.Add(job);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return job.Id;
    }

    /// <summary>Acquires a lease, processes one job outside the acquisition context and applies the leased result.</summary>
    /// <returns>The observed or resulting job state, or a worker outcome such as NotDue, Cancelled or LostLease.</returns>
    public async Task<string> ProcessAsync(Guid jobId, string owner, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(owner) || owner.Length > 200) throw new ArgumentException("Invalid worker identity.");
        Guid version;
        Exception? acquisitionFailure = null;
        await using (var db = createContext())
        {
            var job = await db.TimelineFactJobs.SingleOrDefaultAsync(x => x.Id == jobId, ct);
            if (job is null) return "NotDue";
            if (job.State is "Completed" or "Skipped" or "Failed" or "Superseded" or "AwaitingClarification") return job.State;
            if (job.NextAttemptAtUtc > Now || job.State == "Running" && job.LeaseExpiresAtUtc > Now) return "NotDue";
            if (job.Kind == "Extraction")
            {
                var entry = await db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == job.EntryId, ct);
                job.ExtractionRevision = await db.Timelines.Where(x => x.Id == entry.TimelineId).Select(x => x.FactRevision).SingleAsync(ct);
                try
                {
                    // Older jobs can lack a stored input; snapshot it before validating what the worker will read.
                    if (job.ExtractionInputJson is null) await db.StageExtractionInputAsync(job, entry, ct: ct);
                    await db.ReadExtractionInputAsync(job, entry, ct);
                }
                catch (TimelineFactConflictException) { acquisitionFailure = new TimelineFactProviderException("InvalidResponse", "InvalidEvidence"); }
                if (job.Model == "unassigned")
                {
                    try { job.Model = provider.ExtractionModel; }
                    catch (Exception ex) { acquisitionFailure = ex; }
                }
            }

            // Save the lease first and retain its persisted version as the completion guard.
            job.State = "Running";
            job.LeaseOwner = owner;
            job.LeaseExpiresAtUtc = Now.AddMinutes(3);
            job.Attempts = checked(job.Attempts + 1);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return "LostLease"; }
            version = job.Version;
        }
        try
        {
            if (acquisitionFailure is not null) throw new TimelineFactProviderException("Unavailable");
            // Context is disposed BEFORE the remote call; never hold a DB transaction over HTTP.
            TimelineFactExtraction? source = null;
            string? claim = null;
            string kind;
            await using (var db = createContext())
            {
                var job = await db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id == jobId, ct);
                kind = job.Kind;
                var entry = await db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == job.EntryId, ct);
                if (TimelineFactEvidence.Fingerprint(entry) != job.SourceFingerprint) throw new TimelineFactProviderException("InvalidResponse");
                if (kind == "Extraction")
                {
                    if (job.Model != provider.ExtractionModel) throw new TimelineFactProviderException("Unavailable");
                    if (job.FactId is not null || !TimelineFactEvidence.ExtractionKey(job)
                        || await db.TimelineFacts.AnyAsync(x => x.EntryId == entry.Id, ct)
                        || await db.TimelineFactProposals.AnyAsync(x => x.EntryId == entry.Id && x.Status != "Superseded", ct)
                        || await db.TimelineFactJobs.AnyAsync(x => x.EntryId == entry.Id && x.Id != job.Id && x.State != "Superseded", ct))
                        throw new TimelineFactProviderException("InvalidResponse");
                    var projectId = await db.Timelines.Where(x => x.Id == entry.TimelineId).Select(x => x.ProjectId).SingleAsync(ct);
                    var admin = await db.Users.AnyAsync(x => x.Id == entry.AuthorId && x.IsActive && x.UserRole.RoleName == "Admin", ct);
                    if (!await db.Users.AnyAsync(x => x.Id == entry.AuthorId && x.IsActive, ct)
                        || !await new ProjectAuthorization(db).CanWriteAsync(projectId, entry.AuthorId, admin, ct))
                        throw new TimelineFactProviderException("Unavailable");
                    var snapshot = await db.ReadExtractionInputAsync(job, entry, ct);
                    source = new(entry, snapshot.Input, snapshot.ExtractionFeedback);
                }
                else if (kind == "Embedding") claim = await EligibleClaimAsync(db, job, ct);
                else throw new TimelineFactProviderException("InvalidResponse");
            }

            // Validate extraction evidence or vector shape before opening the completion context.
            TimelineFactExtractionOutcome? outcome = null;
            float[]? vector = null;
            if (source is not null)
            {
                outcome = await provider.ExtractOutcomeAsync(source, ct);
                ValidateOutcome(outcome, source);
            }
            else if (claim is not null)
            {
                vector = await provider.EmbedAsync(claim, ct);
                ValidateVector(vector);
            }
            ct.ThrowIfCancellationRequested();

            // Reopen fresh state after the call; another worker might now own this job.
            await using var completion = createContext();
            await using var tx = completion.Database.IsRelational()
                ? await completion.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            var leased = await completion.TimelineFactJobs.SingleAsync(x => x.Id == jobId, ct);
            if (!Owns(leased, owner, version)) return "LostLease";
            if (kind == "Extraction")
            {
                var entry = await completion.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == leased.EntryId, ct);
                await completion.ReadExtractionInputAsync(leased, entry, ct);
                if (outcome!.Feedback is not null)
                {
                    // Feedback is a non-completion result, not a draft from the rejected candidate set.
                    await completion.StageExtractionFeedbackForLeaseAsync(leased.Id, owner, version, outcome.Feedback, ct);
                    await completion.SaveChangesAsync(ct);
                }
                else if (outcome.Questions.Count > 0)
                {
                    // Generation-qualified stable keys avoid ambiguity when valid rounds reuse provider keys.
                    var questions = outcome.Questions.Select(x => new TimelineEntryQuestion(
                        TimelineExtractionFeedbackCodec.QuestionKey(leased.Id, x.Key), x.Text)).ToArray();
                    await completion.StageEntryQuestionsForLeaseAsync(leased.Id, owner, version, questions, ct);
                    await completion.SaveChangesAsync(ct);
                }
                else await new TimelineFactService(completion).CompleteGeneratedExtractionAsync(leased, outcome, ct);
            }
            else
            {
                if (kind == "Embedding")
                {
                    // A vector computed for an obsolete claim must not be recorded.
                    var eligible = await EligibleClaimAsync(completion, leased, ct);
                    if (eligible is not null && eligible == claim)
                    {
                        var fact = await completion.TimelineFacts.SingleAsync(x => x.Id == leased.FactId, ct);
                        fact.Embedding = new Vector(vector!);
                        fact.EmbeddingModel = "text-embedding-3-small";
                        fact.EmbeddedAtUtc = Now;
                    }
                    else leased.State = "Skipped";
                }
                if (leased.State != "Skipped") leased.State = "Completed";
                leased.LeaseOwner = null;
                leased.LeaseExpiresAtUtc = null;
                leased.LastErrorCode = null;
                await completion.SaveChangesAsync(ct);
            }
            if (tx is not null) await tx.CommitAsync(ct);
            return leased.State;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var state = await RecordFailureAsync(jobId, owner, version, "Cancelled");
            return state == "LostLease" ? state : "Cancelled";
        }
        catch (DbUpdateConcurrencyException) { return "LostLease"; }
        catch (TimelineFactConflictException)
        { return await RecordFailureAsync(jobId, owner, version, "InvalidResponse"); }
        catch (Exception ex)
        {
            // Do not propagate or log provider exception messages/payloads, including unexpected SDK errors.
            var failure = ex as TimelineFactProviderException;
            var state = await RecordFailureAsync(jobId, owner, version, failure?.Code ?? "Unavailable");
            if (failure?.DiagnosticCode is { } diagnostic) validationDiagnostic?.Invoke(diagnostic);
            return state;
        }
    }

    /// <summary>Checks that the provider outcome has valid questions, feedback, or source-supported candidates.</summary>
    private static void ValidateOutcome(TimelineFactExtractionOutcome outcome, TimelineFactExtraction source)
    {
        if (outcome is null || outcome.Questions is null || outcome.Evidence is null || outcome.Candidates is null
            || outcome.Questions.Count + source.Input!.Answers.Count > 20 || outcome.Questions.Any(x => x is null
                || !TimelineEntryClarificationEvidence.Text(x.Key, 100) || !TimelineEntryClarificationEvidence.Text(x.Text, 2000)
                || !x.Text.TrimEnd().EndsWith('?'))
            || outcome.Questions.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() != outcome.Questions.Count)
            throw new TimelineFactProviderException("InvalidResponse", "InvalidQuestions");
        if (outcome.Feedback is not null)
        {
            try
            {
                TimelineExtractionFeedbackCodec.Validate(outcome.Feedback, new TimelineFactJob
                    {
                        Id = source.Input!.JobId, EntryId = source.EntryId, SourceFingerprint = source.Input.SourceFingerprint,
                        EffectiveInputFingerprint = source.Input.EffectiveFingerprint
                    },
                    source.ToEntry(), source.Input);
                if (outcome.Candidates.Count != 0 || outcome.Evidence.Count != 0
                    || !outcome.Questions.SequenceEqual(outcome.Feedback.Questions.Select(x => new TimelineEntryQuestion(x.Key, x.Text))))
                    throw new TimelineFactConflictException("Feedback cannot carry completion candidates.");
                return;
            }
            catch (TimelineFactConflictException) { throw new TimelineFactProviderException("InvalidResponse", "InvalidEvidence"); }
        }
        if (outcome.Questions.Count > 0 && (outcome.Candidates.Count > 0 || outcome.Evidence.Count > 0))
            throw new TimelineFactProviderException("InvalidResponse", "InvalidQuestions");

        // Entry-only results require literal entry quotes; answered inputs also permit clarification spans.
        var candidates = outcome.Candidates;
        if (source.Input!.Answers.Count == 0) ValidateCandidates(candidates, source);
        else
        {
            if (candidates.Any(x => x is null || x.SourceKind is not ("Entry" or "Clarification")))
                throw new TimelineFactProviderException("InvalidResponse", "CandidateShape");
            ValidateCandidateShape(candidates.Select(x => x with { SourceKind = "Entry" }).ToArray());
        }
        Agents.TimelineFactStructuredResponse.ValidateSource(source);
        try
        {
            var entry = new TimelineEntry { Id = source.EntryId, Title = source.Title, Content = source.Content };
            TimelineExtractionEvidence.Validate(entry, source.Input!, candidates.Select(x => new TimelineFact
                { Claim = x.Claim, EntityKey = x.EntityKey, EntityType = x.EntityType, SourceQuote = x.SourceQuote, SourceKind = x.SourceKind }).ToArray(),
                outcome.Evidence.Select(x => x is null || x.Spans is null ? null! : new TimelineExtractionSupport(x.CandidateIndex,
                    x.PrimarySpanId, x.Spans.Select(s => s is null ? null! : Agents.TimelineFactSourceEvidence.ToStored(s)).ToArray())).ToArray());
        }
        catch (TimelineFactConflictException) { throw new TimelineFactProviderException("InvalidResponse", "InvalidEvidence"); }
    }

    /// <summary>Checks whether the given owner and version still hold a live running lease.</summary>
    private bool Owns(TimelineFactJob job, string owner, Guid version) => job.State == "Running"
        && job.LeaseOwner == owner && job.Version == version && job.LeaseExpiresAtUtc > Now;

    /// <summary>Releases an owned lease and records a terminal failure or a retry with bounded backoff.</summary>
    private async Task<string> RecordFailureAsync(Guid id, string owner, Guid version, string code)
    {
        // Do not reuse the caller's cancelled token when releasing a lease.
        await using var db = createContext();
        var job = await db.TimelineFactJobs.SingleAsync(x => x.Id == id);
        if (!Owns(job, owner, version)) return "LostLease";
        job.State = job.Attempts >= 8 && code != "Cancelled" ? "Failed" : "Retry";
        job.LastErrorCode = code;
        job.LeaseOwner = null;
        job.LeaseExpiresAtUtc = null;
        job.NextAttemptAtUtc = Now.AddSeconds(Math.Min(3600, 5 * Math.Pow(2, Math.Min(job.Attempts, 10))));
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return "LostLease"; }
        return job.State;
    }

    /// <summary>Returns a claim only if the job still identifies a valid, effective fact with the expected source.</summary>
    private static async Task<string?> EligibleClaimAsync(ProjectTimelineDbContext db, TimelineFactJob job, CancellationToken ct)
    {
        var fact = await db.TimelineFacts.SingleOrDefaultAsync(x => x.Id == job.FactId && x.EntryId == job.EntryId && x.Valid, ct);
        if (fact is null || fact.SourceFingerprint != job.SourceFingerprint) return null;
        var entry = await db.TimelineEntries.AsNoTracking().SingleAsync(x => x.Id == fact.EntryId, ct);
        if (!await TimelineFactEvidence.Effective(db, entry.TimelineId).AnyAsync(x => x.Id == fact.Id, ct)) return null;
        return fact.Claim;
    }

    /// <summary>Requires a 1,536-component finite vector with at least one nonzero value.</summary>
    public static void ValidateVector(float[] vector)
    {
        if (vector is null || vector.Length != 1536 || vector.Any(x => !float.IsFinite(x)) || !vector.Any(x => x != 0))
            throw new TimelineFactProviderException("InvalidResponse");
    }

    /// <summary>Validates candidate shape and requires each quote to appear literally in the entry text.</summary>
    internal static void ValidateCandidates(IReadOnlyList<TimelineFactCandidate> candidates, TimelineFactExtraction source)
    {
        ValidateCandidateShape(candidates);
        if (candidates.Any(x => !(source.Title.Contains(x.SourceQuote, StringComparison.Ordinal)
            || source.Content.Contains(x.SourceQuote, StringComparison.Ordinal))))
            throw new TimelineFactProviderException("InvalidResponse", "UnsupportedQuote");
    }

    /// <summary>Checks entry-shaped candidate counts, field bounds and uniqueness without validating actual quote support.</summary>
    internal static void ValidateCandidateShape(IReadOnlyList<TimelineFactCandidate> candidates)
    {
        // Keep the same nonblank rule across fields while allowing each its own length bound.
        static bool Text(string? text, int max) => !string.IsNullOrWhiteSpace(text) && text.Length <= max;

        if (candidates is null) throw new TimelineFactProviderException("InvalidResponse", "CandidateShape");
        if (candidates.Count > 200) throw new TimelineFactProviderException("InvalidResponse", "CandidateLimit");
        if (candidates.Any(x => x is null || !Text(x.Claim, 4000) || !Text(x.EntityKey, 300)
            || !Text(x.EntityType, 100) || !Text(x.SourceQuote, 20000) || x.SourceKind != "Entry"))
            throw new TimelineFactProviderException("InvalidResponse", "CandidateShape");
        if (candidates.Distinct().Count() != candidates.Count)
            throw new TimelineFactProviderException("InvalidResponse", "DuplicateCandidate");
    }
}
