using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Stores timeline merge reviews and checks access against the owning project.</summary>
public sealed class MergeReviewService(ProjectTimelineDbContext db, ProjectAuthorization authorization) : IMergeReviewService
{
    /// <summary>The allowed status values; callers may supply them in any casing.</summary>
    private static readonly string[] AllowedStatuses = ["Open", "Approved", "Rejected", "Closed"];

    /// <inheritdoc />
    public async Task<MergeReviewDto> CreateAsync(MergeReviewRequest request, Guid authorId, bool administrator, CancellationToken ct)
    {
        var projectId = await db.Timelines
            .Where(x => x.Id == request.TimelineId)
            .Select(x => x.ProjectId)
            .SingleOrDefaultAsync(ct);
        if (projectId == Guid.Empty || !await authorization.CanWriteAsync(projectId, authorId, administrator, ct))
            throw new UnauthorizedAccessException();
        if (string.IsNullOrWhiteSpace(request.Summary) || request.Summary.Trim().Length > 4000)
            throw new ArgumentException("A merge review summary is required and must be at most 4000 characters.");

        var entity = new MergeRequest { TimelineId = request.TimelineId, AuthorId = authorId, Summary = request.Summary.Trim() };
        db.MergeRequests.Add(entity);
        await db.SaveChangesAsync(ct);
        return ToDto(entity);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MergeReviewDto>> ListAsync(Guid timelineId, Guid userId, bool administrator, CancellationToken ct)
    {
        var projectId = await db.Timelines
            .Where(x => x.Id == timelineId)
            .Select(x => x.ProjectId)
            .SingleOrDefaultAsync(ct);
        if (projectId == Guid.Empty || !await authorization.CanReadAsync(projectId, userId, administrator, ct))
            throw new UnauthorizedAccessException();

        // Project directly to response values; listing does not need tracked entities.
        return await db.MergeRequests.AsNoTracking()
            .Where(x => x.TimelineId == timelineId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .Select(x => new MergeReviewDto(x.Id, x.TimelineId, x.AuthorId, x.Summary, x.Status, x.CreatedAtUtc, x.UpdatedAtUtc))
            .ToListAsync(ct);
    }

    /// <inheritdoc />
    public async Task<MergeReviewDto?> UpdateStatusAsync(Guid id, string status, Guid userId, bool administrator, CancellationToken ct)
    {
        if (!AllowedStatuses.Contains(status, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Merge review status is invalid.");

        // Load the timeline to check write access against the project's ID.
        var entity = await db.MergeRequests.Include(x => x.Timeline).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null)
            return null;
        if (!await authorization.CanWriteAsync(entity.Timeline.ProjectId, userId, administrator, ct))
            throw new UnauthorizedAccessException();

        entity.Status = status;
        await db.SaveChangesAsync(ct);
        return ToDto(entity);
    }

    /// <summary>Maps a persisted merge request to the business-layer response.</summary>
    private static MergeReviewDto ToDto(MergeRequest x) =>
        new(x.Id, x.TimelineId, x.AuthorId, x.Summary, x.Status, x.CreatedAtUtc, x.UpdatedAtUtc);
}
