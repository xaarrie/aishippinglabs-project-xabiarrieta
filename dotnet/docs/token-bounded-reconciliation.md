# Token-bounded reconciliation and manual review

The isolated per-fact section describes a separate path from the proposal planner. The proposal-planner
sections and their measurements below preserve historical checkpoint evidence, not current integrated
validation. Current optimizer source selects `AgentModelPolicy.ChatModel`, currently `gpt-5.6-luna`
(`dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactOptimizationAgent.cs` and
`dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/AgentModelPolicy.cs`). Historical model
capacity and calibration figures below must not be applied to that model without new evidence.

## Isolated per-fact reconciliation

Drafts and fact clarifications use the same entry-scoped search-and-judgment loop, separate from the proposal planner below. A clarification first regenerates its current fact from the current explanation and source, preserving its ID; the regenerated claim guides search. Every execution starts with fresh agent and tool state, without prior conversation or answer-history replay. Existing audit and source/version checks remain server-side.

The model may attempt at most four searches, including invalid attempts. Each returns at most ten effective Accepted facts, with at most 40 distinct facts per operation. Only IDs actually returned may be selected, and every returned hit is revalidated before the existing guarded transaction. Bounded lexical search is not exhaustive. Provider, tool and budget failures do not authorize acceptance.

## Separate proposal planner

The planner freezes source, extraction identities, actual answers and effective history; preflights related batches; runs **independent sequential conversations**; validates every original proof; and assembles one draft. Known competing target/replacement intents now receive bounded, selection-only adjudication before final revalidation.

## Review path

1. Generate current candidates, then request reconciliation. Planning never activates facts.
2. Resolved components retain only selected valid operations. Unresolved components remove disputed replacements, invalidations and their dependency closure, preserving the undisputed subset and truthful unanswered intent questions.
3. Inspect the single pending proposal. Unanswered questions block **manual Accept before any active-fact mutation**; an executable subset is not permission to accept part of it.
4. Submit actual indexed human answers and replan. Answers remain verbatim evidence, not resolution authority. Continuing uncertainty produces distinct unanswered follow-ups, not model-written human answers.
5. Accept a ready proposal explicitly. Existing atomic acceptance, permission, revision, source and provenance guards still apply.

R1 supplies per-request admission and retry-zero review transport; R2 supplies a frozen snapshot and bounded literal proof; R3 supplies independent batches and original-first assembly. Adjudication uses those same operation resources and does not change public schemas, SQL or durable ledgers. Known-edge closure is **not exhaustive semantic contradiction discovery**.

## Opt in around one operation

The review planner starts one shared execution budget using `AgentModelPolicy.InputBudget()`, which supplies a separate maximum-input ceiling. The example below illustrates a generic caller-owned scope, not the review planner's configured values. See `TimelineFactReviewPlanner.cs` and `AgentModelPolicy.cs`.

Use an agent created by `CustomOpenAIClient.CreateAgent` or `CreateHarnessAgent`. Initialization may precede the operation scope:

```csharp
using var operation = AgentExecutionBudget.Start(
    new AgentExecutionBudgetOptions(6, 4096, TimeSpan.FromSeconds(60))
    {
        InputBudget = new AgentInputBudgetOptions(
            ContextWindowTokens: 32768, SafetyMarginTokens: 2048)
    }, requestCancellation);

var response = await agent.RunAsync(prompt, operation.Token);
operation.ThrowIfStopped(); // Check again before publishing an operation result.
```

Choose the context window for the configured model; it is not discovered from the provider. `InputBudget` defaults to null, preserving existing callers. When explicitly constructed, its defaults are 32,768 context units and 2,048 safety units. Output is reserved separately using the request's effective `MaxOutputTokens`, capped by the enclosing execution budget. Invalid reserves are rejected when starting the scope, before replacing its ambient parent.

Admission requires:

```text
counted request + effective output allowance + safety margin <= context window
```

The policy may also specify a separate input-only ceiling. Admission enforces that ceiling as well as the context-window rule above; the output reserve still applies. A trusted `IAgentRequestTokenCounter` can be injected through `AgentInputBudgetOptions.Counter`, including deterministic counters in tests. Such implementations own the upper-bound and supported-content contract; they must not return average estimates or silently ignore unsupported fields. Counters are trusted infrastructure, not untrusted callbacks: they must not mutate or retain request graphs supplied for counting.

## What the default policy counts

The offline policy serializes a supported request projection to a counting stream. It charges **six units per serialized UTF-8 byte**, plus 1,024 request units, 256 per message, 128 per content item, 256 per tool, and 256 for a specified response format. Six is an intentionally pessimistic JSON-escaping/adapter allowance, not a bytes-per-token average or a tokenizer measurement. This policy substantially underuses nominal model context, especially for Unicode and schemas.

The counted projection includes:

- Every message, role, author, identifier, timestamp, text item, function name/call identifier, arguments and result. Instructions and empty-message protocol costs also count.
- Function tool names, descriptions, input schemas and available return schemas; response schema/name/description; tool mode and required function name.
- Model/output settings, sampling parameters, penalties, seed, stop sequences, multiple-tool-call and explicit false background flags.
- Typed Agent Framework request attribution metadata, including its source identifier.
- The **full persisted JSON** of recognized OpenAI `ChatCompletion` and `ChatToolCall` round-trip objects, in addition to their generic content projections. The adapter retains these on real continuations, so ignoring them would create a bypass. Only the explicitly supported text/function JSON shapes are admitted; unknown message fields and audio are rejected.

This is a conservative serialized-byte policy for supported text/function chat requests, **not exact provider tokens** or a universal bound for arbitrary provider-side expansion. It does not initialize a tokenizer, download vocabulary files, or use `CompactionMessageIndex`'s UTF-8-bytes/4 estimate. No lossy automatic evidence compaction or truncation is enabled. The planner's lossless outgoing references are described below.

## Fail-closed support boundary

Supported function values are JSON elements, null, strings, booleans, standard numeric primitives, exact `Dictionary<string, object?>`, `List<object?>`, and `object[]` containers recursively, with a maximum depth of 32. SDK tool results already represented as JSON elements are supported. Arbitrary object getters, custom serializers, `ToString`, and raw option factories are not invoked by the counter.

Unsupported requests fail before the rejected attempt enters provider/usage tracking:

| Unsupported input | Reason |
| --- | --- |
| Images, audio, files, reasoning content, annotations, unknown content classes | No text-byte bound for their context cost |
| Conversation IDs, background responses, continuation tokens | May refer to hidden server-side context |
| Reasoning options, unknown/nonempty option/content/tool extensions, derived chat options | No supported serialization contract, except the single exact-format descriptor below |
| Unknown raw representations, unknown message metadata, malformed typed attribution | Could bypass the counted generic projection |
| Function exceptions or arbitrary function result/argument objects | Avoid exception forwarding and unbounded custom serialization |

Known typed SDK attribution is the only admitted message extension. An SDK upgrade adding `ChatOptions` properties must update the explicit policy; a property-inventory test prevents silent omission. Unsupported policy cases produce `UnsupportedRequest`; invalid values, enumeration or counter failures produce a sanitized `InvalidRequest`; overflow produces `InputLimit`. Admission exceptions contain only a stable reason, without request content, credentials, or an inner exception. Existing host telemetry/privacy controls remain necessary for upstream middleware and provider failures.

## Ordering, lifetime, and usage

The ordinary factory pipeline remains response admission -> execution/input admission -> usage tracking -> provider, below the SDK function-invocation loop. The exact strict-format route additionally owns and validates its request graph before execution/input admission; its lower emitter serializes only the already-counted descriptor. For an opted-in request it caps output, materializes the message sequence once, counts that same list, checks cancellation, and only then reserves a provider call and forwards it. A rejected continuation does not refund earlier provider usage and can occur after its tool has already executed. Streaming is explicitly unsupported inside an execution budget.

Scopes flow through `ExecutionContext`, not through conversation history. Independent operations and nested scopes have independent limits; disposing a nested scope restores its parent. Reuse **one outer scope** across independent conversations to share its finite provider-call cap and deadline. Starting a new scope for each batch would reset those operation-wide limits. Cancellation/disposal closes inherited scopes, and late responses cannot publish success after the execution deadline. Existing local cancellable wrappers propagate scope cancellation to tools; raw SDK agent callers must pass the operation token themselves.

`GetChatClient(model)` remains the raw adapter/injected-client compatibility seam. Admission applies to the tracked agent factories, not arbitrary direct calls to that raw adapter. Injected clients must themselves use a retry-disabled, compatible transport; an inner client's private retries or transformations cannot be controlled by this boundary.

Review hosting now uses `CreateReviewClient`, which selects the existing explicit-key bounded transport with SDK retry count zero, a 90-second network timeout, and the existing response-size/envelope checks. Review still selects `OPENAI_API_KEY` from the environment, as before; extraction's configuration/credential selection and explicit-key constructor behavior are unchanged. Legacy environment-based clients used by other agents are unchanged. R1 itself did not enable planner admission; Stage B now owns the review-specific outer scope.

## Verification boundary

Focused offline tests exercise first-request/component overflow, real plain/Harness SDK continuations, the actual OpenAI adapter over an in-memory HTTP handler, supported structured output, Unicode, unsupported content/options/raw hidden fields, cancellation, usage non-forwarding, nested/parallel/stale scopes, shared call/deadline limits, and review retry-zero behavior on HTTP 503. No live model, database, tokenizer, or network service is needed.

## Exact strict review format (R3 Stage A)

`CustomOpenAIClient.StrictJsonSchemaOptions(schema, name, description)` creates options with one sealed, immutable, data-only descriptor. It owns the complete original schema independently of the caller's `JsonDocument`, plus name, description and `strict=true`. The descriptor is the sole response format: a simultaneous declarative format, any caller raw factory, forged descriptor or unknown extension fails closed. The counter charges the full native serialized response-format representation, including escaping, rather than trusting an opaque delegate.

The installed adapter omits strictness for ordinary declarative `ForJsonSchema`. Its adapter-wide strict switch sets strictness but moves array/string limits, patterns, UUID formats and defaults into descriptions. Those paths are **not equivalent**. Stage A instead uses the installed adapter's native-options hook solely as a framework-owned emitter: it creates fresh native options setting only the exact original strict response format, clears the declarative format, and does not set adapter-wide strictness. The pure emitter consults only immutable descriptor data, never caller options, messages, ambient state or callbacks. Caller raw factories remain prohibited at admission; there is no raw-factory exemption or provider SDK bypass. Extract/verify/search retain their separate existing contracts.

Before counting, this route privately copies supported messages, nested arguments/results, options, tool declarations, JSON values, typed SDK attribution and recognized native completion/tool-call round-trip objects. Count and send share that private graph. Only the four standard message roles and SDK-factory function/declaration types are supported; custom tool getters/declaration wrappers are rejected. The original invocable tools stay in the SDK loop above the leaf; copied declarations serve only wire serialization. Post-count mutation or disposal of caller data cannot change the wire request. Snapshot validation and cancellation precede usage in both ordinary and already-usage-tracked injected branches, including when input admission is off. Other routes retain their prior behavior.

The strict route has an additional logical copy quota of 1 MiB, charging strings/JSON bytes and per-node overhead; this is not a heap-size or token guarantee. Nested values/projections are limited to depth 32. Descriptor schema JSON is limited to 128 KiB, name to 64 ASCII letters/digits/underscore/hyphen, and optional description to 4,096 characters. Overflow, disposed/deep JSON and unsupported shapes fail rather than truncate. Exact strict formats support task-based tracked factories, not streaming or direct raw `GetChatClient` use.

Actual offline Harness/OpenAI HTTP captures prove exact schema equality (required fields, closed objects, all original array/string constraints, patterns, UUID formats and defaults), name/description and `strict=true`. Native optimization-agent initial and real tool-continuation requests pass the real conservative counter and are charged once each. Oversized initial/schema/continuation requests and external cancellation produce no additional HTTP sends or usage forwarding. Mutation tests cover nested values, disposed schema/tool JSON, mutable options, native round-trip data and attribution in both tracking branches. Malformed, duplicate, unknown-field, refused, truncated, deep and oversized responses retain admission guards. These are serialization/safety proofs, **not provider acceptance or semantic-quality evidence**; no paid model was called.

### Calibrated review capacity (Stage B)

At Stage B review was pinned to **gpt-4o-mini**. Its recorded [official capacity](https://developers.openai.com/api/docs/models/gpt-4o-mini) was 128,000 context / 16,384 maximum output tokens; the model was deprecated and that work did not migrate it. The historical review-specific policy window was 128,000 units; generic R1 defaults were 32,768. Policy units are deliberately conservative, **not exact provider tokens**.

With the compact-projection instructions and current-expansion tool registration, the installed native Harness's empty `{}` request measures **81,696 policy units** (previous Stage B recipe: 79,860). Output 4,096 plus safety 2,048 requires 87,840 units; Stage B additionally leaves at least 12,288 units of continuation headroom when packing. Real literal envelopes, Q&A, prior proposals and required historical scopes are measured separately and cost more. Empty-envelope calibration is not proof that arbitrary inputs or continuations fit.

## Immutable review inputs (R2)

`TimelineFactReviewSnapshot.CaptureAsync` captures the current source, revision, coverage, generated extraction identity/result, durable candidate addition IDs and support/input JSON, actual supplied answers, stored clarification evidence and effective-fact metadata. Collections are copied into read-only views; no tracked entity or caller-owned answer list becomes the model's baseline. Effective metadata includes provenance and stored clarification evidence, not all historical entry title/content bodies.

Capture performs a consistency recheck before the first model call. Revalidation compares exact generation/result/candidate identities even for question-only reviews without imported extraction answers, including absent/present generation transitions. Source status is compared separately because the existing source fingerprint does not include it. Source identity, active actor/read/write permission, expected revision, stored prior proposal, actual extraction-answer lineage and effective facts are rechecked before returning a plan. No long database transaction spans a model call; the existing prepare/accept guards remain the persistence boundary.

Planning searches use `TimelineFactSearch.Freeze(snapshot)`, not a fresh effective-fact baseline for each query. Frozen ranking is deterministic matched-lexeme count, followed by descending entry number and fact ID; it is not PostgreSQL full-text rank. Ordinary non-frozen searches retain their existing provider path. Neither ranking nor a result limit guarantees complete historical contradiction coverage.

## Literal catalogue and delivery (R2)

Historical title/content are read lazily only for requested effective facts. Every read is authorization-, chronology-, metadata- and fingerprint-checked. Verified strings are frozen in an operation-owned catalogue; a changed source cannot replace cached content. Required historical contexts are revalidated before publication. Missing/stale context returns `Scope=Unavailable`, not a complete empty document.

`fetch_fact_contexts(ids, passageStart = -1, passageCount = 16)` remains the historical-context tool. Stage B adds a distinct current-source expansion tool:

| Reply field | Meaning |
| --- | --- |
| `ContextId` | Stable fact-context reference; historical `ClarificationEvidenceReference` resolves to this ID |
| `Passages` | Literal field/answer-attributed passages with stable IDs, UTF-16 offsets and lengths |
| `Scope=Partial` | Only part of the historical scope has reached this conversation |
| `Scope=Complete` | This conversation has received every original title/content and actual-answer passage |
| `Scope=Unavailable` | Historical context could not be verified; never contradiction evidence |
| `Delivery=AlreadyDelivered` | References earlier messages in this conversation, not another conversation |
| `TotalPassages`, `NextPassageStart` | Per-fact catalogue size and first passage not yet delivered |

Small bodies are supplied verbatim in `Title`/`Content` when none of that body was already delivered. Their passage metadata references those exact fields without repeating their text. Otherwise only newly delivered literal passages carry text. Default large-document retrieval selects bounded quote-neighbor context. Explicit expansion uses `passageStart >= 0` and a bounded `passageCount`; follow `NextPassageStart` until complete if full comparison scope is required. Explicit pagination also applies to small documents. No arbitrary substring is represented as a complete body, and no summary substitutes for original text.

Passages reuse the DAL's 256-UTF-16-unit, surrogate-safe literal span codec under a review-only namespace. IDs include entry/fingerprint, field/offset and answer attribution where applicable; extraction identities are unchanged. Adjacent passages reconstruct cross-boundary quotes literally. Historical questions without actual answers are not answer evidence. Entry and answer quotations cannot substitute for one another.

`TimelineFactReviewEvidence` owns the shared immutable content/cache and read budget. Each `CreateConversation()` call creates a separate delivered-passages ledger. Another view must receive its own text even if the shared catalogue is already populated. Delivery is committed only after the entire reply passes serialization bounds. Existing tool-call/result messages are retained; deduplication does not remove protocol messages.

An invalidation still requires complete delivered historical scope, a supported replacement with an explicit addition index, and the original bound same-scope semantic assessment. A delivered quote fragment does not establish full scope. Original model-selected replacement quotes are validated before canonical extraction quotations are reused. Genuine semantic ambiguity may produce questions; malformed output, missing required proof and technical failures are never converted into questions.

## Explicit resource limits (R2)

These are serialized UTF-8 **byte** limits, not provider token limits or exact CLR heap limits. JSON values must fit both default and SDK/web camel-case serialization. Limits can be lowered through server-owned `TimelineFactReviewOptions`, not enlarged by model arguments.

| Option or contract | Default / hard maximum |
| --- | --- |
| Effective facts in capture | 4,096 |
| Serialized capture projection | 8 MiB |
| Serialized historical source document | 1 MiB |
| Reserved serialized catalogue data | 8 MiB |
| One tool-result JSON value | 128 KiB |
| Small complete body preference | 2,048 UTF-16 units, including actual answers |
| Explicit expansion passages per fact | 16 |
| Shared counted tool-read attempts | 60 |
| Queries per search batch / hits per query | 20 / 50; the shared four-attempt search budget still applies |
| Generated candidates / output additions / invalidations / questions | 200 / 200 / 50 / 100 |

Capture overflow rejects the operation explicitly; a `Take` limit is never presented as a complete snapshot. Tool/catalogue overflow fails rather than shrinking hit counts or truncating evidence. The reply cap applies to the tool-result JSON value before provider-message wrapping; current entry, instructions, schema, tools, accumulated messages and protocol/output reserves also pass Stage B's actual leaf admission.

A counted read is an uncached tool query or a fact/context fetch attempt, including explicit expansion and failed attempts—not each internal SQL command. A separate limit permits four search attempts across the operation, including the seed, cached and invalid searches. Cached queries avoid another backend read but still consume search attempts. These finite counts are not coverage guarantees, and a large context may be impossible to deliver completely within them.

Every tool body records its first exception in operation-owned terminal failure state, including validation, byte-bound, budget, backend and cancellation errors. `ThrowIfFailed()` rethrows that failure even if SDK dispatch or an injected agent caught it. Creating another conversation cannot clear it. Subsequent diagnostic reads cannot restore publishability. Expected partial/unavailable context is normal data, not automatically a poisoned operation. The planner checks failure immediately after the agent and before returning; provider exceptions and request cancellation still propagate. Each new `PlanAsync` creates a fresh operation and budget.

## Shared operation seams; do not recapture per batch

The existing APIs are:

```csharp
var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(
    db, search, previousProposalId, answers, options, ct);
var frozenSearch = search.Freeze(snapshot);
var evidence = new TimelineFactReviewEvidence(frozenSearch, db, snapshot.Options, ct);
var conversation = evidence.CreateConversation();
```

Independent calls share this snapshot/evidence instance, catalogue/cache, first-failure state and read budget, but have separate delivery views and fresh Harness histories. Scoped DbContext work is sequential. The planner checks `conversation.ThrowIfFailed()` after every run (including failed runs) and before further calls/assembly. Before publication it revalidates evidence, snapshot and extraction-answer lineage, then checks terminal failure, cancellation and the outer execution budget.

## Preparation, packing and execution (R3 Stage B)

`TimelineFactOptimizationAgent.Prepare` owns one recipe: pinned model/profile, instructions, actual invocable tool declarations, immutable exact schema, output cap and serialized literal envelope. `MeasureAsync` runs that same request through an isolated native Harness and the real installed counter. Its operation counter **always rejects before Reserve/usage**; an unconditional no-send client is a second backstop. Measurement refuses a missing/mismatched operation counter. It never initializes/runs an injected typed fake, resolves default credentials or sends HTTP, and disables native content-capture telemetry for measurement. Repacking is local, not a paid retry.

One operation permits **32 underlying provider requests total / five minutes shared work / 4,096 output per call / 2,048 safety**. SDK tool continuations and adjudication consume the same 32-call budget; neither starts a replacement scope. Calls are not monetary guarantees. No failed model call is retried or resubmitted with a smaller batch.

`TimelineFactReviewBatchPlanner` starts from durable `snapshot.Generation.Candidates` IDs. Components conservatively connect related lexical claims, shared literal candidate/neighbor passages and overlapping historical targets, not entity-key equality or whole source-entry membership. Several components pack together when their measured requests fit. Every frozen candidate is assigned and processed once; this proves input consideration, **not semantic independence or exhaustive historical contradiction discovery**.

Envelopes no longer repeat full current content for each batch. Server-owned literal candidate/neighbor passages carry stable hashed identities binding source/fingerprint/field/answer/UTF-16 offsets. Actual Q&A and prior proposal data remain included and measured. `expand_current_source(passageStart, passageCount)` supplies explicit bounded current evidence; it is never mislabeled as historical fetch. Full frozen input remains available to validation. A no-candidate legacy review includes its full source, or refuses explicitly before any provider call.

### Lossless outgoing projection and compatibility

Only the private outgoing envelope is compacted. The immutable snapshot, stored proposal, source/answer provenance and server-owned per-conversation delivery proofs are unchanged.

| Projection | Reconstruction contract |
| --- | --- |
| `clarification_evidence` | Empty `[]`, or a labelled `columns`/`rows` table retaining every distinct Q&A record in order. Optional extraction-generation/answer-ID columns are present whenever any row has lineage; otherwise those IDs are null, as on the original records. |
| `answer_texts` | Numeric Answer cells index exact, ordinal-deduplicated literal strings. A `SubmittedAnswerIndex` text reference resolves `user_answers[index].Answer`, without changing any row's question identity or provenance. |
| `previous_proposal.questions` | Explicit catalogue name and ordered row indices, not a repeated history body. Proposal ID, additions and invalidation cause indices remain intact. Indexed `user_answers` keep their existing submission meaning. |
| Current Answer passages | `ClarificationIndex` resolves the corresponding answer, sliced by the unchanged UTF-16 `Start`/`Length`; stable passage ID and attribution remain intact. |
| `seed_contexts` | `FactIndex` binds `seed_facts`. First-occurrence `Passages`, flattened in context order, form one literal catalogue. Each fact's ordered `PassageIndices` reconstructs its complete original context, including shared passages and answer references. `ContextId`, scope, delivery and coverage metadata remain unchanged. |
| `seed_facts` origin | `CreationReviewId` alone remains explicitly null for a direct-origin fact. Non-null `ExtractionJobId` and all other origin metadata are preserved; null omission is not globally disabled. |

Deterministic tests round-trip all 54 historical Q&A records through every round plus the final review, preserve whitespace/Unicode and immutable extraction-answer IDs, and reconstruct each fact's original passage metadata and complete ordered scope in independent conversations. Native HTTP captures preserve the exact measured compact payload, strict schema and retained SDK continuation messages; measurement adds no provider reservation, send or usage.

| Installed-recipe compatibility fixture | Peak input policy units | Including output + safety + 12,288 continuation reserve |
| --- | ---: | ---: |
| 54 rounds plus final review | 106,536 | 124,968 |
| API shared multi-fact correction | 109,488 | 127,920 |
| Two shared historical facts | 106,944 | 125,376 |
| One historical fact with attributed answers | 106,950 | 125,382 |

These are conservative policy measurements, not exact provider tokens or a general capacity guarantee. The API correction has only **80 units beyond the mandatory reserves**. A larger two-fact fixture with additional historical answers still refuses before invoking the agent; it is not truncated or retried. Larger histories, atomic components or accumulated continuations can still fail safely. These compatibility fixtures remain unchanged by adjudication. They do not establish live-provider semantic quality or replace independent verification.

Known seed historical scopes are prepared completely, deduplicating literal bodies/passages, before any model send. If setup, an atomic related component or required complete context cannot fit, the operation fails without a provider call. Initial preparation uses the capture/catalogue bounds and actual input admission, not a tool-result byte cap. Each activated seed conversation still spends one shared read. Partial/unavailable historical delivery cannot authorize invalidation.

Continuation reply allowances are derived from the remaining measured request capacity after output, safety and a separate 12,288-unit assistant/function/protocol reserve. Delivered replies consume that conversation allowance. Current expansion locally shrinks page count to fit; historical pagination uses a derived MIN clamp. Existing 16-passage/60-read/20-query/50-hit and byte maxima are not raised. Each actual accumulated SDK continuation is recounted, including function arguments/results and raw completion metadata. Unexpected dynamic overflow is a hard leaf failure, with no additional provider send or paid repacking. The allowance is not a promise that arbitrary dynamic tool calls fit.

### Owned decision response references

The owned decision conversation may request `base` to receive literal `original` and a `current.selectionRef` bound to the complete candidate and passages already present in its initial `evidence.selection`; current's kind, return ID and source fingerprint remain literal. The server round-trips this projection against the complete authenticated current return. Separate original/current reads remain supported. After receiving `current` (separately or through `base`), it may request `compact-response:<response-id>`. Its `owned-response-refs-v1` reply retains the complete response: `sourceRef: current` reconstructs the exact current-source reference from the retained current candidate ID; `activeOutputIndex` resolves the exact output ID, response ID and addition from the initial `evidence.activeOutputs`; `currentPassageIndex` reconstructs a Current origin from the already delivered current passage, including its candidate, fingerprint, field, answer reference, offset, length and literal text. A `guidedAnswerIndex` reconstructs an identical GUIDED origin only from the same-conversation retained `answers` entry; a digest binds that exact answer array. Other outputs and origins remain literal. Indices are transport references, never new evidence identities.

The server verifies the initial user payload and prior current tool result remain in this exact conversation, binds the current return ID, and round-trips the compact projection against the authenticated complete response before delivery. Missing, foreign or stale references fail closed; required original/current/answer/response and historical sections still must reach the model before a verdict. Actual compact JSON and every accumulated native request are counted under the same existing limits. This owned wire protocol is separate from the offline shared-frame codec; neither a cached preparation nor another conversation counts as delivery. Large inputs can still refuse without truncation.

## Original-first assembly and bounded adjudication

`TimelineFactReviewAssembler` first validates **every original batch**: source/answer quote support and delivery, assessment/cause indices, authorized effective targets, fingerprints and complete conversation-local historical scope. Only afterward may it reuse a canonical quote with the same field/answer origin, deduplicate exact compatible additions with identical provenance, and map `(batchId, localAdditionIndex)` to a deterministic global index. Both invalidation causes and transient assessments are remapped; original responses stay unchanged. Equal claims from different sources/answers remain distinct; ambiguous provenance does not authorize deduplication.

Stored questions and actual immutable answers merge once. Global bounds are 200 additions, 50 invalidations and 100 questions; each question is at most 2,000 characters and each answer 4,000. **`JsonSerializer.Serialize(questions).Length <= 20000` applies to the questions array only**, not the whole Draft or UTF-8 byte count. Truthful intent that cannot fit fails safely; nothing is truncated or moved into a hidden ledger.

### Selection, not rewritten evidence

Each known conflict component gets a fresh adjudication conversation on the same frozen snapshot, shared catalogue/read budget, sticky failure state, counter and five-minute/32-request operation. It receives every original alternative and intent ID, original literal evidence and its own Complete historical delivery scope. Another batch's delivery ledger is not proof for this conversation. Responses select Keep/Reject/Defer and Apply/Reject/Defer; they cannot author quotes, reasons, assessments, provenance or answers.

Exact IDs and per-component relational checks precede reconstruction. Applied invalidations must have kept causes and cannot compete for one target. Compatible canonical duplicates must agree. One reconstruction map remaps retained causes and assessments together; original assessment quotes are never rebound to substituted canonical quotations. Conflict-free plans add no adjudication calls.

| Outcome | Publication behavior |
| --- | --- |
| Valid resolved selection | Retain selected operations and provenance, then run all final revalidation; manual acceptance still required. |
| Valid unresolved selection | Remove the full disputed dependency closure, retain every deferred replacement/target/intention as unanswered questions, and preserve unaffected work. |
| Exactly zero provider headroom before an optional attempt | Defer unanswered without a provider attempt, only after valid base work and terminal-state checks. |
| Attempted admission/reservation/read/provider/JSON/tool failure, cancellation or deadline | Hard error: no pending partial review or fabricated clarification draft, no retry. |
| Source, revision, permissions, generation/result/status/durable identity, actual-answer or required historical proof changed | Final revalidation rejects publication. No fresh baseline is installed. |

Only after adjudication does the planner revalidate required evidence, the exact snapshot and reconciliation-answer provenance, then check terminal failure/cancellation/budget again. The application performs its **one existing PrepareAsync**. There are no per-component writes or automatic activation.

### Evidence and remaining assurance

Synthetic native HTTP/agents and InMemory fixtures exercise resolved/unresolved/mixed public reviews, selected canonical quotations with original proofs, blocked manual acceptance, actual indexed answer follow-ups and stale/technical no-publication cases. A larger answered-history fixture exceeded admission; the smaller question-first fixture demonstrates a fitting path, not universal fit. Existing no-conflict call counts, calibrated wire sizes and all 54 Q&A rounds remain protected.

Stage C writer verification (PostgreSQL/live-agent gates `0`, `--no-restore -p:SkipClientBuild=true`, sequential): integration-focused **180 passed / 0 failed / 0 skipped**; remaining guards **448 / 0 / 0**; full backend **2,524 / 0 / 28** (2,552 total). The 28 skips are 11 PostgreSQL and 17 live-agent cases, not passes. The full command ran once after both focused gates passed.

These are historical structural safety and integration proofs, not live-provider quality, live SQL isolation, browser or full-stack evidence. The Stage C checkpoint used deprecated gpt-4o-mini and its then-current reserves; it did not claim a model migration, exhaustive history coverage or whole-feature completion. Parent-owned independent assessment remains necessary.
