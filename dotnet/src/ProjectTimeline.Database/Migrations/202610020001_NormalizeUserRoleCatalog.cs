using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.DataAccessLogic;

#nullable disable

namespace ProjectTimeline.Database.Migrations;

/// <summary>Replaces per-user role records with a shared role catalog and a role reference on each user.</summary>
[Migration("202610020001_NormalizeUserRoleCatalog")]
[DbContext(typeof(ProjectTimelineDbContext))]
public partial class NormalizeUserRoleCatalog : Migration
{
    /// <summary>Builds the role catalog, maps existing users, and enforces the new role reference.</summary>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Leave the new role reference nullable until existing users have been mapped.
        migrationBuilder.Sql("ALTER TABLE \"Users\" ADD COLUMN \"IDUserRole\" uuid NULL;");

        // Use a separate catalog while the old role assignments are still needed for the backfill.
        migrationBuilder.Sql("""
CREATE TABLE "UserRoles_new" ("Id" uuid NOT NULL PRIMARY KEY, "RoleName" varchar(40) NOT NULL, "CreatedAtUtc" timestamp with time zone NOT NULL, "UpdatedAtUtc" timestamp with time zone NOT NULL);
INSERT INTO "UserRoles_new" ("Id", "RoleName", "CreatedAtUtc", "UpdatedAtUtc") VALUES
    ('00000000-0000-0000-0000-000000000001', 'Admin', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
    ('00000000-0000-0000-0000-000000000002', 'Consultant', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);
""");

        // Administrator takes precedence over Consultant, and unmapped users default to Admin.
        migrationBuilder.Sql("""
UPDATE "Users" AS u
SET "IDUserRole" = r."Id"
FROM "UserRoles_new" AS r
WHERE r."RoleName" = CASE
    WHEN EXISTS (SELECT 1 FROM "UserRoles" old WHERE old."UserId" = u."Id" AND old."RoleName" = 'Administrator') THEN 'Admin'
    WHEN EXISTS (SELECT 1 FROM "UserRoles" old WHERE old."UserId" = u."Id" AND old."RoleName" = 'Consultant') THEN 'Consultant'
    ELSE 'Admin'
END;
""");

        // Replace the legacy table only after the new role IDs have been assigned.
        migrationBuilder.Sql("ALTER TABLE \"UserRoles\" DROP CONSTRAINT IF EXISTS \"UserRoles_UserId_fkey\";");
        migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_UserRoles_UserId_RoleName\";");
        migrationBuilder.Sql("DROP TABLE \"UserRoles\";");
        migrationBuilder.Sql("ALTER TABLE \"UserRoles_new\" RENAME TO \"UserRoles\";");

        // Require one catalog role per user and prevent deleting a role that is still in use.
        migrationBuilder.Sql("ALTER TABLE \"Users\" ALTER COLUMN \"IDUserRole\" SET NOT NULL;");
        migrationBuilder.Sql("ALTER TABLE \"Users\" ADD CONSTRAINT \"FK_Users_UserRoles_IDUserRole\" FOREIGN KEY (\"IDUserRole\") REFERENCES \"UserRoles\" (\"Id\") ON DELETE RESTRICT;");
        migrationBuilder.Sql("CREATE UNIQUE INDEX \"IX_UserRoles_RoleName\" ON \"UserRoles\" (\"RoleName\");");
    }

    /// <summary>Removes the role reference and catalog without reconstructing the legacy role assignments.</summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Remove the foreign key before dropping its column and the catalog it references.
        migrationBuilder.Sql("ALTER TABLE \"Users\" DROP CONSTRAINT IF EXISTS \"FK_Users_UserRoles_IDUserRole\";");
        migrationBuilder.Sql("ALTER TABLE \"Users\" DROP COLUMN \"IDUserRole\";");
        migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_UserRoles_RoleName\";");
        migrationBuilder.Sql("ALTER TABLE \"UserRoles\" ADD COLUMN \"UserId\" uuid NULL;");
        migrationBuilder.Sql("DROP TABLE \"UserRoles\";");
    }
}
