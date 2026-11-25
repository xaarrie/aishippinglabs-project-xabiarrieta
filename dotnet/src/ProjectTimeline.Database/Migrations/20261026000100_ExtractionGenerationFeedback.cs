using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.DataAccessLogic;

#nullable disable

namespace ProjectTimeline.Database.Migrations;

/// <summary>Allows fact jobs to store extraction generation feedback as JSON text.</summary>
[Migration("20261026000100_ExtractionGenerationFeedback")]
[DbContext(typeof(ProjectTimelineDbContext))]
public partial class ExtractionGenerationFeedback : ClarificationExtractionInputs
{
    /// <summary>Adds an optional feedback column to fact jobs.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) =>
        // Existing jobs need no backfill because they can have no recorded feedback.
        migrationBuilder.AddColumn<string>("ExtractionFeedbackJson", "TimelineFactJobs", type: "text", nullable: true);

    /// <summary>Removes the feedback column and any feedback stored in it.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("ExtractionFeedbackJson", "TimelineFactJobs");
}
