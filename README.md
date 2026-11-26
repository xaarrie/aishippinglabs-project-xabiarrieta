# Project Memory Timeline

Project Memory Timeline helps a team answer **what is known about a project, where that knowledge came from, and how it changed over time**.

Project knowledge is scattered across conversations and documents. A newer statement can correct an older one, and a fluent answer is not necessarily supported by evidence. This application preserves source entries, extracts source-grounded facts, supports explicit review and corrections, and retrieves still-valid facts to answer questions with citations and coverage warnings.

PostgreSQL is the knowledge base. The main implementation is a **.NET application with a React web interface**, a shared agent framework built over Microsoft Agent Framework, and separate evaluation tools. The Python environment at the repository root is not the main application.

[Español](README-es.md)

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

This is a conceptual flow, not a claim that every model autonomously calls tools. Hosted search exposes a read-only search tool that the model can invoke; the application enforces authorization, budgets and evidence validation. Pending review changes are not effective facts until accepted; direct extraction facts can already be effective.

## Repository map

| Path | Purpose |
| --- | --- |
| [dotnet/ProjectTimeline.sln](dotnet/ProjectTimeline.sln) | Main application solution |
| [dotnet/src/](dotnet/src/) | Web applications, business logic, agent framework, persistence and evaluation executables |
| [dotnet/tests/](dotnet/tests/) | Automated tests, including explicitly gated live-agent tests |
| [dotnet/docs/](dotnet/docs/) | Existing technical and operational guides |
| [Evaluations/](Evaluations/) | Judge scenario CSVs and evaluation artifacts |
| [evals/](evals/) | Evaluation examples and runs; distinguish synthetic examples from measured results |
| [notebooks/](notebooks/) | Python exploration notebooks |
| [pyproject.toml](pyproject.toml) and [uv.lock](uv.lock) | Python prototype dependencies |
| [documentation/](documentation/) | Reviewer documentation and translated detailed guides |

## Detailed reviewer documentation

| Topic | Guide |
|---|---|
| Restore test data and configure applications | [Installation and verified backup](installation/README.md) |
| Every persisted table and field | [Database dictionary](documentation/database.md) |
| Review and reconciliation agents | [Agent contracts and orchestration](documentation/review-agents.md) |
| Live tests, judges and new CSV scenarios | [Testing guide with per-case diagrams](documentation/agent-testing.md) |
| Telemetry, dashboard and feedback | [Monitoring](documentation/monitoring.md) |
| Requested search run | [Partial results and failure evidence](documentation/search-run.md) |
| Rubric and historical measurements | [Evaluation evidence](documentation/evaluation-evidence.md) |

## Results available without an API key

The requested search run generated **13 Human answers and 12 LLM judgments**, but exited **2** and is incomplete. All 12 recorded judgments are Good; this is **not an accuracy estimate**. Human labels remain unset. Open the linked comparison file using the evaluation viewer; see [exact instructions](documentation/search-run.md).

Historical extraction: 23 Good / 6 Bad among 29 captured cases. Historical verification: 27 Good / 18 Bad among 45 captured cases. These are model judgments, not independent human agreement or full-dataset accuracy. See [provenance and exclusions](documentation/evaluation-evidence.md).

The installation backup was restored successfully on the existing host into a new database: **11 entries, 134 facts**. A fresh-machine application startup and restored-account handoff remain unverified. Attachments are external to the database archive.

## Self-evaluation and remaining limitations

Estimated rubric score: **13–17/32**, conditional on reviewer interpretation and demonstrated dashboard/reproducibility evidence; see the criterion-by-criterion [assessment](documentation/evaluation-evidence.md). Do not award unproven bonuses for human ground truth, completed manual evaluation, retrieval tuning, log-to-dataset automation, full Compose startup or CI.

The guides provide source-linked contracts and a 21-table schema dictionary. They are not a formal proof of every application workflow restriction. The requested search evaluation remains partial because of a runtime failure with suppressed diagnostics. No retries were used to conceal that result. Screenshots/demo video and dashboard images are still to be supplied; Mermaid diagrams are embedded directly in Markdown, so draw.io is not required.

The rubric explicitly mentions a Python project. Reviewers should assess the .NET implementation transparently rather than assume that Python-specific credit applies. Hybrid retrieval is implemented, but implementation alone does not prove it is the best-performing approach.
