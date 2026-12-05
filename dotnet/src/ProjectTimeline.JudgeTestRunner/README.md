# JudgeTestRunner

From the repository root, inspect help offline:

```sh
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- --help
```

Choose one suite and a fresh test ID. The runner captures one response per case, creates an unrated Human entry for **manual** review, and judges that same captured response for the LLM entry. It never performs the Human rating for you.

Think of capture and judging as separate steps: the target agent produces an answer, and a judge evaluates that saved answer against the scenario. Comparing human and LLM ratings is useful only after a person has supplied a human rating; an unrated entry is not a negative verdict. A judge's assessment is another model output, not proof that the answer is true. Technical failures can leave gaps rather than a quality rating.

The framework's `JudgeAgent` is a separate evaluator used by agent tests, not the production semantic verifier. It builds a prompt from criteria, the previous output and formatted tool call names and arguments, and requests structured feedback. It is created without tools of its own. Its feedback includes per-criterion judgments and an overall assessment; those judgments should be read with their evidence, not treated as an independent guarantee of correctness.

| Suite | Scenario CSV under `Evaluations/` |
| --- | --- |
| `extraction` | `extraction_evaluation_scenarios.csv` |
| `validation` | `fact_validation_evaluation_scenarios.csv` |
| `search` | `search_facts_evaluation_scenarios.csv` |
| `reconciliation` | `reconciliation_judgment_scenarios.csv` |
| `isolated-reconciliation` | `isolated_reconciliation_scenarios.csv` |
| `regeneration` | `regeneration_scenarios.csv` |
| `guided-pair` | `guided_pair_judgment_scenarios.csv` |

Set `OPENAI_API_KEY` in the launching environment, or pass `--config-file <path-to-web-config.json>` to explicitly load the same JSON configuration as the web application. The file can supply `OPENAI_API_KEY` and nested `ConnectionStrings:ProjectTimeline`; environment variables take precedence, with the latter mapped to `ConnectionStrings__ProjectTimeline`. Alternatively, pass an explicit `launchSettings.json`: the application selects the sole profile whose `environmentVariables` contains `OPENAI_API_KEY`, and reads `ConnectionStrings__ProjectTimeline` from that same profile if present. Multiple profiles containing the key are rejected as ambiguous, even when their values match; no profile is chosen. With no such profile, the key remains missing unless supplied by the environment. Only the application reads the file. Never put credential values in arguments or output. For example:

```sh
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- reconciliation --test-id example --config-file "<path-to-web-config.json>"
```

Extraction and validation need no search scope or database. For search, replace the illustrative IDs with your authorized scope; missing answers require an authorized read-only database connection. Obtain an authorized scope through your database administrator.

```sh
# Evaluations/extraction_evaluation_scenarios.csv
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- extraction --test-id example --evaluations-root Evaluations
# Evaluations/fact_validation_evaluation_scenarios.csv
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- validation --test-id example --evaluations-root Evaluations
# Evaluations/search_facts_evaluation_scenarios.csv
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- search --test-id example --evaluations-root Evaluations --actor-id 11111111-1111-1111-1111-111111111111 --timeline-id 22222222-2222-2222-2222-222222222222 --expected-project-id 33333333-3333-3333-3333-333333333333
```

## Verification evidence references

The semantic verifier receives short evidence references scoped to one invocation. Assessment and clarification references are resolved by exact lookup before the existing provenance checks. References from another invocation, altered IDs and abbreviated IDs remain invalid; they are not repaired. Exact canonical IDs belonging to the current source remain accepted for compatibility.

Public verification results, evaluation responses and persisted feedback retain the full canonical IDs. The original wire callback remains unchanged in `FactAttemptCapture` and native telemetry; successful report rows retain their existing no-diagnostic-copy contract. Extraction response semantics and callback-admission gates remain unchanged. Raw native request/response capture, when enabled, records the actual wire references instead: do not compare a raw callback's short IDs directly with canonical stored evidence IDs. Budgets, retry policy and historical evaluation files are unchanged. Offline tests verify binding and compatibility; they do not establish an improved live-model success rate.

## Optional Logfire tracing

Tracing is disabled unless both `Logfire__Endpoint` and `Logfire__Token` are provided. Use a raw Logfire **write** token and an EU or US HTTPS `/v1/traces` endpoint. `Logfire__ServiceName` is optional; it accepts ASCII letters, digits, dots, hyphens and underscores. A read key is not used for export or lookup. Environment variables override an explicitly supplied JSON file's `Logfire:Endpoint`, `Logfire:Token` and `Logfire:ServiceName`. For a selected launch profile, use `Logfire__Endpoint`, `Logfire__Token` (or `LOGFIRE_TOKEN`) and `Logfire__ServiceName` in that profile. Root Logfire settings override profile settings. The runner does not discover an additional file implicitly: provide the other values in the environment when the one explicit file does not contain them.

Set `DOTNET_ENVIRONMENT=Development` in the launching process to capture system/user prompts, tool calls and arguments, tool results, and assistant/session responses. Development uses the shared fail-closed credential-sanitizing export boundary and elevated SDK limits for synthetic data only. One immutable policy is passed explicitly to target and judge factories; no process-global capture switch is used.

Content capture defaults to on in Development. Set `Logfire__CaptureAgentContent=false` to opt out; other environments keep capture disabled through this runner even when the setting is true. The explicit config file also accepts root `Logfire.CaptureAgentContent` (boolean or boolean string) or selected-profile `Logfire__CaptureAgentContent` (string); environment takes precedence over root, then profile. Invalid boolean values fail before dispatch without echoing the value. This does not read `DOTNET_ENVIRONMENT` from the configuration file or migrate historical runs.

Native `gen_ai.system_instructions`, `gen_ai.input.messages`, `gen_ai.output.messages` and the `execute_tool` span's name/arguments/result attributes carry the content. Follow parent links from the session or capture/judge phase. Configured credentials and recognized credential patterns are redacted; this is not a general detector for arbitrary sensitive business content. Existing capture-off defaults for standalone fact/comparison/search adapters remain unchanged unless an explicit policy is supplied. The runner emits run, suite, case and capture/judge phase spans; the run ID is generated, not the test ID. The provider is flushed and disposed on completion, failure or cancellation. Export is best-effort and does not retry a judge invocation or change saved results.

The root defaults to `./Evaluations`. Managed judge mode reuses captured answers and captures missing answers before judging. The first invocation freezes all CSVs for the test ID; underlying runners own artifacts and preflight. Exit codes: 0 success, 2 invalid arguments or technical failure, 130 cancellation. Missing or unknown selection prints a diagnostic and help without running a suite.

Managed search filesystem failures return exit 2 with `reason=IO`, a numeric native error code and an allowlisted operation label (`Unknown` when unavailable). No exception messages, paths or arbitrary exception data are printed. Prior results remain preserved; there is no automatic retry. This diagnostic does not establish the cause of older runs that recorded only generic failures.

New managed runs keep `run.log.json` as a stable manifest and store current state in immutable records under `.run-state/`. Use `EvaluationTestRun.ReadLogSnapshotAsync` or `ReadLogSectionAsync` to inspect logical state; reading the manifest alone does not show later phases. Legacy v1 runs retain their mutable `run.log.json` behavior.

New managed search capture failures retain an optional `FailureCode` in logical run state: `BudgetExceeded`, `Timeout`, `RateLimited`, `InvalidResponse`, `Unavailable` for normalized provider exceptions, otherwise `CaptureFailed`. Exception messages and arbitrary diagnostic data are never saved. New failures also retain an optional `FailureDiagnostic` built from the existing allowlisted diagnostic mapper: category, known exception type, bounded causal chain, and recognized HTTP/provider/domain codes when available. `ExecutionStage` is included only when attributed by the operation; an unknown stage is omitted, never guessed. No exception messages, stack traces, arbitrary type names or payloads are retained. Historical records are not enriched retroactively.

Public failure output remains `CaptureFailed`; reopening any failed attempt still requires a new test ID and never repeats the call. Historical records without this field remain valid and their causes remain unknown. Exit 2 can also mean the suite finished with capture gaps, not necessarily a fatal interruption.

Legacy `search-evaluate` and `search-judge` subcommands, arbitrary input/comparison files and calibration modes are not exposed by this runner. Historical data remains untouched.

## Search publication failure diagnostics

Managed search emits a best-effort `search.execution.failure` activity event without changing console messages or exit codes. Fields use closed vocabularies: category (`IO`, `AccessDenied`, `Other`), phase (`HumanPublication`, `LlmPublication`, `Unknown`), allowlisted atomic operation, an optional numeric native code, and target (`Human`, `Llm`, `RunLog`, `Unknown`). Only exact known filenames map to a target; paths and unexpected values map to `Unknown`. Older events without a target remain readable as `Unknown`. Cancellation is not reported as a publication failure. Exception messages, paths, payloads, and arbitrary exception metadata are never included.

A listener must observe case and suite activities, not only the root. `SearchExecutionFailureDiagnostic.Observe` validates event fields and isolates observer failures. The one-off launcher under `odd/evidence/facts-only-search/` retains the first validated event as optional `failureDiagnostic` invocation metadata; it never persists captured console streams. Without a listening activity, diagnostics are unavailable rather than fabricated. Historical invocation metadata without the field remains valid.

These diagnostics do not repair pending publications, change atomic writes or recovery, retry providers, or replay evaluations. A pending role file can contain its new bytes while the transaction log still carries the old hash; preserve that state until a separately authorized recovery.
