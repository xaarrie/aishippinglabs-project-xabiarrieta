# Seven judge suites: saved run overview

[Español](judge-runs-es.md) · [Ratings and agreement](evaluation-evidence.md) · [Search detail](search-run.md)

This describes only [all-judges-20261202-134033-7250c6 under JsonFiles](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/). Inspect the frozen CSV, then the suite's role files and logical journal. A capture is the target's output; a judge rating assesses that output, not the entire application. `Human` identifies the captured-response role, not proof of who rated it. The numbers below are saved records / frozen scenarios, not pass rates.

| Suite and artifacts | Input and task | Capture / judgment meaning | Human and LLM records / scenarios |
|---|---|---|---:|
| [extraction](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/extraction/) · [CSV](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/extraction_evaluation_scenarios.csv) | Source text and expectations; extract facts | Captured extracted facts, judged against the scenario | 30 / 30 / 30 |
| [verification](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/verification/) · [CSV](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/fact_validation_evaluation_scenarios.csv) | Facts and sources; validate support | Captured verification, judged against expectations | 51 / 51 / 53 |
| [search](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/) · [CSV](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search_facts_evaluation_scenarios.csv) | Questions over a scoped timeline; retrieve and answer | Captured answer and judge assessment | 47 / 47 / 50 |
| [guided-pair](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/guided-pair/) · [CSV](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/guided_pair_judgment_scenarios.csv) | Authored paired facts and guidance | Captured paired decision, judged against scenario | 3 / 3 / 3 |
| [isolated-reconciliation](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/isolated-reconciliation/) · [CSV](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/isolated_reconciliation_scenarios.csv) | Candidate facts and context; isolated reconciliation | Captured reconciliation decision and judgment | 3 / 3 / 3 |
| [reconciliation](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/reconciliation/) · [CSV](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/reconciliation_judgment_scenarios.csv) | Fact reconciliation scenarios | Captured reconciliation output and judgment | 3 / 3 / 3 |
| [regeneration](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/regeneration/) · [CSV](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/regeneration_scenarios.csv) | Candidate fact, source and explanation; regenerate | Captured regenerated output and judgment | 2 / 2 / 3 |

## Illustrative examples: what each suite asks

These invented examples explain the tasks, not actual saved scenarios or outputs. A model judge evaluates the captured output in its scenario; none of the examples promises a particular rating.

- **Extraction:** Given a source saying a delivery is planned for Friday, extract a supported fact. The judge checks the captured extraction against the source and scenario expectations, including whether the plan remains a plan.
- **Verification:** Given that source and a candidate claiming the delivery happened, assess whether the source supports the candidate. The judge checks the captured verification against the scenario, rather than assuming a plan proves completion.
- **Search:** Given a question about the planned delivery, retrieve evidence and answer. The judge assesses the captured answer against the question and available evidence; see the [walkthrough](search-run.md).
- **Guided pair:** Given two virtual claims and their quotes, decide whether they can coexist, conflict or are semantically unresolved. The judge assesses the captured pair decision and its rationale in the scenario; a shared subject alone does not prove conflict.
- **Isolated reconciliation:** Given a candidate and a bounded synthetic search fixture of accepted facts, reconcile the candidate with the returned facts. The judge assesses the captured decision and its references in context; the fixture is not a database search.
- **Reconciliation:** Given a candidate and an authored set of effective accepted facts, decide how they relate. The judge assesses the captured reconciliation against the supplied facts and scenario expectations.
- **Regeneration:** Given a candidate, source and explanation, produce an updated fact and supporting quote. The judge assesses the captured revision against the supplied context; it should not invent evidence.

## Gaps and inspection

Verification has two `NoModel` target phases; search has 47 completed and two failed targets, with one scenario lacking a target phase; regeneration has two ready and one failed target. Extraction and the other three additional suites have ready target and judge phases for all scenarios. These are operational states, not quality labels. See the [rating table](evaluation-evidence.md#agreement-on-saved-pairs) for missing Human ratings, disagreement and denominators.

Each suite contains `human.jsonl`, `llm.jsonl`, `comparison.jsonl`, `run.log.json` and `.run-state`. The physical log is a manifest, not the whole logical log: replay ordered journal frames for phases and evidence. The canonical Human and LLM files are the source for saved labels; journal copies can predate edits. [ReadLogSnapshotAsync](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.cs) and [InspectScenarioAsync](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.ScenarioInspection.cs) are designed for detached inspection, but opening or reading a managed run through `OpenAsync`/`ReadAsync` can recover and rewrite files. For untouched originals, use an aggregate-only read-only script; the [rating script](evaluation-evidence.md#reproduce-the-rating-table-without-model-calls) does not open a managed run. Do not retry failed phases or launch a model just to read results.

Journal interpretation follows [ReplayJournalAsync](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.Journal.cs): ordered contiguous frames, owner, previous hash and body hash, then changes/removals. The observed journals have no pending publication. Runner implementation: [facts](../dotnet/src/ProjectTimeline.JudgeTestRunner/Facts/FactManagedRunner.cs), [search](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/SearchManagedRunner.cs), [additional suites](../dotnet/src/ProjectTimeline.JudgeTestRunner/Additional/AdditionalManagedRunner.cs). Results are incomplete where stated, and do not establish deployment performance or accuracy.
