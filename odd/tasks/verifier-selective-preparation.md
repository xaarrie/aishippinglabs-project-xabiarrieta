# Selective verifier preparation maintenance

Scoped installed-helper repair required by the accumulated reconciliation checkpoint.
The parent owns installation maintenance; no publishing or package upgrade.

## Specs

- S1: User authorized the identified installation repair: “pues toca la instalacion”. Limit the installed change to `C:/Users/biarunxa/AppData/Local/nvm/v24.19.0/node_modules/gentle-pi/scripts/prepare-verifier.mjs`; preserve default behavior and existing guards.
- S2: User confirmed “si” to local temporary copying of existing Git history and index, including potentially historical private data, while excluding current private files and publishing nothing. Add explicit public-file selection; reject staged changes outside that selection before transferring them.
- S3: Original outcome remains the accumulated checkpoint: “mete todo porque sino nos vamos a volver locos”. Include all search/reconciliation history, not unrelated or current private/generated material. Maintenance does not complete that checkpoint.

## Tasks

- T1 [dropped] S1-S2 — human created application checkpoint before maintenance implementation; no backup, candidate or installed mutation occurred.
- T2 [dropped] S1-S2 — independent maintenance verification no longer required for the superseded checkpoint route.
- T3 [dropped] S1-S3 — installation update not performed; resume application work after human checkpoint.

## Constraints

- Preserve source/index freshness, complete Git index, path/link guards, finite preparation limits and truthful results. Keep legacy behavior unchanged when the option is absent.
- Selected mode must not collect arbitrary tracked worktree bytes. Every staged changed path must be explicitly selected. Missing selected tracked paths may represent deletions; arbitrary missing inputs fail.
- Git history/index exposure is explicitly permitted locally; never claim excluded historical blobs are absent. Excluded tracked worktree files will be absent, not evidence of source deletion.
- Use synthetic sources only for maintenance tests, keep one sequential runner, no installs/restores/live services, no automatic cleanup. Backup/candidate/test artifacts stay outside the intended application checkpoint.
- Required independent verification before installing; unavailable proof blocks deployment.

## Log

L1: “pues toca la instalacion”
L2: “lo resolvemos” / “s0” (ambiguous, not approval) / “si” (explicit history/index consent after confirmation).
L3: Exact helper read confirmed unconditional tracked collection and full staged patch. Read-only design challenge identified historical Git object exposure; human subsequently approved that local exposure. Optional exact-file selection must preserve native Git provenance and reject excluded staged changes.
L4: User: “he hecho yo el commit, continua”. Observed application HEAD `2dc9008f34e03b65a56338f7df02fe131d370255` (`checkpoint`), index empty. Maintenance route dropped before implementation; installation unchanged. This does not establish full application verification.
