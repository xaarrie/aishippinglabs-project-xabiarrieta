using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.DataAccessLogic;

#nullable disable

namespace ProjectTimeline.Database.Migrations;

/// <summary>Adds fact versions, conflict reasons, and explicit links between facts.</summary>
[Migration("20261026000300_FactReconciliation")]
[DbContext(typeof(ProjectTimelineDbContext))]
public partial class FactReconciliation : PersistedFactDrafts
{
    /// <summary>Adds reconciliation metadata and creates a table for relationships between facts.</summary>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Existing facts keep their identity and provenance. The version is scoped to each row,
        // so existing rows can share an initial value that later transitions replace.
        migrationBuilder.AddColumn<Guid>(
            "Version",
            "TimelineEntryFacts",
            type: "uuid",
            nullable: false,
            defaultValue: Guid.Empty);

        // The default is only for existing rows; new rows must supply their own version.
        migrationBuilder.Sql("ALTER TABLE \"TimelineEntryFacts\" ALTER COLUMN \"Version\" DROP DEFAULT;");

        migrationBuilder.AddColumn<string>(
            "ConflictReason",
            "TimelineEntryFacts",
            type: "character varying(4000)",
            maxLength: 4000,
            nullable: true);

        // Each ordered pair is unique, and neither endpoint can be deleted while the link exists.
        migrationBuilder.CreateTable(
            name: "TimelineFactRelations",
            columns: table => new
            {
                FactId = table.Column<Guid>(type: "uuid", nullable: false),
                RelatedFactId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TimelineFactRelations", x => new { x.FactId, x.RelatedFactId });
                table.ForeignKey(
                    "FK_TimelineFactRelations_TimelineEntryFacts_FactId",
                    x => x.FactId,
                    "TimelineEntryFacts",
                    "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    "FK_TimelineFactRelations_TimelineEntryFacts_RelatedFactId",
                    x => x.RelatedFactId,
                    "TimelineEntryFacts",
                    "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        // The primary key starts with FactId; this index supports lookups from the other endpoint.
        migrationBuilder.CreateIndex(
            "IX_TimelineFactRelations_RelatedFactId",
            "TimelineFactRelations",
            "RelatedFactId");
    }

    /// <summary>Rejects an automatic downgrade to avoid losing reconciliation history.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
        DO $migration$ BEGIN
          RAISE EXCEPTION 'Reconciled fact history cannot be downgraded without losing information';
        END $migration$;
        """);
}
