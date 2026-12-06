-- Operator-only reset for the explicitly approved local database; not an application migration.
-- Run only after a verified full backup, with the application stopped, using psql ON_ERROR_STOP.
BEGIN ISOLATION LEVEL SERIALIZABLE;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '60s';
CREATE TEMP TABLE preserved_before (table_name text PRIMARY KEY, digest text) ON COMMIT DROP;
DO $reset$
DECLARE
    t record;
    digest_after text;
    affected bigint;
    derived constant text[] := ARRAY['TimelineEntryFacts','TimelineFactProposals','TimelineFactAdditions','TimelineFactInvalidations','TimelineFactJobs'];
BEGIN
    IF current_database() <> 'ibernovatimeline' OR inet_server_port() <> 5432
       OR inet_server_addr() NOT IN (inet '::1', inet '127.0.0.1') THEN
        RAISE EXCEPTION 'Unexpected database target';
    END IF;
    IF (SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_type='BASE TABLE') <> 19 THEN
        RAISE EXCEPTION 'Schema drift: expected 19 public tables';
    END IF;
    -- Lock all existing public tables, including preserved records, against concurrent mutation.
    FOR t IN SELECT table_name FROM information_schema.tables
        WHERE table_schema='public' AND table_type='BASE TABLE' ORDER BY table_name LOOP
        EXECUTE format('LOCK TABLE public.%I IN ACCESS EXCLUSIVE MODE', t.table_name);
    END LOOP;
    IF (SELECT count(*) FROM pg_constraint WHERE contype='f' AND connamespace='public'::regnamespace) <> 33
       OR EXISTS (SELECT 1 FROM pg_trigger WHERE NOT tgisinternal AND tgrelid IN
            (SELECT c.oid FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public')) THEN
        RAISE EXCEPTION 'Constraint or trigger drift';
    END IF;
    IF (SELECT count(*) FROM "TimelineEntries") <> 10
       OR EXISTS (SELECT 1 FROM "TimelineEntries" WHERE "Status" IS DISTINCT FROM 'Draft')
       OR (SELECT count(*) FROM "TimelineEntryFacts") <> 65
       OR (SELECT count(*) FROM "TimelineFactProposals") <> 20
       OR (SELECT count(*) FROM "TimelineFactAdditions") <> 185
       OR (SELECT count(*) FROM "TimelineFactInvalidations") <> 11
       OR (SELECT count(*) FROM "TimelineFactJobs") <> 88
       OR (SELECT count(*) FROM "TimelineArtifacts") <> 1
       OR EXISTS (SELECT 1 FROM "TimelineEntryClarifications") THEN
        RAISE EXCEPTION 'Approved row inventory changed';
    END IF;
    IF EXISTS (SELECT 1 FROM "TimelineFactJobs" WHERE "State"='Running' OR "LeaseOwner" IS NOT NULL)
       OR (SELECT count(*) FROM "TimelineFactJobs" WHERE "Kind"='Embedding' AND "State"='Pending') <> 65
       OR (SELECT count(*) FROM "TimelineFactJobs" WHERE "Kind"='Extraction' AND "State"='Completed') <> 10
       OR (SELECT count(*) FROM "TimelineFactJobs" WHERE "Kind"='Extraction' AND "State"='Superseded') <> 13
       OR EXISTS (SELECT 1 FROM "TimelineEntryFacts" f JOIN "TimelineFactJobs" j ON j."Id"=f."ExtractionJobId" WHERE j."Kind"<>'Extraction') THEN
        RAISE EXCEPTION 'Unexpected job state or extraction dependency';
    END IF;
    -- Fingerprint every row/column of every preserved public table; never emit its contents.
    FOR t IN SELECT table_name FROM information_schema.tables
        WHERE table_schema='public' AND table_type='BASE TABLE' AND NOT(table_name=ANY(derived)) LOOP
        EXECUTE format('INSERT INTO preserved_before SELECT %L, md5(COALESCE(string_agg(row_to_json(r)::text, chr(10) ORDER BY row_to_json(r)::text), %L)) FROM public.%I r', t.table_name, '', t.table_name);
    END LOOP;
    DELETE FROM "TimelineFactInvalidations";
    GET DIAGNOSTICS affected = ROW_COUNT;
    IF affected <> 11 THEN RAISE EXCEPTION 'Invalidation count changed'; END IF;
    DELETE FROM "TimelineFactJobs" WHERE "Kind"='Embedding';
    GET DIAGNOSTICS affected = ROW_COUNT;
    IF affected <> 65 THEN RAISE EXCEPTION 'Embedding job count changed'; END IF;
    -- A single statement removes all facts, including their internal causal references.
    DELETE FROM "TimelineEntryFacts";
    GET DIAGNOSTICS affected = ROW_COUNT;
    IF affected <> 65 THEN RAISE EXCEPTION 'Fact count changed'; END IF;
    DELETE FROM "TimelineFactJobs";
    GET DIAGNOSTICS affected = ROW_COUNT;
    IF affected <> 23 THEN RAISE EXCEPTION 'Extraction job count changed'; END IF;
    DELETE FROM "TimelineFactAdditions";
    GET DIAGNOSTICS affected = ROW_COUNT;
    IF affected <> 185 THEN RAISE EXCEPTION 'Addition count changed'; END IF;
    DELETE FROM "TimelineFactProposals";
    GET DIAGNOSTICS affected = ROW_COUNT;
    IF affected <> 20 THEN RAISE EXCEPTION 'Proposal count changed'; END IF;
    -- Entries already are Draft. Do not rewrite their content, timestamps or any other columns.
    FOREACH digest_after IN ARRAY derived LOOP
        EXECUTE format('SELECT count(*) FROM public.%I', digest_after) INTO affected;
        IF affected <> 0 THEN RAISE EXCEPTION 'Derived records remain'; END IF;
    END LOOP;
    FOR t IN SELECT * FROM preserved_before LOOP
        EXECUTE format('SELECT md5(COALESCE(string_agg(row_to_json(r)::text, chr(10) ORDER BY row_to_json(r)::text), %L)) FROM public.%I r', '', t.table_name) INTO digest_after;
        IF digest_after IS DISTINCT FROM t.digest THEN RAISE EXCEPTION 'Preserved table changed: %', t.table_name; END IF;
    END LOOP;
END
$reset$;
SELECT 'validated_before_commit' AS outcome, count(*) AS preserved_entries FROM "TimelineEntries" WHERE "Status"='Draft';
COMMIT;
