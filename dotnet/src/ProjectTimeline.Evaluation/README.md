# Isolated scenario storage

`EvaluationTestRun` can keep each scenario's results and execution phases separate until they are consolidated into the existing suite files. A failed aggregate write therefore need not discard completed local work. Callers must still implement scenario-level exception handling; the storage API does not execute or retry models.

## Lifecycle

1. Open the aggregate and validate the frozen corpus, scope and worker lease.
2. Use `InspectScenarioAsync(number)` for preflight. It returns detached effective results and log sections, including valid pending publication evidence, without recovering, cleaning or creating a scenario workspace. When a child exists, `PhaseKeys` exposes its complete owned key set for preflight comparison; otherwise it is null. Validate that set for every existing child before credentials or provider calls. Inspection also rejects aggregate phases that conflict with the child's original baseline. `EvaluationTestRun.IsPathGuardFailure(exception)` distinguishes fatal reparse-path guards from recoverable storage I/O while preserving the original exception type and message; runners must never continue after such a guard.
3. Open each case with `OpenScenarioAsync(number, phaseKeys)`. Supply the same complete phase-key set across execution modes. Keys must contain the case-number token delimited by `-` or `:`; metadata and evidence namespaces are reserved.
4. Persist Started before a provider call and its outcome afterward through the returned store. A Started or failed attempt is not permission to repeat a call.
5. After local execution, call `ConsolidateScenarioAsync(number)`. It merges into the current locked aggregate, retains existing Human annotations, commits results, evidence and phases, and only then cleans verified owned files.

The caller should finish local execution before aggregate consolidation so an aggregate write failure cannot prevent unrelated case execution. Cancellation leaves local state available for resume rather than forcing cleanup.

## Files and recovery

The existing `human.jsonl`, `llm.jsonl` and `comparison.jsonl` retain their formats and locks. New runs use a stable `run.log.json` manifest and immutable records in `.run-state/<owner>/`; `LogPath` identifies the physical manifest, **not** the current logical log. Use `ReadLogSnapshotAsync` for a detached, validated logical snapshot without recovering pending role writes, or `ReadLogSectionAsync` for a section. Legacy v1 runs keep their existing mutable-log behavior; no historical migration occurs. Local work lives below the suite's `.scenarios/<number>/<suite>/`; `.scenarios/<number>.owner.json` binds its generation, corpus and phase ownership.

Each aggregate and child has its own lock and sequence. Records bind their ordinal, explicit owner and predecessor to the manifest. Corrupt inventory or hash chains are rejected before normal mutation. The chain is not a signature and cannot detect removal of a complete valid suffix.

- Failed consolidation retains local results and no-replay state.
- A durable aggregate checkpoint binds the merged results, evidence, phases and owned-file hashes before cleanup.
- Cleanup deletes exact known files, not a startup wildcard. Unknown or changed files prevent deletion.
- The ownership marker is deleted after the data directory. After closure, interrupted cleanup resumes by checking every remaining owned file against the committed checkpoint; missing files are allowed only with the matching closed-generation marker. Unknown, changed or reparse-point entries prevent deletion.
- Existing scenario handles become invalid after closure or generation replacement.
- No historical run is migrated or cleaned merely by adding this API. Resume unfinished isolated runs with a version that understands scenario workspaces; older binaries cannot inspect unconsolidated work.

## Verification

`EvaluationScenarioIsolationTests` covers isolation, consolidation, no-mutation inspection, stale handles, ownership rejection and interrupted cleanup. Windows-specific cases use synthetic held readers to reproduce denied replacement/deletion; they do not prove which process caused any historical access-denied incident.
