# Shared agent framework
[README](../README.md) · [Español](agent-framework-es.md)

## Architecture

The project does not implement an LLM runtime from scratch. It wraps Microsoft Agent Framework agents and adds application-owned execution policy, structured admission, function-call tracking, budgets and telemetry.

```mermaid
flowchart TD
    Domain[Domain agent and validated input] --> Wrapper[LocalCustomAgent or LocalCustomHarnessAgent]
    Wrapper --> Policy[Application run policy and telemetry]
    Wrapper --> Client[CustomOpenAIClient]
    Client --> Budget[Provider admission and accounting]
    Budget --> SDK[Microsoft Agent Framework]
    SDK --> Model[OpenAI model]
    SDK --> Tools[Explicitly registered application tools]
```

An agent is the configured model-facing worker: its instructions and registered tools determine the task it can attempt. The wrapper is the application layer around that worker, not a second model. It provides a common place to apply execution policy and tracing while domain agents still decide what input, output and tools they need.

A harness is another execution wrapper used by some agents; here it applies the ambient budget on all its run paths. Admission means checking that input or a response satisfies the required contract before continuing. Passing those checks establishes shape and boundary rules, not the truth of a model's answer.

## Components and contracts

| Component | Responsibility |
|---|---|
| [Reusable LocalCustomAgent](../dotnet/src/ProjectTimeline.AgentFramework/LocalCustomAgent.cs) | Holds the SDK AIAgent and delegates provider creation and execution policy through interfaces |
| [BusinessLogic wrapper](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/LocalCustomAgent.cs) | Installs application telemetry and ambient-budget run policy |
| [Harness wrapper](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/LocalCustomHarnessAgent.cs) | Harness-based execution with the ambient budget on all three run paths |
| [CustomOpenAIClient](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/CustomOpenAIClient.cs) | Creates SDK/harness agents and wraps provider calls with accounting, admission and native telemetry |
| [Execution budget](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/AgentExecutionBudget.cs) | Optional provider-attempt, output, context and elapsed-time bounds |
| [Model policy](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/AgentModelPolicy.cs) | Model identity and admission policy constants |

Call `Init` with name, model, instructions and explicit tools before running. Inferred typed `RunAsync<T>(message)` and `RunAsync<T>(message, ct)` return `AgentResponse<T>`. Explicit `RunAsync<T>(message, StructuredAgentRunOptions, ct)` returns `StructuredAgentResult<T>` with a precomputed `Result`.

For the explicit structured overload, both wrappers call the non-generic SDK run to preserve the supplied schema, then use shared extraction. The inferred typed overload calls the SDK's typed run directly. Admission validation precedes extraction; optional `ExtractAdmittedResult` reuses an admitted projection after binding it to the final aggregate, rather than deserializing it twice. Invalid/null extraction is rejected. See the [technical contract](../dotnet/src/ProjectTimeline.AgentFramework/README.md) for validation, cancellation and error details.

In the standard wrapper, text/inferred paths request the whole-run budget but the explicit structured overload does not. The harness wrapper applies the ambient budget to all paths. Domain-level timeouts and validators still matter: these APIs are not interchangeable guarantees.

Tool-call and result events are emitted **after successful response completion**, in message order, correlated by call ID. They are not real-time callbacks. Tool availability is chosen by each domain agent: extraction/verifier register none; hosted search exposes one; review optimization registers several read-only tools.

## Isolation and limits

Harness web search is disabled. Isolation disables file memory, skills, todo and agent-mode providers; file access/background agents are unconfigured. This does not replace application authorization or data validation.

Explicit-key provider construction disables SDK retries and sets a 90-second network timeout. Injected chat clients may retry internally. Ambient budgets are opt-in; without a scope the leaf forwards transparently. Failed attempts still consume admission. Bounded streaming is unsupported. Cancellation does not guarantee provider billing has stopped.

The checked-in model policy currently names `gpt-5.6-luna`; its context/input/output constants are 1,050,000/922,000/128,000 tokens with 2,048 admission-headroom tokens. These are application configuration constants, **not a verified provider-availability claim**, and individual operations impose tighter caps. Initialization can receive model names; unknown models use fallback input-budget settings. Check availability for your account before spending on evaluations.

## Optional framework judge

[JudgeAgent](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/JudgeAgent.cs) creates a separate tool-free agent. Its input combines prior output, evaluation criteria and formatted tool names/arguments; this formatting does not include tool results. Output `JudgeFeedback` contains `Criteria` and overall `Feedback`; each criterion contains `CriterionDescription`, `Passed`, `Judgement`. This is not automatically invoked after every agent execution and is distinct from the scenario-specific judge runner.

For example, a caller can ask the judge whether an extraction met a criterion after the extractor has answered. That feedback evaluates a run; it does not itself accept a fact. The semantic verifier in the extraction flow instead checks proposed claims against the frozen source before completion. Neither role guarantees that a model's conclusion is correct.

Review optimization is another explicit facility, not generic self-improvement of every agent. [TimelineFactOptimizationAgent](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactOptimizationAgent.cs) uses an isolated harness, strict responses, read-only tools, serialized shared-runner access and a no-send measurement path.

## Monitoring inherited by agents

[AgentTelemetryOptions](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/AgentTelemetryOptions.cs) controls native content capture, which defaults **on**. [Web host registration](../dotnet/src/ProjectTimeline.UI.WebApi/Program.cs) calls [AddLogfireTelemetry](../dotnet/src/ProjectTimeline.UI.WebApi/LogfireTelemetry.cs), providing shared policy even when export is disabled.

Logfire OTLP export is opt-in and requires endpoint plus token. The host subscribes to application/native sources and applies privacy processors before export. Use `Logfire__CaptureAgentContent=false` to opt out of content capture; do not assume that flag alone suppresses all SDK exception text outside the host's export boundary. Questions, answers and tool data can contain project information. Inspect the [monitoring guide](../dotnet/docs/agent-telemetry-logfire.md) before enabling external export.

Using the common framework makes instrumentation available; it does not prove every executable configures an exporter or every run appears in a dashboard. No new dashboard or live-model verification is claimed here.
