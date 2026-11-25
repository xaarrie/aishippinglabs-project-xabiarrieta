using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Identifies an existing timeline that can be selected as the primary timeline.</summary>
/// <param name="Id">The timeline ID to submit when selecting a candidate.</param>
/// <param name="Code">The timeline code within the project.</param>
/// <param name="Name">The timeline display name.</param>
public sealed record ProjectTimelineCandidate(Guid Id, string Code, string Name);

/// <summary>Reports an unsuccessful primary timeline resolution.</summary>
public sealed class ProjectTimelineResolutionException(string error, IReadOnlyList<ProjectTimelineCandidate>? candidates = null)
    : InvalidOperationException(error)
{
    /// <summary>The machine-readable reason resolution failed.</summary>
    public string Error { get; } = error;

    /// <summary>The available timelines when the caller needs to select one; otherwise null.</summary>
    public IReadOnlyList<ProjectTimelineCandidate>? Candidates { get; } = candidates;
}

/// <summary>
/// Resolves only the canonical timeline; never deletes or merges legacy data. Use a clean scoped
/// context and dispose it after a failed write. Identity and project rights come from persisted data.
/// </summary>
public sealed class ProjectTimelineProvisioning(ProjectTimelineDbContext db)
{
    /// <summary>
    /// A bounded set of process-local gates, including for InMemory callers. Serializable transactions protect
    /// competing server processes; a serialization or uniqueness conflict asks the client to resolve again.
    /// </summary>
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    /// <summary>Adds the default MAIN timeline to a project's in-memory entity graph without saving it.</summary>
    internal static Timeline AddDefaultTimeline(Project project)
    {
        var timeline = new Timeline { Project = project, ProjectId = project.Id, Code = "MAIN", Name = "Timeline" };
        project.Timelines.Add(timeline);
        return timeline;
    }

    /// <summary>Returns the current primary timeline or establishes one when the actor has write access.</summary>
    /// <remarks>When no primary is set and several timelines exist, the caller must select a candidate.</remarks>
    public async Task<Timeline> ResolveAsync(Guid projectId, Guid actorId, Guid? timelineId = null, CancellationToken ct = default)
    {
        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Resolution requires a clean context.");

        var gate = Gates[(int)((uint)projectId.GetHashCode() % (uint)Gates.Length)];
        await gate.WaitAsync(ct);
        try
        {
            await using var tx = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
                : null;
            var actor = await db.Users.AsNoTracking().Include(x => x.UserRole)
                .SingleOrDefaultAsync(x => x.Id == actorId && x.IsActive, ct);
            if (actor is null)
                throw new ProjectTimelineResolutionException("authentication_required");

            var authorization = new ProjectAuthorization(db);
            var admin = actor.UserRole.RoleName == "Admin";
            if (!await authorization.CanReadAsync(projectId, actorId, admin, ct))
                throw new ProjectTimelineResolutionException("project_access_denied");

            var project = await db.Projects.SingleOrDefaultAsync(x => x.Id == projectId, ct)
                ?? throw new KeyNotFoundException("Project not found.");
            await db.Entry(project).ReloadAsync(ct); // A repeated call must not reuse a stale tracked primary.

            var timelines = await db.Timelines.AsNoTracking().Where(x => x.ProjectId == projectId).ToListAsync(ct);
            var selected = timelineId.HasValue ? timelines.SingleOrDefault(x => x.Id == timelineId.Value) : null;
            if (timelineId.HasValue && selected is null)
                throw new ProjectTimelineResolutionException("invalid_timeline_selection");

            var current = timelines.SingleOrDefault(x => x.Id == project.PrimaryTimelineId);
            if (current is not null)
            {
                if (selected is not null && selected.Id != current.Id)
                    throw new ProjectTimelineResolutionException("timeline_already_resolved");
                return current;
            }

            // A caller who can read may reuse the existing primary; assigning one requires write access.
            if (!await authorization.CanWriteAsync(projectId, actorId, admin, ct))
                throw new ProjectTimelineResolutionException("project_write_required");
            if (selected is null && timelines.Count > 1)
                throw new ProjectTimelineResolutionException("timeline_selection_required",
                    timelines.OrderBy(x => x.Code)
                        .ThenBy(x => x.Id)
                        .Select(x => new ProjectTimelineCandidate(x.Id, x.Code, x.Name))
                        .ToArray());

            selected ??= timelines.SingleOrDefault();
            if (selected is null)
            {
                selected = AddDefaultTimeline(project);
                db.Timelines.Add(selected);
                await db.SaveChangesAsync(ct);
            }

            project.PrimaryTimelineId = selected.Id;
            await db.SaveChangesAsync(ct);
            if (tx is not null)
                await tx.CommitAsync(ct);
            return selected;
        }
        catch (Exception ex) when (IsConcurrencyConflict(ex))
        {
            throw new ProjectTimelineResolutionException("timeline_resolution_conflict");
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Identifies EF and PostgreSQL failures reported as timeline resolution conflicts.</summary>
    private static bool IsConcurrencyConflict(Exception ex) => ex is DbUpdateConcurrencyException
        || (ex as PostgresException ?? ex.InnerException as PostgresException) is
            { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.UniqueViolation };
}
