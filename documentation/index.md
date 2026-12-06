# Documentation index

[Español](index-es.md) · [Project README](../README.md)

Start with [the application](applications.md) → [fact lifecycle](../dotnet/docs/timeline-facts.md) → [database](database.md) → [tests](agent-testing.md) → [saved results](evaluation-evidence.md). For setup, start with [installation](../installation/README.md) and [keys](../installation/keys.md). Live model calls can incur costs; saved results and illustrations are not fresh measurements.

## Project goal and experience

- [Agentic development retrospective](agentic-development.md): the author's experiment, recovery and lessons.

## Application and operations

| Guide | Purpose |
| --- | --- |
| [Applications](applications.md) | Screens, navigation and configuration. |
| [Installation](../installation/README.md) | Setup and backup restoration. |
| [Containers](../installation/containers.md) | Docker startup and operations. |
| [Dependencies](../installation/dependencies.md) | Runtime prerequisites. |
| [Demo readiness](../installation/demo-readiness.md) | Demo preparation and limitations. |
| [Keys](../installation/keys.md) | Configure documented credentials and settings. |
| [Design system](../design/system.md) | UI design conventions. |
| [Database](database.md) | Tables and fields in application context. |
| [UI simplification specification (Spanish)](../dotnet/uisimplification.md) | Agreed scope and recorded task status; not a deployment claim. No English edition is available. |
| [Graph search requirements](../dotnet/grafsearchrequiremenest.md) | Proposal, not implemented migration. |

## Agents and fact lifecycle

| Guide | Purpose |
| --- | --- |
| [Agent framework](agent-framework.md) | Shared agent execution. |
| [Extraction and verification](extraction-verification.md) | Extraction, semantic checks and limits. |
| [Review agents](review-agents.md) | Review and reconciliation orchestration. |
| [Search agent](search-agent.md) | Retrieval and grounded answers. |
| [Timeline facts](../dotnet/docs/timeline-facts.md) | Fact lifecycle and provenance. |
| Entry-to-facts flow | Historical entry processing guide is available in [Spanish](../dotnet/docs/flujo-entrada-facts-es.md); no English edition is available. |
| [Document import](../dotnet/docs/entry-document-import.md) | Import source documents. |
| [Extraction clarifications](../dotnet/docs/entry-extraction-clarifications.md) | Resolve entry extraction questions. |
| [Clarification API](../dotnet/docs/fact-clarification-api.md) | Fact clarification endpoints. |
| [Facts initializer](../dotnet/docs/facts-initializer.md) | Initialize facts. |
| [Fact budget policy](../dotnet/docs/fact-budget-policy.md) | Bound fact-processing work. |
| [Reconciliation evidence](../dotnet/docs/fact-reconciliation-evidence.md) | Evidence for reconciliation. |
| [Token-bounded reconciliation](../dotnet/docs/token-bounded-reconciliation.md) | Reconciliation within token limits. |
| [Verified candidate continuation](../dotnet/docs/verified-candidate-continuation.md) | Continue processing verified candidates. |
| [Agentic fact search](../dotnet/docs/agentic-fact-search.md) | Fact-focused agentic retrieval. |
| [Full-text fact search](../dotnet/docs/fact-fulltext-search.md) | Search facts with full text. |
| [Information search batching](../dotnet/docs/information-search-batching.md) | Batch information searches. |
| [Unknown fact recovery](../dotnet/docs/search-unknown-fact-recovery.md) | Handle unknown search evidence. |
| [Conversation search API](../dotnet/docs/conversation-search-api.md) | Conversational search endpoints. |
| [Extraction agent](../dotnet/docs/agents/extractionagent.md) | Extraction agent details. |
| [Optimization agent](../dotnet/docs/agents/optimizationagent.md) | Optimization agent details. |
| [Search agent reference](../dotnet/docs/agents/searchagent.md) | Search agent implementation. |
| [Semantic verifier](../dotnet/docs/agents/semanticverifieragent.md) | Verifier implementation. |
| [Typed SDK contract](../dotnet/docs/sdk-typed-contract.md) | Typed agent SDK boundary. |
| [Model migration](../dotnet/docs/gpt56-luna-migration.md) | Model migration context and constraints. |
| [Model pricing](../dotnet/docs/agent-model-pricing.md) | Agent model cost configuration. |
| [Monitoring](monitoring.md) | Operational telemetry and feedback. |
| [Agent telemetry](../dotnet/docs/agent-telemetry-logfire.md) | Logfire integration. |

## Tests, evaluation and components

| Guide | Purpose |
| --- | --- |
| [Agent testing](agent-testing.md) | Tests, scenarios and judge workflows. |
| [Agent test README](../dotnet/tests/ProjectTimeline.Tests/AgentTests/README.md) | Running agent tests and their limits. |
| [Judge runs](judge-runs.md) | Seven suites and saved artifacts. |
| [Search run](search-run.md) | Saved search results and gaps. |
| [Evaluation evidence](evaluation-evidence.md) | Interpret saved human and model ratings. |
| [Historical findings](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/findings.md) | Earlier captured results and coverage gaps, not the latest package. |
| [Evaluation comparison](../dotnet/docs/evaluation-comparison.md) | Comparison viewer and evaluation formats. |
| [Evaluation test runs](../dotnet/docs/evaluation-test-runs.md) | Managed run storage and execution. |
| [Agent framework component](../dotnet/src/ProjectTimeline.AgentFramework/README.md) | Framework component usage. |
| [Business logic agents](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/README.md) | Agent component overview. |
| [Document conversion](../dotnet/src/DocumentConversion/README.md) | Document conversion component. |
| [Database migrations](../dotnet/src/ProjectTimeline.Database/Migrations/README.md) | Migration guidance. |
| [Evaluation library](../dotnet/src/ProjectTimeline.Evaluation/README.md) | Evaluation library. |
| [Evaluation labeler](../dotnet/src/ProjectTimeline.EvaluationLabeler/README.md) | Separate labeling tool. |
| [Judge runner](../dotnet/src/ProjectTimeline.JudgeTestRunner/README.md) | Managed judge execution. |
| [Additional judge suites](../dotnet/src/ProjectTimeline.JudgeTestRunner/Additional/README.md) | Additional suite details. |
| [Fact judge suites](../dotnet/src/ProjectTimeline.JudgeTestRunner/Facts/README.md) | Fact evaluation suites. |
| [Search calibration](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/README.md) | Search judge calibration. |
| [Search capture](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Capture/README.md) | Capturing search results. |
| [Telemetry component](../dotnet/src/ProjectTimeline.Telemetry/README.md) | Telemetry implementation. |
| [Trace downloader](../dotnet/src/ProjectTimeline.LogfireTraceDownloader/README.md) | Download Logfire traces. |
