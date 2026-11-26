using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Optionally creates a synthetic project without adopting existing data.</summary>
public static class DemoDataBootstrap
{
    public const string ProjectCode = "SYNTHETIC-DEMO";

    public static async Task SeedAsync(ProjectTimelineDbContext db, bool enabled, CancellationToken ct)
    {
        if (!enabled || await db.Projects.AnyAsync(x => x.Code == ProjectCode, ct))
            return;

        // Never create, change, activate, or promote an account here.
        var admin = await db.Users.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Email == "x.arrieta@ibernova.com" && x.IsActive && x.UserRole.RoleName == "Admin", ct);
        if (admin is null)
            return;

        // ProjectService creates project, membership and primary timeline in one transaction.
        // Do not create an entry here: entry creation queues extraction and would require a
        // second transaction, leaving a partially initialized demo after interruption.
        await new ProjectService(db).CreateAsync(admin.Id, ProjectCode,
            "Synthetic demonstration", "Example data; not a real project.", ct);
    }
}
