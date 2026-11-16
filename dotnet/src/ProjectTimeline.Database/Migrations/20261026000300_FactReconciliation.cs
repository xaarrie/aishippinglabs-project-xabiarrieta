using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.DataAccessLogic;

#nullable disable
namespace ProjectTimeline.Database.Migrations;

[Migration("20261026000300_FactReconciliation")]
[DbContext(typeof(ProjectTimelineDbContext))]
public partial class FactReconciliation : PersistedFactDrafts
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Existing facts retain their original identity and provenance. The shared initial version
        // is safe: it is scoped to the row, and each subsequent transition replaces it.
        migrationBuilder.AddColumn<Guid>("Version", "TimelineEntryFacts", type: "uuid", nullable: false, defaultValue: Guid.Empty);
        migrationBuilder.Sql("ALTER TABLE \"TimelineEntryFacts\" ALTER COLUMN \"Version\" DROP DEFAULT;");
        migrationBuilder.AddColumn<string>("ConflictReason", "TimelineEntryFacts", type: "character varying(4000)", maxLength: 4000, nullable: true);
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
                table.ForeignKey("FK_TimelineFactRelations_TimelineEntryFacts_FactId", x => x.FactId,
                    "TimelineEntryFacts", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_TimelineFactRelations_TimelineEntryFacts_RelatedFactId", x => x.RelatedFactId,
                    "TimelineEntryFacts", "Id", onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex("IX_TimelineFactRelations_RelatedFactId", "TimelineFactRelations", "RelatedFactId");
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $migration$ BEGIN
          RAISE EXCEPTION 'Reconciled fact history cannot be downgraded without losing information';
        END $migration$;
        """);
}
