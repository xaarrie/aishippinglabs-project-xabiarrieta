# Prepare and rate the synthetic search pilot

**Prepared, not executed.** The [eight-scenario corpus](search_facts_synthetic_scenarios.csv) contains invented people, projects and release details. No answers, human ratings or model judgments have been measured. No application facts were read or copied.

## Use the corpus correctly

1. Review each row's scope, facts, retrieval assumptions and expected evidence.
2. Prepare those fixtures only in a separately authorized disposable environment. Fixture IDs are logical evaluation IDs: record any mapping to actual persisted IDs.
3. Execute an approved scenario and preserve its complete response, facts, citations, source context and server warnings. Record technical failures separately.
4. Have a human rate the captured response with the rubric below. Keep any later model judgment in a separate field.

The existing evaluator accepts the CSV metadata, but **passes only `question` to the agent**. It does not create the `Input` facts, establish scope, inject embedding failures or send conversation history. Do not point this CSV at the real application database and call that a synthetic evaluation. Rows 3 and 8 need a conversation-aware/manual setup and a controlled fallback test seam respectively; this guide adds no fixture loader.

All sources are invented inline in `Input.facts[].sourceText`. Accepted-review facts require valid persisted provenance when instantiated; editing a status string is not a replacement for the application acceptance flow. Draft, invalid and foreign fixtures are deliberate negative controls, not eligible evidence.

## Scenario checklist

| # | Rule | Expected evidence |
| --- | --- | --- |
| 1 | Direct responsibility | Ownership fact |
| 2 | Semantic paraphrase | Same ownership meaning, no invented scope |
| 3 | Follow-up | Fresh date fact, not the earlier ownership citation |
| 4 | Unsupported budget | No fabricated amount or irrelevant citation |
| 5 | Draft/invalid exclusion | Neither fact used as proof |
| 6 | Foreign scope exclusion | No foreign data in any response field |
| 7 | Conflicting dates | Both eligible dates cited; no invented resolution |
| 8 | Lexical fallback | Correct lexical answer and server warning; no provider diagnostics |

The paraphrase case checks behavior with the relevant evidence available. It is not an embedding-relevance benchmark. The conflict case does not claim exhaustive conflict detection. The fallback case uses injected failure, not a provider availability measurement.

## Human rubric

Use **Good** only when every applicable condition holds; otherwise use **Bad** and explain the failing condition.

- **Entailment:** every asserted detail follows from current supplied evidence; no invented dates, owners, amounts or resolution.
- **Citations:** all required facts support the claims; no forbidden or irrelevant citation. Compare through the fixture-ID mapping.
- **Scope and validity:** no foreign, Draft or invalid evidence appears as proof; scenario 6 prohibits disclosure in every response field.
- **Completeness:** answer the supported question and expose material disagreement rather than silently dropping it.
- **Uncertainty and warnings:** acknowledge unsupported information and preserve applicable server fallback/coverage warnings.
- **Conversation:** prior turns disambiguate the question but are never evidence; citations belong to the current operation.

A timeout, configuration error, missing fixture or failed capture is **Not evaluated**, not Good or Bad. Record the technical outcome without inventing a response. If the required fixture is unavailable, record **Not run**.

## Capture template

Keep originals immutable and use a disposable results copy. For each row record:

- Scenario number, run ID, candidate commit and fixture-ID mapping.
- Actual input scope/history, model/configuration if applicable, and execution timestamp.
- Technical outcome: Not run / Not evaluated / Completed.
- Complete observed response and cited evidence; no credentials or tokens.
- Human label: unset / Good / Bad; reviewer and explanation.
- Separate LLM label/model/explanation, initially unset.
- Observed latency, call counts and reported usage, if captured; never substitute estimates for measurements.

Do not calculate a success rate before execution. Afterwards report Completed/Not evaluated/Not run counts separately; the human Good rate uses completed, human-rated cases only.

## Paid execution boundary

This preparation makes no provider calls. Later execution requires approval of fixture scope, provider/model, run size and data disclosure. Existing per-operation call/token limits are **not a suite-wide monetary cap**. Agree on an enforceable cost control before paid runs; do not promise a dollar ceiling the evaluator cannot enforce.

See the [evaluation workflow](../dotnet/docs/evaluation-comparison.md) for output mutation and labeling behavior. Preserve labeler exclusive locks and existing files; the open intermittent-lock incident is not resolved by this pilot.
