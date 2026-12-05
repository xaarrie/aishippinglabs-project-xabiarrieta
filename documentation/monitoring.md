# Monitoring and feedback
[Español](monitoring-es.md) · [Home](../README.md) · [Testing](agent-testing.md)

The web host integrates OpenTelemetry traces with Logfire via OTLP HTTP/protobuf. Export is **off unless both endpoint and token are configured**; instrumentation in the shared framework does not prove a particular run was exported or a dashboard is operational. See [host configuration and privacy](../dotnet/docs/agent-telemetry-logfire.md), [registration](../dotnet/src/ProjectTimeline.UI.WebApi/LogfireTelemetry.cs) and [framework](agent-framework.md).

```mermaid
flowchart LR
  U[Approved web request] --> H[HTTP root] --> S[Agent cost session] --> A[Agent wrapper]
  A --> N[Native invocation chat tool spans] --> P[Privacy processors] --> O[OTLP batch exporter] --> L[Logfire project dashboard]
```

A trace helps follow an execution through its recorded spans, such as a request and an agent run. It is operational evidence about that execution, not a judge's quality rating: a visible trace does not establish that an answer is correct. Conversely, an absent trace can reflect the export or sampling limits described below rather than proving the agent did not run.

## Configuration and access

Choose the project's region and inject `Logfire__Endpoint` as `https://logfire-eu.pydantic.dev/v1/traces` or `https://logfire-us.pydantic.dev/v1/traces`, and `Logfire__Token` via private secret management. Optional `Logfire__ServiceName` defaults to `ProjectTimeline.WebApi`. Content capture defaults **on**; set `Logfire__CaptureAgentContent=false` before sensitive work. Never publish tokens or production data. Even with capture disabled, other subscribers must implement equivalent exception filtering. An endpoint without token or vice versa fails startup. A configuration change requires an approved host restart; ordinary startup also initializes the database.

Access the Logfire project associated with the token using your organization's authorized account and select the configured service. After an approved request inspect `HTTP request` → `agent.session` → `agent.run`/`agent.harness.run` → native `invoke_agent`, `chat`, and `execute_tool` spans where present. Dashboard access and live delivery were **not verified** here. Sampling, disabled export and sanitized dropped spans can yield gaps. No outgoing HTTP, database, metrics or log exporter is claimed. With capture on, prompts, responses and tool data can be exported; privacy filtering is not a secret detector.

**Image placeholder:** add an approved, redacted Logfire trace/dashboard screenshot here manually; no screenshot is supplied.

## Coverage and processing

The web host supplies a shared capture policy for extraction, semantic verification, review and Search Facts. Standard and harness wrappers provide run spans and automatic cost sessions; direct factory consumers such as JudgeAgent have native spans but no automatically invented wrapper span/session. Other executables need their own exporter; raw clients and streaming are not automatically accounted for. `agent.session` reports provider calls, token counts and estimated cost only when known; unknown pricing/usage is not zero and estimates are not invoices. Outside Development, parent-based sampling preserves upstream decisions. Outside Development, allowlist processors sanitize HTTP and native metadata before batching; unsafe events or links can cause a span to be dropped. Full details and offline fake-transport tests are in the [telemetry guide](../dotnet/docs/agent-telemetry-logfire.md).

### Development tracing boundary

In `Development`, the web host samples children of unsampled parents and retains HTTP and native span names, attributes, events, links and exception details subject to the export boundary. Startup overrides the process-wide OpenTelemetry attribute, event, link and value-length limits to `Int32.MaxValue`, including externally supplied lower values; this affects other telemetry in that Development process. Production does not change these variables.

Before sending, an HTTP/protobuf schema boundary redacts configured credentials and recognized credential fields and patterns, including nested JSON. This is not a general secret detector: use **synthetic, credential-free data only**. Requests over 8 MiB, unknown protobuf fields, unsupported encoding, opaque non-UTF-8 attribute bytes and malformed configured connection strings fail closed; the host logs a generic rejection. This is not unlimited capture and is not a guarantee that unknown secrets cannot escape. Independent safety verification and live delivery remain unverified.

### Standalone judge runner

The [judge runner](../dotnet/src/ProjectTimeline.JudgeTestRunner/README.md) has a separate opt-in provider and does not start WebApi. Set both `Logfire__Endpoint` and the write-only `Logfire__Token`; the read key is not used. Its spans cover run, suite, case and actual capture/judge phases, with a generated run ID and bounded metadata rather than test IDs or private paths. Known budget rejections can carry their measured counter, request and limit; absence of a measurement does not establish a cause. Development uses the same fail-closed serialized boundary and process-wide startup limits; use synthetic data only. The runner enables agent content capture only in Development, subject to its capture setting; other environments keep it off. Flush and disposal are best-effort, and live delivery has not been verified.

## Feedback and datasets

Fact generation has explicit user feedback and review paths; see [generation feedback tests](../dotnet/tests/ProjectTimeline.Tests/TimelineFactGenerationFeedbackTests.cs) and [application guide](applications.md). This demonstrates application feedback mechanisms, not a verified Logfire feedback dashboard or completed human evaluation. The comparison viewer separately saves Human ratings and LLM corrections in local JSONL; see [testing guide](agent-testing.md). No evidence found here establishes an automatic pipeline converting monitoring logs into ground-truth datasets and running evaluation. Treat that bonus as unproven, not as an implemented capability.

**Image placeholder:** add an approved, redacted example of feedback or a trace detail here manually.
