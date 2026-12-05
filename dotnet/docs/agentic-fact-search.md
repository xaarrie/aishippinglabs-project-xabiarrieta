# Search timeline facts with separate source context

Search Facts performs bounded, read-only research over eligible timeline facts. `SearchEntriesAgent` starts a model loop with the read-only `search_accepted_facts` tool, then revalidates the evidence ledger before returning an answer. The model uses `AgentModelPolicy.ChatModel`; when an embedding client is supplied, retrieval can combine lexical and semantic search. The final answer cites returned facts, not source contexts. A typed refusal uses fixed server text. Retrieval and citations do not guarantee that every sentence is supported or that all relevant information was found. The source paths are `dotnet/src/ProjectTimeline.BusinessLogic/Agents/SearchEntriesAgent.cs` and `dotnet/src/ProjectTimeline.BusinessLogic/Agents/Tools/TimelineFactInformationTools.cs`; this does not verify a deployment.

## Quick path

1. Open **Search Facts** in the intended project/timeline and enter a question (1–300 characters).
2. Read **Research outcome** and **Search coverage** first. Check partial, insufficient-evidence, budget, truncation and server warnings.
3. Compare the model narrative with **Facts cited in answer**. The current UI shows cited claims and summary, not raw source bodies or provenance.
4. To stop a pending search, navigate away or change timeline. There is no dedicated cancel button; question input and submission are disabled while pending. Wait for completion before submitting a replacement question. There is no streaming progress display.

## Read the evidence correctly

| Evidence or outcome | Meaning |
|---|---|
| Fact citation | References a returned effective fact with exactly one review or extraction origin. Pending proposals and invalid facts are excluded. |
| Clarification fact | Its quote/evidence is a review answer, **not original entry text**. Its entry link does not turn that answer into entry text. |
| Source-entry context | Separate entry text, explicitly **not accepted fact proof**. Server evidence IDs identify contexts; entry IDs are not context citation IDs. Each context must retain returned fact anchors with matching entry, entry number and fingerprint. |
| Context-only answer | The current search response requires fact citations for a narrative and rejects context citations; context alone cannot ground an answer. |
| Complete | The bounded operation finished, not an exhaustive search or semantic-entailment guarantee. Retrieval may combine lexical and semantic ranking when configured. |
| Partial | Research stopped at a limit or evidence was truncated. A provider-call limit before the final answer suppresses narrative and shows available evidence only. |
| Empty / InsufficientEvidence | No grounded model answer is shown. Coverage warnings still matter; absence of matches does not prove absence of information or contradictions. |
| Refused / SafeRefusal | Only typed `OutOfScope` or `UnsafeRequest` decisions qualify. Fixed server text: `This request cannot be answered by read-only timeline fact search.` Facts, citations, contexts and context citations are empty. A refusal after tool calls is rejected. Native provider refusal remains an execution error. |

The UI rejects malformed context evidence and withholds narrative when context citation identity/provenance cannot be verified. Legacy fact-only responses remain supported; omitted context arrays become empty and research metadata may be null.

### Current entry text, not historical snapshots

The server rechecks current eligibility, access, revision and evidence before responding. A source link opens the current entry, not a guaranteed historical body. Re-run research after changes. The model-visible standalone search projection contains accepted fact claims and identifiers, not source-entry text or review evidence.

## Bounds, cancellation and observability

Default server limits (the response's limit metadata is authoritative):

| Resource | Default allowance |
|---|---:|
| Model/provider admission safeguard | 20 provider calls across the operation, including tool-loop continuations |
| Tool attempts | 20 across the operation; the model receives the read-only `search_accepted_facts` tool |
| Search expressions | Up to 4 attempted searches, or the lower configured tool limit; failed binding attempts count |
| Distinct facts / hits per expression | 40 / 10 |
| Source contexts | The standalone model tool emits no source contexts |
| Context limit metadata | Legacy fields are derived from the fact and evidence limits |
| Total serialized tool evidence characters | 32,000 |
| Output tokens per model call | 1,500 |
| Operation deadline | 60 seconds |

Tool and search counters include rejected attempts and SDK argument-binding failures. Legacy context limit fields are conservative bounds derived from fact/global limits, not extra allowances. Fatal validation errors reject synthesis. Counts can exceed allowances without indicating that extra evidence was admitted. Character limits are not exact input-token ceilings. Provider retries are disabled on the bounded production construction path; cancellation or the deadline can end the operation without a completed answer.

The SDK model loop can produce native `execute_tool` spans; such a span does not imply successful retrieval or independent verification of a claim. Content export depends on the host's telemetry configuration: see [telemetry privacy](agent-telemetry-logfire.md). The model provider receives selected evidence for research. Missing model prices remain **unknown**, not zero, and bounded calls do not imply a known monetary cost.

## Offline verification and next step

`ClientApp/tests/timelineFactResearch.fixtures.json` contains one synthetic complete `mixed` response plus small `cases` overlays for `contextOnly`, `partial` and `malformed`. Apply an overlay at the top level; merge its `research` object into the base research object and replace arrays. IDs/fingerprints are illustrative; there is no real source data. Fields match the public R3 DTO; no public author ID is included.

The structured model outcome and final ledger are validated before publication. Native provider refusals, invalid finish reasons and unknown/invented citations are errors, not safe refusals. If the provider-call limit stops the loop, only revalidated available evidence is returned; unfinished model prose is withheld.

Node tests exercise normalization and actual React SSR, including fixed safe-refusal visibility/contradictions, legacy origins, context-only/mixed answers, tampering, warnings, escaping and request fences. Independent verification must also exercise the production-built UI with fully mocked APIs and offline TestServer coverage:

- Mixed/context-only: context never becomes an accepted fact citation; the current UI keeps raw bodies, fingerprints and hidden provenance out of the result view.
- Partial: show limits, attempt counts and warnings; keep valid final narrative for tool/evidence limits or truncation. Provider-limit/empty/insufficient results show no model guess.
- Malformed: unseen/tampered context citations cannot ground narrative; malformed context evidence produces an error.
- Navigation cancellation: late responses, including from abort-ignoring transports, must not populate another project/timeline; existing feedback/action lifecycle remains intact.

Build the UI into an isolated ignored test-bin output with the task-authorized Vite `--outDir`, and verify that production bundle, not just source or SSR output. Do not overwrite unrelated dirty `wwwroot` assets during verification. Building does not restart the running application. Real models, real provider API calls, live telemetry exports and end-to-end real-data behavior have **not** been verified by these offline tests.
