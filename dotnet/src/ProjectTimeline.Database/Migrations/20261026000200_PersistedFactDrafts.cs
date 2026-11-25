using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.DataAccessLogic;

#nullable disable

namespace ProjectTimeline.Database.Migrations;

/// <summary>Introduces explicit fact statuses and persists pending generated additions as draft facts.</summary>
[Migration("20261026000200_PersistedFactDrafts")]
[DbContext(typeof(ProjectTimelineDbContext))]
public partial class PersistedFactDrafts : ExtractionGenerationFeedback
{
    /// <summary>Backfills fact statuses, converts pending additions, and enforces status consistency.</summary>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Introduce the column as nullable so existing rows can be classified using their validity flag.
        migrationBuilder.AddColumn<string>(
            "Status",
            "TimelineEntryFacts",
            type: "character varying(30)",
            maxLength: 30,
            nullable: true);
        migrationBuilder.Sql("""
            UPDATE "TimelineEntryFacts"
            SET "Status" = CASE WHEN "Valid" THEN 'Accepted' ELSE 'Invalidated' END;
            """);

        // Generated evidence on an entry with an accepted proposal is history, not pending work.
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

        // Keep the addition's identity and link the new draft to the originating proposal.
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

        // Require a status once all rows have one; only Invalidated may be paired with a false validity flag.
        migrationBuilder.AlterColumn<string>(
            "Status",
            "TimelineEntryFacts",
            type: "character varying(30)",
            maxLength: 30,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(30)",
            oldMaxLength: 30,
            oldNullable: true);
        migrationBuilder.AddCheckConstraint(
            "CK_TimelineEntryFacts_Status",
            "TimelineEntryFacts",
            "\"Status\" IN ('Draft', 'Accepted', 'Conflict', 'Invalidated') AND ((\"Status\" = 'Invalidated') = NOT \"Valid\")");
    }

    /// <summary>Rejects an automatic downgrade to avoid losing persisted fact history.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        // The old schema does not represent drafts or newly reconciled facts the same way.
        migrationBuilder.Sql("""
        DO $migration$ BEGIN
          RAISE EXCEPTION 'Persisted fact history cannot be downgraded without losing information';
        END $migration$;
        """);
}
