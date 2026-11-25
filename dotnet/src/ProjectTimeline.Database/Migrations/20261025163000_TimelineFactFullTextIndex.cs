using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.DataAccessLogic;

#nullable disable

namespace ProjectTimeline.Database.Migrations;

/// <summary>Introduces full-text search over stored fact claims and entity metadata.</summary>
[Migration("20261025163000_TimelineFactFullTextIndex")]
[DbContext(typeof(ProjectTimelineDbContext))]
public partial class TimelineFactFullTextIndex : FactInvalidationCause
{
    /// <summary>Creates a PostgreSQL full-text index on the claim, entity key, and entity type.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) =>
        // Npgsql uses these annotations to build a GIN index with the simple text search configuration.
        migrationBuilder.CreateIndex(
            name: "IX_TimelineEntryFacts_FullText",
            table: "TimelineEntryFacts",
            columns: new[] { "Claim", "EntityKey", "EntityType" })
            .Annotation("Npgsql:IndexMethod", "gin")
            .Annotation("Npgsql:TsVectorConfig", "simple");

    /// <summary>Removes the full-text index without changing the stored facts.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropIndex(
            name: "IX_TimelineEntryFacts_FullText",
            table: "TimelineEntryFacts");
}
