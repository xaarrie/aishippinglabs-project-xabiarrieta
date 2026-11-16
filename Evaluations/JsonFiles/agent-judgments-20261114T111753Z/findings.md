# Current-agent datasets generated with explicit coverage gaps

**Partial coverage, not a failed connectivity run.** The unchanged production extractor and semantic verifier ran through the existing FactsEvaluator CLI using `gpt-4o-mini` for targets and judges. Both main JSONL files contain genuine captured responses paired with automatic judgments. Human review is still pending: all 74 main Human entries have null Rating/Correction and empty Explanation. Independent parent read-only ASSESS remains pending.

## Main results

| Suite | Expected rows | Captured Human/LLM pairs | LLM Good | LLM Bad | Unrated LLM | Technical gaps | NoModel |
|---|---:|---:|---:|---:|---:|---:|---:|
| Extraction | 30 | 29 | 23 | 6 | 0 | 1 | 0 |
| Verification | 53 | 45 | 27 | 18 | 0 | 6 | 2 |

- Main files: `extraction.jsonl` (58 entries), `verification.jsonl` (90 entries).
- Exact provenance: `extraction.target-report.json` -> `extraction.judge-report.json`; `verification.target-report.json` -> `verification.judge-report.json`.
- All captures were judged without regenerating target responses. Judges changed only the LLM entries in the same canonical files. Frozen whole-Human-entry hashes, Response equality, metadata, runtime identities/digests, CSV identity and exact source-report hashes passed checks.
- Missing extraction Number: **301**.
- Missing verification Numbers: **6, 9, 15, 151, 157, 204, 205, 212**. No fabricated responses or Bad ratings were inserted for missing rows.

## Execution evidence

The authorized no-restore build succeeded with zero warnings/errors. Exact absolute child arguments, start/end times, PID/exit, input/source/binary inventory references, report/file hashes and counts are in `run-manifest.json` and `command-plan.json`.

| Foreground command stage | Exit | Captures/judgments |
|---|---:|---:|
| Pilot extract, Number 305 | 0 | 1 |
| Pilot judge-extract | 0 | 1 |
| Pilot validate, Number 303 | 0 | 1 |
| Pilot judge-validate | 0 | 1 |
| Full extract | 2 | 29/30 |
| Full judge-extract | 0 | 29/29 |
| Full validate | 2 | 45/53 |
| Full judge-validate | 0 | 45/45 |

Pilots in `pilot/` are **one-row subsets, not full results**. Their CSV headers/cells/Numbers were copied unchanged, with nonempty extraction source and nonempty verification source/candidates. Both target captures had one admitted callback, both judges returned Bad, and neither had a technical failure. Default 60-second row timeout and existing retry configuration were not changed. No auth, network, quota, provider-availability or timeout failures were reported. No paid commands were replayed, resumed or retried. All nine build/evaluator child processes completed foreground and were reaped. Observed target callback counts plus judge rows total 159 including pilots; actual billable tokens/cost are not supplied by these reports.

## Technical gaps

- Extraction **301**: `InvalidResponse / InvalidEvidence`; diagnostic question has one evidence ID absent from its frozen runtime spans.
- Verification **9**: `InvalidResponse / InvalidEvidence`; diagnostic assessment has one evidence ID absent from its runtime spans.
- Verification **151, 157, 204, 205, 212**: `InvalidResponse / MalformedAssessment`; each diagnostic response adds an assessment index beyond the supplied candidates (one candidate with indexes 0,1; Number 212 has two candidates with indexes 0,1,2).
- Verification **6, 15**: `NoModel`, not provider failures. Empty candidate lists short-circuit the production verifier, with zero callbacks and no canonical response. Their production outcomes remain in the target report.

Both partial target reports are Completed and Published with every input scenario represented diagnostically. The existing judge preflight accepts their exact captured Answer subsets, binding the same CSV and Human-content digest. Partial-prejudge sidecars document this decision. Diagnostic text/JSON is not promoted to canonical Human data when production admission failed.

## Quality findings and judge limitations

These are **automatic model judgments, not human accuracy measurements**. Target and judge use the same model; Good does not establish correctness, and Bad does not establish an agent defect.

- Likely extraction gaps: **302** omitted a missing-owner clarification question; **305** omitted a question resolving the ambiguous pronoun “her.” **303** mixed the clarified owner with the stale statement that ownership was unrecorded.
- Mechanical comparison of captured verification support flags to original seeded expectations finds mismatches at **207, 208, 303, 305**: unsupported/negated/ambiguous claims admitted or a saved clarification rejected. Number 303 fails in the pilot and full capture. These require human adjudication, not new generation.
- Expected issue labels are missing at **155, 156, 158, 206, 207, 208, 209, 211, 305**. This is a direct seed-rubric comparison, not a full semantic quality score; exact contrasts are in `quality-observations.json`.
- Judge reliability concerns: extraction **5** is marked Bad for stating that the full-entry screen shows full text, although that is explicitly required by its rubric and quoted by the response. Extraction **6, 15** are penalized for empty responses even though their empty/title-only rubrics do not require facts and forbid invented detail.
- Verification **213** receives a Bad explanation interpreting “candidates” as political/selection candidates. **16, 306** are similarly penalized for supposedly not addressing candidates despite returning structured assessments with the expected supported=true flag. **7, 10, 14** show potential extraction-style completeness demands applied to per-candidate verification. Fourteen verification Bad rows nevertheless match all expected support flags; this alone does not prove those rows are wholly correct.
- Coverage is this fixed scenario corpus only. Excluded technical rows and NoModel cases are not quality-rated, so the Good/Bad mix is conditional on captured rows. Human agreement, precision/recall and correction metrics are not meaningful before annotations.

## Preservation and integrity

`identity.before.json` and `identity.after.json` match across **68** source/project/config-hash/input paths, including all BusinessLogic/Agents C# files and FactsEvaluator/EvaluationAgents/Evaluation inputs. Config content was never copied. `dll.before.json` and `dll.after.json` match across **36** built DLLs. No source, prompts, model settings, original CSVs or existing results were changed.

- Extraction CSV SHA256: `44f28fe62b3847de92e956b31093fb677f055d3f38448acab28c63f6d560fef9`.
- Verification CSV SHA256: `cd937d96dd5c92847a52ef344b3a588f2b924e286c354b3252bf4e6713c40496`.
- Source/input inventory SHA256: `a82e1a0e7f3dfefd8ec09aa586e25c02cda8eb101dd0cfc49110c02a5a62dec5`.
- Built DLL inventory SHA256: `ef1e5ce9c21bc5b410237762ae5be6d8c5912b35de8b94742bcc91e91a5807e6`.
- FactsEvaluator DLL SHA256: `4319c5dd1074ce5b7e7594af61f818aa57a727f024110fcb9d02377b4bb4acc2`.

JSON/JSONL parsing, duplicate-property checks, unique Number/judge identities, category/type preservation, whole Human-entry preservation, paired Responses, admitted callbacks, source-report bindings, runtime identity preservation and UTF-16 source/clarification span coverage passed. Exact credential and key-like-token scans found no secret values in artifacts. The named web profile credential was parsed only inside the runner and passed only in evaluator-child environment, never arguments or prompts.

Two offline verification issues are recorded transparently in the manifest: an initial assertion incorrectly expected a successful capture duplicated in a diagnostic-only report field; a later oversized inline command was transport-truncated and failed Python parsing before execution. Corrected bounded checks passed without paid reruns. No unit-test RED/GREEN applies to existing-CLI data generation; no source/test/config code was written.

## Next step

Independently verify `integrity-checks.json`, `quality-observations.json`, provenance reports and canonical JSONL **read-only, with no further paid calls**, then annotate Human rows. Preserve the nine coverage gaps and judge/rubric concerns rather than treating automatic ratings as final truth.
