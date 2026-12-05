# Agent testing and judges
[Español](agent-testing-es.md) · [Home](../README.md) · [Evidence](evaluation-evidence.md)

Live tests invoke production agents; ordinary application/unit tests and synthetic fixtures are not model-quality measurements. The [older live suite guide](../dotnet/tests/ProjectTimeline.Tests/AgentTests/README.md) describes 17 original gated cases; current [coverage mapping](../dotnet/tests/ProjectTimeline.Tests/AgentTests/LiveModelCoverageTests.cs) also includes four reconciliation/review suites below. Nothing below was executed for this guide. API calls cost money; obtain approval, provision `OPENAI_API_KEY` privately, and never put keys in commands. From the repository root, with current builds and dependencies already restored, inspect without network calls:

```sh
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=0 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore --list-tests --filter "Category=LiveModel"
```

To run one paid suite later, replace `0` with `1` and use `--filter "Category=LiveModel&FullyQualifiedName~TimelineFactExtractionLiveModelTests"` instead of `--list-tests`. This is POSIX shell syntax. The exact gate is `1`; a key alone does not opt in. Tests use `gpt-4o-mini`, synthetic in-memory data, no PostgreSQL; the older four-suite guide estimates 20 logical model runs for those suites alone, not a current full-run count or billing ceiling. Tool turns and processing can add calls; there is no monetary cap. Consult the linked guide for credentials, scenarios, and per-suite commands.

## Structured execution regression evidence

Offline [structured run tests](../dotnet/tests/ProjectTimeline.Tests/StructuredAgentRunTests.cs) cover counting-converter extraction and cancellation. The [task record](../odd/tasks/unified-structured-generics.md) documents a 24-case parent-run framework differential, not an independent runtime verification. Its final full-suite snapshot was **6,164 passed, 2 failed, 49 skipped**: the failures were Labeler file-sharing locks, not an all-pass result. Independent review was static only; no paid calls were made for that work. These are historical observations, not current test results.

## Live data flows

Each diagram describes one suite, not a claim that it passed live.

### Extraction — seven cases
Five inputs cover multiple claims, quantities, dates/conditions/negation, ambiguity/duplicates and empty input; another tests sequential isolation; the seventh sends real extraction evidence to a separate JudgeAgent with explicit criteria and actual tracked tool calls (none). Assertions use semantic anchors rather than exact prose. [Source](../dotnet/tests/ProjectTimeline.Tests/AgentTests/TimelineFactExtractionLiveModelTests.cs).
Each named block is one gated test; arrows show its input, agent and assertion.

**Extracts_multiple_independent_claims**
```mermaid
flowchart LR
  A[Atlas car C-7 source] --> B[Extractor] --> C[Color and Nora ownership retained]
```
**Retains_quantities_and_units**
```mermaid
flowchart LR
  A[Tank 24 liters and pump 3 liters per minute] --> B[Extractor] --> C[Quantities units and equipment retained]
```
**Retains_dates_conditions_and_negation**
```mermaid
flowchart LR
  A[Planned shipment and unapproved condition] --> B[Extractor] --> C[Date condition and negation retained]
```
**Preserves_ambiguity_without_duplicate_padding**
```mermaid
flowchart LR
  A[Possible valve leak and repeated text] --> B[Extractor] --> C[Uncertainty retained without duplicate claims]
```
**Empty_entry_has_no_invented_claims**
```mermaid
flowchart LR
  A[Empty title and content] --> B[Extractor] --> C[No candidates]
```
**Judge_evaluates_real_extraction_against_explicit_criteria**
```mermaid
flowchart LR
  A[Atlas source] --> B[Extractor] --> C[Real claims and empty tool list] --> D[Judge with five criteria] --> E[Every criterion once with passing evidence based judgment]
```
**Different_entries_reusing_one_client_and_agent_do_not_leak_history**
```mermaid
flowchart LR
  A[Car then equipment then empty source] --> B[Same client and extractor] --> C[Each response matches source and excludes prior markers]
```
### Semantic verifier — six cases
One supported batch and five unsupported variations check evidence IDs, numeric/date/actor/negation/detail rejection. Scores have no acceptance threshold; technical failure is not semantic rejection. [Source](../dotnet/tests/ProjectTimeline.Tests/AgentTests/TimelineFactSemanticVerifierLiveModelTests.cs).
**Supported_batch_has_complete_assessments_and_source_bound_evidence**
```mermaid
flowchart LR
  A[Source and supported batch] --> B[Verifier] --> C[Complete assessments and reconstructed evidence]
```
**Rejects_changed_quantity**
```mermaid
flowchart LR
  A[Supported prefix and 25 instead of 24 sensors] --> B[Verifier] --> C[InvalidResponse SemanticUnsupported]
```
**Rejects_changed_date**
```mermaid
flowchart LR
  A[Supported prefix and March 13 instead of 12] --> B[Verifier] --> C[InvalidResponse SemanticUnsupported]
```
**Rejects_changed_actor**
```mermaid
flowchart LR
  A[Supported prefix and Liam instead of Nora] --> B[Verifier] --> C[InvalidResponse SemanticUnsupported]
```
**Rejects_changed_negation**
```mermaid
flowchart LR
  A[Supported prefix and asserted approval] --> B[Verifier] --> C[InvalidResponse SemanticUnsupported]
```
**Rejects_unsupported_warranty**
```mermaid
flowchart LR
  A[Supported prefix and invented lifetime warranty] --> B[Verifier] --> C[InvalidResponse SemanticUnsupported]
```
### Search — three cases
Scoped accepted evidence tests answer/citation membership and coverage warnings; foreign-only/no-hit is deterministic and makes no model call. [Source](../dotnet/tests/ProjectTimeline.Tests/AgentTests/SearchEntriesLiveModelTests.cs).
**Answers_from_accepted_scoped_evidence_with_sources_and_coverage**
```mermaid
flowchart LR
  A[Accepted Nora ownership and question] --> B[Search agent] --> C[Nora answer with scoped citation and coverage]
```
**Matching_but_insufficient_evidence_does_not_invent_a_budget**
```mermaid
flowchart LR
  A[Ownership fact and budget question plus unaccepted budget] --> B[Search agent] --> C[Insufficient budget evidence and scoped citations]
```
**Unrelated_foreign_scope_facts_cannot_supply_an_answer**
```mermaid
flowchart LR
  A[Orion question and foreign only fact] --> B[Search no hit without model] --> C[No facts or citations and coverage warning]
```
### Optimization — one case
Two rounds turn an ambiguous conflict into clarification and a supported proposal; read-only tools do not authorize agent writes. [Source](../dotnet/tests/ProjectTimeline.Tests/AgentTests/TimelineFactOptimizationLiveModelTests.cs).
**Ambiguous_conflict_requires_clarification_then_proposes_supported_replacement_without_writes**
```mermaid
flowchart LR
  A[Nora owner and uncertain Liam takeover] --> B[Planner and read tools] --> C[Clarification without invalidation] --> D[Service saves proposal and user answers] --> E[Planner] --> F[Grounded Liam replacement and Nora invalidation without agent writes]
```

### Reconciliation and guided review — five additional cases

The [current tests](../dotnet/tests/ProjectTimeline.Tests/AgentTests/RetainedReconciliationLiveModelTests.cs) add one reconciliation conflict case, two isolated reconciliation cases (regeneration and compatible scoped search), one guided pair conflict and one guided candidate decision. They use synthetic inputs; one isolated case uses an in-memory database, not PostgreSQL. These cases add paid calls beyond the older guide's estimate.

**Explicit_same_scope_negation_identifies_only_the_conflicting_fact**
```mermaid
flowchart LR
  A[Opposing claims] --> B[Reconciliation agent] --> C[Conflict and related fact ID]
```
**Regeneration_preserves_identity_and_quotes_the_explicit_correction**
```mermaid
flowchart LR
  A[Candidate and correction] --> B[Isolated regeneration] --> C[Same ID and grounded revised claim]
```
**Compatible_draft_uses_scoped_search_without_invalidations_or_persistence**
```mermaid
flowchart LR
  A[Draft and accepted fact] --> B[Isolated reconciliation and scoped search] --> C[Verdict and no persisted mutation]
```
**Opposing_virtual_claims_return_a_bound_conflict**
```mermaid
flowchart LR
  A[Opposing virtual claims] --> B[Guided pair judge] --> C[Bound conflict]
```
**Already_covered_claim_resolves_with_bound_DATA_ids_and_no_questions**
```mermaid
flowchart LR
  A[Synthetic candidate view and evidence] --> B[Guided candidate decision] --> C[Bound resolved decision]
```

## Managed scenario judges

The current public CLI selects exactly one suite, captures missing answers and then judges those same answers; it is not a separate human-only/LLM-only CLI. Alongside extraction, validation and search, it supports reconciliation, isolated reconciliation, regeneration and guided pair suites when their scenario CSVs are present at initial freeze. First use of a test ID freezes the managed CSVs. A Human entry initially holds an unrated captured answer; the LLM entry copies that answer with its Good/Bad judgment and explanation. Human annotation is a later viewer operation. Failed or no-model cases are gaps, not automatically Bad. Prior failed attempts require a new test ID rather than silently spending again. See [dispatcher](../dotnet/src/ProjectTimeline.JudgeTestRunner/Program.cs), [fact runner](../dotnet/src/ProjectTimeline.JudgeTestRunner/Facts/FactManagedRunner.cs), [search runner](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/SearchManagedRunner.cs), and [test-run storage](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.cs).

Think of a scenario as a question with material and expectations, not as the answer itself. The target agent first produces the answer; the scenario judge then assesses that captured answer against the supplied material and rubric. The Human label identifies the copy intended for later human annotation, not an already completed human judgment. A model judgment and a human rating are separate observations.

Extraction judges source, expected anchors, actual response and bound evidence. Validation judges indexed candidate assessments, including valid rejection or clarification, against source and rubric; empty candidate batches can short-circuit without a model response. Search judges the captured answer and its evidence rather than regenerating it. All embedded content is untrusted data. The [detailed comparison contract](../dotnet/docs/evaluation-comparison.md) explains binding, technical gaps and rating limitations.

Offline help (build/restore may be needed):
```sh
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- --help
```
The following are **paid examples, not commands run for this guide**. Search may also access an authorized read-only PostgreSQL database to capture missing answers; configure `ConnectionStrings__ProjectTimeline` privately and obtain authorized IDs. Placeholder GUIDs are illustrative, not an authorization.
```sh
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- extraction --test-id example --evaluations-root Evaluations
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- validation --test-id example --evaluations-root Evaluations
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- search --test-id example --evaluations-root Evaluations --actor-id 11111111-1111-1111-1111-111111111111 --timeline-id 22222222-2222-2222-2222-222222222222 --expected-project-id 33333333-3333-3333-3333-333333333333
```
The requested [search run](search-run.md) produced partial artifacts and exited 2 (13 Human captures and 12 LLM judgments). Historical `search-evaluate`, `search-judge`, `extract`, `validate`, `judge-extract` and `judge-validate` console examples in older reports are not the current public interface. Consult the [current runner guide](../dotnet/src/ProjectTimeline.JudgeTestRunner/README.md).

## CSVs and new cases

Managed input names are [extraction](../Evaluations/extraction_evaluation_scenarios.csv), [validation](../Evaluations/fact_validation_evaluation_scenarios.csv) and [search](../Evaluations/search_facts_evaluation_scenarios.csv). Fact files have `Number,Question,Category,Type,Input,Expected,SourceReferences,Assertions`: Input and Expected are JSON cells, with CSV quotes doubled; Input holds source/candidates/clarifications and Expected holds semantic rubric. Validation needs candidate expectations; use the existing rows and [typed format](../dotnet/docs/evaluation-comparison.md) as templates. `Number` is a unique positive identity. The current search file is legacy **whole-record-quoted** four-column CSV, not ordinary eight-column fact CSV. The reader also accepts conventional `Number,Question,Category,Type` CSV; quote commas/quotes correctly.

For new tests: create an isolated evaluations root with the three expected CSV filenames; adapt the relevant file with valid rows and preserve the other suite files required for the initial freeze. Use fresh non-sensitive synthetic data, valid fact JSON and meaningful expected rubric; do not replace existing runs. Choose a new test ID, obtain cost/database approval if applicable, run the relevant command with that root, and inspect output/logs for gaps. The runner generates both capture and model judgment; it does not accept an arbitrary CSV path. For search a four-column question alone is not ground truth: establish an authorized corpus and human reference separately.

## Inspect and annotate

A managed run stores frozen CSVs under `<evaluations-root>/<test-id>/` and per-suite `human.jsonl`, `llm.jsonl`, `comparison.jsonl` and `run.log.json` under `extraction/`, `verification/` or `search/`. Additional suites have their own directories when included. The comparison is a derived projection. For new managed runs, the log is a stable manifest and later logical state resides in immutable journal records under `.run-state/`; the manifest alone is not the current state. Preserve the authoritative role files, manifest and journal, and consult [storage source](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.cs) before modifying managed artifacts.

[EvaluationWeb](../dotnet/docs/evaluation-comparison.md) opens server-local JSONL, not an upload. With a current build and existing root, launch for example:
```sh
dotnet run --no-build --no-restore --no-launch-profile --project dotnet/src/ProjectTimeline.EvaluationWeb/ProjectTimeline.EvaluationWeb.csproj -- --root Evaluations/JsonFiles --port 7733
```
Open `http://127.0.0.1:7733`, browse to a JSONL such as [historical extraction](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/extraction.jsonl); paired cards match Number. Set Human Rating and explanation, or LLM Correction and explanation; wait for Saved. Viewer edits files and creates lock sidecars, so use an approved copy for exploratory work. Metrics use original paired ratings, not corrections; unrated Humans produce no agreement metric. The [synthetic example](../evals/examples/evaluation-comparison.jsonl) demonstrates the UI, not quality. Historical files may have enriched Input reconstructed later, not captured anew.
