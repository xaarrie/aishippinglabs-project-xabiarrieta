# Project Memory Timeline

Project Memory Timeline helps a team answer **what is known about a project, where that knowledge came from, and how it changed over time**.

Project knowledge is scattered across conversations and documents. A newer statement can correct an older one, and a fluent answer is not necessarily supported by evidence. This application preserves source entries, extracts source-grounded facts, supports explicit review and corrections, and retrieves still-valid facts to answer questions with citations and coverage warnings.

PostgreSQL is the knowledge base. The main implementation is a **.NET application with a React web interface**, a shared agent framework built over Microsoft Agent Framework, and separate evaluation tools. The Python environment at the repository root is not the main application.

One project goal is to explore autonomous coding and its limits; read the author's [agentic development retrospective](documentation/agentic-development.md), including the manual framework exception.

[Español](README-es.md)

A timeline entry is the source material; a fact is a smaller claim drawn from it. Its provenance points back to the source, so a reader can inspect the basis of an answer instead of relying on fluent wording alone.

## Start here as a reviewer

You do not need an API key to read the code, inspect scenario files, or inspect existing evaluation artifacts. Running live agents and model judges can incur OpenAI charges. Historical reports and synthetic UI examples must not be mistaken for a fresh measurement of agent quality.

| Review question | Evidence available now |
| --- | --- |
| How are facts stored, corrected and retrieved? | [Timeline facts](dotnet/docs/timeline-facts.md) |
| Where are live agent tests described? | [Agent test guide](dotnet/tests/ProjectTimeline.Tests/AgentTests/README.md) |
| How are judge runs generated? | [Managed judge runner](dotnet/src/ProjectTimeline.JudgeTestRunner/README.md) |
| How are human and model evaluations compared? | [Evaluation comparison UI](dotnet/docs/evaluation-comparison.md) |
| How is agent telemetry exported? | [Agent monitoring](dotnet/docs/agent-telemetry-logfire.md) |
| Where are scenarios? | [Evaluation datasets](Evaluations/) |

## Run with Docker

Run the Linux application and PostgreSQL stack locally: follow the [Docker installation and operations guide](installation/containers.md) for private configuration, startup, health, demo, tests and troubleshooting. It includes direct Compose commands for Windows without Make and the limits of the observed runtime checks.

## Application guide

See [applications, screens, navigation and configuration](documentation/applications.md) for the main web application and the two distinct evaluation viewers.

## Agent guides

- [Shared agent framework](documentation/agent-framework.md): SDK boundary, typed execution, optional judging and telemetry.

- [Extraction and independent semantic verification](documentation/extraction-verification.md): input/output fields, clarification, evidence and limits.
- [Search agent](documentation/search-agent.md): model-driven read-only tool calls, PostgreSQL retrieval, citations and budgets.

## Conceptual flow

```mermaid
flowchart LR
    U[User documents and conversations] --> E[Timeline entries]
    E --> X[Fact extraction and verification]
    X --> K[(PostgreSQL facts and provenance)]
    R[Explicit review and corrections] --> K
    Q[User question] --> S[Authorized retrieval]
    K --> S
    S --> A[Answer with citations and coverage warnings]
```

This is a conceptual flow, not a claim that every model autonomously calls tools. Hosted search exposes a read-only search tool that the model can invoke; the application enforces authorization, budgets and evidence validation. Completed extraction persists generated draft facts, not effective facts or embedding jobs. Review and acceptance are separate; historical direct-extraction facts can be effective when they satisfy the current eligibility rules.

## Repository map

| Path | Purpose |
| --- | --- |
| [dotnet/ProjectTimeline.sln](dotnet/ProjectTimeline.sln) | Main application solution |
| [dotnet/src/](dotnet/src/) | Web applications, business logic, agent framework, persistence and evaluation executables |
| [dotnet/tests/](dotnet/tests/) | Automated tests, including explicitly gated live-agent tests |
| [dotnet/docs/](dotnet/docs/) | Existing technical and operational guides |
| [Evaluations/](Evaluations/) | Judge scenario CSVs and evaluation artifacts |
| [notebooks/](notebooks/) | Python exploration notebooks |
| [pyproject.toml](pyproject.toml) and [uv.lock](uv.lock) | Python prototype dependencies |
| [documentation/](documentation/) | Reviewer documentation and translated detailed guides |

## Detailed reviewer documentation

Browse the [complete documentation index](documentation/index.md) or configure credentials with the [keys guide](installation/keys.md).

| Topic | Guide |
|---|---|
| Restore test data and configure applications | [Installation and verified backup](installation/README.md) |
| Every persisted table and field | [Database dictionary](documentation/database.md) |
| Review and reconciliation agents | [Agent contracts and orchestration](documentation/review-agents.md) |
| Live tests, judges and new CSV scenarios | [Testing guide with per-case diagrams](documentation/agent-testing.md) |
| Telemetry, dashboard and feedback | [Monitoring](documentation/monitoring.md) |
| All seven judge suites | [Saved judge runs and artifacts](documentation/judge-runs.md) |
| Requested search run | [Saved search results and gaps](documentation/search-run.md) |
| Human and model measurements | [Evaluation evidence](documentation/evaluation-evidence.md) |
