# GPT-5.6 Luna defaults and admission

Application chat defaults use `gpt-5.6-luna`, centralized in `AgentModelPolicy`; embeddings remain `text-embedding-3-small` at 1536 dimensions. Explicit CLI/configuration model overrides remain authoritative. No live availability or quality is established by offline tests.

## Input capacity versus operation limits

The published model context is 1,050,000 tokens, with a separate maximum input of 922,000 and maximum output of 128,000. Admission uses `min(maximumInput, context - reservedOutput - safetyMargin)` on every turn. Existing operation output caps (for example search 1,500), call/tool limits, deadlines, evidence limits and the strict snapshot copy bound remain unchanged. Search previously had no opted-in input-token admission; it now uses this explicit model policy. Reconciliation planning and continuation allowances use the same separate input ceiling.

The existing counter remains a conservative six-units-per-serialized-UTF-8-byte bound, **not an exact provider tokenizer**. Increasing the model ceiling does not make its estimate equal to actual usage. Physical memory/copy/evidence limits are independent and may stop a request sooner. Old-model overrides retain their smaller admission profile; unknown model overrides do not inherit Luna's published capacity.

The Luna SDK leaf requests `reasoning_effort: none` so the existing small output caps are not silently consumed by default reasoning. It omits temperature/top-p, retains strict structured formats and uses the SDK completion-token cap. No dependency upgrade or Responses migration is included.

## Rollout without losing assigned jobs

Do not resume or restart a running application merely to apply a source change. Jobs already assigned to another extraction model retain that identity. Use the existing `TimelineFacts__ExtractionModel` override to drain old-model jobs before switching the configured extraction model; changing defaults does not rewrite jobs, facts or stored vectors. A model mismatch is still rejected rather than silently consuming work with another model.

See [cost accounting](agent-model-pricing.md) for per-request long-context and cache-write pricing. Existing explicit tariffs and historical model prices remain available. Outputs are estimates, not invoices.
