# Install the reviewer database
[Project README](../README.md) · [Español](README-es.md) · [Application startup](../documentation/applications.md)

## Included backup and verification

[projecttimeline-test-data.backup](projecttimeline-test-data.backup) is a PostgreSQL custom-format dump of the web application's configured test database, exported with PostgreSQL 18.6 using `--no-owner --no-acl`. The data owner explicitly authorized this test-data export. It includes existing accounts/password hashes and project content: use it only for this local reviewer installation, never as production data or reusable credentials. OpenAI keys and application configuration files are not included.

- Size: **132,077 bytes**.
- SHA-256: `bd81eed4a582b6c161c4b9307bfc2f22e33d7b4880b79901d340725f426168e3`.
- `pg_dump`: exit 0; `pg_restore --list`: exit 0, 168 listing lines.
- Actual restore into a separate newly created database: exit 0; **11 entries and 134 facts** readable afterward.
- Verification database `projecttimeline_docs_restore_20261126` was retained locally. The original database was not overwritten.

This proves archive restoration on the existing PostgreSQL 18.6 host, not a complete clean-machine application installation. Attachment file bytes live outside PostgreSQL; the dump includes attachment metadata, not those files. Some historical artifact links may therefore require separately provided files.

The archive is a database backup, not a complete copy of the running application. Listing it checks what the archive contains; restoring into a separate database is the step that makes its database records available to query. Neither step restores external attachment files.

## Restore safely

Install PostgreSQL 18 with compatible pgvector extension files and PostgreSQL client utilities. Ensure `pg_dump`, `pg_restore`, `createdb`, and `psql` are on PATH. Configure `PGHOST`, `PGPORT`, `PGUSER` and authentication privately, preferably using a protected PostgreSQL password file. Never put a password in the command line or repository.

From the repository root, choose a **new, unused** database name:

```sh
pg_restore --list installation/projecttimeline-test-data.backup
createdb projecttimeline_review
pg_restore --exit-on-error --no-owner --no-acl --dbname projecttimeline_review installation/projecttimeline-test-data.backup
psql --dbname projecttimeline_review -c 'SELECT count(*) FROM "TimelineEntries"; SELECT count(*) FROM "TimelineEntryFacts";'
```

Expected counts for this archive: 11 and 134. Do not add `--clean`, restore over the source database or reuse an existing target after a failed restore. Inspect the failure first. The restore role needs privileges to create the included extension/schema objects. Source [migration prerequisites](../dotnet/src/ProjectTimeline.Database/Migrations/README.md) explain pgvector requirements.

## Configure applications

Set `ConnectionStrings__ProjectTimeline` privately to the restored target, with host, port, database, username and password appropriate to your installation. Configure a **new** `Authentication__SigningKey`; do not reuse checked-in developer settings. Launch with `--no-launch-profile` as described in the [application guide](../documentation/applications.md). Startup may apply pending migrations, so use only your restored review database.

The backup has existing users. `PROJECT_TIMELINE_ADMIN_PASSWORD` only initializes an entirely empty user table; it does not reset restored users. Obtain a test-account password from the project owner privately, or use the application's documented recovery workflow. Password hashes cannot be used as login passwords. This account handoff remains a reproducibility prerequisite.

Set `OPENAI_API_KEY` in each process running live agents or judges. A fresh reviewer supplies their own key. The comparison viewer and labeler need neither database nor key. The managed search judge also needs the authorized actor/timeline/project IDs, preserved in the backup; see [tests and judges](../documentation/agent-testing.md). Extraction/validation judge suites do not require this database.

## Creating another backup

Against the explicitly selected test database, with private PostgreSQL authentication:

```sh
pg_dump --format=custom --no-owner --no-acl --file installation/new-test-data.backup
pg_restore --list installation/new-test-data.backup
```

Use a new filename and independently restore it before distributing. `PGDATABASE` must identify the intended source. Do not export unrelated databases. This export does not back up external attachments or application secrets.
