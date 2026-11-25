using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.DataAccessLogic;

#nullable disable

namespace ProjectTimeline.Database.Migrations;

/// <summary>Stores clarification-aware extraction inputs, their fingerprint, and supporting data on fact jobs.</summary>
[Migration("20261025233000_ClarificationExtractionInputs")]
[DbContext(typeof(ProjectTimelineDbContext))]
public partial class ClarificationExtractionInputs : EntryExtractionClarifications
{
    /// <summary>Adds the nullable extraction input, fingerprint, and support columns.</summary>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Nullable columns let existing jobs keep their history without fabricating input metadata.
        migrationBuilder.AddColumn<string>("ExtractionInputJson", "TimelineFactJobs", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>(
            "EffectiveInputFingerprint",
            "TimelineFactJobs",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);
        migrationBuilder.AddColumn<string>("ExtractionSupportJson", "TimelineFactJobs", type: "text", nullable: true);
    }

    /// <summary>Removes the extraction input, fingerprint, and support columns from fact jobs.</summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("ExtractionSupportJson", "TimelineFactJobs");
        migrationBuilder.DropColumn("EffectiveInputFingerprint", "TimelineFactJobs");
        migrationBuilder.DropColumn("ExtractionInputJson", "TimelineFactJobs");
    }
}
