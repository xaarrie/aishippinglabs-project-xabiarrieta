using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Reports whether the initialized host can currently reach its database.</summary>
public static class ContainerReadiness
{
    public static IResult Result(bool available) => Results.Text(available ? "ready" : "not ready",
        statusCode: available ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);

    public static async Task<IResult> CheckAsync(ProjectTimelineDbContext db, CancellationToken ct)
    {
        try { return Result(await db.Database.CanConnectAsync(ct)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return Result(false); }
    }
}
