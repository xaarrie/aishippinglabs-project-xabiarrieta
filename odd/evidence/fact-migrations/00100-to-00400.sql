ALTER TABLE "TimelineEntryFacts" ADD "Status" character varying(30);

UPDATE "TimelineEntryFacts"
SET "Status" = CASE WHEN "Valid" THEN 'Accepted' ELSE 'Invalidated' END;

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

ALTER TABLE "TimelineEntryFacts" ALTER COLUMN "Status" SET NOT NULL;

ALTER TABLE "TimelineEntryFacts" ADD CONSTRAINT "CK_TimelineEntryFacts_Status" CHECK ("Status" IN ('Draft', 'Accepted', 'Conflict', 'Invalidated') AND (("Status" = 'Invalidated') = NOT "Valid"));

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261026000200_PersistedFactDrafts', '10.0.0');

ALTER TABLE "TimelineEntryFacts" ADD "Version" uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000';

ALTER TABLE "TimelineEntryFacts" ALTER COLUMN "Version" DROP DEFAULT;

ALTER TABLE "TimelineEntryFacts" ADD "ConflictReason" character varying(4000);

CREATE TABLE "TimelineFactRelations" (
    "FactId" uuid NOT NULL,
    "RelatedFactId" uuid NOT NULL,
    CONSTRAINT "PK_TimelineFactRelations" PRIMARY KEY ("FactId", "RelatedFactId"),
    CONSTRAINT "FK_TimelineFactRelations_TimelineEntryFacts_FactId" FOREIGN KEY ("FactId") REFERENCES "TimelineEntryFacts" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_TimelineFactRelations_TimelineEntryFacts_RelatedFactId" FOREIGN KEY ("RelatedFactId") REFERENCES "TimelineEntryFacts" ("Id") ON DELETE RESTRICT
);

CREATE INDEX "IX_TimelineFactRelations_RelatedFactId" ON "TimelineFactRelations" ("RelatedFactId");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261026000300_FactReconciliation', '10.0.0');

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

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261026000400_FactClarificationAudit', '10.0.0');

