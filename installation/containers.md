# Container build (IMP-02)

[Español](containers-es.md)

Status: prepared for external validation. Docker/Podman were unavailable on the authoring host. No image build, Linux startup, conversion or database integration is claimed. IMP-02 stays unchecked until those checks pass. Compose and automatic demonstration setup belong to IMP-03.

## Build

From the repository root, with Docker and network access to public image/package registries:

```sh
docker build --tag project-timeline:local .
```

The Node stage uses the npm lockfile and builds React. The SDK stage publishes .NET 10 with that output already in `wwwroot`, skipping the duplicate frontend build. The final stage contains ASP.NET runtime and published files, not Node or the SDK. Image tags receive upstream updates; digest pinning and NuGet lock enforcement remain IMP-06, so byte-identical rebuilds are not promised.

The allowlisted context excludes local configuration, IDE caches, database backups, evaluations and generated output. The project explicitly includes launch settings; the build supplies an empty placeholder instead of copying developer profiles. Never pass secrets as build arguments or copy a private environment file into the context.

## Runtime prerequisites

Provide an external PostgreSQL instance with the pgvector extension available (for example a separately managed `pgvector/pgvector:pg17` container). No database is provisioned by this Dockerfile. Startup applies migrations and needs appropriate database privileges. Do not point a smoke test at a production database.

Create a private environment file **outside the repository** containing these keys, with your own values:

- `ConnectionStrings__ProjectTimeline`: database connection string; use a container-reachable host, not container-local `localhost`.
- `Authentication__SigningKey`: private signing key meeting application validation.
- `PROJECT_TIMELINE_ADMIN_PASSWORD`: required to initialize the first administrator on an empty database. Follow existing [installation instructions](README.md) for access; no demo credentials are baked in.
- `Recovery__BaseUrl`: externally reachable application URL if recovery is used.
- Provider configuration: supply separately when enabling model-backed operations; no model call is part of image verification.

```sh
docker run --rm --name project-timeline -p 8080:8080 \
  --env-file /absolute/private/path/project-timeline.env \
  --mount type=volume,src=project-timeline-artifacts,dst=/data/artifacts \
  --mount type=volume,src=project-timeline-recovery,dst=/data/recovery \
  project-timeline:local
```

The image runs as the .NET image's non-root `APP_UID`. Existing/bind-mounted storage must be writable by that user. Attachments and recovery outbox are separate persistent volumes; the database backup does not contain attachments. Recovery files contain sensitive reset links: restrict access and retention. Removing the application container must not remove these volumes.

## Required acceptance evidence

On a container-capable host: build the image; confirm `/` serves the bundled UI; verify database migration/startup, login and a non-model read against an isolated database; verify attachment write/read across restart and Linux PDF/DOCX conversion. Check that private configuration is absent from context/image, the process is non-root and failed startup exposes no secrets. Record commands, versions and outcomes before checking IMP-02. Installing host tooling, running paid evaluations and deleting persistent storage are not implicit steps.
