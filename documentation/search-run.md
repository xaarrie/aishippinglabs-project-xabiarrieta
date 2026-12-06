# Search judge: requested saved run

[Español](search-run-es.md) · [All seven suites](judge-runs.md) · [Rating comparison](evaluation-evidence.md)

The requested [JsonFiles search suite](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/) has 50 [frozen questions](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search_facts_evaluation_scenarios.csv), 47 captured responses and 47 judge records. There are 47 rated pairs: 46 agree on original Good/Bad ratings. This is agreement on available pairs, not accuracy.

## What was saved

- [Human](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/human.jsonl): target responses and saved Human labels, 42 Good and 5 Bad.
- [LLM](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/llm.jsonl): judge ratings, 43 Good and 4 Bad. Correction is null throughout.
- [Comparison](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/comparison.jsonl): derived paired view; canonical role files determine the saved labels.
- [Manifest](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/run.log.json) and [.run-state](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/.run-state/): replay the latter to see logical phase state. The physical log alone is incomplete.

The logical journal records 47 completed target phases, two failed (14 and 46), and no target phase for 10. The 47 completed captures have completed judge phases. A failed or absent capture is not a Bad quality label. The [agreement table](evaluation-evidence.md#agreement-on-saved-pairs) explains pairing, gaps and limitations; the [overview](judge-runs.md#gaps-and-inspection) explains read-only inspection. Do not call `OpenAsync` or `ReadAsync` on original evidence: they can recover or regenerate files.

## Earlier run, not this result

The historical [reviewer-docs-20261126](../Evaluations/reviewer-docs-20261126/search/) run exited 2 after about 2 minutes 23 seconds; it saved 13 target answers, 12 judgments and no Human ratings. Nine listed target captures failed; a further capture lacked a judge phase. Its console suppressed exception details. It is a different package, and its partial results neither describe this run nor establish the underlying failure cause. Retrying under a new ID can incur charges; no retry or repair is implied here.
