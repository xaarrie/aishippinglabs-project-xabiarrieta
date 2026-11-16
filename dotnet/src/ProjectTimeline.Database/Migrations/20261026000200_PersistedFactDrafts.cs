using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.DataAccessLogic;

#nullable disable
namespace ProjectTimeline.Database.Migrations;

[Migration("20261026000200_PersistedFactDrafts")]
[DbContext(typeof(ProjectTimelineDbContext))]
public partial class PersistedFactDrafts : ExtractionGenerationFeedback
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("Status", "TimelineEntryFacts", type: "character varying(30)", maxLength: 30, nullable: true);
        migrationBuilder.Sql("""
            UPDATE "TimelineEntryFacts"
            SET "Status" = CASE WHEN "Valid" THEN 'Accepted' ELSE 'Invalidated' END;
            """);
        // Generated evidence on an already accepted entry is history, not pending work.
        // Fail on inconsistent pending identity/provenance rather than silently dropping it.
        migrationBuilder.Sql("""
            DO $migration$
            BEGIN
              IF EXISTS (
                SELECT 1 FROM "TimelineFactProposals" p
                LEFT JOIN "TimelineFactJobs" j ON j."Id" = p."Id"
                WHERE p."Status" = 'Generated'
                  AND NOT EXISTS (SELECT 1 FROM "TimelineFactProposals" r WHERE r."EntryId" = p."EntryId" AND r."Status" = 'Accepted')
                  AND (j."Id" IS NULL OR j."Kind" <> 'Extraction' OR j."State" <> 'Completed'
                    OR j."EntryId" <> p."EntryId" OR j."SourceFingerprint" <> p."SourceFingerprint"
                    OR j."ExtractionResultHash" IS NULL
                    OR EXISTS (SELECT 1 FROM "TimelineEntryFacts" f WHERE f."EntryId" = p."EntryId"))
              ) OR EXISTS (
                SELECT 1 FROM "TimelineFactProposals" p
                JOIN "TimelineFactAdditions" a ON a."ProposalId" = p."Id"
                JOIN "TimelineEntryFacts" f ON f."Id" = a."Id" OR f."AdditionId" = a."Id"
                WHERE p."Status" = 'Generated'
                  AND NOT EXISTS (SELECT 1 FROM "TimelineFactProposals" r WHERE r."EntryId" = p."EntryId" AND r."Status" = 'Accepted')
              ) THEN
                RAISE EXCEPTION 'Cannot convert generated facts: identity or provenance collision';
              END IF;
            END $migration$;
            """);
        migrationBuilder.Sql("""
            INSERT INTO "TimelineEntryFacts"
              ("Id", "EntryId", "CreationReviewId", "AdditionId", "ExtractionJobId", "CandidateKey",
               "Claim", "EntityKey", "EntityType", "SourceQuote", "SourceKind", "SourceFingerprint",
               "ClarificationEvidence", "Status", "Valid", "InvalidatedAtUtc", "InvalidationReviewId",
               "InvalidatedByFactId", "Embedding", "EmbeddingModel", "EmbeddedAtUtc", "CreatedAtUtc", "UpdatedAtUtc")
            SELECT a."Id", p."EntryId", p."Id", a."Id", NULL, NULL,
                   a."Claim", a."EntityKey", a."EntityType", a."SourceQuote", a."SourceKind", p."SourceFingerprint",
                   p."ClarificationEvidence", 'Draft', TRUE, NULL, NULL, NULL, NULL, 'text-embedding-3-small', NULL,
                   a."CreatedAtUtc", a."UpdatedAtUtc"
            FROM "TimelineFactProposals" p
            JOIN "TimelineFactAdditions" a ON a."ProposalId" = p."Id"
            WHERE p."Status" = 'Generated'
              AND NOT EXISTS (SELECT 1 FROM "TimelineFactProposals" r WHERE r."EntryId" = p."EntryId" AND r."Status" = 'Accepted');
            """);
        migrationBuilder.AlterColumn<string>("Status", "TimelineEntryFacts", type: "character varying(30)", maxLength: 30,
            nullable: false, oldClrType: typeof(string), oldType: "character varying(30)", oldMaxLength: 30, oldNullable: true);
        migrationBuilder.AddCheckConstraint("CK_TimelineEntryFacts_Status", "TimelineEntryFacts",
            "\"Status\" IN ('Draft', 'Accepted', 'Conflict', 'Invalidated') AND ((\"Status\" = 'Invalidated') = NOT \"Valid\")");
    }

    // Neither newly reconciled facts nor converted identities can be discarded safely.
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $migration$ BEGIN
          RAISE EXCEPTION 'Persisted fact history cannot be downgraded without losing information';
        END $migration$;
        """);
}
