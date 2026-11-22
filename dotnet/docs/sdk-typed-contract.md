# SDK contracts and request budgets

Business response classes/schemas and tool declarations define the application contracts. SDK transport metadata is not a second application schema.

The shared request pipeline accepts SDK-owned `ChatCompletion` and `ChatToolCall` representations through the SDK serializer. It copies and counts their complete JSON, including extension metadata, instead of maintaining a duplicate list of allowed SDK fields. Adding metadata such as an empty `annotations` array does not invalidate a tool continuation.

This does not disable typed response validation, tool argument checks, scoped authorization, evidence validation, provider-call caps, output limits or deadlines. Configured input-token admission still counts every continuation. The strict snapshot retains its 1 MiB copy bound, depth checks and cancellation; arbitrary raw CLR objects and unsupported content such as audio are not silently admitted.

`AgentInputBudgetException` is not a spending-limit signal. Its `Reason` distinguishes `InputLimit`, `UnsupportedRequest` and `InvalidRequest`. Increasing a token allowance cannot repair a rejected request shape.

Offline regression coverage: `SdkMetadataContractTests` exercises search and isolated reconciliation through the actual SDK with intercepted HTTP, proves metadata contributes to counting, and checks that stored facts stay unchanged. This is not live model quality evidence.
