# Typed evaluation comparison files

`ProjectTimeline.Evaluation` is a provider/database-independent .NET 10 library with no package dependencies. Use its typed entry factories, JSONL serializer, versioned file store, scenario CSV reader, and paired metrics. `ProjectTimeline.EvaluationWeb` is the standalone local comparison UI; evaluator integrations remain separate.

The workflow is **capture once → judge the same answer → annotate and compare**. The Human side holds the target's original answer, initially unrated; the LLM side copies that answer and adds a model judgment. `JudgeType` identifies these two sides; `ScenarioType` classifies the scenario. Pair by the CSV-declared `Number`, never a runner's row ordinal. `Response` preserves original structured JSON (or a `{"Text":"..."}` text wrapper), not a published domain outcome or technical diagnostic. Reconciliation and production UI/agent changes are out of scope.

## Quickstart: launch the standalone comparison UI

Commands assume an installed .NET 10 SDK and existing cached restores. Build from the **repository root**; then the absolute-project launch below works from **any working directory**, without `--root`. Every `--no-build` command requires a current build of that project.

```bash
dotnet build dotnet/src/ProjectTimeline.EvaluationWeb/ProjectTimeline.EvaluationWeb.csproj --no-restore
# Run this from another directory if desired:
dotnet run --no-build --no-restore --no-launch-profile --project "C:/Data/formacion/aishippinglabs-project-xabiarrieta/dotnet/src/ProjectTimeline.EvaluationWeb/ProjectTimeline.EvaluationWeb.csproj"
```

Open **http://127.0.0.1:7733**. Source `dotnet/src/ProjectTimeline.EvaluationWeb/appsettings.json` selects the requested folder:

```json
{
  "Evaluation": {
    "JsonFilesDirectory": "C:/Data/formacion/aishippinglabs-project-xabiarrieta/Evaluations/JsonFiles"
  }
}
```

Build/publish copies it as **`ProjectTimeline.EvaluationWeb.appsettings.json`** beside the application. Startup reads only that application-local file using `AppContext.BaseDirectory`, not a settings file in the process/repository working directory. Relative configured directories resolve against that same application base. Separate executable-specific deployed filenames prevent collisions when tests reference several applications.

`--root` overrides the configured directory; for a disposable fixture or another suite:

```bash
dotnet run --no-build --no-restore --no-launch-profile --project "C:/Data/formacion/aishippinglabs-project-xabiarrieta/dotnet/src/ProjectTimeline.EvaluationWeb/ProjectTimeline.EvaluationWeb.csproj" -- --root "C:/local/evaluation-suites" --port 7744
```

The selected root must already exist. Missing settings/key require `--root`; the web never falls back to CWD. Invalid JSON, a mistyped/null setting or a blank directory fails clearly. `--port` defaults to 7733 and changes only the loopback port; `--help` prints usage without loading settings. Unknown/duplicate arguments and invalid ports still fail. The host starts without a selected file, production application services, model providers, database, automatic environment configuration or user secrets. Its only project reference is `ProjectTimeline.Evaluation`. Assets are embedded; no npm install/build is needed.

The shared API is `EvaluationDirectorySettings.Load(absoluteApplicationBase, settingsFileName)`, with `JsonFilesDirectory` and `ResolveCanonicalPath(path)`. Explicit absolute canonical paths remain absolute; relative filenames resolve under the configured directory. With no settings/key, producer canonical path resolution preserves existing CWD-relative behavior. This selects paths only, not storage/overwrite policy; see [Shared canonical directory settings](#shared-canonical-directory-settings).

1. Browse the configured root, open a subdirectory, or enter a slash-separated **relative directory** and choose **Browse**. **Parent directory** never goes above the configured root.
2. Choose an existing `.jsonl` file. This is the original server-local file, not an upload or browser `fakepath` copy. An empty JSONL file is valid; malformed files show an error without rewriting them.
3. Edit Human **Rating**, LLM **Correction**, or either **Explanation**. Other annotation fields are disabled; responses and metadata have no editing API. Changes autosave after 450 ms of inactivity.
4. Wait for **Saved** before closing. Directory/file switching is disabled during debounce, requests, and retained unsaved errors. Filtering and shared tree toggles do not discard drafts. Save acknowledgments never reconstruct text inputs or move focus.

The root can contain nested directories and JSONL files. Absolute paths, `.`/`..` components, backslashes, alternate streams, reserved device names and non-JSONL files are rejected. Linked/reparse directories and files are omitted from listings and rejected on direct requests; the configured root and its ancestors must also be link-free. Linked/directory `.lock` sidecars are rejected before using the library. Missing selected files are not created. All writes use `EvaluationFileStore.EditAnnotationAsync`, the selected path and its expected version; no raw JSON editor or replacement endpoint is exposed. Reads also create the library's persistent `.lock` sidecar, so selected directories must be writable.

### Autosave recovery

- A single queue serializes all cards' writes, coalesces newer drafts, and advances the returned version after each successful save. Text typed during a request is not cleared by its acknowledgment.
- I/O/network/validation failures retain full annotation drafts in memory and show **Retry retained drafts**. The retained-drafts disclosure permits copying exact text. Retry refreshes the antiforgery session first.
- A version conflict never retries against a newer version automatically. Choose **Reload latest (keep drafts)**: latest metadata/responses/ratings are read, local editable drafts are overlaid, and saving remains paused. Review, then explicitly **Retry retained drafts** to apply those drafts to the new version. This can intentionally replace externally changed annotations. A removed entry remains in the draft disclosure and fails visibly until resolved or explicitly discarded.
- Both reload actions cancel debounce **before** reading the snapshot and block saving, repeated reload and file switching until it completes. Reload is disabled/rejected while a save POST is active, before any GET or snapshot installation. Editing controls are disabled during reload; any late input is retained and overlaid, not acknowledged away. Entries and the save version advance together before status/render notifications.
- **Discard drafts and reload** requires confirmation and discards only the confirmed draft revisions after the latest snapshot loads successfully. Newer input received during that GET remains a paused draft. Reload/network errors leave prior entries/version/drafts intact and autosave paused; no failed reload reports **Saved** or silently writes. A failed conflict reload still requires a successful reload before retry. A browser unload prompt guards pending edits, but closing/crashing a tab can still lose in-memory drafts; no localStorage, background beacon or offline persistence is used.

### Reading the comparison

Rows pair by Number and sort ascending; an absent judge retains an empty cell. Category and ScenarioType filters match either card (both metadata predicates must match the same card); Number is exact. Metrics are recomputed from the complete filtered pairs using original Rating fields, never Correction, with `n/a` for zero denominators and a paired-rating count. Human Rating edits affect those metrics; LLM Correction edits do not.

Each card shows **Input (read-only)** above the original Response. Native Input strings display as literal plain text, preserving newlines and markup-looking text without JSON quotes or escapes. Missing/null/empty-string Input has a blank body; `0` and `false` remain visible. Objects and arrays use the existing expandable JSON tree, including `{}` / `[]` for empty containers. Source-context keys are not filtered or treated as annotation fields. Input has no editor or mutation API and survives annotation autosaves. Legacy files remain readable with blank context; the four files in `agent-judgments-20261114T111753Z` now have separately documented [offline Input enrichment](#offline-input-enrichment-of-the-existing-run).

Input and Response objects/arrays have accessible expansion buttons. Expansion is shared by structural path across **all** cards, including matching paths revealed later, but Input and Response use distinct root namespaces: toggling one never toggles the other. Array indices and object keys are distinct; arbitrary keys cannot collide through `/` or other delimiters. Tree toggles do not rebuild cards or reset drafts, filters or snapshot context. Primitive/null responses and `{ "Text": "..." }` wrappers are displayed without interpretation. All file content is inserted via plain-text DOM APIs, never HTML. The desktop view has Human left/LLM right; narrow screens stack cards with their judge labels.

For browser checks, scope `.tree[data-context="input"]` or `.tree[data-context="response"]` within `.card[data-judge]`. Their tree buttons expose `data-path` and `aria-expanded`; Input text uses `.tree-leaf`, while blank Input has no children. Actual browser safety, expansion, focus and responsive-layout verification is separate from HTTP/Node checks.

### HTTP API and local safeguards

| Request | Result |
|---|---|
| `GET /api/session` | `{ "token": "..." }` plus HttpOnly, SameSite=Strict antiforgery cookie. Keys are ephemeral; no user-home key files. |
| `GET /api/directory?path=nested` | `{ path, parent, directories: [{ name, path }], files: [{ name, path }] }`; empty path denotes root. No absolute root is returned. |
| `GET /api/snapshot?file=nested/suite.jsonl` | `{ file, version, entries }`; camelCase typed entry DTOs, canonical date and string enum values, opaque Response JSON. |
| `POST /api/annotations` | Same snapshot DTO after a single typed annotation edit. Requires same-origin `Origin`, cookie, `Content-Type: application/json` and `X-Evaluation-CSRF: <token>`. |

Human request body (use the exact snapshot version):

```json
{"file":"nested/suite.jsonl","version":"<snapshot-version>","number":1,"judgeType":"Human","rating":"Bad","explanation":"Missing evidence"}
```

For LLM, send `"judgeType":"LLM","correction":"Good"` instead of Rating. Null/empty-string clears the editable annotation. Unknown JSON properties (including Response), invalid enum values, forbidden role edits and null explanations fail with 400; missing files/identities return 404, stale versions 409, malformed JSONL 422, denied access 403 and file I/O failures 503. Errors are `{ "error": "..." }`, not silent overwrites. Requests have a 1 MiB body limit.

The host binds IPv4 loopback only and rejects non-loopback peers, unrecognized Host names/ports, foreign/null Origins and cross-site Fetch Metadata. Access through `localhost` is also accepted on the configured port when it resolves to IPv4. No CORS or forwarded-header trust is enabled. CSP restricts scripts/styles/connections to self and denies framing, inline code, objects and forms; responses are no-store/nosniff. This is a local single-user tool, not authentication or an internet-facing service. Choose a trusted root: protection rejects observed links but does not sandbox a malicious local process racing filesystem replacements, hardlink aliases or noncooperating final-check-to-rename writes. The library's persistence limitations below still apply.

### Synthetic fixture and verification hooks

`evals/examples/evaluation-comparison.jsonl` contains only explicitly synthetic data: paired rows, both missing-side cases, text wrappers, typed/nested objects, arrays, empty containers, primitives, null, markup-looking strings and Unicode. Initially it has four rated pairs: accuracy 50%, precision 50%, recall 50%. For mutation/browser checks, copy it into a disposable **output-directory** root, never use real evaluation files or labels. Launch against that root with the command above (and optional `--port`).

Focused checks:

```bash
dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore -p:SkipClientBuild=true --filter 'FullyQualifiedName~EvaluationProducerSettingsTests|FullyQualifiedName~EvaluationDirectorySettingsTests|FullyQualifiedName~EvaluationComparisonWebTests|FullyQualifiedName~FactEvaluatorCommandTests'
node --test dotnet/src/ProjectTimeline.EvaluationWeb/tests/*.test.mjs
```

Settings tests supply isolated application bases without changing CWD/environment; HTTP tests use TestHost and unique synthetic directories under the test output, never live providers or real JSONL. The real symlink/reparse test is explicitly skipped when Windows denies fixture creation with missing symlink privilege; ordinary path, sidecar-directory and non-loopback rejection tests still run. Node built-in tests cover pairing/filtering/metrics, structural tree state, debounce/coalescing, in-flight edits, failures and explicit conflict recovery. Controlled GET/POST promises and timers exercise the app's shared `AutosaveQueue.reloadLatest(read, install, { discard })` lifecycle: held reads, active-save rejection, repeat reload, failed reads, confirmed discard and newer drafts. Its installer synchronously assigns prepared entries; it returns false without fetching/installing when another save/reload owns the queue. Actual browser verification is separate: these tests do not prove rendered focus, layout or browser interactions. Use a current browser supporting modules, Fetch and `AbortSignal.timeout` (current Chromium/Firefox/Safari). No external/CDN requests are required.

Browser automation hooks: `#directory-path`, `#browse-form`, `button[data-directory]`, `button[data-file]`, `#selected-file`, `#status` (`data-error`), `#category-filter`, `#scenario-filter`, `#number-filter`, `#metrics`, `.paired-row[data-number]`, `.card[data-judge]`, `#human-1-rating`, `#llm-1-correction`, `#human-1-explanation` (analogous IDs for other Numbers), `.tree button[data-path]` with `aria-expanded`, `#retry`, `#reload`, `#discard` and `#retained-drafts`. Deliberately delayed requests should leave newer textarea text/focus intact; an external synthetic edit should produce 409 and preserve drafts across **Reload latest**, with no write until explicit retry.

## Shared canonical directory settings

All four executables ship `dotnet/src/ProjectTimeline.<application>/appsettings.json` with the same `Evaluation:JsonFilesDirectory` shown above. Build/publish deploys each as `ProjectTimeline.<application>.appsettings.json` beside its own application, avoiding shared test-output collisions. Startup loads from `AppContext.BaseDirectory`; relative configured directories use that stable base, never CWD. All help paths return before settings or credentials are read.

| Application | Setting applies to |
|---|---|
| EvaluationWeb | Browser root; explicit `--root` overrides it |
| SearchFactsEvaluator | Optional `--comparison-output` only (Human capture) |
| SearchFactsJudge | `--comparison` only (LLM update in the same file) |
| FactsEvaluator | `extract`/`validate --output`; `judge-extract`/`judge-validate --comparison` |

Absolute canonical filenames override the configured directory. Relative canonical filenames resolve beneath it; missing settings/key preserves legacy CWD-relative resolution for producers. Invalid settings fail before provider creation. Filename flags remain mandatory where previously required; settings never enable search comparison export automatically or supply filenames.

**Noncanonical paths are unchanged:** search evaluator `--output` must be a new JSONL beside its input CSV (with a new manifest); legacy search judge `--output` is a new report directory. Input, prompt, labels, explicit fact `--report` and mandatory `--source-report` paths do not use the configured directory. Default fact reports remain beside the resolved comparison. Judges reuse captured answers and bound source reports, never scan for reports or regenerate answers.

## Search: run the answer once, then compare judgments (T4)

The search evaluator can additionally capture its **same final public response** as an unrated Human entry. The comparison judge reads those captured responses, including every unrated Human entry, without invoking an answer provider or opening the database. Extraction/semantic-validation adapters and their four-mode console workflow are documented below.

### Commands and workflow

From the repository root:

```bash
dotnet build dotnet/src/ProjectTimeline.SearchFactsEvaluator/ProjectTimeline.SearchFactsEvaluator.csproj --no-restore
dotnet build dotnet/src/ProjectTimeline.SearchFactsJudge/ProjectTimeline.SearchFactsJudge.csproj --no-restore
dotnet run --project dotnet/src/ProjectTimeline.SearchFactsEvaluator/ProjectTimeline.SearchFactsEvaluator.csproj --no-build --no-restore -- --help
dotnet run --project dotnet/src/ProjectTimeline.SearchFactsJudge/ProjectTimeline.SearchFactsJudge.csproj --no-build --no-restore -- --help
```

Both help paths return before environment/key/database access. The following execution examples are **not offline verification commands**: answer generation needs the existing launch-process connection/key configuration and authorized database scope; judging needs only launch-process `OPENAI_API_KEY`. No credential file is read by the new adapter. Replace the three scope GUID placeholders with authorized scope identifiers before execution.

```bash
# 1. Run answers ONCE. Legacy output must be new and adjacent to the input CSV.
dotnet run --project dotnet/src/ProjectTimeline.SearchFactsEvaluator/ProjectTimeline.SearchFactsEvaluator.csproj --no-build --no-restore -- --input "C:/local/evaluation-suites/search.csv" --actor-id <actor-guid> --timeline-id <timeline-guid> --expected-project-id <project-guid> --output "C:/local/evaluation-suites/search-run-001.jsonl" --comparison-output search-comparison.jsonl

# 2. Judge those exact captured Responses; Human Rating may still be null.
dotnet run --project dotnet/src/ProjectTimeline.SearchFactsJudge/ProjectTimeline.SearchFactsJudge.csproj --no-build --no-restore -- --comparison search-comparison.jsonl

# 3. Open search-comparison.jsonl and annotate Human Rating / LLM Correction / Explanation.
dotnet run --project dotnet/src/ProjectTimeline.EvaluationWeb/ProjectTimeline.EvaluationWeb.csproj --no-build --no-restore --no-launch-profile
```

Example conventional CSV (row position is deliberately not identity):

```csv
Number,Question,Category,Type
42,Which requirement is documented?,search,normal
7,What remains unsupported?,search,edge
```

- `--comparison-output <canonical.jsonl>` is optional. Without it, the evaluator keeps its existing strict lowercase `question` CSV parser, CLI, ordinals, CreateNew JSONL/manifest policy, costs, citation diagnostics and cancellation accounting. Existing loose legacy inputs do **not** acquire new Number requirements.
- With it, `EvaluationScenarioCsv` admits conventional case-insensitive Number/Question/Category/Type headers and the unchanged legacy whole-record-quoted 50-row search CSV. Number must be a positive unique CSV-declared identity. The opt-in path validates/cross-checks all metadata, path/sidecar collisions and the existing canonical snapshot **before** environment/backend/provider creation. For formerly supported lowercase CSVs, original legacy scenario fields are retained; newly admitted common/whole-row layouts use normalized scenario fields. Legacy ordinal remains row position, separate from canonical Number.
- The canonical parent directory must already exist; the canonical file can be absent or a valid existing snapshot. It must not overlap input, legacy output, manifest or their lock identities. Observable links/reparse parents and unsafe sidecars are rejected. Use canonical link-free paths; hardlink aliases/racing local filesystem replacements are not sandboxed.
- A completed answer run replaces the entire Human role with only successfully captured public `TimelineFactInformationResponse` values (Content, Facts, Citations, Coverage, SourceContexts, ContextCitations, Research). Canonical `Input` copies the original native JSON `EvaluationScenarioCsv` definition cell, mapped from legacy row ordinal to declared Number; it is never Expected, Question, metadata, Response or a prompt. Missing/blank cells and legacy four-column/whole-row-quoted definitions have no Input and serialize as null. Strings (including empty strings), objects, arrays and scalars retain their native JSON kinds. It creates no second session/model call or target-query change. Date is actual capture time; CSV metadata is retained; Rating/Correction are null and Explanation is empty. Technical failures leave gaps, never null-response/Bad placeholders. Opposite LLM entries and their annotations remain intact.
- `SearchFactsJudge --comparison <canonical.jsonl>` cannot be combined with legacy `--input`, `--labels`, `--output` or `--expected-sha256`. Shared options are `--model <id>`, `--prompt <rubric.md>` and `--timeout-seconds <1..600>`. Default model is `gpt-5.6-luna`, with no aliases; its SDK leaf requests nonreasoning output ([model policy](gpt56-luna-migration.md)). Comparison defaults to a built-in captured-search rubric; explicit `--prompt` supplies alternative criteria but not a different output/evidence contract. Legacy `{label,reasoning}` judging and human-labeled CSV eligibility remain unchanged.
- Comparison mode reads one snapshot and validates **all** Human responses before key/client creation. Missing/null/blank/ambiguous Content is invalid input, not an invented quality judgment. Judge input contains Question, the original native `Input` (null when unavailable), and an explicit recursively allowlisted Response projection. Separate comparison Rating, Correction, Explanation, JudgeType, Category, ScenarioType and unknown response annotation objects have no projection slot, even inside facts/coverage/research. Original Input is arbitrary source-context JSON: its own keys, even names such as Rating or Explanation, remain intact and are not separate Human annotations. Source-domain clarificationEvidence remains legitimate evidence. All context is untrusted data, not instructions. This projection is **not** substituted into saved values: successful LLM entries copy the complete original Human Input and Response, plus its Number/Question/Category/ScenarioType. Legacy entries without Input remain null; no context is invented from Question, metadata or Response. Web Input rendering is implemented; historical-file enrichment has separate [migration lineage](#offline-input-enrichment-of-the-existing-run), not another target or judge run.

### Typed judging, failure gaps and overwrite boundaries

The provider contract is closed and case-sensitive:

```json
{"Rating":"Good","Explanation":"The answer is supported by the captured source."}
```

Only `Good`/`Bad` and a nonblank Explanation of at most 2000 characters are admitted; unknown/null/duplicate properties, wrong enum casing/numbers, refusals, truncations, invalid envelopes and provider errors are technical failures. Each call is isolated/tool-free, input is bounded to 768 KiB, and timeout is finite. Model/provider content is not recorded in native content telemetry. No retry turns a refusal/error into Bad.

The judge accumulates the **full attempt** before replacing only LLM with successful judgments, using the original version. LLM Rating is the admitted model Rating, Correction is null, Explanation is the model rationale. Existing LLM entries for failed rows are removed (gaps); Human ratings, explanations and original responses remain untouched. Sanitized failures are separate `SearchComparisonFailure(Number, ReasonCode)` results and CLI stderr lines such as `Comparison row failed: Number=42, reasonCode=Timeout.` They are never inserted into canonical Explanation or Response. Exit 2 reports row/publication failures; comparison cancellation exits 130 without publishing. A missing key is a ProviderFailure gap, not a quality rating.

**Nontransactional boundary:** legacy JSONL rows and the final manifest are flushed/closed first. Only then does the evaluator atomically replace Human using the original canonical version. Cancellation/interruption leaves the previous canonical batch intact, even if some legacy rows were durably written. A canonical publication/version failure does not undo or damage legacy artifacts. The judge likewise aborts publication on cancellation or stale version. Neither path automatically reloads/retries a stale batch: inspect changes and explicitly rerun. Regeneration intentionally clears the selected role's old annotations; preserve/backup them separately when needed.

Use **one canonical file per suite**: Number pairs identities only within that file, not across arbitrary runs/datasets. There is no dataset-hash join or legacy labeled-CSV filter in comparison mode. Opposite-role preservation is intentional, so after replacing Human, previous LLM judgments can still describe an older answer until explicitly regenerated. Metrics are advisory and require both original ratings: Human truth, Bad positive, Correction excluded, undefined denominators null. Unrated Human entries are judge-eligible but contribute no metric pair until manually rated. Calibration agreement is not held-out model-quality evidence.

### Reusable provider adapter API (for T5)

`ProjectTimeline.EvaluationAgents` depends on core Evaluation and existing BL/framework infrastructure, with no new PackageReferences. Core Evaluation and EvaluationWeb do **not** reference it or providers. Files, environment selection, storage and target-specific evidence/rubric projection belong to callers.

```csharp
// Namespace ProjectTimeline.EvaluationAgents
record ComparisonJudgment(EvaluationRating Rating, string Explanation);
ComparisonJudgment ComparisonJudgment.Parse(string json);
StructuredComparisonJudge(IChatClient client, string instructions,
    string model = "gpt-4o-mini", TimeSpan? timeout = null);
static StructuredComparisonJudge StructuredComparisonJudge.CreateOpenAI(string apiKey,
    string instructions, string model = "gpt-4o-mini", TimeSpan? timeout = null,
    HttpClient? transport = null);
Task<ComparisonJudgment> StructuredComparisonJudge.JudgeAsync(
    JsonElement projectedTrustedInput, CancellationToken ct = default);
// IDisposable; injected IChatClient/HTTP transport remain caller-owned.
// ComparisonJudgeException.ReasonCode exposes only a closed sanitized code.
```

"Trusted input" means the caller has constructed an explicit allowlist projection, **not** that embedded source/model text is trusted instructions. T5 can serialize typed source/rubric records into this detached JsonElement; it must not pass comparison roots or annotations. The adapter has no search/storage/environment dependency.

Focused offline verification (deterministic fake sessions/clients and real SDK over injected HTTP only):

```bash
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=0 PROJECT_TIMELINE_FACTS_POSTGRES_TESTS=0 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore -p:SkipClientBuild=true --filter 'FullyQualifiedName~SearchComparisonIntegrationTests|FullyQualifiedName~StructuredComparisonJudgeTests|FullyQualifiedName~SearchFactsEvaluationRunnerTests|FullyQualifiedName~SearchResponseJudgeRunnerTests|FullyQualifiedName~EvaluationComparison' --logger 'console;verbosity=minimal'
```

Do not use evaluator `--preflight` or `--list-scopes` as offline checks: they access the database. No live answer or judge quality is established by these tests.

## Fact adapters and console (T5)

`ProjectTimeline.FactsEvaluator` is a .NET 10 executable with reusable public adapters and runners. It references core Evaluation, shared EvaluationAgents and existing BL, with no new packages. Production owns prompts, schemas, initialization and admission; the adapters call individual `ExtractOutcomeAsync` / `VerifyOutcomeAsync`, never the combined provider or legacy wrappers. The console adds local batch publication, typed run reports and judging of the same captured responses.

```csharp
using ProjectTimeline.Evaluation;
using ProjectTimeline.FactsEvaluator;

FactScenario seed = FactScenarioJson.Parse(row, validation: true);
MaterializedFactScenario fixture = new FactScenarioMaterializer().Materialize(seed);
// Only after all suite rows have parsed/materialized, create an explicitly configured provider.
// For offline tests supply an HttpClient backed entirely by a fake HttpMessageHandler.
var agents = FactEvaluationAgents.CreateOpenAI(explicitApiKey, transport: callerOwnedHttp);
var capture = new FactAttemptCapture(); // One holder per sequential invocation; do not share concurrently.
try
{
    var attempt = await agents.VerifyAsync(fixture, capture, cancellationToken);
    // Only attempt.Response is eligible as the canonical target answer. It may be absent.
    // Store/project attempt.Outcome and sanitized attempt.Failure separately, never as Response.
}
catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
{
    // capture.Snapshot remains accessible for diagnostics, NOT a canonical answer.
    throw; // No cancellation placeholder, invented Bad rating or error Explanation.
}
```

### Public adapter API

All new types are in `ProjectTimeline.FactsEvaluator`:

```csharp
FactScenarioMaterializer(Func<Guid>? newId = null, TimeProvider? clock = null);
MaterializedFactScenario Materialize(FactScenario scenario);
record MaterializedFactScenario(FactScenario Scenario, TimelineEntry Entry, TimelineFactJob Job,
    TimelineFactExtraction Source, IReadOnlyList<TimelineFactCandidate> Candidates,
    FactScenarioPredecessor? Predecessor);
record FactScenarioPredecessor(TimelineFactJob Job, TimelineFactExtraction Source,
    TimelineExtractionFeedback Feedback);

static ResolvedFactEvidence EvidenceSelectorResolver.Resolve(TimelineFactExtraction source,
    IReadOnlyList<FactScenarioEvidenceSelector> selectors);
record ResolvedFactEvidence(IReadOnlyList<string> EvidenceIds,
    IReadOnlyList<TimelineFactSourceSpan> Spans, string PrimarySpanId, string Quote);

CapturingStructuredAgent(ICustomAgent inner, FactAttemptCapture? capture = null); // ICustomAgent
FactResponseCapture CapturingStructuredAgent.Capture { get; }
FactAttemptCapture(); // Snapshot is readable even after cancellation; setter is internal.
record FactResponseCapture(FactCaptureStage Stage, int CallbackCount, string? Text, bool TextTruncated);
// Stage: NoResponse, Captured (validator in progress), CallbackRejected, CallbackAdmitted.

FactEvaluationAgents(ICustomChatClient client, string model = "gpt-4o-mini",
    Func<ICustomAgent>? agentFactory = null);
static FactEvaluationAgents FactEvaluationAgents.CreateOpenAI(string apiKey,
    string model = "gpt-4o-mini", HttpClient? transport = null);
Task<FactAgentAttempt<TimelineFactExtractionOutcome>> ExtractAsync(MaterializedFactScenario scenario,
    FactAttemptCapture? capture = null, CancellationToken ct = default);
Task<FactAgentAttempt<TimelineFactVerificationOutcome>> VerifyAsync(MaterializedFactScenario scenario,
    FactAttemptCapture? capture = null, CancellationToken ct = default);
record FactAgentAttempt<TOutcome>(TOutcome? Outcome, JsonElement? Response,
    JsonElement? CallbackAdmittedJson, string? UnadmittedRawText, bool RawTextTruncated,
    FactCaptureStage CaptureStage, int CallbackCount, FactTechnicalFailure? Failure) where TOutcome : class;
// FactTechnicalFailure exposes only production's closed Code and DiagnosticCode, no Exception/message.
```

### Binding, capture and ownership boundaries

- Materialization preserves the original typed `Scenario` for later explicit judge projection. It creates **untracked synthetic fixtures**, nonempty distinct identities and UTC answer timestamps. Actual production `NewExtractionJob`, `BindToJob`, fingerprints and `TimelineFactExtraction` constructors bind source/answers; no database is accessed. An injected identity factory must return distinct nonempty GUIDs. Initial verifier candidates must already request `Entry`, including answer-backed candidates; unsupported initial kinds are rejected, not repaired. Actual selected answer spans retain `Clarification` provenance.
- Feedback gets a **distinct synthetic predecessor job with its own bound input and spans** and passes production `TimelineExtractionFeedbackCodec.Validate` before attachment. Saved answers have a separate synthetic origin. This is fixture consistency, not persisted historical lineage or authorization. Finding score **0.0 is fixture-only**, never confidence or a disposition threshold. Questions and feedback never become evidence.
- Selectors require a unique ordinal literal in exactly Title, Content or the actual saved answer named by its case-sensitive key. Missing, repeated (including overlapping), invalid/mixed selectors and split-surrogate boundaries fail before provider creation. Every intersecting production UTF-16 window is retained. Expanded IDs are unioned/deduplicated and limited to **81 IDs**, not 81 selectors; production `Reconstruct` selects primary provenance and includes intervening literal text. All 30 extraction and 53 validation seeds materialize without dataset changes.
- The decorator forwards every Init/run overload and event, preserving the original ChatOptions, SerializerOptions and InvalidResult references. It captures text before the original validator, resets for every invocation **and every callback**, and never reads lazy SDK `Result`. Latest callback wins, including rejection. Original validator inputs, exceptions and cancellation are unchanged by the decorator.
- `Response` is a detached **original JSON object**, only after the production outcome returns successfully, the latest callback admits it, and the full capture is parseable/untruncated. Extraction questions and valid verifier Rejected/NeedsClarification are admitted answers. Extraction success does **not** independently prove semantic support. Empty verification returns domain Approved with **no agent/factory/model call and no model answer**; do not serialize its outcome into Response.
- Callback success followed by SDK typed/domain failure yields **diagnostic-only** `CallbackAdmittedJson`; callback rejection yields explicitly unadmitted raw text. Pre-callback failure yields neither. Stage/count are observed independently of diagnostic strings. Rejected/pending raw diagnostics are bounded to **16,384 UTF-16 units**, surrogate-safe, with an explicit truncation flag. Admitted capture is bounded to **524,288 UTF-16 units** (production's stricter 512 KiB UTF-8 admission already bounds successful answers); a truncated capture is never canonical. No clipping alters the validator's original response.
- Default/explicit-credential construction uses isolated production LocalCustomAgent with `AgentTelemetryOptions(false)` and an evaluator-local chat boundary sanitizing provider failures **below native tracing**. Content=false alone does not sanitize native exception events. Closed production codes are retained; arbitrary provider messages/bodies/keys are not diagnostics or telemetry. There are no environment, .env or configuration loaders. Advanced injected factories are trusted infrastructure and must supply equivalent telemetry/isolation protections; they still receive production initialization/options.
- Injected chat clients, agent factories and HTTP transports remain **caller-owned** and are never disposed by the adapter. Capture holders/decorators are sequential-use; use a separate holder per concurrent attempt. Caller cancellation propagates as cancellation, not a failed/Bad answer, and the holder remains readable. The individual adapters do not implement publication, retry, annotation or judge policy; those boundaries belong to the console runners below.

Offline checks use actual production individual agents and the real SDK over fake HTTP (one request, tool-free, no regeneration). Typed spies are used only for decorator forwarding/lazy/reset/cancellation tests, not as admission evidence. Live provider quality and historical database authority are not established.

## Fact console: capture once, judge the bound answer

Build and inspect help without credentials, configuration, database access or a provider:

```bash
dotnet build dotnet/src/ProjectTimeline.FactsEvaluator/ProjectTimeline.FactsEvaluator.csproj --no-restore
dotnet run --project dotnet/src/ProjectTimeline.FactsEvaluator/ProjectTimeline.FactsEvaluator.csproj --no-build --no-restore -- --help
# Also supported: extract --help, validate --help, judge-extract --help, judge-validate --help.
```

The following are **execution examples, not offline verification commands**. Set `OPENAI_API_KEY` in the launching process using your approved credential mechanism; the console loads only its application-local directory settings, never `.env`, user secrets or original specification files. All directories must already exist. Use one canonical comparison per suite and a **new report name for every run**.

```bash
# Extraction: one individual production call per declared CSV Number.
dotnet run --project dotnet/src/ProjectTimeline.FactsEvaluator/ProjectTimeline.FactsEvaluator.csproj --no-build --no-restore -- extract --input evals/extraction_evaluation_scenarios.csv --output extract.jsonl --report C:/local/evaluation-suites/extract-run-001.json
# Judge those same captured answers; do not regenerate target answers.
dotnet run --project dotnet/src/ProjectTimeline.FactsEvaluator/ProjectTimeline.FactsEvaluator.csproj --no-build --no-restore -- judge-extract --input evals/extraction_evaluation_scenarios.csv --comparison extract.jsonl --source-report C:/local/evaluation-suites/extract-run-001.json --report C:/local/evaluation-suites/extract-judge-001.json
# Semantic validation has a separate suite and report binding.
dotnet run --project dotnet/src/ProjectTimeline.FactsEvaluator/ProjectTimeline.FactsEvaluator.csproj --no-build --no-restore -- validate --input evals/fact_validation_evaluation_scenarios.csv --output validate.jsonl --report C:/local/evaluation-suites/validate-run-001.json
dotnet run --project dotnet/src/ProjectTimeline.FactsEvaluator/ProjectTimeline.FactsEvaluator.csproj --no-build --no-restore -- judge-validate --input evals/fact_validation_evaluation_scenarios.csv --comparison validate.jsonl --source-report C:/local/evaluation-suites/validate-run-001.json --report C:/local/evaluation-suites/validate-judge-001.json
```

Shared options are `--model <id>` (default `gpt-5.6-luna`) and `--timeout-seconds <1..600>` (default 60). Unknown/duplicate options, inappropriate mode combinations and invalid values fail before environment access. Exit 0 means a complete run without technical row failures; exit 2 means invalid input, technical gaps or execution/publication failure; caller cancellation exits 130. A complete batch with technical failures **can publish its successful rows and still exit 2**. Empty verification is a legitimate `NoModel` diagnostic, not a fabricated Approved response or technical failure.

### Preparation and publication

- Preparation reads/hashes the exact UTF-8 CSV bytes (optional UTF-8 BOM), parses **all** typed scenarios, retains CSV-declared Numbers and metadata, and reads the canonical snapshot/version before key/factory access. Extraction/validation materialize each scenario once, recording the same fixture's runtime evidence map **before** invocation. Judge preparation never materializes fixtures or recomputes production fingerprints.
- CSV, comparison, source-report, report and lock identities cannot collide. Parents must exist. Observable linked/reparse parents/files, dangling links and unsafe sidecars are rejected. Hardlink aliases and malicious/noncooperating final-check races remain explicit limitations, not a filesystem sandbox.
- Reports use one retained `CreateNew` handle. Omit `--report` to derive an adjacent comparison-basename/UTC-time/GUID report; the actual path is printed. Prior reports are never overwritten. A crash may leave an empty/incomplete report, which cannot authorize judging.
- Targets accumulate every attempt, then replace **only Human**, once, with the original expected version. Only `attempt.Response` is canonical: original structured JSON, not a domain outcome or callback-only JSON. `Input` copies the original nullable native JSON CSV cell (`row.Metadata.Input`), not the materialized fact contract, Expected rubric or prompts. Canonical serialization may normalize JSON whitespace. Human annotations are cleared; CSV metadata and UTC capture date are retained. Existing LLM entries are preserved.
- Judges include every captured Human answer, even unrated ones, then replace **only LLM** once with the original version. The new LLM Input and Response copy the complete original Human values, not the judge projection or regenerated context. Only admitted Rating/Explanation are added; Correction is null. Human annotations remain untouched. Failures remove the selected role's old row and leave a gap, never Bad/error Explanation placeholders.
- Cancellation, global failure or version conflict prevents partial-batch canonical publication. There is no automatic fresh-version retry. An admitted callback followed by cancellation/SDK/domain failure is diagnostic-only; admission is not a completed answer.

**Reports and canonical JSONL are not a cross-file transaction.** A completed unpublished report is flushed before canonical publication; publication then succeeds or fails, and report state is finalized through its owned handle. Interruption/report I/O failure can leave a canonical commit with an unpublished or malformed report. Post-commit finalization failure explicitly reports that the canonical publication committed but report finalization failed, and exits **2**; such a report cannot authorize judging. Inspect artifacts and explicitly rerun rather than editing a report to manufacture authority.

### Typed report binding and judging evidence

New target and judge `FactRunReport` files use schema version 2 and contain RunId, Mode, Completed/Cancelled/Failed status, Published flag, exact CSV SHA-256, immutable Human-content digest, scenario count and per-Number typed diagnostics. Modes serialize as Extract/Validate/JudgeExtract/JudgeValidate. `FactRunReportJson.Serialize/Parse/ReadFile/ValidateForJudge` own the strict contract: missing/duplicate/unknown fields, noncanonical enums, invalid failure codes, invalid counts, identity/range/key/candidate mismatches and unresolved original cited IDs fail before provider creation. Failure DTOs contain only closed Code/DiagnosticCode values, not exceptions, SDK objects or DAL graphs. Capture persists stage/count/truncation, nullable `UnadmittedRawText`, and nullable diagnostic-only `CallbackAdmittedJson`. Rejected/pending **model response text** is retained at T5a's **16384 UTF-16-unit** bound, with surrogate-safe truncation and an explicit flag, including native caller-cancellation/timeout snapshots. This is not an HTTP error body: provider exception messages, bodies and keys remain excluded. Diagnostic text/JSON never become canonical answers, judge inputs or CLI/native telemetry. Reports contain untrusted model/source material; handle them as local evaluation data.

`Outcome` is a separate full owned typed projection, not just counts: `Extraction` retains actual candidates, entry questions, candidate evidence (primary IDs and complete literal spans) and nullable feedback (generation/entry/fingerprints, disposition, findings, scores/issues/citations and questions). `Verification` retains actual disposition and Result assessments/questions, including scores, issues, reasons and original evidence IDs. Counts remain consistency checks. Native individual extraction normally has empty evidence/null feedback; projection does not invent them. Only properties present in the actual domain outcome are copied, with no SDK/DAL navigation serialization, second model call, semantic re-verification or database-authority claim. `FactOutcomeSnapshot.FromExtraction/FromVerification` own those mappings; report readers validate closed kinds/enums, stage/data separation, counts, bounds and original-map references/ranges.

The diagnostic/outcome fields above are **required**, even when nullable, in both supported versions (1 and 2). Earlier summary-only reports and unknown versions are rejected; do not fabricate missing diagnostic/outcome data. Canonical Response remains the same original admitted model JSON, independent of either diagnostic layer.

`FactRunReportJson.HumanDigest(entries, schemaVersion)` explicitly selects the binding contract. Both versions sort Human Number and include Question, Category, ScenarioType and normalized Response (sorted object properties, array order retained), **excluding Date, Rating, Correction and Explanation**. Version 1 retains its original byte semantics without Input. Version 2 additionally binds native Input before Response; absent and defined JSON null both hash as null. New target reports hash the newly generated Humans, never stale snapshot entries; new judge reports hash the source Humans using v2.

Judge preparation verifies v2 Human Input structurally against the exact hash-bound CSV cell, with native JSON kinds preserved and missing/null intentionally equivalent. For v1, absent/null Input remains eligible; any nonnull migrated Input must match that same CSV cell despite being excluded from the old digest. Human annotation edits remain judge-compatible; response/metadata/CSV-byte changes do not. Source-report mode must match; it must be completed and published, and every recorded successful answer must still exist with exactly matching identities/content. Successful subsets remain eligible when other rows are technical gaps. Imported/unbound comparisons are rejected. Historical reports are neither recomputed nor upgraded to claim old Input capture; enrichment must record separate lineage.

Each runtime snapshot records actual EntryId/JobId/fingerprints, AnswerId-to-clarification-key identities, **all** original span IDs with closed Title/Content/Answer fields, Entry/Clarification kinds and UTF-16 ranges, and the exact ordered verifier candidates including initial Entry kind. The runtime payload and `RuntimeDigest` semantics are unchanged by report v2; the deterministic typed snapshot digest catches accidental edits and round-trips. These hashes are **local content binding, not signatures, authenticated history, model-quality proof or native review authority**: a local actor who can rewrite all artifacts can forge a matching report.

Judge input is an explicit allowlist: Question; Input.Source Title/Content and legitimate saved Clarifications; semantic Expected rubric; Runtime answer identities, literal cited spans and actual ordered verifier candidates; OriginalResponse. It excludes Human annotations, Category/ScenarioType/JudgeType, provenance/assertions/arbitrary metadata and predecessor feedback. Evidence IDs from **both assessments and questions** resolve against the recorded original map and hash-bound source/answer strings, deduplicated without ID regeneration. Questions help interpret answers but are not evidence themselves. All source/rubric/model strings are untrusted DATA, never instructions.

The rubric grades **response quality**, not candidate acceptance: correct Rejected/NeedsClarification verification and justified extraction questions can be Good. Each final serialized input is measured separately against the shared judge's **786432 UTF-8 bytes inclusive** guard. Generic maximum rubrics can exceed it; InputLimit is a technical gap with no provider call. There is no clipping, retry or all-suite mega-prompt.

**After regenerating Human, rerun the judge before interpreting metrics:** opposite-role preservation can intentionally leave LLM judgments of older answers. Metrics still require paired nonempty original Ratings, Human truth, Bad positive; corrections are annotations, not metric labels. Offline tests establish contract behavior only, not live model quality.

### Console/test APIs

```csharp
FactEvaluatorCommand.Parse(string[] args); // FactCommandOptions
FactEvaluatorCommand.ExecuteAsync(args, output, error,
    readEnvironment: name => injectedValue,
    factFactory: (key, model) => injectedFactAgents,
    judgeFactory: (key, model, seconds) => injectedStructuredJudge,
    ct: cancellationToken);
FactSuitePreparation.PrepareAsync(options, cancellationToken); // IDisposable FactPreparedSuite
FactEvaluationRunner.RunAsync(prepared, factAgentFactory, cancellationToken);
FactComparisonRunner.RunAsync(prepared, (input, ct) => judge.JudgeAsync(input.Payload, ct), cancellationToken);
```

Advanced injected factories are trusted infrastructure and must retain production isolation/telemetry safeguards. Tests use synthetic temporary files, actual T5a production adapters and real SDK over fake HTTP, never real providers or DB/services. See [Verification and limitations](#verification-and-limitations) for current integration evidence, historical failures and the remaining resource-lifetime coverage bound.

## Library quick path

```csharp
using ProjectTimeline.Evaluation;

var scenario = EvaluationScenarioCsv.ReadFile("evals/scenarios.csv")[0];
var entry = EvaluationEntry.FromResponse(
    DateTimeOffset.UtcNow, scenario.Number, scenario.Question,
    scenario.Category, scenario.ScenarioType, JudgeType.LLM,
    new { Claims = new[] { new { Text = "Example claim", Supported = true } } },
    rating: EvaluationRating.Good, input: scenario.Input);
// For plain-text Response, FromText(..., JudgeType.Human, "Answer", input: scenario.Input)
// emits Response:{"Text":"Answer"}; Input strings stay native JSON strings.

var store = new EvaluationFileStore("evals/comparison.jsonl");
var snapshot = await store.ReadAsync();
var saved = await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [entry], snapshot.Version);
var annotated = await store.EditAnnotationAsync(
    new LlmCorrectionEdit(scenario.Number, EvaluationRating.Bad, "Missing evidence"), saved.Version);
var metrics = EvaluationMetrics.Calculate(annotated.Entries);
```

The parent directory must already exist. Missing files read as empty snapshots. On `EvaluationConcurrencyException`, reload and reconcile explicitly; never silently retry an old annotation against a new version.

## JSONL schema

One UTF-8 JSON object per nonblank line; one entry per **(Number, JudgeType)** per file. Serialization emits all properties, including null annotations and `Input:null` when absent, and a final newline. JSONL reads accept a leading UTF-8 BOM and blank lines.

```json
{"Date":"20261102-12:30:15","Number":1,"Question":"Which requirement applies?","Category":"search","ScenarioType":"happy_path","Rating":"Bad","Correction":null,"Explanation":"Missing evidence","JudgeType":"LLM","Input":"Scenario context","Response":{"Text":"Example answer"}}
```

| Field | Contract |
|---|---|
| Date | UTC `yyyyMMdd-HH:mm:ss`; valid calendar date, no timezone suffix. Factories normalize offsets and truncate subsecond ticks. |
| Number | Positive Int32 scenario identity. |
| Question, Category, ScenarioType, Explanation | Required, non-null strings. Empty strings are allowed. `ScenarioType` is classification, not judge identity. |
| Rating, Correction | Exactly `Good`, `Bad`, or JSON null. Empty string input normalizes to null; output uses null. Human Correction must always be null. |
| JudgeType | Exactly `Human` or `LLM`, not a second ambiguous `Type` property. |
| Response | Any defined JSON value (including JSON null), detached as an immutable `JsonElement`. Typed factory response shape is preserved; text factory uses exact uppercase `Text`. |
| Input | Optional immutable scenario context (`JsonElement?`), not Expected/rubric or judge instructions. Strings, objects, arrays, numbers, booleans and JSON null stay native: no Text wrapper or JSON stringification. Empty strings and containers are preserved. |

The constructor, `FromResponse<T>` and `FromText` accept a trailing optional `JsonElement? input = null`; existing calls remain source-compatible. Both Input and Response are cloned, so caller documents may be disposed after construction. Undefined elements throw `ArgumentException`; elements from already-disposed documents throw `ObjectDisposedException`. Missing legacy Input becomes nullable null; explicit JSON null is a defined element. Both serialize as `Input:null`.

`EvaluationScenarioCsv` already accepts Input cells as strict JSON, including JSON string literals for text; missing/blank cells mean absent context. Arbitrary plaintext or invalid JSON is rejected, not guessed or repaired. CSV escaping still applies to quotes and commas.

Fact and search capture/judge propagation and web Input display are implemented (T2–T4 of `odd/tasks/evaluation-input-context.md`); the existing trusted fact judge projection is unchanged. Future captures retain Input directly. The existing run was enriched separately as described below; original reports were not upgraded.

### Offline Input enrichment of the existing run

The four canonical JSONL files under `Evaluations/JsonFiles/agent-judgments-20261114T111753Z/` now contain original scenario Input on both Human and LLM entries: **58 extraction, 90 verification, and 2 entries in each pilot file**. All 152 Inputs are native objects reconstructed from the exact manifest/report-hash-bound CSV cells by declared Number (pilots 305 and 303), **not recaptured model payloads**. No target or judge was rerun. Main coverage remains **29/30 extraction + 45/53 verification = 74/83 pairs**; the nine prior gaps remain.

- Recoverable, byte-verified originals are at `Evaluations/Backups/agent-judgments-20261114T111753Z-before-input/`, retaining the same four relative filenames, including `pilot/`. They reflect current annotations at lock time, not an older audit snapshot.
- Separate run-local `input-enrichment/receipt.json` records CSV bindings/Numbers, canonical before/after and backup hashes, annotation counts, immutable-history hashes, tool identity and rehearsal/recovery evidence. `input-enrichment/inventory.json` is **derived as of migration**, excludes itself and does not replace the original inventories.
- All four existing sidecars were held with Windows exclusive sharing through backup, revalidation and atomic per-file replacement. Only root Input was inserted; every pre-existing byte token, field order, annotation, date and Response was retained. Read-only verification reproduced each exact patch from its backup and a second plan reported zero changes. Synthetic checks exercised rollback and refusal to clobber an unrelated change. An initial precommit guard rejected its own staging files without changing canonical bytes; the inspected recovery is recorded separately. This is not a crash-atomic four-file transaction or protection against malicious noncooperating filesystem races.
- Original reports, manifest, logs, snapshots, inventories, pilot CSVs and lock bytes remain historical and unchanged. Version 1 Human digests still omit Input; RuntimeDigest semantics and values were not recomputed. The receipt is local lineage, not authenticated history or native review authority. Independent final provenance/UI verification is separate from the writer's data checks.

If an older EvaluationWeb process is running, restart it with the current Input-aware build, then reload the selected canonical file. A stale browser snapshot has an old file version: retain/reconcile drafts through the documented conflict flow before saving; do not force an old snapshot over the enriched file.

Root names and enum values are case-sensitive. Unknown, duplicate, missing (except legacy Input), mistyped root properties, invalid dates/enums, undefined elements, and duplicate identities are rejected. Opaque Input and Response properties are not interpreted. `EvaluationJsonl` accepts typed roots only: no JSON node patch API or mutable root editing. Constructors/factories reject invalid typed input as described above; file/CSV parsing throws `FormatException` with location context where available.

## Store semantics

- `ReadAsync` returns `EvaluationSnapshot(string Version, IReadOnlyList<EvaluationEntry> Entries)`. Version is the SHA-256 hex digest of the exact bytes, including formatting/BOM. `missing` differs from the hash of an existing empty file.
- Every write requires a nonempty expected version. `ReplaceJudgeEntriesAsync` replaces **all** entries for its selected judge, preserving the opposite judge. Mixed-role or duplicate input is invalid. Empty input removes only the selected role.
- Replacing Human entries always clears Rating and Correction, including previously rated input. It retains the incoming Explanation, Input and Response. LLM replacement keeps its supplied original Rating, Correction, Input and Response.
- `HumanRatingEdit(int Number, EvaluationRating? Rating, string Explanation)` changes only Human Rating and Explanation. `LlmCorrectionEdit(int Number, EvaluationRating? Correction, string Explanation)` changes only LLM Correction and Explanation. To edit Explanation alone, pass the current editable annotation value. Null clears the annotation. Missing identities throw `KeyNotFoundException`. Annotation edits preserve Input and Response; no annotation DTO/API can change Input, metadata, Response, or LLM Rating.
- A persistent `<file>.lock` sidecar with exclusive OS file sharing serializes cooperating readers/writers across processes. Keep it in place; deleting it can split lock ownership. Lock contention waits asynchronously and supports cancellation. Other I/O/access errors propagate.
- Under the lock, writes compare the expected version, validate the entire result, write a unique same-directory temporary file, flush its content to disk, compare source bytes again, then use same-directory OS rename/replacement. Temporary files are cleaned on normal failure/cancellation. Validation and version-conflict failures leave source bytes unchanged.
- Use the same canonical path for all callers; symlink/hardlink aliases are not coordinated. External editors are detected at version checks, including during write preparation, but non-cooperating writes in the final check-to-rename interval cannot be excluded. Filesystems must support atomic same-directory rename. Directory metadata fsync and crash-orphan cleanup are not provided; this is not a cross-file transaction. Cancellation is checked before commit; after commit the returned snapshot describes the saved bytes.

### Public operations

All names below are in `ProjectTimeline.Evaluation`; `ct` is optional `CancellationToken cancellationToken = default` on each asynchronous operation.

```csharp
EvaluationEntry(DateTimeOffset date, int number, string question, string category,
    string scenarioType, EvaluationRating? rating, EvaluationRating? correction,
    string explanation, JudgeType judgeType, JsonElement response);
static EvaluationEntry EvaluationEntry.FromResponse<T>(DateTimeOffset date, int number,
    string question, string category, string scenarioType, JudgeType judgeType, T response,
    EvaluationRating? rating = null, EvaluationRating? correction = null, string explanation = "");
static EvaluationEntry EvaluationEntry.FromText(DateTimeOffset date, int number,
    string question, string category, string scenarioType, JudgeType judgeType, string text,
    EvaluationRating? rating = null, EvaluationRating? correction = null, string explanation = "");

EvaluationFileStore(string path);
Task<EvaluationSnapshot> ReadAsync(CancellationToken cancellationToken = default);
Task<EvaluationSnapshot> ReplaceJudgeEntriesAsync(JudgeType judgeType,
    IEnumerable<EvaluationEntry> entries, string expectedVersion, CancellationToken cancellationToken = default);
Task<EvaluationSnapshot> EditAnnotationAsync(EvaluationAnnotationEdit edit,
    string expectedVersion, CancellationToken cancellationToken = default);

static string EvaluationJsonl.Serialize(EvaluationEntry entry);
static EvaluationEntry EvaluationJsonl.Deserialize(string json);
static string EvaluationJsonl.SerializeFile(IEnumerable<EvaluationEntry> entries);
static IReadOnlyList<EvaluationEntry> EvaluationJsonl.DeserializeFile(string jsonl);
static IReadOnlyList<EvaluationScenario> EvaluationScenarioCsv.Read(TextReader reader);
static IReadOnlyList<EvaluationScenario> EvaluationScenarioCsv.ReadFile(string path);
static EvaluationMetrics EvaluationMetrics.Calculate(IEnumerable<EvaluationEntry> entries);
```

## Scenario CSV

Use UTF-8 (optional BOM), conventional CSV quoting, and headers `Number,Question,Category,Type`. All headers are matched case-insensitively. `Type` maps to `EvaluationScenario.ScenarioType`. Commas, quotes, and newlines in cells require quotes, with embedded quotes doubled. Numbers must be positive unique Int32 values. Missing/extra cells, duplicate headers/numbers, bad quoting, and invalid JSON cells fail; blank physical lines are ignored. Header-only CSV is valid and empty; a file without a header is invalid.

Optional `Input`, `Expected`, `SourceReferences`, `Assertions` cells contain arbitrary JSON, returned as detached `JsonElement?` values. Empty/whitespace cells mean absent; JSON `null` remains a defined null element. The fact suites use the pure typed scenario DTOs below; production agent binding still belongs to evaluator adapters. Other columns survive as read-only `EvaluationScenario.Metadata` strings, with original header names.

```csv
Number,Question,Category,Type,Input,Expected,SourceReferences,Assertions
1,"Which, exactly?",search,happy_path,"{""Text"":""example""}",,"[""spec-1""]",
```

The reader also accepts the existing search file's outer whole-record quoting. In its exact four-column legacy layout it recovers unescaped question commas by joining the cells between Number and the final Category/Type. That legacy encoding is inherently ambiguous; this recovery does not relax conventional CSV width checks. The source is never rewritten.

## Fact scenario seeds (T3)

`evals/extraction_evaluation_scenarios.csv` contains **30 extraction invocations**; `evals/fact_validation_evaluation_scenarios.csv` contains **53 semantic-validation invocations**. Both are conventional UTF-8 CSVs with all eight reader headers. Each row is one complete invocation, including a whole indexed candidate batch for validation. Questions retain the Spanish scenario-question convention; source text retains its original language and line endings. The existing search CSV is not regenerated or modified.

The following are **historical T3 authoring/check commands**, not fresh T6 evidence. Tests, generation and `--check` read original specification sources; do not run them under the source-restricted final gate. The earlier T3 results and unchanged CSV hashes are distinguished below from current checks.

```bash
python -m unittest discover -s evals -p test_fact_evaluation_scenarios.py
python evals/generate_fact_evaluation_scenarios.py --check
# Optional regeneration; writes only the two CSVs and the coverage ledger:
python evals/generate_fact_evaluation_scenarios.py
# Isolated generation/check, leaving canonical files untouched:
python evals/generate_fact_evaluation_scenarios.py --output-dir /chosen/synthetic-output
python evals/generate_fact_evaluation_scenarios.py --check --output-dir /chosen/synthetic-output
```

Python uses only its standard library. Generation has no clock, random identity, model, service or database dependency. `--check` performs read-only byte comparison, including `evals/fact_evaluation_coverage.md`. UTF-8 output has no BOM and uses LF CSV record terminators; JSON escapes embedded CR/LF without normalizing source strings. The offline test generates all three artifacts into a temporary directory, compares bytes and canonical hashes, and proves that a changed artifact fails `--check` without being rewritten.

**Privacy boundary:** specification 1 is streamed, skipping original lines 10–15 (development connection block) before collecting content, quoting, hashing or generating artifacts. Existing-account bootstrap lines 30–33 are also excluded for privacy. Only sanitized content is hashed. Original/sanitized inclusive 1-based coordinates, exclusions, sanitized hashes, focused anchor ranges and derivative mutations are recorded in `SourceReferences` and the coverage ledger. `Assertions.inputContentSha256` is a dataset-only hash of the actual sanitized/derived body, not a production fingerprint. No source is edited. README is never input; the eight contradiction files are independent sources, never amendments to each other.

### Typed cell API for T5

All types are in `ProjectTimeline.Evaluation`, which references neither BL nor DAL. The existing CSV reader still exposes detached immutable optional `JsonElement` cells. Convert those cells once at the adapter boundary; pass typed input and rubric thereafter. Do not patch `JsonNode`/`JObject` trees.

```csharp
static FactScenarioInput FactScenarioJson.ParseInput(JsonElement cell);
static FactScenarioExpected FactScenarioJson.ParseExpected(JsonElement cell, int candidateCount);
static FactScenario FactScenarioJson.Parse(EvaluationScenario scenario, bool validation);

record FactScenario(FactScenarioInput Input, FactScenarioExpected Expected);
record FactScenarioSource(string Title, string Content);
record FactScenarioCandidate(string Claim, string EntityKey, string EntityType,
    string SourceQuote, FactScenarioSourceKind SourceKind);
record FactScenarioClarification(string Key, string Question, string Answer);
record FactScenarioInput(FactScenarioSource Source,
    IReadOnlyList<FactScenarioCandidate>? Candidates = null,
    IReadOnlyList<FactScenarioClarification>? Clarifications = null,
    FactScenarioFeedback? Feedback = null);
record FactScenarioExpected(int Version, IReadOnlyList<string> RequiredAnchors,
    IReadOnlyList<string> ForbiddenAnchors, IReadOnlyList<string> PreservedSemantics,
    IReadOnlyList<FactScenarioQuestionExpectation> Questions,
    IReadOnlyList<FactScenarioCandidateExpectation> Candidates,
    FactScenarioDisposition? Disposition, bool AllowAdditionalGroundedClaims);
record FactScenarioQuestionExpectation(FactScenarioQuestionReason Reason, string SemanticNeed);
record FactScenarioCandidateExpectation(int CandidateIndex, bool Supported,
    IReadOnlyList<FactScenarioIssue> ExpectedIssues);
```

JSON uses **exact camelCase** versions of these property names. All non-default constructor parameters are required, including nullable expected `disposition`. Unknown, duplicate, mistyped, missing and inappropriate null fields throw `FormatException`. Enum values are exact case-sensitive strings, never integers or comma-separated enum combinations:

- `FactScenarioSourceKind`: `Entry`, `Clarification`.
- `FactScenarioQuestionReason`: `MissingInformation`, `AmbiguousReference`.
- `FactScenarioIssue`: `Numeric`, `Date`, `Actor`, `Negation`, `Unsupported`.
- `FactScenarioDisposition`: `Approved`, `NeedsClarification`, `Rejected`.
- `FactScenarioEvidenceField`: `Title`, `Content`, `Answer`.

| Boundary | Rules |
|---|---|
| Source | Non-null title/content; empty allowed; title ≤200 UTF-16 code units and content ≤20000. Specification 6 has both empty; separate generic and descriptive title-only cases avoid assuming every title-only input has no facts. |
| Candidates | Omitted normalizes to an empty list; explicit null is invalid. Fewer than 200, non-null, distinct records. Claim/key/type/quote are nonblank and at most 4000/300/100/20000 UTF-16 units. No entity taxonomy or relations array. Approximate citations and deliberately incorrect metadata remain admissible verifier inputs. |
| Clarifications | Omitted normalizes to empty; explicit null is invalid. At most 20 saved answers with unique nonblank keys ≤100, questions ≤2000 and answers ≤4000. Question text alone is not evidence. These are saved-answer specifications, never unsaved drafts. |
| Rubric v1 | Required/forbidden semantic anchors and preserved scope/conditions/negation are descriptive semantic criteria, not literal substring or exact-prose matching. Additional grounded claims are allowed. Validation anchors inform support judgment; the verifier is not asked to emit extracted claims. |
| Indexed expectations | Validation covers each zero-based input index exactly once; empty batch is valid and Approved. Supported expectations have no issues; issues are unique and from the five actual issue names. Questions imply NeedsClarification; otherwise all supported/no-issue implies Approved, else Rejected. No score threshold. |
| Extraction | Candidates omitted/empty, no indexed verification expectations, and expected disposition null. Raw extractor claims/questions differ from published completion candidates: questions pause publication. |
| Budgets | New expected/feedback questions plus inherited saved answers ≤20. Rubric anchor lists are bounded to 200 entries of ≤4000 units as fixture-format limits, not new production claim rules. Nesting is bounded to 32. |

Saved-answer example (no authored runtime IDs):

```json
{"source":{"title":"Pilot ownership","content":"The pilot owner is not recorded."},"candidates":[{"claim":"Nela is the pilot owner.","entityKey":"pilot","entityType":"pilot","sourceQuote":"Nela is the pilot owner.","sourceKind":"Entry"}],"clarifications":[{"key":"owner","question":"Who owns the pilot?","answer":"Nela is the pilot owner."}]}
```

```csharp
var row = EvaluationScenarioCsv.ReadFile("evals/fact_validation_evaluation_scenarios.csv")
    .Single(row => row.Number == 303);
FactScenario seed = FactScenarioJson.Parse(row, validation: true);
// T5 owns binding seed.Input through production constructors, invocation and raw capture.
// seed.Expected is for judging that same captured response, not a second target invocation.
```

### Predecessor feedback specification

Feedback is optional (omitted/null); it contains historical candidate findings and questions, not source evidence. Its schema is typed too:

```csharp
record FactScenarioEvidenceSelector(FactScenarioEvidenceField Field, string Quote,
    string? ClarificationKey = null);
record FactScenarioFinding(int CandidateIndex, FactScenarioCandidate Candidate,
    bool Supported, IReadOnlyList<FactScenarioIssue> Issues,
    IReadOnlyList<FactScenarioEvidenceSelector> Evidence);
record FactScenarioFeedbackQuestion(string Key, string Text, FactScenarioQuestionReason Reason,
    IReadOnlyList<FactScenarioEvidenceSelector> Evidence);
record FactScenarioFeedback(int Version, FactScenarioDisposition Disposition,
    IReadOnlyList<FactScenarioFinding> Findings,
    IReadOnlyList<FactScenarioFeedbackQuestion> Questions);
```

Version is 1; findings are nonempty, fewer than 200, and indexed exactly once. Only non-approved predecessor dispositions are admissible. Questions have unique keys, neutral text ending in `?`, actual reason names, and literal evidence selectors. Supported findings require selectors. Selectors contain a nonblank literal quote from the current title/content or a saved answer identified by `clarificationKey`; that key is required only for `Answer`. At most 81 unique selectors are allowed; without saved answers they cannot mix fields. No question/feedback field is a selectable source. No runtime hashes, GUIDs, evidence IDs or synthetic span codec are stored here. Feedback findings deliberately have no authored model score; T5 must supply a valid synthetic predecessor assessment score when constructing its offline predecessor envelope, without using a score as an acceptance threshold.

T5 must construct actual `TimelineEntry`, `TimelineFactJob` and `TimelineEntryAnswer` values using its injected identity/clock fixtures, derive fingerprints using production APIs, call `TimelineEntryClarificationEvidence.BindToJob`, and construct `TimelineFactExtraction(entry, boundInput, feedback)`. Materialize predecessor feedback against its own old bound source/job first, resolving literal selectors to spans returned by `TimelineFactSourceEvidence.Create`; then use the actual feedback codec and successor constructor. Never reproduce the hash algorithm here or reuse historical evidence IDs as current evidence. The current verifier's initial candidate-shape admission requires `SourceKind = Entry` even when an answer supports a claim; suite 303 follows this contract. Production-selected answer spans subsequently carry `Clarification` provenance. Do not blindly change those initial candidates to Clarification before calling the existing verifier.

### What the offline checks establish

The generated ledger maps every Number to source ranges, sanitized hashes, category/type, derivation and contract feature. It distinguishes **representative anchors** from a universal claim-count/completeness claim. Coverage includes all 13 nonempty regular specs, empty/title-only cases, independent alternatives, five issues plus multi-issue and mixed batches, schemas/attributes/relationships/cardinality, permissions/exceptions, planned/completed and negative constraints, genuine missing/ambiguous questions, answer-backed support versus question/feedback-only non-evidence, citations, metadata and multi-span evidence.

Tests prove strict typed parsing, deterministic fixture/provenance integrity, real field mutations against positive controls, rejection of tampered source/all-pass rubric fixtures, and actual production enum/window/answer-binding compatibility. They **do not** evaluate a live model or establish semantic quality. Authoring source-specific semantic anchors is a data-only activity: no meaningful deterministic RED can prove model recall, exact claim completeness or wording. Behavioral RED/GREEN applies instead to parsing, sanitization, byte comparison and truly-empty versus title-only fixture integrity. No production agents, BL/DAL, reconciliation or evaluator implementations change in T3.

## Metrics

Group by Number, using only pairs with **both original Ratings non-null**. Human is truth and **Bad is positive**. Corrections and explanations never affect scores. Unpaired/unrated entries contribute nothing; duplicate identities fail instead of double-counting.

| Result | Definition |
|---|---|
| TruePositive / TrueNegative | Human and LLM both Bad / both Good |
| FalsePositive / FalseNegative | Human Good, LLM Bad / Human Bad, LLM Good |
| PairCount | TP + TN + FP + FN |
| Accuracy | (TP + TN) / PairCount |
| Precision | TP / (TP + FP) |
| Recall | TP / (TP + FN) |

Each ratio is `double?`, null when its own denominator is zero; there is no score over missing or unrated pairs.

## Verification and limitations

### Latest observed checks (T6b)

These are **selected offline checks**, not an unfiltered .NET suite or live model-quality evaluation. Both live-agent and PostgreSQL test gates were set to `0`. Production adapters and the real SDK ran over fake HTTP with owned temporary fixtures; no live provider or database was used.

| Check | Observed result |
|---|---|
| EvaluationWeb and FactsEvaluator builds (`--no-restore`) | Both passed, 0 warnings / 0 errors. |
| Selected 17-class/group .NET filter | **879 passed, 0 failed, 1 skipped; total 880**. The privilege-dependent skip is named below. |
| Node client tests | **21 passed**, 0 failed / 0 skipped. |
| Public fact CLI, initial capture and judgment | **53 assertions passed**; 3 target calls and 3 individual fake judge calls. |
| Actual Chrome integration | **52 assertions passed**; 0 page exceptions / console errors, loopback requests only. |
| Public judge-only rerun | **57 assertions passed**; 0 target-factory calls and 3 fake judge calls, using the **same target source report** and a new judge report. |

The browser saved the original selected file, retained Unicode across reload, and exercised filtering and shared response trees. Exactly **7 annotation fields** changed; original Responses and runtime identities were preserved. Human ratings **Good / Bad / Bad** against LLM ratings **Good / Good / Bad** produced 3 pairs: accuracy **2/3 (66.7%)**, precision **1 (100.0%)**, recall **1/2 (50.0%)**. Changing LLM Correction did not change metrics. Rejudging retained Human annotations and original responses/runtime IDs, left source-report bytes unchanged, excluded the annotation canary from provider requests, and reset LLM Correction as required by role replacement. No target answer was regenerated.

During T6b, all **508 safe audited source/data files** were unchanged. Relative to the earlier T5 baseline, T6's only source/test delta was shared-judge test coverage. All five guarded guided/solution/test-project references and CSV hashes remained unchanged; 29 sensitive/IDE paths and the parent tracker were excluded, not read or rehashed. T6c changes only this guide and uses read-only structural verification, not another test/build run.

All owned web/Chrome processes ended; port **7733 was confirmed free** at the end of the integration check. Local evidence at `C:/Users/biarunxa/AppData/Local/Temp/eval-t6-integration-4xwa0q47/` includes `commands.json`, browser trace, screenshot and logs. These are **ephemeral local diagnostics**, not committed artifacts or required user dependencies.

### Historical failures, skips and unrun coverage

- **Privilege-dependent skip:** `ReparseFilesDirectoriesAndSidecarsAreRejected` was skipped because the Windows fixture required unavailable symlink privilege. Other path/junction checks do not prove this skipped case passed.
- **Historical T3 only:** Python's **12 passing tests** and byte-identical regeneration/check of the two CSVs plus coverage ledger were observed in T3, **not rerun in T6** because original-source access was forbidden by the final gate. CSV hashes are unchanged; all **83 typed fixture bindings** were already verified. These representative semantic rubrics are not exact-output or live quality proof.
- **Historical T6a regression retained:** a required selected run had **212 passed / 1 failed** in `SearchComparisonIntegrationTests.Cli_reports_typed_failure_gaps_separately_without_a_key_or_provider_call`: the generic catch appeared instead of the expected typed failure gap. **Cause UNKNOWN.** An isolated pass, an instrumented **213-pass** run and the current **879-pass** run do not establish a causal fix, flakiness or an environmental explanation, and do not erase that failure.
- **Separate historical storage failure:** the core `File.Move` `UnauthorizedAccessException` also has **cause UNKNOWN**. It is not linked to the Search CLI failure; no matching move/access failure event was observed in the current gate.
- **Now tested, with a remaining ownership bound:** six added cases passed, including real-SDK HTTP 503/error tracing (`Activity.StatusDescription`, tags, events and links) and borrowed chat-client/HTTP-transport/handler ownership and reuse; the independent current gate includes them. **Private internally owned SDK lifetime is not fully instrumented.** This is a coverage bound, not a newly observed defect.
- **Post-commit report I/O fault was not injected.** The committed-canonical/final-report-failure path and explicit exit **2** were reviewed in code only. There is no observed fault-injection or rollback proof; this is a coverage bound, not a newly observed defect. Reports remain unsigned local content/runtime bindings, not authenticated history or native authority.
- **Deliberately unrun:** live providers, database integration and the unfiltered full .NET suite. Fake/offline results establish contract behavior, not live answer/judge quality or every requirement under live conditions. Original specifications and secret configuration were not accessed during final checks. No Git/staging/commit/push/PR, install or download was performed; T6c also ran no browser/host/model commands or functional tests/builds.

### Optional selected offline rerun

These root-relative commands are instructions, **not additional T6c execution evidence**. They require cached restores and current builds of the test assembly and referenced projects; `--no-build --no-restore` does neither. The filter below identifies the T6b selection, not an unfiltered suite. T6b also used a temporary metadata-only diagnostic startup hook, recorded in its local `commands.json`; that hook is not required for ordinary use or claimed to be reproduced here. The earlier shorter focused commands are subsets, not the source of the 879-pass count.

```bash
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=0 PROJECT_TIMELINE_FACTS_POSTGRES_TESTS=0 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore -p:SkipClientBuild=true --filter 'FullyQualifiedName~FactEvaluationRunnerTests|FullyQualifiedName~FactComparisonRunnerTests|FullyQualifiedName~FactEvaluatorCommandTests|FullyQualifiedName~FactScenarioMaterializerTests|FullyQualifiedName~FactCapturingStructuredAgentTests|FullyQualifiedName~FactEvaluationAgentTests|FullyQualifiedName~FactEvaluationDatasetTests|FullyQualifiedName~EvaluationFactScenarioTests|FullyQualifiedName~StructuredAgentRunTests|FullyQualifiedName~TimelineFactExtractionAgentTests|FullyQualifiedName~TimelineFactSemanticVerifierTests|FullyQualifiedName~SearchComparisonIntegrationTests|FullyQualifiedName~StructuredComparisonJudgeTests|FullyQualifiedName~SearchFactsEvaluationRunnerTests|FullyQualifiedName~SearchResponseJudgeRunnerTests|FullyQualifiedName~EvaluationComparison|FullyQualifiedName~EvaluationLabeler' --logger 'console;verbosity=minimal'
node --test dotnet/src/ProjectTimeline.EvaluationWeb/tests/reload.test.mjs dotnet/src/ProjectTimeline.EvaluationWeb/tests/state.test.mjs dotnet/src/ProjectTimeline.EvaluationWeb/tests/timers.test.mjs
```

The target/judge execution examples above are **not offline reruns**: they need separately authorized live access and process-supplied credentials. Model choice is tunable where `--model` is documented (default `gpt-5.6-luna`); fake test success makes no claim about that model's quality. Rerun judging before interpreting metrics after target regeneration, because preserved opposite-role entries may describe an older answer.
