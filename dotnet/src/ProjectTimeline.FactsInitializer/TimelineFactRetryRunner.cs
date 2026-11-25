using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.FactsInitializer;

/// <summary>Limits retry recovery to a single explicitly selected timeline.</summary>
/// <param name="ActorId">The active user whose project write access is required.</param>
/// <param name="TimelineId">The timeline whose existing retry jobs are eligible for inspection.</param>
/// <param name="Apply">Whether to attempt eligible retries rather than only report them.</param>
/// <param name="PageSize">The maximum number of entries fetched in one page.</param>
public sealed record TimelineFactRetryOptions(Guid ActorId, Guid TimelineId, bool Apply = false, int PageSize = 50);

/// <summary>Opt-in recovery of existing due extraction retries, never a queue drain or job reset.</summary>
/// <param name="createContext">Creates a context for each database scope.</param>
/// <param name="createProvider">Creates the extraction provider lazily for apply mode.</param>
/// <param name="extractionModel">The model the retry and the provider must be compatible with.</param>
public sealed class TimelineFactRetryRunner(
    Func<ProjectTimelineDbContext> createContext,
    Func<ITimelineFactProvider> createProvider,
    string extractionModel)
{
    /// <summary>Scans a bounded range of timeline entries and reports the retry outcome for each.</summary>
    public async Task RunAsync(TimelineFactRetryOptions options, Action<EntryResult> report, CancellationToken ct = default)
    {
        if (options.ActorId == Guid.Empty || options.TimelineId == Guid.Empty || options.PageSize is < 1 or > 100
            || string.IsNullOrWhiteSpace(extractionModel))
            throw new ArgumentException("Invalid retry options.");

        int upper;
        await using (var db = createContext())
        {
            // Check write access before scanning and fix the upper entry number for this run.
            await AuthorizeAsync(db, options, ct);
            upper = await db.TimelineEntries
                .Where(x => x.TimelineId == options.TimelineId)
                .Select(x => (int?)x.EntryNumber)
                .MaxAsync(ct) ?? 0;
        }

        int? after = null;
        ITimelineFactProvider? provider = null;
        while (true)
        {
            List<TimelineEntry> entries;
            await using (var db = createContext())
            {
                var query = db.TimelineEntries.AsNoTracking()
                    .Where(x => x.TimelineId == options.TimelineId && x.EntryNumber <= upper);
                if (after is int cursor)
                    query = query.Where(x => x.EntryNumber > cursor);

                entries = await query.OrderBy(x => x.EntryNumber).Take(options.PageSize).ToListAsync(ct);
            }

            if (entries.Count == 0)
                return;

            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                string outcome;
                string? diagnostic = null;
                try
                {
                    // Share a provider across eligible retries without creating it for dry runs.
                    outcome = await RetryAsync(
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
                    // Report a fixed code, not source text or an exception payload.
                    outcome = "Failed";
                }

                report(new(entry.Id, outcome, diagnostic));
            }

            after = entries[^1].EntryNumber;
        }
    }

    /// <summary>Attempts only a uniquely selected, eligible retry and verifies evidence produced by this invocation.</summary>
    private async Task<string> RetryAsync(
        TimelineEntry selected,
        TimelineFactRetryOptions options,
        Func<ITimelineFactProvider> provider,
        Action<string> diagnostic,
        CancellationToken ct)
    {
        TimelineFactJob job;
        await using (var db = createContext())
        {
            // Two rows are enough to detect competing jobs without loading every match.
            var jobs = await db.TimelineFactJobs.AsNoTracking()
                .Where(x => x.EntryId == selected.Id && x.Kind == "Extraction" && x.State != "Superseded")
                .Take(2)
                .ToListAsync(ct);
            if (jobs.Count != 1)
                return "ExistingWork";

            job = jobs[0];
        }

        var owner = $"retry:{Guid.NewGuid():N}";
        var check = await CheckAsync(selected, job, options, "Retry", owner, ct);
        if (check is not null)
            return check;
        if (!options.Apply)
            return "WouldRetry";

        var actual = provider();
        if (actual.ExtractionModel != extractionModel)
            return "IncompatibleModel";

        // Recheck before handing off to the processor, which claims the existing job and preserves attempt history.
        check = await CheckAsync(selected, job, options, "Retry", owner, ct);
        if (check is not null)
            return check;

        string? blocked = null;
        var invoked = false;
        var guarded = new GuardedProvider(actual, async token =>
        {
            // Runs AFTER lease acquisition and immediately BEFORE the only paid operation.
            try
            {
                blocked = await CheckAsync(selected, job, options, "Running", owner, token);
            }
            catch (UnauthorizedAccessException)
            {
                blocked = "AccessDenied";
            }

            if (blocked is not null)
                throw new TimelineFactProviderException("Unavailable");

            invoked = true;
        });

        // Supply contexts that verify the original snapshot when the shared processor claims a lease.
        ProjectTimelineDbContext ProcessingContext()
        {
            var db = createContext();
            db.SavingChanges += (_, _) =>
            {
                var claim = db.ChangeTracker.Entries<TimelineFactJob>().SingleOrDefault(x => x.Entity.Id == job.Id
                    && x.Entity.State == "Running" && x.Entity.LeaseOwner == owner);
                // The shared processor also supports Pending/expired Running work. This mode must not:
                // bind its first lease write to the exact Retry snapshot selected by this invocation.
                if (claim is not null && (claim.Property(x => x.State).OriginalValue != "Retry"
                    || claim.Property(x => x.Version).OriginalValue != job.Version))
                    throw new DbUpdateConcurrencyException("Retry selection changed.");
            };
            return db;
        }

        var state = await new TimelineFactProcessing(ProcessingContext, guarded, validationDiagnostic: diagnostic)
            .ProcessAsync(job.Id, owner, ct);
        ct.ThrowIfCancellationRequested();
        if (blocked is not null)
            return blocked;
        if (state == "AwaitingClarification")
            return invoked ? state : "Stale";
        if (state != "Completed")
            return state is "NotDue" or "LostLease" ? "Stale" : "ExtractionFailed";

        // Another invocation's completion is never reported as our save.
        if (!invoked)
            return "Stale";

        await using var completed = createContext();
        var stored = await completed.TimelineFactJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == job.Id, ct);
        if (stored is null || stored.State != "Completed" || stored.Attempts != job.Attempts + 1
            || stored.SourceFingerprint != job.SourceFingerprint || stored.LeaseOwner is not null
            || stored.LeaseExpiresAtUtc is not null)
            return "Stale";

        // Saved reports only current pending candidate evidence from this invocation, never effective facts.
        return await GeneratedExtractionOutcome.ReadAsync(completed, selected, job.Id, ct);
    }

    /// <summary>Returns a blocking code unless the source, actor, and job still match the requested retry stage.</summary>
    private async Task<string?> CheckAsync(
        TimelineEntry selected,
        TimelineFactJob original,
        TimelineFactRetryOptions options,
        string stage,
        string owner,
        CancellationToken ct)
    {
        await using var db = createContext();
        await AuthorizeAsync(db, options, ct);
        var entry = await db.TimelineEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == selected.Id, ct);
        if (entry is null || entry.TimelineId != options.TimelineId
            || TimelineFactEvidence.Fingerprint(entry) != TimelineFactEvidence.Fingerprint(selected)
            || TimelineFactEvidence.Fingerprint(entry) != original.SourceFingerprint)
            return "Stale";

        if (await db.TimelineFacts.AnyAsync(x => x.EntryId == entry.Id, ct)
            || await db.TimelineFactProposals.AnyAsync(x => x.EntryId == entry.Id && x.Status != "Superseded", ct)
            || await db.TimelineFactJobs.AnyAsync(x => x.EntryId == entry.Id && x.Id != original.Id && x.State != "Superseded", ct))
            return "ExistingWork";

        var job = await db.TimelineFactJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == original.Id, ct);
        if (job is null || job.EntryId != entry.Id || job.Kind != "Extraction" || job.FactId is not null
            || !TimelineFactEvidence.ExtractionKey(job) || job.SourceFingerprint != original.SourceFingerprint)
            return "Stale";
        if (job.Model != "unassigned" && job.Model != extractionModel)
            return "IncompatibleModel";
        if (job.State != stage)
            return stage == "Retry" ? "ExistingWork" : "Stale";

        // Before acquisition, verify the selected version is due; after acquisition, verify this attempt's lease.
        var now = DateTime.UtcNow;
        if (stage == "Retry")
        {
            if (job.Version != original.Version)
                return "Stale";
            if (job.NextAttemptAtUtc > now)
                return "NotDue";
            if (job.LeaseExpiresAtUtc > now)
                return "ActiveLease";
        }
        else
        {
            if (job.Attempts != original.Attempts + 1)
                return "Stale";
            if (stage == "Running" && (job.LeaseOwner != owner || !(job.LeaseExpiresAtUtc > now)))
                return "Stale";
        }

        return null;
    }

    /// <summary>Requires an active actor who can write to the project containing the selected timeline.</summary>
    private static async Task<(Guid ProjectId, bool Administrator)> AuthorizeAsync(
        ProjectTimelineDbContext db,
        TimelineFactRetryOptions options,
        CancellationToken ct)
    {
        var actor = await db.Users.AsNoTracking()
            .Where(x => x.Id == options.ActorId && x.IsActive)
            .Select(x => new { Administrator = x.UserRole != null && x.UserRole.RoleName == "Admin" })
            .SingleOrDefaultAsync(ct);
        if (actor is null)
            throw new UnauthorizedAccessException();

        var projectId = await db.Timelines
            .Where(x => x.Id == options.TimelineId)
            .Select(x => (Guid?)x.ProjectId)
            .SingleOrDefaultAsync(ct);
        if (projectId is null || !await new ProjectAuthorization(db).CanWriteAsync(projectId.Value, options.ActorId, actor.Administrator, ct))
            throw new UnauthorizedAccessException();
        return (projectId.Value, actor.Administrator);
    }

    /// <summary>Wraps extraction with retry eligibility checks and disallows embedding.</summary>
    /// <param name="inner">The provider that performs extraction.</param>
    /// <param name="check">Checks ownership of the running retry and continued eligibility.</param>
    private sealed class GuardedProvider(ITimelineFactProvider inner, Func<CancellationToken, Task> check) : ITimelineFactProvider
    {
        /// <summary>The extraction model reported by the wrapped provider.</summary>
        public string ExtractionModel => inner.ExtractionModel;

        /// <summary>Extracts candidates only while the retry passes the surrounding eligibility checks.</summary>
        public async Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            await check(ct);
            var result = await inner.ExtractAsync(source, ct);
            await check(ct); // Also recheck the invoking actor and eligibility before candidate persistence.
            return result;
        }

        /// <summary>Applies the same retry checks to extraction that can also request clarification.</summary>
        public async Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            await check(ct);
            var result = await inner.ExtractOutcomeAsync(source, ct);
            await check(ct);
            return result;
        }

        /// <summary>Rejects embedding because retry mode never enriches an existing fact.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new InvalidOperationException("Retry never embeds.");
    }
}
