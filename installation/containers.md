# Run the Linux Compose stack

[Español](containers-es.md) · [Bootstrap and readiness](demo-readiness.md)

Use an isolated development host and database. Docker Engine/Desktop must run Linux containers with Compose v2 supporting `up --wait`. Services target `linux/amd64`; ARM needs compatible emulation. GNU Make is optional. No backup is restored automatically.

Compose starts the application and database as separate services. Their persistent volumes keep data outside the lifetime of an individual container; stopping the stack is therefore different from deleting its stored data. Keep credentials private even in a local setup.

## Quick path

1. Copy `installation/container.env.example` to a private location **outside the repository**, restrict access using your OS permissions, and edit the placeholders privately. Never put secrets in commands, logs or Git. Use strong random secrets. `CONNECTION_STRING` must use `Host=db;Database=projecttimeline;Username=projecttimeline` and the same password as `POSTGRES_PASSWORD`. Both Compose environment-file and Npgsql connection-string quoting rules apply. Set `RECOVERY_BASE_URL` to the local URL with the chosen `APP_PORT`.
2. Set `ENV_FILE` to the absolute private file path. In PowerShell, for example: `$env:ENV_FILE = 'C:\path\outside\repo\container.env'`. In a POSIX shell export `ENV_FILE` with your private path. Set `PROJECT_TIMELINE_DEMO=true` in the file only if you want synthetic data.
3. From the repository root run `make up`, then `make logs`. Check `docker compose --env-file "$ENV_FILE" ps` and visit `http://localhost:8080/health/ready` (adjust for `APP_PORT`): 200 `ready` means the initialized app can reach the database; 503 means it cannot. Health alone does not prove login.
4. Open `http://localhost:8080` (or your port), and log in with the bootstrap administrator identity defined in [DatabaseSetup.cs](../dotnet/src/ProjectTimeline.Database/DatabaseSetup.cs) and the private `ADMIN_PASSWORD`. This account is created only when the user table is empty; existing accounts are not reset. With demo enabled, inspect `SYNTHETIC-DEMO` and its primary `MAIN` timeline in the UI or authenticated `/api/projects`: the seed creates no entries, facts or provider jobs. Demo reads do not call a model.

## Lifecycle and offline tests

`make down` stops the stack without deleting volumes. `make logs` follows app and database logs. `make test` builds an SDK image with locked restore and runs non-live tests without network or forwarded model/database credentials. Building needs registry/package access. The test stage uses synthetic settings, not developer settings; it builds in **Debug**, and `dotnet test --no-build --no-restore` uses that build with `Category!=LiveModel`. Skipped gated tests are not evidence of live behavior. All Make targets require `ENV_FILE` as an environment variable or Make argument.

### Without Make, including Windows

From the repository root, after setting `ENV_FILE`, these PowerShell commands match the lifecycle targets. In a POSIX shell use `"$ENV_FILE"` instead of `$env:ENV_FILE`.

```powershell
docker compose --env-file $env:ENV_FILE up --build --wait --wait-timeout 180 app
docker compose --env-file $env:ENV_FILE ps
docker compose --env-file $env:ENV_FILE logs --tail=100 -f app db
docker compose --env-file $env:ENV_FILE run --rm --build --no-deps test
docker compose --env-file $env:ENV_FILE down
```

Stop following logs with Ctrl+C. These exact command forms have not all been independently exercised.

## Verify Make in an isolated export

The [verification helper](../scripts/containers/verify_make.py) requires Python, Git, GNU Make and Docker in Linux-container mode with Compose. From the repository root, inspect its options with `python scripts/containers/verify_make.py --help`. Supply an **existing empty directory below the OS temporary directory**; it is retained for inspection. The optional `--revision` defaults to `HEAD` and is resolved once to a commit; only the Docker manifest inputs and required helper files are exported, not a full checkout or a clean physical host. Uncommitted changes are not included. `--prepare-only` exports without invoking Make or Docker.

For example, after creating an empty directory at the indicated temporary path, Windows PowerShell can use the separately installed GNU Make executable (adjust the paths for your system):

```powershell
python scripts/containers/verify_make.py --work-dir "$env:TEMP\timeline-make-check" --make-path 'C:\Program Files (x86)\GnuWin32\bin\make.exe'
```

The helper creates a unique Compose project and generates synthetic credentials in memory instead of reading private project configuration; it retains volumes and writes separate redacted stdout/stderr logs and a result file in the work directory. Review logs before sharing. It tests only the paid-judge **refusal** guard, never a paid call. Its [offline unit tests](../scripts/containers/test_verify_make.py) accept `--help`; they do not call Docker. The parent reports [job-13 passed](../odd/evidence/linux-make-verification.md) against a 491-file manifest export and fresh volumes: up, public readiness/login/demo, bounded logs, offline test and down/up persistence passed. The judge refusal guard passed; paid execution was not tested.

## Persistence and safety

The database has no published port; the app binds to host loopback. The app runs as non-root. Named volumes `database`, `artifacts` and `recovery` preserve database files, attachments and recovery outbox separately. Back them up consistently: a database backup does not include attachment bytes. Recovery files contain sensitive links; restrict access and retention. Existing mounts must be writable by the image user. Do not remove volumes if you need the data. Review exposure, secrets and backups before production use.

Startup applies migrations and existing role/admin bootstrap. Demo requires the bootstrap identity to belong to an active administrator and leaves an existing project with that code untouched. The normal project service creates the project, creator membership and primary timeline transactionally. Compose disables background fact processing. Run only one initializer at a time: concurrent migration/replica coordination is not provided. See [readiness details](demo-readiness.md).

## Paid judge: explicit consent

`make judge` rejects execution without `PAID_JUDGE=yes`. Only after approving costs, set `OPENAI_API_KEY` privately in the shell, and provide `JUDGE_SUITE` (`extraction` or `validation`), a fresh `JUDGE_TEST_ID`, and an absolute external writable `JUDGE_ROOT` with required CSVs. Example with non-secret placeholders: `make judge PAID_JUDGE=yes JUDGE_SUITE=extraction JUDGE_TEST_ID=my-new-run JUDGE_ROOT=/absolute/private/evaluations`. Results are written there and model calls may incur charges. Up and test never invoke it. Search requires separately authorized database scope and is not supported by this shortcut; see [judge documentation](../documentation/agent-testing.md).

Without Make, after approving costs and privately setting those inputs, the equivalent PowerShell commands below **do not enforce Make's consent or input guards**. Validate the suite, fresh ID, absolute external root and key yourself; do not put the key value in the command:

```powershell
docker compose --env-file $env:ENV_FILE build judge
docker compose --env-file $env:ENV_FILE run --rm --no-deps -e OPENAI_API_KEY -v "${env:JUDGE_ROOT}:/evaluations" judge run --no-build --no-restore --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- $env:JUDGE_SUITE --test-id $env:JUDGE_TEST_ID --evaluations-root /evaluations
```

## Troubleshooting

- Compose rejects configuration: check the private path, required values, matching database passwords and quoting. Do not share the file or rendered configuration.
- Startup times out or readiness is 503: inspect `ps`, logs, database health, `Host=db`, writable mounts and port conflicts. Logs may contain sensitive information; review before sharing.
- Login fails: bootstrap applies only to an empty user table. Check the identity in source and use the appropriate existing account or recovery workflow.
- Demo missing: enable it before startup and ensure the bootstrap administrator is active. An existing project with the demo code is untouched; avoid concurrent initializers.
- Build/restore fails: check network, Docker Linux mode and amd64 emulation on ARM. Test execution itself is offline.

## Build context and dependencies

See [dependency isolation](dependencies.md): SDK aligned with `global.json`, locked NuGet restore and `npm ci`. Mutable image tags are not digest-pinned. `.dockerignore` is a generated inventory of literal file exceptions, not directory-wide exceptions. After adding build inputs, run `python scripts/containers/update_context.py` and review the diff; `--check` detects drift and `python scripts/containers/test_context.py` checks privacy examples. Python is a development helper, not required for an existing checkout's container build. The test image sets `SYNTHETIC_PILOT_ROOT=/src`; a local full offline suite must set it to the checkout path. `.gitattributes` preserves the synthetic corpus's canonical LF bytes and pinned hash.

## Observed checks

The [isolated runtime evidence](../odd/evidence/linux-docker-runtime-20261129.md) records Linux amd64 build, readiness, login and demo/MAIN persistence across restarts; a separate empty database with demo disabled had no projects. Synthetic TXT, DOCX and PDF imports were converted. Public document-original and legacy attachment uploads/downloads returned matching bytes after app recreation; the post-fix legacy route superseded an earlier HTTP 500. Recovery requests created an outbox file that remained after recreation, but its content and password reset were not tested. A stale demoted administrator bearer received 403, and an inactive bearer 401; rejected uploads did not increase the artifact count. The attachment test created a synthetic entry and a pending extraction job, with processing disabled; no model or paid call was made. These are scoped observations, not complete acceptance.

The parent confirmed a fresh build and offline suite job-6: exit 0, 5,806 passed, 27 skipped and zero failed. An earlier run had a Windows sharing violation. A fresh Compose project initialized a new database and passed readiness, login and demo reads; its initial lifecycle harness stalled after startup, so its command exit was not captured. The parent subsequently observed `down` and `up --no-build --wait` succeed, with the same demo IDs; volumes were retained. A combined `up --build --wait` also succeeded on the earlier retained project.

## Evidence still required

Recovery file contents and password reset, comprehensive image secret-content/layer audit, concurrent initialization, and reproduction on a clean physical host remain unverified. The initial fresh-project `up --build --wait` exit was not captured; combined startup passed against retained volumes. Image inspection covered filenames and selected history metadata, not all layer contents. GNU Make 3.81 verification passed on a manifest-only export and fresh volumes; it was not a clean physical host or full checkout. No paid judge was run.
