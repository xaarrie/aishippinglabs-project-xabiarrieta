# Continue with supported candidates

A rejected semantic batch can retain its supported candidates without another model run. Discard removes only the unsupported proposals—not the source, the entire batch, or active facts. Retained candidates still require normal manual review and acceptance.

## Quick path

1. Open **extraction** to read saved progress (GET only).
2. Inspect the separate supported and unsupported lists, exact kept/discard counts, and reasons. A **claimed citation** is an assertion under review; only **canonical source/answer evidence** shows source text or an actual saved answer.
3. Choose **Discard N unsupported candidate(s) and continue**. Inspect the generation/count confirmation. **Cancel discard** performs no write and hides no candidates.
4. Confirm once. The server creates a normal Generated successor containing only supported, issue-free candidates, with rebound canonical evidence. The complete original rejected feedback remains immutable in predecessor/successor history.
5. Inspect the refreshed candidates, then choose **Continue to reconciliation**. This handoff does not plan or accept anything. Reconcile and explicitly accept in the existing fact review separately.

If all candidates are unsupported, confirmation explicitly warns that **0 are kept** and the result is **Empty**. The source remains intact.

## Eligibility and safety

- Only current, source-bound Rejected feedback with no clarification questions and coherent per-candidate findings/counts can offer discard. Genuine clarification questions retain the existing answer/save/resume flow.
- The server capability is only a hint. Write permission, clean source, matching generation, no conflicting review/write, and the existing source/lifetime guards must also hold. Refresh, close, source/permission changes, or sibling review invalidate confirmation.
- Legacy feedback without findings retains its summary, but offers no discard action. Incoherent findings/counts require refreshing; they never authorize a client-chosen subset.
- The only POST body is `{ "expectedGenerationId": "<displayed generation GUID>" }`. The client sends no candidate indexes, evidence, approval, or counts. The server validates the complete transaction.
- Discard invokes no extractor, verifier, embedding, regeneration, reconciliation or acceptance. Supported candidates are not active facts.

## Technical failures

An uncertain response, malformed receipt, or HTTP 409 triggers fresh GET recovery—not automatic POST replay. The wizard keeps a conflict warning until **Refresh server state** explicitly acknowledges saved state. If recovery fails, refresh is required before any new action. A different generation read back is authoritative, but is not claimed as this action's success. Closing/reopening never repeats the write; navigation aborts transport and fences late results. There is no background polling.

## Offline verification

From `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp`, use the parent's authorized Node 24 commands:

- `node --test src/*.test.js`: client payload, coherent partition, confirmation/mutex/epoch guards, uncertain-write recovery, and existing clarification/import regressions.
- `node tests/entryExtractionWizard.browser.mjs <installed-playwright-index.mjs> <chrome.exe>`: actual App with deterministic intercepted API; preserves all 37 existing wizard scenarios and adds partial-review, cancellation, discard, failure and navigation scenarios.
- `node tests/entryDocumentImport.browser.mjs <installed-playwright-index.mjs> <chrome.exe>`: existing import regressions plus an isolated production Vite build.

Browser fixtures use owned temporary caches/output and disable Vite config/environment loading. They make no backend, database or model calls and do not update `wwwroot`. Backend validation and final independent verification remain parent-owned.
