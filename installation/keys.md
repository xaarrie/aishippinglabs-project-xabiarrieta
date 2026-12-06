# Keys and configuration: choose the process first

[Español](keys-es.md) · [Installation](README.md) · [Applications](../documentation/applications.md) · [Containers](containers.md)

These examples are **illustrations, not working credentials**. Do not execute them as a setup or test. For real deployments, inject strong, independently generated secrets through an approved secret manager or private process environment. Never commit them or place them in commands, shell history, screenshots, logs or shared artifacts. A shell variable is inherited only by processes launched from that session; the Web API, judge and downloader are separate processes.

## Start with the component

1. For the Web API, prepare an authorized PostgreSQL database with pgvector and a backup. Startup can apply migrations and initialize data. Supply its connection and signing key privately; add the bootstrap password only for an empty user table. See [application startup](../documentation/applications.md) and [database setup](../dotnet/src/ProjectTimeline.Database/DatabaseSetup.cs).
2. Supply `OPENAI_API_KEY` separately to each process performing authorized live model work. Calls, including embeddings and reviews with background processing off, can cost money. A viewer or labeler does not need the key. Do not run a paid call merely to check configuration.
3. For optional telemetry, choose the correct write or read token below. For tests, use the separate gates and dedicated test connection; never point them at an application database.

For a **disposable illustration only**, these set invalid placeholders in the current shell; they do not launch anything. Real values should come from private injection, not typed commands. Restart the target process after changing its environment.

```powershell
$env:OPENAI_API_KEY = 'INVALID-EXAMPLE-NOT-A-KEY'
$env:ConnectionStrings__ProjectTimeline = 'Host=invalid.example;Database=illustration;Username=invalid;Password=INVALID'
$env:Authentication__SigningKey = 'INVALID-EXAMPLE-NOT-A-REAL-SIGNING-KEY-0000'
```

```sh
export OPENAI_API_KEY='INVALID-EXAMPLE-NOT-A-KEY'
export ConnectionStrings__ProjectTimeline='Host=invalid.example;Database=illustration;Username=invalid;Password=INVALID'
export Authentication__SigningKey='INVALID-EXAMPLE-NOT-A-REAL-SIGNING-KEY-0000'
```

`Authentication__SigningKey` must have at least 32 characters; length alone does not make a key secure. `PROJECT_TIMELINE_ADMIN_PASSWORD` creates the initial administrator only when the user table is empty. It does **not** reset restored accounts: obtain access privately from the owner or use the recovery workflow, not a stored hash.

## Configuration loading is not universal

A repository `.env` does not mean every executable loads it. Inject into the actual launching process. For the Web API, use the normal host configuration and avoid a launch profile accidentally overriding your target; see [applications](../documentation/applications.md). The [judge runner](../dotnet/src/ProjectTimeline.JudgeTestRunner/README.md) can explicitly load one JSON or launch-settings file: environment overrides the documented JSON key/connection and Logfire settings; a launch profile with `OPENAI_API_KEY` must be unambiguous. For runner Logfire settings, environment overrides root, which overrides the selected profile. Do not assume this precedence for other executables. The [search calibration tool](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/README.md) uses the launching environment only, with no automatic `.env`, appsettings or user-secret loading. The initializer requires an explicit connection even for dry-run. Consult each tool's guide before relying on any other precedence.

## Docker: private file and aliases

Compose interpolation uses an explicit private file. Copy the supplied `installation/container.env.example` to a restricted location **outside** the checkout and edit it privately, following [container setup](containers.md); do not paste secrets into commands or share rendered Compose output. The example below is a nonfunctional file shape, **not real values**:

```text
POSTGRES_PASSWORD=INVALID-EXAMPLE-NOT-A-PASSWORD
CONNECTION_STRING=Host=db;Database=projecttimeline;Username=projecttimeline;Password=INVALID-EXAMPLE-NOT-A-PASSWORD
SIGNING_KEY=INVALID-EXAMPLE-NOT-A-REAL-SIGNING-KEY-0000
ADMIN_PASSWORD=INVALID-EXAMPLE-NOT-A-PASSWORD
```

Compose maps `CONNECTION_STRING` to `ConnectionStrings__ProjectTimeline`, `SIGNING_KEY` to `Authentication__SigningKey`, and `ADMIN_PASSWORD` to `PROJECT_TIMELINE_ADMIN_PASSWORD`; `POSTGRES_PASSWORD` configures the database container. Real database passwords in both places must match; apply Compose and Npgsql quoting rules. Set `ENV_FILE` to the absolute private file path in the launching shell, for example:

```powershell
$env:ENV_FILE = 'C:\invalid-example\outside-repo\container.env'
```
```sh
export ENV_FILE='/invalid-example/outside-repo/container.env'
```

The path is a placeholder, not a created file. `ENV_FILE` is used by the Make targets; direct Compose commands must pass `--env-file` explicitly as shown in [containers](containers.md). The supplied Compose configuration fixes background processing off; putting the OpenAI key in the private file does not automatically forward it to the app. Docker startup also changes database state; do not start it against unapproved data.

## Examples for test and telemetry processes

**Hypothetical only; do not execute.** These invalid placeholders cannot connect or authenticate. For real PostgreSQL integration tests, obtain explicit approval for a dedicated disposable test database/server and inject its separate connection privately; never use the application database. The test gate remains off unless separately enabled; these examples do not enable tests or invoke a provider. The invalid telemetry endpoint illustrates the shape only: real export requires an approved regional endpoint. Write and read tokens belong to different consumers; do not set both in one process unless it actually needs both.

```powershell
$env:PROJECT_TIMELINE_FACTS_TEST_CONNECTION = 'Host=invalid.example;Database=postgres;Username=invalid;Password=INVALID'
$env:Logfire__Endpoint = 'https://invalid.example/v1/traces'
$env:Logfire__Token = 'INVALID-EXAMPLE-WRITE-TOKEN'
$env:LOGFIRE_READ_TOKEN = 'INVALID-EXAMPLE-READ-TOKEN'
```

```sh
export PROJECT_TIMELINE_FACTS_TEST_CONNECTION='Host=invalid.example;Database=postgres;Username=invalid;Password=INVALID'
export Logfire__Endpoint='https://invalid.example/v1/traces'
export Logfire__Token='INVALID-EXAMPLE-WRITE-TOKEN'
export LOGFIRE_READ_TOKEN='INVALID-EXAMPLE-READ-TOKEN'
```

## Example value for each setting

These are values for recognition, not a deployment recipe: use only the settings relevant to the selected consumer. Secret and path placeholders are unusable; numeric, boolean and model examples are illustrative, not permission to run anything. See the purpose table below for defaults, constraints and aliases. In particular `LOGFIRE_TOKEN` is the documented selected-profile alias, not a universal substitute.

<!-- setting-examples -->
| Setting | Illustrative value |
|---|---|
| `ADMIN_PASSWORD` | `INVALID-EXAMPLE-NOT-A-PASSWORD` |
| `APP_PORT` | `18080` |
| `Authentication__SigningKey` | `INVALID-EXAMPLE-NOT-A-REAL-SIGNING-KEY-0000` |
| `CONNECTION_STRING` | `Host=db;Database=projecttimeline;Username=projecttimeline;Password=INVALID` |
| `ConnectionStrings__ProjectTimeline` | `Host=invalid.example;Database=illustration;Username=invalid;Password=INVALID` |
| `DOTNET_ENVIRONMENT` | `Production` |
| `ENV_FILE` | `/invalid-example/outside-repo/container.env` |
| `JUDGE_ROOT` | `/invalid-example/evaluations` |
| `JUDGE_SUITE` | `extraction` |
| `JUDGE_TEST_ID` | `illustration-only` |
| `LOGFIRE_READ_TOKEN` | `INVALID-EXAMPLE-READ-TOKEN` |
| `LOGFIRE_TOKEN` | `INVALID-EXAMPLE-WRITE-TOKEN` |
| `Logfire__CaptureAgentContent` | `false` |
| `Logfire__Endpoint` | `https://invalid.example/v1/traces` |
| `Logfire__ReadToken` | `INVALID-EXAMPLE-READ-TOKEN` |
| `Logfire__ServiceName` | `Illustration.Service` |
| `Logfire__Token` | `INVALID-EXAMPLE-WRITE-TOKEN` |
| `OPENAI_API_KEY` | `INVALID-EXAMPLE-NOT-A-KEY` |
| `PAID_JUDGE` | `no` |
| `PGDATABASE` | `illustration` |
| `PGHOST` | `invalid.example` |
| `PGPORT` | `5432` |
| `PGUSER` | `invalid` |
| `POSTGRES_PASSWORD` | `INVALID-EXAMPLE-NOT-A-PASSWORD` |
| `PROJECT_TIMELINE_ADMIN_PASSWORD` | `INVALID-EXAMPLE-NOT-A-PASSWORD` |
| `PROJECT_TIMELINE_DEMO` | `false` |
| `PROJECT_TIMELINE_FACTS_POSTGRES_TESTS` | `0` |
| `PROJECT_TIMELINE_FACTS_TEST_CONNECTION` | `Host=invalid.example;Database=postgres;Username=invalid;Password=INVALID` |
| `PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS` | `0` |
| `RECOVERY_BASE_URL` | `http://invalid.example:18080` |
| `SIGNING_KEY` | `INVALID-EXAMPLE-NOT-A-REAL-SIGNING-KEY-0000` |
| `SYNTHETIC_PILOT_ROOT` | `/invalid-example/checkout` |
| `TimelineFacts__ExtractionModel` | `gpt-5.6-luna` |
| `TimelineFacts__MaxJobsPerCycle` | `10` |
| `TimelineFacts__PollSeconds` | `15` |
| `TimelineFacts__ProcessingEnabled` | `false` |

## Reference: names, purpose and consumer

Double underscores are environment spellings of nested .NET configuration keys, for example `ConnectionStrings:ProjectTimeline`. Inject secrets privately, including connection strings containing passwords.

| Name | Consumer and purpose |
|---|---|
| `ConnectionStrings__ProjectTimeline` | Web API, initializer and search judge: authorized PostgreSQL connection. Initializer requires explicit host, database and username, even in dry-run. |
| `Authentication__SigningKey` | Web API: token signing secret, at least 32 characters. |
| `PROJECT_TIMELINE_ADMIN_PASSWORD` | Database initializer: bootstrap password only for an empty user table. |
| `OPENAI_API_KEY` | Live agents, embeddings, initializer apply and judges: provider credential; not needed by dry-run initializer or offline viewers. |
| `PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS` | Live-agent test gate; `1` enables the gated tests, which may incur costs. |
| `PROJECT_TIMELINE_FACTS_POSTGRES_TESTS` | PostgreSQL integration test gate; `1` opts in. |
| `PROJECT_TIMELINE_FACTS_TEST_CONNECTION` | Dedicated disposable-test PostgreSQL connection; explicit host, username and `Database=postgres`. Tests skip before connecting unless the gate is `1`; never use application credentials. |
| `Logfire__Endpoint`, `Logfire__Token` | Web API and judge runner: full regional HTTPS `/v1/traces` endpoint and raw **write** token, without `Bearer`. Both required for export. |
| `Logfire__ServiceName` | Optional export label; Web API default `ProjectTimeline.WebApi`. |
| `OTEL_EXPORTER_OTLP_*` | Generic OTLP environment options are not a substitute for the explicit Logfire endpoint and token; the configured trace endpoint is used as-is. |
| `Logfire__CaptureAgentContent` | Web API defaults to `true`, including production; `false` opts out of content capture. Judge runner defaults on in Development and disables content capture in other environments. Export can disclose sensitive content; review [monitoring](../documentation/monitoring.md). |
| `DOTNET_ENVIRONMENT` | Judge runner reads the launching environment; `Development` permits content capture with the above option. It does not read this setting from its explicit config file. |
| `LOGFIRE_TOKEN` | Judge runner's documented write-token alias in a selected launch profile. |
| `LOGFIRE_READ_TOKEN`, `Logfire__ReadToken` | Trace downloader's **read** token; explicit JSON may instead supply `Logfire:ReadToken`. Write and read tokens are not interchangeable. See [downloader](../dotnet/src/ProjectTimeline.LogfireTraceDownloader/README.md). |
| `TimelineFacts__ProcessingEnabled` | Web API background processing; default `false`. Enabling can trigger paid work; review requests can bill even when off. |
| `TimelineFacts__ExtractionModel` | Background extraction/initializer model, default `gpt-5.6-luna`; not the review model. Assigned old jobs retain their model; see [migration](../dotnet/docs/gpt56-luna-migration.md). |
| `TimelineFacts__MaxJobsPerCycle`, `TimelineFacts__PollSeconds` | Background processor: defaults 10 and 15 seconds, clamped to 1–100 and 1–300 respectively. |
| `ENV_FILE`, `CONNECTION_STRING`, `SIGNING_KEY`, `ADMIN_PASSWORD`, `POSTGRES_PASSWORD` | Docker/Make private-file path and Compose aliases described above. |
| `APP_PORT`, `RECOVERY_BASE_URL` | Compose host port (default 8080) and recovery base URL (default `http://localhost:8080`); adjust to the actual local URL. |
| `PROJECT_TIMELINE_DEMO` | Compose/Web API opt-in synthetic demo seed, default `false`; existing projects are not overwritten. |
| `PAID_JUDGE`, `JUDGE_SUITE`, `JUDGE_TEST_ID`, `JUDGE_ROOT` | Make judge controls: explicit `PAID_JUDGE=yes`, suite `extraction` or `validation`, fresh ID and external writable root with required CSVs. Approval and key are separate prerequisites. |
| `PGHOST`, `PGPORT`, `PGUSER`, `PGDATABASE` | PostgreSQL client tools: select host, port, user and database; use protected authentication. See [installation](README.md). |
| `SYNTHETIC_PILOT_ROOT` | Local full offline test suite: checkout path; test image sets `/src`. |

Budget limits are not API credentials or an invitation to invent environment names. The [budget policy](../dotnet/docs/fact-budget-policy.md) describes four attempted searches at most (or a lower configured limit), while [research options](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactResearchOptions.cs) are server-owned bounds. No general environment override is established here. An exhausted budget is not proof of an empty result.

For detailed test prerequisites and cost boundaries see [tests and judges](../documentation/agent-testing.md), [timeline facts](../dotnet/docs/timeline-facts.md) and [Logfire telemetry](../dotnet/docs/agent-telemetry-logfire.md). Examples in this guide have not been executed.
