# Results of search-agent tests

[Español](search-run-es.md) · [All seven suites](judge-runs.md) · [Rating comparison](evaluation-evidence.md)

A search test asks the agent a frozen question, captures its answer and records a model judge's assessment. The saved Human and LLM ratings can then be compared. This guide separates what the test tried to do from what the requested [JsonFiles search suite](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/) actually saved.

## Example: a planned delivery

The following is illustrative, not an actual saved scenario or output. Imagine the available evidence says: “The delivery is planned for Friday,” and the question is “When is the delivery planned?”

1. **Supported answer:** “The delivery is planned for Friday,” with a citation to the supporting fact, preserves the uncertainty of a plan. The judge assesses the captured response in its scenario; this example does not guarantee a Good rating.
2. **Incorrect claim:** “The delivery happened on Friday” turns a plan into a completed event that the evidence does not establish. A judge can assess that problem only if an answer was captured.
3. **Failure before an answer:** If the target fails before returning an answer, there is no answer to assess. That operational failure is not itself a Good or Bad quality label.

A citation is evidence to inspect, not proof that the underlying source is true. `Human` names the role containing the captured target response and its saved rating; it does not identify who supplied the label. The separate LLM judge assesses the captured answer and records its own rating. The files do not establish authorship or blind review.

## Results actually saved

The suite has 50 [frozen questions](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search_facts_evaluation_scenarios.csv), 47 captured responses and 47 judge records. **47/50 is capture coverage**, not a quality rate: missing captures have no answer to assess. There are 47 pairs with both original Good/Bad ratings; **46/47 is agreement** between the saved ratings on those pairs, not accuracy or proof that either rating is correct.

## What was saved

- [Human](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/human.jsonl): target responses and saved Human labels, 42 Good and 5 Bad.
- [LLM](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/llm.jsonl): judge ratings, 43 Good and 4 Bad. Correction is null throughout.
- [Comparison](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/comparison.jsonl): derived paired view; canonical role files determine the saved labels.
- [Manifest](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/run.log.json) and [.run-state](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/.run-state/): replay the latter to see logical phase state. The physical log alone is incomplete.

The logical journal records 47 completed target phases, two failed (14 and 46), and no target phase for 10. The 47 completed captures have completed judge phases. A failed or absent capture is not a Bad quality label. The [agreement table](evaluation-evidence.md#agreement-on-saved-pairs) explains pairing, gaps and limitations; the [overview](judge-runs.md#gaps-and-inspection) explains read-only inspection. Do not call `OpenAsync` or `ReadAsync` on original evidence: they can recover or regenerate files.

## Earlier run, not this result

The historical [reviewer-docs-20261126](../Evaluations/reviewer-docs-20261126/search/) run exited 2 after about 2 minutes 23 seconds; it saved 13 target answers, 12 judgments and no Human ratings. Nine listed target captures failed; a further capture lacked a judge phase. Its console suppressed exception details. It is a different package, and its partial results neither describe this run nor establish the underlying failure cause. Retrying under a new ID can incur charges; no retry or repair is implied here.
