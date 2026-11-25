using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProjectTimeline.Database.Migrations
{
    /// <summary>Adds an optional primary timeline reference to projects.</summary>
    [Migration("202610020002_ProjectPrimaryTimeline")]
    public partial class ProjectPrimaryTimeline : Migration
    {
        /// <summary>Adds the nullable reference, its index, and its foreign key.</summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing projects do not need a primary timeline when the column is introduced.
            migrationBuilder.AddColumn<Guid>(
                name: "PrimaryTimelineId",
                table: "Projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Projects_PrimaryTimelineId",
                table: "Projects",
                column: "PrimaryTimelineId");

            // Deleting the referenced timeline clears the project's selection rather than deleting the project.
            migrationBuilder.AddForeignKey(
                name: "FK_Projects_Timelines_PrimaryTimelineId",
                table: "Projects",
                column: "PrimaryTimelineId",
                principalTable: "Timelines",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <summary>Removes the primary timeline reference from projects.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Remove the foreign key and index before dropping the column they use.
            migrationBuilder.DropForeignKey(
                name: "FK_Projects_Timelines_PrimaryTimelineId",
                table: "Projects");

            migrationBuilder.DropIndex(
                name: "IX_Projects_PrimaryTimelineId",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "PrimaryTimelineId",
                table: "Projects");
        }
    }
}
