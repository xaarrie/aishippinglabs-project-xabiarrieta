using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Supplies an optional explicit timeline when resolving the project's primary timeline.</summary>
/// <param name="TimelineId">The selected timeline ID, or null to resolve without an explicit selection.</param>
public sealed record ResolveProjectTimelineRequest(Guid? TimelineId);

/// <summary>Identifies the timeline resolved for a project.</summary>
/// <param name="ProjectId">The project whose primary timeline was resolved.</param>
/// <param name="TimelineId">The resolved timeline ID.</param>
public sealed record ResolvedProjectTimeline(Guid ProjectId, Guid TimelineId);

/// <summary>Registers project timeline resolution and the project settings update route.</summary>
public static class ProjectTimelineEndpoints
{
    /// <summary>
    /// POST /api/projects/{projectId}/timeline/resolve accepts an empty body, {}, or {"timelineId":"uuid"}.
    /// 200: {projectId,timelineId}. 409 timeline_selection_required includes candidates [{id,code,name}].
    /// Other errors: 400 invalid_timeline_selection; 401 authentication_required; 403 project_access_denied
    /// or project_write_required; 409 timeline_already_resolved or timeline_resolution_conflict (retry).
    /// Readers can resolve a valid primary without writing; initial adoption/provisioning requires write rights.
    /// Explicit switching remains available through the legacy manager-only project PUT, not this selector.
    /// </summary>
    public static void MapProjectTimelines(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/projects/{projectId:guid}/timeline/resolve", ResolveAsync).RequireAuthorization();
        app.MapPut("/api/projects/{id:guid}", UpdateAsync).RequireAuthorization();
    }

    /// <summary>Resolves a primary timeline and translates provisioning errors to the public response contract.</summary>
    private static async Task<IResult> ResolveAsync(
        Guid projectId, ResolveProjectTimelineRequest? request,
        ClaimsPrincipal principal, ProjectTimelineProvisioning service, CancellationToken ct)
    {
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
            return Results.Unauthorized();

        try
        {
            // The provisioning service decides whether resolution needs a write or an explicit selection.
            var timeline = await service.ResolveAsync(projectId, actorId, request?.TimelineId, ct);
            return Results.Ok(new ResolvedProjectTimeline(projectId, timeline.Id));
        }
        catch (ProjectTimelineResolutionException ex)
        {
            var status = ex.Error switch
            {
                "authentication_required" => 401,
                "project_access_denied" or "project_write_required" => 403,
                "invalid_timeline_selection" => 400,
                _ => 409
            };
            return ex.Candidates is null
                ? Results.Json(new { error = ex.Error }, statusCode: status)
                : Results.Json(new { error = ex.Error, candidates = ex.Candidates }, statusCode: status);
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
    }

    /// <summary>Updates managed project settings, permitting only administrators to change the owner.</summary>
    private static async Task<IResult> UpdateAsync(
        Guid id, UpdateProjectRequest r, ClaimsPrincipal p,
        ProjectTimelineDbContext db, ProjectAuthorization authorization)
    {
        var actorId = Guid.Parse(p.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var admin = p.IsInRole("Admin");
        if (r.OwnerId.HasValue && !admin)
            return Results.Forbid();
        if (!await authorization.CanManageAsync(id, actorId, admin))
            return Results.Forbid();

        var project = await db.Projects.Include(x => x.Owner).SingleOrDefaultAsync(x => x.Id == id);
        if (project is null)
            return Results.NotFound();

        if (r.OwnerId.HasValue)
        {
            var owner = await db.Users.SingleOrDefaultAsync(u => u.Id == r.OwnerId.Value && u.IsActive);
            if (owner is null)
                return Results.BadRequest(new { error = "The selected project owner is invalid." });
            project.OwnerId = owner.Id;
            project.Owner = owner;
        }

        // Omitted/null primary means preserve, not clear. Legacy explicit manager selection still works.
        if (r.PrimaryTimelineId.HasValue)
        {
            var timeline = await db.Timelines.SingleOrDefaultAsync(t => t.Id == r.PrimaryTimelineId.Value && t.ProjectId == id);
            if (timeline is null)
                return Results.BadRequest(new { error = "The selected primary timeline must belong to this project." });
            project.PrimaryTimelineId = timeline.Id;
        }

        project.Name = r.Name.Trim();
        project.Description = r.Description?.Trim();
        await db.SaveChangesAsync();
        return Results.Ok(ApiMappers.ToDto(project));
    }
}
