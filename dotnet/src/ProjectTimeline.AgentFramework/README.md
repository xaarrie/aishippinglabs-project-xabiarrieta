# Structured agent execution

Explicit structured runs use `ICustomAgent.RunAsync<T>(message, options, cancellationToken)` and return a `StructuredAgentResult<T>`. Its `Result` is extracted once before the run returns; `Response`, `Messages`, and `Text` expose the original SDK response. The simpler typed overloads without `StructuredAgentRunOptions` retain the SDK's `AgentResponse<T>` behavior.

Custom implementations that already captured an extraction exception can use `StructuredAgentResult<T>.FromException` to expose that same failure on `Result` without re-running extraction; the built-in adapters continue to reject extraction failures before returning.

`ValidateResponse` runs at the chat response boundary, before extraction. It may run more than once for a run. Contracts that extract a typed value during admission can supply `ExtractAdmittedResult` to reuse it; that callback must verify that the aggregate corresponds to the admitted value. Other contracts use the copied, read-only serializer options for one final SDK extraction. Cancellation, host policy, budgets, and tool-event reporting remain the responsibility of the agent wrapper.
