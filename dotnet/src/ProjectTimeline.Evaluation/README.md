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

The existing `human.jsonl`, `llm.jsonl`, `comparison.jsonl` and `run.log.json` remain the aggregate interface used by the viewer. Local work lives below the suite's `.scenarios/<number>/<suite>/`; `.scenarios/<number>.owner.json` binds its generation, corpus and phase ownership.

- Failed consolidation retains local results and no-replay state.
- A durable aggregate checkpoint binds the merged results, evidence, phases and owned-file hashes before cleanup.
- Cleanup deletes exact known files, not a startup wildcard. Unknown or changed files prevent deletion.
- The ownership marker is deleted after the data directory. Interrupted cleanup can resume using the verified checkpoint.
- Existing scenario handles become invalid after closure or generation replacement.
- No historical run is migrated or cleaned merely by adding this API. Resume unfinished isolated runs with a version that understands scenario workspaces; older binaries cannot inspect unconsolidated work.

## Verification

`EvaluationScenarioIsolationTests` covers isolation, consolidation, no-mutation inspection, stale handles, ownership rejection and interrupted cleanup. Windows-specific cases use synthetic held readers to reproduce denied replacement/deletion; they do not prove which process caused any historical access-denied incident.
