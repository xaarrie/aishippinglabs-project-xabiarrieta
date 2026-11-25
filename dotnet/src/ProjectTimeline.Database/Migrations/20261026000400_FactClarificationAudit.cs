using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.DataAccessLogic;

#nullable disable

namespace ProjectTimeline.Database.Migrations;

/// <summary>Introduces an audit trail for fact clarification attempts and revisions.</summary>
[Migration("20261026000400_FactClarificationAudit")]
[DbContext(typeof(ProjectTimelineDbContext))]
public partial class FactClarificationAudit : FactReconciliation
{
    /// <summary>Creates the audit tables and lets invalidation causes cite a clarification revision.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) =>
        // Keep attempts separate from revisions so an attempt can be recorded even if no revision is created.
        migrationBuilder.Sql("""
        CREATE TABLE "TimelineFactClarificationRevisions" (
            "Id" uuid PRIMARY KEY, "FactId" uuid NOT NULL, "GenerationId" uuid NOT NULL, "AdditionId" uuid NOT NULL,
            "PriorVersion" uuid NOT NULL, "Version" uuid NOT NULL, "PriorRevisionId" uuid,
            "Claim" character varying(4000) NOT NULL, "EntityKey" character varying(300) NOT NULL,
            "EntityType" character varying(100) NOT NULL, "SourceQuote" character varying(20000) NOT NULL,
            "SourceKind" character varying(30) NOT NULL, "Status" character varying(30) NOT NULL,
            "Reason" character varying(4000), "RelatedJson" text NOT NULL, "InvalidationsJson" text NOT NULL,
            FOREIGN KEY ("FactId") REFERENCES "TimelineEntryFacts" ("Id") ON DELETE RESTRICT,
            FOREIGN KEY ("GenerationId") REFERENCES "TimelineFactProposals" ("Id") ON DELETE RESTRICT,
            FOREIGN KEY ("AdditionId") REFERENCES "TimelineFactAdditions" ("Id") ON DELETE RESTRICT,
            FOREIGN KEY ("PriorRevisionId") REFERENCES "TimelineFactClarificationRevisions" ("Id") ON DELETE RESTRICT);
        CREATE UNIQUE INDEX "IX_TimelineFactClarificationRevisions_FactId_Version" ON "TimelineFactClarificationRevisions" ("FactId", "Version");
        CREATE INDEX "IX_TimelineFactClarificationRevisions_GenerationId" ON "TimelineFactClarificationRevisions" ("GenerationId");
        CREATE INDEX "IX_TimelineFactClarificationRevisions_AdditionId" ON "TimelineFactClarificationRevisions" ("AdditionId");
        CREATE INDEX "IX_TimelineFactClarificationRevisions_PriorRevisionId" ON "TimelineFactClarificationRevisions" ("PriorRevisionId");
        CREATE TABLE "TimelineFactClarificationAttempts" (
            "Id" uuid PRIMARY KEY, "FactId" uuid NOT NULL, "ActorId" uuid NOT NULL,
            "AtUtc" timestamp with time zone NOT NULL, "Explanation" character varying(4000) NOT NULL,
            "InputVersion" uuid NOT NULL, "OutputVersion" uuid NOT NULL, "RevisionId" uuid,
            "Outcome" character varying(30) NOT NULL, "Changed" boolean NOT NULL,
            FOREIGN KEY ("FactId") REFERENCES "TimelineEntryFacts" ("Id") ON DELETE RESTRICT,
            FOREIGN KEY ("ActorId") REFERENCES "Users" ("Id") ON DELETE RESTRICT,
            FOREIGN KEY ("RevisionId") REFERENCES "TimelineFactClarificationRevisions" ("Id") ON DELETE RESTRICT);
        CREATE INDEX "IX_TimelineFactClarificationAttempts_FactId" ON "TimelineFactClarificationAttempts" ("FactId");
        CREATE INDEX "IX_TimelineFactClarificationAttempts_ActorId" ON "TimelineFactClarificationAttempts" ("ActorId");
        CREATE INDEX "IX_TimelineFactClarificationAttempts_RevisionId" ON "TimelineFactClarificationAttempts" ("RevisionId");
        ALTER TABLE "TimelineEntryFacts" ADD COLUMN "InvalidationClarificationRevisionId" uuid;
        CREATE INDEX "IX_TimelineEntryFacts_InvalidationClarificationRevisionId" ON "TimelineEntryFacts" ("InvalidationClarificationRevisionId");
        ALTER TABLE "TimelineEntryFacts" ADD FOREIGN KEY ("InvalidationClarificationRevisionId") REFERENCES "TimelineFactClarificationRevisions" ("Id") ON DELETE RESTRICT;
        ALTER TABLE "TimelineEntryFacts" DROP CONSTRAINT "CK_TimelineEntryFacts_InvalidationCause";
        ALTER TABLE "TimelineEntryFacts" ADD CONSTRAINT "CK_TimelineEntryFacts_InvalidationCause" CHECK (
          "InvalidatedByFactId" IS NULL OR ("InvalidatedByFactId" <> "Id" AND NOT "Valid" AND "InvalidatedAtUtc" IS NOT NULL
            AND (("InvalidationReviewId" IS NOT NULL AND "InvalidationClarificationRevisionId" IS NULL)
              OR ("InvalidationReviewId" IS NULL AND "InvalidationClarificationRevisionId" IS NOT NULL))));
        """);

    /// <summary>Rejects an automatic downgrade to avoid losing clarification history.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
        DO $migration$ BEGIN
          RAISE EXCEPTION 'Clarification history cannot be downgraded without losing information';
        END $migration$;
        """);
}
