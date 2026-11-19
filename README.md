# Project Timeline MVP

The Web API hosts the production React bundle and the layered .NET 10 application. Run one process for local development.

## Quick path

These are operator instructions for a new development setup. An isolated source copy with empty dependency caches passed installation, Release build and authenticated startup on the existing Windows development host; SDK/PostgreSQL installation on a new machine remains unverified. Do not run these steps against an existing application database merely to check the build.

1. Install the .NET 10 SDK, Node.js/npm, PostgreSQL and official pgvector server files. Follow the [timeline facts deployment guide](dotnet/docs/timeline-facts.md) for extension permissions and migration review.
2. Explicitly select a new empty development database, or obtain backup and migration approval for an existing database. Inject `ConnectionStrings__ProjectTimeline` and an `Authentication__SigningKey` of at least 32 characters privately. Never commit either value. Preserve existing facts; no reset or regeneration is a setup step.
3. On the first empty database only, set `PROJECT_TIMELINE_ADMIN_PASSWORD` to create `x.arrieta@ibernova.com`. There is no password fallback. A missing value logs an explicit initialization error and creates no administrator.
4. Run `npm ci --prefix dotnet/src/ProjectTimeline.UI.WebApi/ClientApp`, then `dotnet restore dotnet/ProjectTimeline.sln`. These commands require dependency access; normal Web API builds regenerate `wwwroot` assets.
5. Only after schema/deployment approval, run `dotnet run --project dotnet/src/ProjectTimeline.UI.WebApi` and open the URL printed by ASP.NET Core. Startup migrates and seeds the selected database; it is not a read-only installation check.

## API and authorization

JWTs contain role claims. `/api/admin/*` requires the `Administrator` policy. Project, timeline, entry, and artifact endpoints check owner or participant access; project writes require owner, Creator, or Contributor behavior. Password hashes are never returned by DTOs. Artifact paths are normalized and confined below the configured base path. Administrators are authorized by the same centralized project predicates for every descendant resource, including projects they do not own or participate in.

## Password recovery

`POST /api/auth/recovery` always returns a generic acknowledgement. For an active account it creates a one-time token that expires after `Recovery:LifetimeMinutes` (30 by default), stores only its SHA-256 representation, and sends a recovery link to the configurable local outbox. `POST /api/auth/recovery/reset` accepts the token and a new password; successful reset invalidates the token and stores a PBKDF2 password hash. Tokens, passwords, and hashes are never returned or logged.

Set `Recovery__BaseUrl` and `Recovery__OutboxPath` for local development. The default provider writes JSON messages to `recovery-outbox` beside the application. Inspect that directory during development to copy the link into the hosted UI's **Reset password** form; do not commit outbox files or paste their secret values into logs, source, or documentation. The UI supports both request and reset journeys.

## OData

`/odata/Projects` is served by ASP.NET Core OData with a convention EDM. Supported options are `$select`, `$filter`, `$orderby`, `$top`, `$skip`, and `$count`; server page size and `$top` are capped at 100. The project query is authorization-filtered before OData applies client query options.

## Database

PostgreSQL schema creation starts with `dotnet/src/ProjectTimeline.Database/Migrations/202610010001_InitialCreate.cs`; timeline facts additionally require official pgvector server files and per-database extension creation. Runtime initialization uses `MigrateAsync()` only and schema failure is fatal. Back up and review migration SQL offline before applying it to an explicitly selected database. See the [deployment, configuration, backfill and opt-in test guide](dotnet/docs/timeline-facts.md); never pass connection passwords on the command line or reset/drop the application database as a deployment shortcut.

Development seeding is separate and secret-gated. No credentials are stored in source control.

## Hosted UI workflows

`dotnet/src/ProjectTimeline.UI.WebApi/ClientApp` is the React source project. Run `npm ci --prefix dotnet/src/ProjectTimeline.UI.WebApi/ClientApp` followed by `npm run build --prefix dotnet/src/ProjectTimeline.UI.WebApi/ClientApp` to reproduce the committed `wwwroot` assets. The Web API project also runs this build before a normal .NET build; `dotnet run --project dotnet/src/ProjectTimeline.UI.WebApi` serves the committed bundle without a separate frontend server. The hosted UI contains sign-in, recovery request/reset, profile name/password maintenance, administrator user CRUD/deactivation, project creation/listing, participant add/update/remove, timeline and entry CRUD, and artifact upload/list/download controls. All calls use the Web API and the bearer token.

Use **Project conversation** (`/search`) for follow-up questions on a project's canonical timeline; the timeline sidebar remains available for single-question search. See the [conversation and hybrid retrieval contract](dotnet/docs/conversation-search-api.md).

For cached-dependency backend verification without rebuilding UI assets, use `dotnet build dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore -p:SkipClientBuild=true`. This does not prove a fresh installation or application startup.

## AI/RAG and merge review foundation

The business layer publishes provider-neutral `IRagIndexService`, `IRagQueryService`, and `ILifecycleAnalysisService` contracts plus request/read models. Their protected API routes deliberately return `501 Not Implemented` until a provider is selected; no live AI behavior is claimed. `IMergeReviewService` and its protected timeline routes persist review requests and support `Open`, `Approved`, `Rejected`, and `Closed` status transitions after the same project authorization checks as timeline writes.

## Verification

Run the commands in `odd/tasks/project-timeline-mvp.md`. The canonical tracker records original evidence without alteration, reopened corrective tasks, and final correction evidence. The complete mirror is `odd/project-timeline-mvp/tasks`.
