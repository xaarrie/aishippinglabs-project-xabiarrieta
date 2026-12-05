# Evaluation tests with frozen scenarios

A test identifier groups evaluations made at different times. Its CSV snapshot is copied once from `Evaluations`; reopening the identifier uses the existing snapshot, not today's source CSVs. Historical reports and standalone JSONL files are unchanged.

## Files

```text
Evaluations/<test-id>/
  search_facts_evaluation_scenarios.csv
  extraction_evaluation_scenarios.csv
  fact_validation_evaluation_scenarios.csv
  search/                       # extraction/ and verification/ use the same layout
    human.jsonl
    llm.jsonl
    comparison.jsonl
    run.log.json
    comparison.jsonl.lock
    worker.lock
```

Each role file contains all completed scenarios for that suite. Suite separation prevents scenario number 1 from search colliding with scenario number 1 from extraction. A Human entry is a captured target response awaiting human review; it does not imply that a person has already rated it. LLM ratings are advisory.

`comparison.jsonl` is derived from the two role files using the existing comparison-web schema. Opening an existing projection through the web regenerates it when stale or damaged. If the projection file is missing, reopen the test with the judge command or open its existing role file in the web; this reconstructs the comparison before it can be selected again. Web ratings and corrections update their role source before refreshing the comparison. Do not edit the derived file manually: edit through the web instead. Role sources have integrity checks: external file changes fail closed rather than silently losing previous responses.

## Progress and preservation

- Completed cases are published one at a time. Other cases and the other role are preserved.
- Publishing the same response again is a no-op and retains annotations. A different response for a completed identity is rejected; use a new test identifier for a new experiment.
- Human and LLM runs may happen separately. Empty role files are valid; a missing role file on reopening is an error, not permission to erase its previous results.
- Source files are authoritative. Recoverable publication intent and source hashes are part of logical run state. New managed runs keep `run.log.json` as a stable manifest and later state in immutable `.run-state/` records; legacy v1 runs retain their mutable log. A managed read can finish a valid pending publication and regenerate the comparison. Invalid UTF-8 in the disposable comparison does not prevent recovery.
- The entire initial test, all three frozen CSV checksums, and empty files for all suites are published together. A copied CSV changed before a suite's first execution is rejected too.
- Failed execution is not a Good/Bad judgment. Logical run state supports separate named sections for target and judge evidence. Use `ReadLogSnapshotAsync` or `ReadLogSectionAsync` rather than reading the manifest alone for current journaled state.
- The persistent `.lock` file coordinates all cooperating readers and writers for one suite. Keep it; deleting a held lock can permit conflicting writers. Stale web versions are rejected rather than silently overwriting another editor.
- Identifiers use 1–64 ASCII letters, digits, hyphens or underscores, starting with a letter or digit. Device names and path traversal are rejected. Test paths must not traverse symbolic links.

The shared storage API is `EvaluationTestRun.OpenAsync`, `PublishCaseAsync`, `PublishCaseWithEvidenceAsync`, `ReadAsync`, `ReadLogSectionAsync` and `WriteLogSectionAsync`. `PublishCaseWithEvidenceAsync` commits a case's provenance with its response using the same recoverable publication intent. Evidence is read using `CaseEvidenceKey(role, number)` and cannot be reassigned by generic log writes or a repeated publication. Use `JudgeTestRunner extraction|validation|search --test-id <id>`; search additionally requires an authorized scope. The identifier is mandatory; `--evaluations-root` overrides `./Evaluations`. Start EvaluationWeb with `--root Evaluations` (or the selected root) to browse the resulting comparison files. The standalone legacy executables are no longer available.
