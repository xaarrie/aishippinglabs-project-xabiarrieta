BEGIN ISOLATION LEVEL SERIALIZABLE;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='60s';
CREATE TEMP TABLE expected_before(table_name text PRIMARY KEY, rows bigint, digest text) ON COMMIT DROP;
INSERT INTO expected_before SELECT key,(value->>'rows')::bigint,value->>'digest'
FROM jsonb_each($inventory${"Users": {"rows": 1, "digest": "587edb164d11ba1950b74a93a2dd1d90"}, "Projects": {"rows": 1, "digest": "61855b507f342b3354f312df8cea4836"}, "Timelines": {"rows": 1, "digest": "b4c18062ab42e8cbbd3214235cbaf3d5"}, "UserRoles": {"rows": 2, "digest": "7368abf2f268df10ce535d064c47fddf"}, "ProjectRoles": {"rows": 3, "digest": "257981dcdaa5c75590cc94d8c396e1ec"}, "MergeRequests": {"rows": 0, "digest": "d41d8cd98f00b204e9800998ecf8427e"}, "TimelineEntries": {"rows": 10, "digest": "6b2ed2a0905dafc814b648f2be8478ea"}, "TimelineFactJobs": {"rows": 0, "digest": "d41d8cd98f00b204e9800998ecf8427e"}, "TimelineArtifacts": {"rows": 1, "digest": "31febefbd5dbad483194a65726a2a482"}, "TimelineSnapshots": {"rows": 0, "digest": "d41d8cd98f00b204e9800998ecf8427e"}, "TimelineEntryFacts": {"rows": 0, "digest": "d41d8cd98f00b204e9800998ecf8427e"}, "ProjectParticipants": {"rows": 1, "digest": "bc203a45a3b931600cf696aecf7826da"}, "TimelineFactAdditions": {"rows": 0, "digest": "d41d8cd98f00b204e9800998ecf8427e"}, "TimelineFactProposals": {"rows": 0, "digest": "d41d8cd98f00b204e9800998ecf8427e"}, "__EFMigrationsHistory": {"rows": 11, "digest": "ac7c462a35cca6422084f4024362deee"}, "PasswordRecoveryStates": {"rows": 0, "digest": "d41d8cd98f00b204e9800998ecf8427e"}, "TimelineSnapshotEntries": {"rows": 0, "digest": "d41d8cd98f00b204e9800998ecf8427e"}, "TimelineFactInvalidations": {"rows": 0, "digest": "d41d8cd98f00b204e9800998ecf8427e"}, "TimelineEntryClarifications": {"rows": 0, "digest": "d41d8cd98f00b204e9800998ecf8427e"}}$inventory$::jsonb);
DO $guard$
DECLARE t record; actual_rows bigint; actual_digest text;
BEGIN
 IF current_database()<>'ibernovatimeline' OR inet_server_port() IS DISTINCT FROM 5432
    OR inet_server_addr() IS NULL OR inet_server_addr() NOT IN (inet '::1',inet '127.0.0.1') THEN
  RAISE EXCEPTION 'Unexpected migration target';
 END IF;
 IF (SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_type='BASE TABLE')<>19 THEN
  RAISE EXCEPTION 'Schema drift';
 END IF;
 FOR t IN SELECT * FROM expected_before ORDER BY table_name LOOP
  EXECUTE format('LOCK TABLE public.%I IN ACCESS EXCLUSIVE MODE',t.table_name);
 END LOOP;
 FOR t IN SELECT * FROM expected_before LOOP
  EXECUTE format('SELECT count(*),md5(COALESCE(string_agg(row_to_json(r)::text,chr(10) ORDER BY row_to_json(r)::text),%L)) FROM public.%I r','',t.table_name) INTO actual_rows,actual_digest;
  IF actual_rows<>t.rows OR actual_digest IS DISTINCT FROM t.digest THEN
   RAISE EXCEPTION 'Data changed since clean backup: %',t.table_name;
  END IF;
 END LOOP;
 IF (SELECT max("MigrationId") FROM "__EFMigrationsHistory")<>'20261026000100_ExtractionGenerationFeedback'
    OR EXISTS(SELECT 1 FROM "TimelineEntries" WHERE "Status" IS DISTINCT FROM 'Draft') THEN
  RAISE EXCEPTION 'Unexpected migration history or entry status';
 END IF;
END $guard$;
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


DO $verify$
DECLARE t record; actual_rows bigint; actual_digest text;
BEGIN
 FOR t IN SELECT * FROM expected_before WHERE table_name<>'__EFMigrationsHistory' LOOP
  EXECUTE format('SELECT count(*),md5(COALESCE(string_agg(row_to_json(r)::text,chr(10) ORDER BY row_to_json(r)::text),%L)) FROM public.%I r','',t.table_name) INTO actual_rows,actual_digest;
  IF actual_rows<>t.rows OR actual_digest IS DISTINCT FROM t.digest THEN
   RAISE EXCEPTION 'Preserved data changed: %',t.table_name;
  END IF;
 END LOOP;
 IF (SELECT count(*) FROM "__EFMigrationsHistory")<>14
    OR (SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" IN
      ('20261026000200_PersistedFactDrafts','20261026000300_FactReconciliation','20261026000400_FactClarificationAudit'))<>3
    OR (SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_type='BASE TABLE')<>22
    OR EXISTS(SELECT 1 FROM "TimelineFactRelations") OR EXISTS(SELECT 1 FROM "TimelineFactClarificationRevisions")
    OR EXISTS(SELECT 1 FROM "TimelineFactClarificationAttempts") THEN
  RAISE EXCEPTION 'Migration postconditions failed';
 END IF;
END $verify$;
SELECT 'migration_checks_passed' AS outcome;
COMMIT;
