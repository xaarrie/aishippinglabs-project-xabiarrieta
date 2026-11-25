using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProjectTimeline.Database.Migrations
{
    /// <summary>Introduces timeline snapshots, their entry memberships, and full-text search on entry content.</summary>
    public partial class TimelineEntrySnapshotsModel : Migration
    {
        /// <summary>Creates the snapshot tables and indexes the snapshot and entry lookups.</summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A snapshot belongs to one timeline and is deleted with it.
            migrationBuilder.CreateTable(
                name: "TimelineSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TimelineId = table.Column<Guid>(type: "uuid", nullable: false),
                    SnapshotNumber = table.Column<int>(type: "integer", nullable: false),
                    CapturedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SummaryContent = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TimelineSnapshots", x => x.Id);
                    table.ForeignKey(
                        "FK_TimelineSnapshots_Timelines_TimelineId",
                        x => x.TimelineId,
                        "Timelines",
                        "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Deleting a snapshot removes its links, but deleting a linked entry is restricted.
            migrationBuilder.CreateTable(
                name: "TimelineSnapshotEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uuid", nullable: false),
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TimelineSnapshotEntries", x => x.Id);
                    table.ForeignKey(
                        "FK_TimelineSnapshotEntries_TimelineEntries_EntryId",
                        x => x.EntryId,
                        "TimelineEntries",
                        "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        "FK_TimelineSnapshotEntries_TimelineSnapshots_SnapshotId",
                        x => x.SnapshotId,
                        "TimelineSnapshots",
                        "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TimelineSnapshotEntries_EntryId",
                table: "TimelineSnapshotEntries",
                column: "EntryId");

            // Enforce one membership per entry in a snapshot and one snapshot per number in a timeline.
            migrationBuilder.CreateIndex(
                name: "IX_TimelineSnapshotEntries_SnapshotId_EntryId",
                table: "TimelineSnapshotEntries",
                columns: new[] { "SnapshotId", "EntryId" },
                unique: true);
            migrationBuilder.CreateIndex(
                name: "IX_TimelineSnapshots_TimelineId_SnapshotNumber",
                table: "TimelineSnapshots",
                columns: new[] { "TimelineId", "SnapshotNumber" },
                unique: true);

            // Use a PostgreSQL expression index to search the content without storing a separate vector column.
            migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS \"IX_TimelineEntries_Content_Fts\" ON \"TimelineEntries\" USING GIN (to_tsvector('simple', \"Content\"));");
        }

        /// <summary>Removes full-text search on entries and drops the snapshot tables.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The search index is on TimelineEntries, so dropping the snapshot tables would not remove it.
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_TimelineEntries_Content_Fts\";");
            migrationBuilder.DropTable(name: "TimelineSnapshotEntries");
            migrationBuilder.DropTable(name: "TimelineSnapshots");
        }
    }
}
