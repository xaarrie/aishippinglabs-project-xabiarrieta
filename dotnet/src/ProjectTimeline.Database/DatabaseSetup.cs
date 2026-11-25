using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.Database;

/// <summary>Applies schema migrations and seeds the development database.</summary>
public static class DatabaseSetup
{
    /// <summary>Applies pending migrations before seeding roles and, if needed, a development administrator.</summary>
    /// <param name="db">The database context to migrate and seed.</param>
    /// <param name="adminPasswordHash">The password hash required if the database has no users.</param>
    /// <param name="ct">A token to cancel the asynchronous operations.</param>
    public static async Task MigrateAndSeedAsync(
        ProjectTimelineDbContext db,
        string? adminPasswordHash,
        CancellationToken ct = default)
    {
        // Apply schema changes before seeding queries use the current model.
        await db.Database.MigrateAsync(ct);
        await SeedAsync(db, adminPasswordHash, ct);
    }

    /// <summary>Ensures the default roles exist and creates a development administrator only if there are no users.</summary>
    /// <param name="db">The database context used to seed roles and users.</param>
    /// <param name="adminPasswordHash">The password hash required if the database has no users.</param>
    /// <param name="ct">A token to cancel the asynchronous operations.</param>
    /// <exception cref="InvalidOperationException">There are no users and the password hash is blank or missing.</exception>
    public static async Task SeedAsync(
        ProjectTimelineDbContext db,
        string? adminPasswordHash,
        CancellationToken ct = default)
    {
        // Look up each role by name so rerunning setup does not insert duplicate roles.
        foreach (var roleName in new[] { "Admin", "Consultant" })
            if (!await db.UserRoles.AnyAsync(x => x.RoleName == roleName, ct))
                db.UserRoles.Add(new UserRole { RoleName = roleName });

        // Persist the role catalog before looking up the administrator's foreign key.
        await db.SaveChangesAsync(ct);

        // Any existing user means setup must not create a development account.
        if (await db.Users.AnyAsync(ct))
            return;

        if (string.IsNullOrWhiteSpace(adminPasswordHash))
            throw new InvalidOperationException("First development initialization requires PROJECT_TIMELINE_ADMIN_PASSWORD; no administrator was created.");

        var adminRole = await db.UserRoles.SingleAsync(x => x.RoleName == "Admin", ct);
        db.Users.Add(new User
        {
            Email = "x.arrieta@ibernova.com",
            DisplayName = "Development Administrator",
            PasswordHash = adminPasswordHash,
            IDUserRole = adminRole.Id
        });

        await db.SaveChangesAsync(ct);
    }
}
