# Initialize facts for legacy timeline entries

## Safety contract

`ProjectTimeline.FactsInitializer` finds entries with **zero physical `TimelineEntryFacts` rows**. An invalid fact still counts as a row and excludes the entry. It does not equate missing effective facts with missing physical facts.

The default is **dry-run**: database reads only, no provider construction, extraction calls or writes. `--apply` authorizes paid extraction and persistence of a `Generated` proposal with one physical `Draft` fact per addition, not activation of facts. `Saved` means nonempty, verified pending evidence; reconciliation and explicit acceptance remain separate. This console does not accept proposals, queue embeddings or drain the embedding queue.

This is a dedicated console, not Web API startup: it performs no migrations, seeding or background hosting. The operator must first arrange the deployed schema, including pgvector and forward migrations `20261018000200_DirectTimelineFactExtraction` and `20261018000300_FactInvalidationCause` (do not rewrite existing migrations); see [timeline-facts.md](timeline-facts.md). Do not start the Web API as a schema workaround.

## Operator usage

Inject secrets privately through the environment or a secret manager. Never put connection strings or API keys in command arguments, shell history or captured output.

| Environment | Requirement |
| --- | --- |
| `ConnectionStrings__ProjectTimeline` | Required even for dry-run; explicit Host, Database and Username. No application/local database fallback. |
| `OPENAI_API_KEY` | Required for `--apply`, not read for dry-run. |
| `TimelineFacts__ExtractionModel` | Optional; provider default `gpt-5.6-luna`. |

Use an existing **active user ID** with normal project write access. Administrator status is read from the user's database role (`Admin`), never supplied by a CLI flag. Project owners, Creators and Contributors can write; Readers cannot. Authorization is rechecked per entry and immediately before and after extraction, before completion; source-author access is also enforced by the shared processor/guards. Choosing an actor ID is an operator responsibility; this utility does not authenticate an interactive login.

After offline build, run the built executable directly from the repository root (replace the example actor UUID with the approved active identity):

```powershell
dotnet dotnet/src/ProjectTimeline.FactsInitializer/artifacts/bin/ProjectTimeline.FactsInitializer/debug/ProjectTimeline.FactsInitializer.dll --actor-id 11111111-1111-1111-1111-111111111111
```

Review the dry-run output, database target privately, permissions and billing intent. Only then repeat with `--apply` to extract and save pending candidate evidence. Optional `--page-size 1` through `--page-size 100` controls bounded database pages (default 50), **not a total entry limit**. `--help` does not read configuration or connect.

## Explicit existing-job recovery (opt-in)

Without `--retry-existing`, **all existing jobs are skipped**, including historical completed work.
To inspect retries in exactly one timeline, supply both flags in addition to the active actor:

```powershell
dotnet dotnet/src/ProjectTimeline.FactsInitializer/artifacts/bin/ProjectTimeline.FactsInitializer/debug/ProjectTimeline.FactsInitializer.dll --retry-existing --timeline-id 22222222-2222-2222-2222-222222222222 --actor-id 11111111-1111-1111-1111-111111111111
```

This remains **dry-run** (`WouldRetry`): no provider construction, calls or database writes.
Only a separately approved future invocation with `--apply` authorizes paid retry and persistence of pending candidate evidence. Reconciliation and acceptance are separate. Do not run apply as a development check.

Recovery captures one entry-number upper bound and reads bounded pages in increasing entry order,
only inside the requested timeline. Page size is not a total limit. It selects exactly one existing
`Extraction` job in `Retry`, due now, with matching source and no active lease. It never creates a
replacement extraction job or resets attempts. A selected job is processed once per invocation;
failed attempts retain its ID and increment its attempt count using the existing backoff policy.
Pending, Running (even expired), terminal, future-due and competing jobs are not recovered here.
Any physical fact (including invalid facts), or any non-superseded proposal, excludes the retry entry.

Assigned model evidence must match `TimelineFacts__ExtractionModel` (default `gpt-5.6-luna`); use an explicit old-model override to drain already assigned jobs before switching ([migration guide](gpt56-luna-migration.md));
`unassigned` is assigned by the existing processor. No new prompt-version or other absent model
criteria are inferred. Retry acquisition is bound to the selected job version and Retry state.
Active-user status and the current database role/write permission, source, competing evidence and
lease ownership are checked again immediately before and after extraction, before completion. No transaction
is held over the provider call. Shared completion validates source evidence and timeline revision and saves pending
candidate evidence; the console does not activate facts or queue embeddings.
No global work queue is scanned. Existing accepted facts are never enriched, overwritten or re-extracted.

Additional outcomes: `WouldRetry`, `NotDue`, `ActiveLease`, `IncompatibleModel`. Existing or competing
work remains `ExistingWork`; changed source/job version or lost lease is `Stale`. Provider failures
remain sanitized `ExtractionFailed`. Skips preserve durable evidence; no deletion, terminal reset,
acceptance of arbitrary pending proposals, enrichment or force override is offered. Historical completed work
or pending review proposals remain untouched, not accepted on a later invocation. Inspect them through a
separately approved workflow. The previously observed retry-row snapshot is stale after manual deletions;
no operational rows are reconstructed and current eligibility must be inspected read-only before any future run.
Fake tests do not establish PostgreSQL isolation, live-provider completeness, or current deployed-row eligibility.

## Results and resuming (legacy mode)

Output contains entry UUIDs, fixed outcome codes, optional allowlisted `Diagnostic=<code>` and summary counts, never source text, entity keys, claims, connection strings, provider bodies or raw exceptions.

- `WouldSave`: dry-run eligible at inspection, not a guarantee of extraction/persistence success.
- `Saved`: this invocation completed with nonempty pending Generated evidence; facts are not activated.
- `ExistingWork`: any existing job (including completed, failed or expired jobs) or proposal is preserved. Nothing is resumed, reset, replaced or silently accepted.
- `Questions`: unanswered questions in an inspected pending proposal; no answers are invented. Existing proposals remain untouched. Extraction can also yield clarification questions and wait for human answers.
- `Empty`: extraction completed with no additions in the Generated evidence. Completion marks the entry `Accepted` with no facts to activate; its durable job prevents repeated billing on later runs.
- `AwaitingClarification`: extraction or verification produced valid questions; no provisional candidates are completed. A human must answer and explicitly resume through the application; the initializer does not invent answers.
- `Stale`: source/eligibility changed, competing evidence appeared, or a concurrency/lease conflict occurred. Pending evidence and jobs are retained for inspection.
- `AccessDenied`, `ExtractionFailed`, `Failed`: invocation did not complete the pending-evidence save. Later entries can still proceed; failure payloads are intentionally suppressed.

Exit codes: `0` completed (including ordinary existing-work skips and empty extractions); `1` invalid arguments/configuration; `2` incomplete work, questions, access/stale/processing failures or fatal database failure; `130` cancellation. Ctrl+C requests cancellation. An interrupted provider call can already have billed; cancellation is not a refund.

Timeline UUIDs use bounded keyset pages within an initial UUID upper bound. Each timeline captures an entry-number upper bound when visited, then scans increasing unique entry numbers in bounded pages. Eligibility is checked again before reserving a new job and before/after extraction, before pending-evidence persistence. Concurrent timeline changes can invalidate completion even when another entry changed; the job retains retry history and no partial facts are saved. There is no database transaction held over HTTP and no whole-run snapshot. Newer entries beyond captured bounds are deferred; concurrent inserts below bounds can appear or be missed until the next run. Rerunning safely discovers remaining eligible entries, but **does not recover pre-existing work**. A crash after reservation/extraction deliberately leaves durable work that a later run skips. Investigate through the existing separately approved operational workflow; the explicit retry mode above is limited to due Retry jobs, not a general force/resume switch.

## Detailed extraction and validation limits

Extraction now uses `TimelineFactExtractionAgent` over the existing framework `ICustomChatClient`; its strict JSON schema is generated from the `TimelineFactExtractionResult` class, not maintained separately. The agent uses the explicit structured `ICustomAgent.RunAsync<T>` overload with request options and cancellation; its validator admits raw finish/refusal metadata at the chat boundary. The simpler inferred typed overloads do not expose per-run options, although a cancellable inferred overload exists when implemented. Missing/unknown metadata fails closed. `CustomOpenAIClient` uses the installed OpenAI SDK for both chat and numerical embeddings; the thin fact provider contains no HTTP transport. The explicit-credential SDK path bounds responses before parsing, disables SDK retries and applies a 90-second call timeout. Existing durable job retries still apply and can rebill.

The separate `ICustomEmbeddingClient` returns numerical arrays validated for 1536 finite, nonzero values using `text-embedding-3-small`; persistence owns pgvector conversion. Offline tests inject framework chat clients or SDK HTTP transports without credentials/network. Console apply still calls extraction only, never this embedding API.

The extraction prompt requests every independent explicitly supported statement across the full title/content, including **entity descriptions, definitions and attributes**, not only events. A car's explicit color is a fact. An explicit table definition includes its purpose and individual columns/types/lengths/nullability/keys/defaults/relationships/constraints, with units/dates only when stated. No schema convention or outside knowledge may fill gaps. Every claim names its entity and retains required project/system/table/scope and conditions, preserving original names and language; entity keys alone do not make pronouns or relative fragments self-contained. Distinct facts about the same entity are retained, not deduplicated by entity. A bounded complete definition may be one claim; larger definitions split into meaningful self-contained components within the 4000-character claim limit without losing context/details or silently truncating. Logical atomicity must not erase context. The prompt also covers quantities/units, dates, actors, conditions, dependencies, negations and relationships. It forbids lossy summaries, invention, count padding and treating plans/conditions as completed unconditional events. It prefers verbatim citations but admits approximate `SourceQuote` candidates after shape/count/duplicate/source-kind validation; it does not reject a model-written citation merely for substring mismatch. No arbitrary minimum count is imposed.

A nonempty extraction without questions triggers one separate semantic-verifier call using `TimelineFactSemanticVerifierAgent` and the same configured model. Extractor questions pause before verification and discard provisional candidates; an empty extraction skips verification. The verifier assesses the complete indexed batch against the frozen source and actual human answers, treating them as untrusted data. It requires unique complete candidate-index coverage, finite `SupportScore` in 0..1 and valid issues and evidence. With valid questions the server derives `NeedsClarification`; without questions it derives `Approved` only if all candidates are supported and issue-free, otherwise `Rejected`. **No numeric acceptance threshold exists.** A score is not a calibrated probability; nonapproved verifier feedback may persist scores and findings as non-evidentiary guidance.

The verifier selects source-span references, never replacement evidence text. Literal spans cover title, content and actual saved answers in windows of at most 256 UTF-16 units without splitting surrogate pairs. Supported candidates and questions require 1–81 current, unique reconstructible IDs; unsupported candidates may omit them, but supplied IDs are still checked. Without answers a selection must use one title or content field; with answers, selections may combine sources. Code reconstructs `SourceQuote` from the contiguous envelope in the selected primary field or answer, including intervening text, while retaining all supporting spans. Wire references are invocation-scoped and resolved to canonical IDs. Literal reconstruction establishes provenance, not semantic entailment.

Processing, service and database guards validate evidence, fingerprints, hashes and review quotes; a valid verifier rejection or clarification persists feedback rather than publishing provisional candidates. Questions wait for actual answers and an explicit successor generation; rejection without questions is terminal and can be followed by explicit regeneration. Technical failures use job retry policy, not invented questions. Extra verification increases cost and latency; each call retains cancellation and a 90-second bound, and the explicit-credential transport disables SDK retries. The three-minute lease can expire across calls; technical retries may rebill.

Input is sent intact or rejected: title at most 200 characters, content at most 20,000. The request uses a 12,000 completion-token budget and schema ceiling of 200 candidates; the HTTP response is capped at 512 KiB. The verifier also uses 12,000 output tokens and a 512 KiB response bound, with a 768 KiB serialized input bound (source, span catalog and all candidates). Model-specific context/output capacity is not negotiated. A `length` finish reason is rejected, not parsed as partial success; refusal/filter output, malformed envelopes/schema, unsupported semantic assessments, invalid evidence IDs, invalid fields and duplicates are also rejected. At **200 candidates** the extraction agent conservatively rejects the batch because ceiling saturation may conceal omissions; it never silently keeps a prefix. These are safety ceilings, not desired extraction sizes. Dense entries can therefore fail safely and require a separately designed workflow; there is no automatic chunking or enrichment.

Granular diagnostics are allowlisted: `InputLimit`, `ResponseLimit`, `ResponseEnvelope`, `ResponseSchema`, `ResponseTruncated`, `ResponseRefused`, `CandidateLimit`, `CandidateShape`, `UnsupportedQuote`, `DuplicateCandidate`, `SemanticUnsupported`, `MalformedAssessment`, `InvalidEvidence`, `InvalidQuestions` and `ClarificationInputUnsupported`. The exception and this invocation's output carry only the fixed class. Durable `LastErrorCode` retains the compatible `InvalidResponse` category (or existing timeout/rate-limit/unavailable categories); granular diagnostics are **not** a new persisted history field and cannot explain old rows retroactively. An invalid candidate rejects the entire batch before persistence.

Offline fake responses verify request instructions, intact source/candidates, grounded evidence reconstruction and all-or-nothing gating. Contradictory number/date/actor/negation fixtures supply fake model findings; they **do not prove actual semantic reasoning, completeness or accuracy of a live model**. Exact-quote validation proves quote presence, not entailment of the claim. Successful output below all limits may still omit statements or receive an incorrect model assessment; no exhaustive-coverage or live semantic guarantee is claimed. This source-only change performs no paid calls, existing-job recovery, database mutation/migration, review mutation or embedding execution.

## Future derived-data regeneration: dependency gate

This document does **not** authorize a reset or migration execution. Original timeline entries (IDs, numbers, titles, content and authors) **must survive** any separately approved regeneration. Preserve proposals, review answers, invalidations and audit history too; the initializer is not a reset tool.

Before future operations, inspect the current migration state, target timeline/entry IDs, row counts, active leases and all references privately. Obtain a fresh approved database backup, archive listing and hash; backup creation is not proof of tested restoration. The new forward cause migration is required before code using cause columns can run. Review its SQL and frozen metadata; historical nullable causes are preserved, never guessed/backfilled.

A facts/jobs-only reset may now be impossible without destroying retained evidence: facts can reference other facts through `InvalidatedByFactId`, and preserved proposal invalidations, accepted additions/reviews or other external references can depend on targeted facts. Stop if preserving those rows prevents the scoped reset; do not cascade, disable guards/FKs, delete reviews, or expand scope. Parent/operator must resolve that dependency before any mutation. If safe and separately authorized, the operation must order dependent embedding jobs before targeted facts before extraction jobs, preserve original entries and all retained evidence, and recheck timeline revisions/concurrent proposals atomically. Do not copy old row-count snapshots as current proof.

After independent offline verification and fresh operational approval, inspect dry-run eligibility before one bounded regeneration invocation. This console does not queue embeddings. Existing proposal/job exclusions still apply; do not remove them to force eligibility. Failures are reported, not blindly replayed. Curated car/schema fake fixtures demonstrate prompt, exact-output transport and semantic rejection contracts, not a guarantee that a live model extracts every attribute.

## Offline verification (no remote feeds)

Dependencies must already exist in the local NuGet package cache. `Offline.NuGet.Config` clears package sources and fallback folders; auditing is disabled during restore. A missing cached package fails rather than downloading anything. All new restore/build/test artifacts stay under the initializer's ignored `artifacts/` directory.

From the repository root in PowerShell:

```powershell
$base = (Resolve-Path dotnet/src/ProjectTimeline.FactsInitializer).Path
$artifacts = Join-Path $base artifacts
$props = Join-Path $base IsolatedBuild.props

dotnet restore dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --configfile "$base/Offline.NuGet.Config" --artifacts-path "$artifacts" -p:NuGetAudit=false -p:DesignTimeBuild=true "-p:CustomAfterMicrosoftCommonProps=$props"
dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --artifacts-path "$artifacts" -p:DesignTimeBuild=true -p:BuildProjectReferences=true "-p:CustomAfterMicrosoftCommonProps=$props" --filter 'FullyQualifiedName~TimelineFactInitializerTests|FullyQualifiedName~TimelineFactRetryTests'
dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore --artifacts-path "$artifacts" -p:DesignTimeBuild=true -p:BuildProjectReferences=true "-p:CustomAfterMicrosoftCommonProps=$props" --filter 'FullyQualifiedName~TimelineFact&FullyQualifiedName!~TimelineFactPostgresTests&Category!=LiveModel'
dotnet build dotnet/src/ProjectTimeline.FactsInitializer/ProjectTimeline.FactsInitializer.csproj --no-restore --artifacts-path "$artifacts" -p:DesignTimeBuild=true -p:BuildProjectReferences=true "-p:CustomAfterMicrosoftCommonProps=$props"
```

`DesignTimeBuild=true` bypasses the Web API frontend hook when building test references. `IsolatedBuild.props` excludes legacy `bin/obj` and relocated artifacts from source globs. No launch settings, user secrets, database connection or paid provider is required by these initializer tests. Regression filtering excludes actual PostgreSQL tests and live-model cases regardless of externally supplied opt-in flags. The opt-in safety-unit tests can run offline.

EF InMemory/fake-provider tests and offline SQL translation are **not** proof of PostgreSQL transaction isolation, live-model accuracy or deployment readiness. Do not run the utility against a real database, relational tests or paid models as part of offline verification.
