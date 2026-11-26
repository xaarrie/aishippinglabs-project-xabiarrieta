# Recover partial search judging

Preserve original evidence and unrelated documentation edits. Reproduce offline before changing runtime behavior.

## Specs

S1: "realiza esto Antes de ampliar las evaluaciones, resolvería el fallo del search judge: la última ejecución quedó parcial. Eso no aporta\n un extra por sí solo, pero evita construir nuevas métricas sobre una ejecución incompleta."

## Tasks

T1 | S1 | inline | blocked | diagnostic commit: b341d56 | Offline projections, log write, runner replay and fresh publication pass. Missing runtime non-IO exception evidence blocks original-cause attribution.
T2 | S1 | inline | done | commit: b1086aa | Persist closed-vocabulary provider capture failure codes; retain generic public output and replay guards. Risk: item 2 (diagnostic privacy). RED6, GREEN60/60, independent static privacy review passed and fallback assertion added. Review slice: 53 authored changed lines, only code/tests/runner docs; unrelated edits excluded.
T4 | S1 | inline | pending | commit: pending | Correct original fatal cause only when reproduced; observability is not causal correction.
T3 | S1 | independent verification | blocked | diagnostic commit: b1086aa | Diagnostic regression verification complete:60 passed,0 failed,0 skipped (job21). Full recovery unproven: original fatal cause unknown;14 failed captures cannot be replayed under this test ID. eval.md/eval-es.md preserve distinction.

## Log

L1 — Original request: realiza esto Antes de ampliar las evaluaciones, resolvería el fallo del search judge: la última ejecución quedó parcial. Eso no aporta
 un extra por sí solo, pero evita construir nuevas métricas sobre una ejecución incompleta.

L2 — Existing run reviewer-docs-20261126 exited2; capture22 has Human output but no judge phase. Nine failed captures lack causes; preserve artifacts and uncommitted eval separation.

L3 — Diagnostic correction b341d56: safe managed IOException metadata, RED then 1+53 GREEN tests, independent privacy review passed. Original exception remains unknown.

L5 — User continuation: "continua". Job18 on diagnostic copy reached all50 captures:36 completed with36 completed judgments (72 comparison rows),14 failed captures. Exit2 was normal incomplete completion, not the original fatal exception. First-chance observations include budget, provider validation and synthesis exceptions but cannot be attributed retrospectively. Add normalized provider Code to future durable failed capture records; unknown exceptions stay CaptureFailed. Original artifacts unchanged; no further live calls needed for this change.

L4 — Continuation on copy (same test ID and guards) completed judge22, capture/judge23 and capture24, then exited2 with Pending publication. No further provider calls authorized by a guess. Offline reopening repairs Pending. Direct JsonDocument replay conflicts, but actual ReadLogSectionAsync replay succeeds: formatting-bug hypothesis disproved. Synthetic replay test passes unchanged. Fresh publication of captured24 on original-run copy also passed (job16 exit0). No equality/replay guards changed. Synthetic formatting test passed unchanged and was removed as an unsupported fix hypothesis. Offline hypotheses exhausted: no further blind paid retry. Safe IO diagnostics are verified, but the original non-IO failure remains unresolved and IMP-01 stays unchecked.
