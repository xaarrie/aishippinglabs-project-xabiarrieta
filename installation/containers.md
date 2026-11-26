# Linux Compose stack

[Español](containers-es.md)

Requires Docker Engine/Desktop in Linux-container mode, Docker Compose v2 with `up --wait`, and GNU Make (or use the equivalent `docker compose --env-file "$ENV_FILE"` commands). All Compose services explicitly use `linux/amd64`; an ARM host needs compatible emulation.

Prepared for validation, not yet proven: Docker was unavailable on the authoring host. Use an isolated database and host. No backup is restored automatically.

## Quick path

1. Copy `installation/container.env.example` **outside the repository**, restrict its permissions, and replace all placeholders. The two database passwords must match. Quote special characters in the Npgsql connection string according to its syntax; do not put credentials in command lines or Git.
2. Set `ENV_FILE` to the absolute path of that private file. Set `PROJECT_TIMELINE_DEMO=true` in it only if synthetic data is wanted.
3. Run `make up`; check `make logs` and the container health status. Browse `http://localhost:8080` (or the configured `APP_PORT`). The first empty database creates the existing bootstrap administrator described in [installation](README.md), using your password.
4. Log in and read the synthetic project and its MAIN timeline through the UI or authenticated `/api/projects`. The timeline intentionally has no entries or facts; the seed creates no extraction jobs. This read does not call a model. With demo disabled no example project is created.

`make down` stops the stack without removing volumes. `make up` builds and starts it again. `make test` builds an SDK test image with locked package restoration, then runs the complete non-live .NET suite without networking or forwarded model/database credentials. Image construction needs registry/package network access; test execution does not. Synthetic evaluation settings exist only in the test stage and are asserted through `PROJECT_TIMELINE_TEST_SETTINGS_DIRECTORY`; developer settings are never copied. `make logs` follows app/database logs. Each command requires `ENV_FILE=/absolute/private/path` as an environment variable or Make argument.

## Safety and persistence

The database has no published port; only the app is published, bound to loopback. The image runs as non-root. Named volumes persist database files, attachments and recovery outbox separately; existing mounts must be writable by the image user. Back up all three consistently: database backups do not include attachments. Recovery files contain sensitive reset links; restrict host access and retention. No target removes volumes. Do not use this development Compose setup as a production security configuration without reviewing exposure, secret handling and backups.

Startup runs existing schema migrations and administrator/role initialization. Demo requires the original bootstrap email to belong to an active administrator. It never changes existing users; if the `SYNTHETIC-DEMO` project code already exists, it leaves that project untouched. Creation uses the normal project service, which creates the project, creator membership and primary timeline in one relational transaction. No entry or extraction job is created. Compose forces background fact processing off; no model is invoked for the demo. Run one application initializer at a time; this development setup does not orchestrate concurrent migrations/replicas.

See [bootstrap and readiness details](demo-readiness.md) for the opt-in and tested boundaries.

`/health/ready` returns 200 only when the initialized application can reach the database, otherwise 503. The health probe uses the app executable, not curl. It does not prove login or end-to-end functionality.

## Paid judge (explicit consent)

`make judge` refuses without `PAID_JUDGE=yes`. Only after approving costs, set `OPENAI_API_KEY` privately in the shell and supply `JUDGE_SUITE` (`extraction` or `validation`), a fresh `JUDGE_TEST_ID`, and absolute external `JUDGE_ROOT` containing the required scenario CSVs. For example: `make judge PAID_JUDGE=yes JUDGE_SUITE=extraction JUDGE_TEST_ID=my-new-run JUDGE_ROOT=/absolute/private/evaluations`. The runner writes results there and may incur costs; it is never invoked by up or test. Search needs additional authorized database scope and is not supported by this shortcut; see [judge documentation](../documentation/agent-testing.md).

SDK and NuGet locking: see [dependency isolation](dependencies.md). The SDK image version matches `global.json`; npm uses `npm ci`. Mutable image tags are not digest-pinned, so bit-identical rebuilds are not promised.

## Maintain the build context

`.dockerignore` is a generated inventory of literal file exceptions, not directory-wide exceptions. Docker trims trailing slashes, so broad directory negations would expose unintended files. After adding build inputs, developers run `python scripts/containers/update_context.py` and review its diff; `--check` detects drift and `python scripts/containers/test_context.py` checks privacy examples. Python is only a development helper; an existing checkout builds with container tools alone. Regeneration is deliberate, never part of `make up`.

The synthetic offline pilot uses `SYNTHETIC_PILOT_ROOT=/src` in the test image and canonical LF bytes enforced by `.gitattributes`; its pinned SHA-256 is unchanged. A full local offline suite must also set that root to the checkout path.

## Observed checks

Local locked restore passed for all 14 projects; focused bootstrap/configuration checks passed. The full non-live suite recorded 5,799 passed, 27 skipped and one Windows sharing violation (`IOException` native code 32, reported as `labels-writer-active`) in the unchanged labeler migration test. That suite is **not green**; no retry, exclusion or weakened lock was used to conceal the failure. PostgreSQL/live gated cases remain skipped. Static checks and review do not establish Linux/container runtime behavior.

## Evidence still required

On a container-capable host, verify build, readiness, login, sample reads, restart persistence, attachments and Linux conversion, plus secret exclusion from the image. Record commands and outcomes before marking IMP-02/03 complete. No real container execution or paid call is claimed here.
