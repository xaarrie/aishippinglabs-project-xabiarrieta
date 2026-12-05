# Search judge run: partial result
[README](../README.md) · [Español](search-run-es.md)

Run `reviewer-docs-20261126` used the repository's `Evaluations/search_facts_evaluation_scenarios.csv` and the single authorized populated timeline in the web application's test database. The managed runner exited **2** after approximately 2 minutes 23 seconds with `Input/output or execution failed; inspect any reserved reports. No exception details are logged.`

## Artifacts

- [Human JSONL](../Evaluations/reviewer-docs-20261126/search/human.jsonl): **13** captured answers; all human ratings unset.
- [LLM JSONL](../Evaluations/reviewer-docs-20261126/search/llm.jsonl): **12** judgments, all Good.
- [Comparison JSONL](../Evaluations/reviewer-docs-20261126/search/comparison.jsonl): **25** entries, 12 complete Human/LLM pairs and one Human-only row.
- [Run log](../Evaluations/reviewer-docs-20261126/search/run.log.json): phase states and provenance.
- [Frozen input](../Evaluations/reviewer-docs-20261126/search_facts_evaluation_scenarios.csv).

Target captures 1, 6, 8, 12, 16, 17, 18, 19 and 21 have Failed state. Capture 22 completed but has no judge-phase record. No successful completion of the whole corpus is claimed. **12 Good judgments are not 100% accuracy:** missing captures, the unjudged answer and absence of human labels prevent that conclusion.

A capture is an answer obtained from the target; a judgment is the evaluator's assessment of a captured answer. A missing capture or judgment is a gap in the record, not an automatic quality rating.

## View without API charges

```sh
dotnet run --project dotnet/src/ProjectTimeline.EvaluationWeb --no-launch-profile -- --root Evaluations/reviewer-docs-20261126
```

Open http://127.0.0.1:7733, browse `search`, then `comparison.jsonl`. Copy the artifacts first if you wish to preserve the original evidence while adding human ratings.

## Failure boundary

The console intentionally suppresses exception details. Source inspection of [SearchManagedRunner](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/SearchManagedRunner.cs) and [SearchJudgeConsole](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/SearchJudgeConsole.cs) establishes phase behavior, not the underlying cause. Failed/started captures are not silently replayed with the same test ID; changing IDs can repeat paid work. No blind retry or artifact repair was performed. Completing the evaluation requires a separately diagnosed runtime failure; the original partial files remain intact.
