using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.FactsInitializer;

/// <summary>Controls the legacy initializer's authorization, write mode, and page size.</summary>
/// <param name="ActorId">The active user whose write permissions govern each entry.</param>
/// <param name="Apply">Whether to persist pending extraction evidence rather than only report eligibility.</param>
/// <param name="PageSize">The maximum number of timelines or entries fetched in one page.</param>
public sealed record InitializerOptions(Guid ActorId, bool Apply = false, int PageSize = 50);

/// <summary>The public result of inspecting or processing one entry.</summary>
/// <param name="EntryId">The entry inspected or processed.</param>
/// <param name="Outcome">Saved means durable, nonempty Generated evidence; Empty means verified Generated evidence with no additions. Neither activates facts; activation requires explicit reconciliation and acceptance elsewhere.</param>
/// <param name="DiagnosticCode">An optional validation code, not source text or an exception payload.</param>
public sealed record EntryResult(Guid EntryId, string Outcome, string? DiagnosticCode = null);

/// <summary>Explicit legacy initialization only. Never resumes existing work or drains a queue.</summary>
/// <param name="createContext">Creates a context for each database scope.</param>
/// <param name="createProvider">Creates the extraction provider lazily for eligible apply work.</param>
public sealed class FactInitializer(Func<ProjectTimelineDbContext> createContext, Func<ITimelineFactProvider> createProvider)
{
    /// <summary>Pages through legacy timelines and reports an outcome for each selected entry.</summary>
    public async Task RunAsync(InitializerOptions options, Action<EntryResult> report, CancellationToken ct = default)
    {
        if (options.ActorId == Guid.Empty || options.PageSize is < 1 or > 100)
            throw new ArgumentException("Invalid initializer options.");

        // Reject missing or inactive actors before querying timelines.
        await using (var db = createContext())
            await AdministratorAsync(db, options.ActorId, ct);

        // Fixed UUID upper bound, keyset pagination; no unbounded ID list or global queue query.
        Guid through;
        await using (var db = createContext())
            through = await db.Timelines
                .OrderByDescending(x => x.Id)
                .Select(x => x.Id)
                .FirstOrDefaultAsync(ct);

        Guid? after = null;
        ITimelineFactProvider? provider = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            List<Guid> timelines;
            await using (var db = createContext())
            {
                var query = db.Timelines.AsNoTracking().Where(x => x.Id.CompareTo(through) <= 0);
                if (after is Guid cursor)
                    query = query.Where(x => x.Id.CompareTo(cursor) > 0);

                timelines = await query.OrderBy(x => x.Id).Select(x => x.Id).Take(options.PageSize).ToListAsync(ct);
            }

            if (timelines.Count == 0)
                return;

            foreach (var timelineId in timelines)
            {
                // Freeze the upper entry number for this timeline so the scan remains bounded.
                int upper;
                await using (var db = createContext())
                    upper = await db.TimelineEntries
                        .Where(x => x.TimelineId == timelineId)
                        .Select(x => (int?)x.EntryNumber)
                        .MaxAsync(ct) ?? 0;

                int? last = null;
                while (true)
                {
                    List<TimelineEntry> entries;
                    await using (var db = createContext())
                    {
                        var query = db.TimelineEntries.AsNoTracking().Where(x => x.TimelineId == timelineId
                            && x.EntryNumber <= upper
                            && !db.TimelineFacts.Any(f => f.EntryId == x.Id));
                        if (last is int number)
                            query = query.Where(x => x.EntryNumber > number);

                        entries = await query.OrderBy(x => x.EntryNumber).Take(options.PageSize).ToListAsync(ct);
                    }

                    if (entries.Count == 0)
                        break;

                    foreach (var entry in entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        string outcome;
                        string? diagnostic = null;
                        try
                        {
                            // Share one provider for the run, without constructing it on the dry-run path.
                            outcome = await ProcessEntryAsync(
                                entry,
                                options,
                                () => provider ??= createProvider(),
                                code => diagnostic = code,
                                ct);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            outcome = "AccessDenied";
                        }
                        catch (Exception ex) when (ex is TimelineFactConflictException or DbUpdateConcurrencyException)
                        {
                            outcome = "Stale";
                        }
                        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" or "40001" or "40P01" })
                        {
                            outcome = "Stale";
                        }
                        catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01")
                        {
                            outcome = "Stale";
                        }
                        catch (Exception)
                        {
                            // Never expose provider or database payloads or entry text.
                            outcome = "Failed";
                        }

                        report(new(entry.Id, outcome, diagnostic));
                    }

                    last = entries[^1].EntryNumber;
                }
            }

            after = timelines[^1];
        }
    }

    /// <summary>Checks eligibility, reserves new extraction work in apply mode, and verifies the resulting evidence.</summary>
    private async Task<string> ProcessEntryAsync(
        TimelineEntry selected,
        InitializerOptions options,
        Func<ITimelineFactProvider> provider,
        Action<string> diagnostic,
        CancellationToken ct)
    {
        Guid jobId;
        await using (var db = createContext())
        {
            // Keep the relational eligibility check and reservation in the same transaction.
            await using var tx = options.Apply && db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
                : null;
            var check = await CheckAsync(db, selected, options.ActorId, null, ct);
            if (check.Outcome is not null)
                return check.Outcome;
            if (!options.Apply)
                return "WouldSave";

            var job = TimelineFactProcessing.NewExtractionJob(check.Entry!);
            db.TimelineFactJobs.Add(job);
            await db.SaveChangesAsync(ct);
            if (tx is not null)
                await tx.CommitAsync(ct);

            jobId = job.Id;
        }

        // Recheck after reservation, before even constructing a paid provider.
        await using (var db = createContext())
        {
            var check = await CheckAsync(db, selected, options.ActorId, jobId, ct);
            if (check.Outcome is not null)
                return check.Outcome;
        }

        string? blocked = null;
        var guarded = new CheckedProvider(provider(), async token =>
        {
            await using var db = createContext();
            blocked = (await CheckAsync(db, selected, options.ActorId, jobId, token)).Outcome;
            if (blocked is not null)
                throw new TimelineFactProviderException("Unavailable");
        });

        // Use the shared processor for just the reserved job, not the global queue.
        var state = await new TimelineFactProcessing(createContext, guarded, validationDiagnostic: diagnostic)
            .ProcessAsync(jobId, $"initializer:{jobId:N}", ct);
        ct.ThrowIfCancellationRequested();
        if (blocked is not null)
            return blocked;
        if (state == "AwaitingClarification")
            return state;

        // Distinguish a changed entry or lease from an extraction failure.
        if (state != "Completed")
        {
            await using var db = createContext();
            var changed = await CheckAsync(db, selected, options.ActorId, jobId, ct);
            return changed.Outcome ?? (state is "LostLease" or "NotDue" ? "Stale" : "ExtractionFailed");
        }

        await using var completed = createContext();
        return await GeneratedExtractionOutcome.ReadAsync(completed, selected, jobId, ct);
    }

    /// <summary>Rechecks write access, the source snapshot, and competing work; a null outcome means eligible.</summary>
    private static async Task<(TimelineEntry? Entry, bool Administrator, string? Outcome)> CheckAsync(
        ProjectTimelineDbContext db,
        TimelineEntry selected,
        Guid actorId,
        Guid? ownJob,
        CancellationToken ct)
    {
        var administrator = await AdministratorAsync(db, actorId, ct);
        var entry = await db.TimelineEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == selected.Id, ct);
        if (entry is null || TimelineFactEvidence.Fingerprint(entry) != TimelineFactEvidence.Fingerprint(selected))
            return (entry, administrator, "Stale");

        var projectId = await db.Timelines.Where(x => x.Id == entry.TimelineId).Select(x => x.ProjectId).SingleAsync(ct);
        if (!await new ProjectAuthorization(db).CanWriteAsync(projectId, actorId, administrator, ct))
            throw new UnauthorizedAccessException();

        // ANY physical row disqualifies, including invalid facts. Do not use EffectiveAsync here.
        if (await db.TimelineFacts.AnyAsync(x => x.EntryId == entry.Id, ct))
            return (entry, administrator, "Stale");

        var proposals = db.TimelineFactProposals.AsNoTracking().Where(x => x.EntryId == entry.Id);
        if (await proposals.AnyAsync(ct))
        {
            if (ownJob.HasValue)
                return (entry, administrator, "Stale");

            // Inspect only a bounded pending proposal for reporting; never answer or accept existing evidence.
            var questionsJson = await proposals
                .Where(x => x.Status == "Pending")
                .OrderBy(x => x.Id)
                .Select(x => x.QuestionsJson)
                .FirstOrDefaultAsync(ct);
            if (questionsJson is not null && JsonSerializer.Deserialize<TimelineFactQuestion[]>(questionsJson)
                is { } questions && questions.Any(x => x is null || string.IsNullOrWhiteSpace(x.Answer)))
                return (entry, administrator, "Questions");
            return (entry, administrator, "ExistingWork");
        }

        // Ignore only the reservation made by this invocation.
        var jobs = db.TimelineFactJobs.Where(x => x.EntryId == entry.Id);
        if (ownJob is Guid ownId)
            jobs = jobs.Where(x => x.Id != ownId);
        if (await jobs.AnyAsync(ct))
            return (entry, administrator, ownJob.HasValue ? "Stale" : "ExistingWork");

        return (entry, administrator, null);
    }

    /// <summary>Wraps extraction with eligibility checks and disallows embedding.</summary>
    /// <param name="inner">The provider that performs extraction.</param>
    /// <param name="check">Revalidates the actor and source around each extraction call.</param>
    private sealed class CheckedProvider(ITimelineFactProvider inner, Func<CancellationToken, Task> check) : ITimelineFactProvider
    {
        /// <summary>The extraction model reported by the wrapped provider.</summary>
        public string ExtractionModel => inner.ExtractionModel;

        /// <summary>Extracts candidates only while the entry passes the surrounding eligibility checks.</summary>
        public async Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            await check(ct);
            var result = await inner.ExtractAsync(source, ct);
            await check(ct); // Recheck the invoking actor and eligibility after HTTP, before candidate completion.
            return result;
        }

        /// <summary>Applies the same checks to extraction that can also request clarification.</summary>
        public async Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            await check(ct);
            var result = await inner.ExtractOutcomeAsync(source, ct);
            await check(ct);
            return result;
        }

        /// <summary>Rejects embedding because initializer work produces only pending evidence.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new InvalidOperationException("Initializer never embeds.");
    }

    /// <summary>Requires an active actor and returns whether the actor currently has the admin role.</summary>
    private static async Task<bool> AdministratorAsync(ProjectTimelineDbContext db, Guid actorId, CancellationToken ct)
    {
        var actor = await db.Users.AsNoTracking()
            .Where(x => x.Id == actorId && x.IsActive)
            .Select(x => new { Administrator = x.UserRole != null && x.UserRole.RoleName == "Admin" })
            .SingleOrDefaultAsync(ct);
        if (actor is null)
            throw new UnauthorizedAccessException();

        return actor.Administrator;
    }
}

/// <summary>Shared reporting only: never creates, accepts, resumes, or rewrites evidence.</summary>
internal static class GeneratedExtractionOutcome
{
    /// <summary>Verifies completed extraction evidence and classifies it as Saved, Empty, or Stale.</summary>
    public static async Task<string> ReadAsync(ProjectTimelineDbContext db, TimelineEntry selected, Guid jobId, CancellationToken ct)
    {
        // Read the related rows in one serializable view on relational stores.
        await using var tx = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
            : null;
        var job = await db.TimelineFactJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == jobId, ct);
        var source = await db.TimelineEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == selected.Id, ct);
        var fingerprint = TimelineFactEvidence.Fingerprint(selected);

        // Require the completed job to still match the selected source and not compete with other work.
        if (source is null || TimelineFactEvidence.Fingerprint(source) != fingerprint
            || job is null || job.EntryId != source.Id || job.Kind != "Extraction" || job.State != "Completed"
            || !TimelineFactEvidence.ExtractionKey(job) || job.FactId is not null
            || job.SourceFingerprint != fingerprint || job.ExtractionRevision is null || job.ExtractionResultHash is null
            || job.LeaseOwner is not null || job.LeaseExpiresAtUtc is not null
            || await db.TimelineFactJobs.AnyAsync(x => x.EntryId == source.Id && x.Kind == "Extraction"
                && x.Id != jobId && x.State != "Superseded", ct)
            || await db.TimelineFactProposals.AnyAsync(x => x.EntryId == source.Id && x.Status == "Accepted", ct))
            return "Stale";

        var proposal = await db.TimelineFactProposals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == jobId, ct);
        if (proposal is null || proposal.Status != "Generated" || proposal.EntryId != source.Id
            || proposal.SourceFingerprint != fingerprint || proposal.ExpectedRevision != job.ExtractionRevision + 1
            || proposal.QuestionsJson != "[]" || proposal.ClarificationEvidence != ""
            || await db.TimelineFactInvalidations.AnyAsync(x => x.ProposalId == jobId, ct))
            return "Stale";

        // Reuse the extraction ledger reader: its immutable input, answer and support checks
        // remain authoritative even though completion now persists one physical Draft per addition.
        var (_, additions) = await db.ReadReconciliationEvidenceAsync(source, jobId, ct);

        // Fetch one past the allowed maximum so excess rows can be detected without an unbounded read.
        var drafts = await db.TimelineFacts.AsNoTracking().Where(x => x.EntryId == source.Id).Take(201).ToListAsync(ct);
        if (drafts.Count != additions.Count || drafts.Count > 200 || (drafts.Count != 0 && source.Status == "Accepted")
            || await db.TimelineFactJobs.AnyAsync(x => x.EntryId == source.Id && x.Kind == "Embedding", ct))
            return "Stale";

        // Each stored draft must still match its ledger addition and remain unembedded.
        var byId = additions.ToDictionary(x => x.Id);
        if (drafts.Any(f => !byId.TryGetValue(f.Id, out var a) || f.AdditionId != f.Id || f.CreationReviewId != jobId
            || f.ExtractionJobId is not null || f.CandidateKey is not null || f.Status != "Draft" || !f.Valid
            || f.InvalidatedAtUtc is not null || f.InvalidationReviewId is not null || f.InvalidatedByFactId is not null
            || f.InvalidationClarificationRevisionId is not null || f.Embedding is not null || f.EmbeddedAtUtc is not null
            || f.EmbeddingModel != "text-embedding-3-small" || f.SourceFingerprint != fingerprint
            || f.ClarificationEvidence != proposal.ClarificationEvidence || f.Claim != a.Claim || f.EntityKey != a.EntityKey
            || f.EntityType != a.EntityType || f.SourceQuote != a.SourceQuote || f.SourceKind != a.SourceKind))
            return "Stale";

        if (tx is not null)
            await tx.CommitAsync(ct);

        return additions.Count == 0 ? "Empty" : "Saved";
    }
}
