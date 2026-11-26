# Recover partial search judging

Preserve original evidence and unrelated documentation edits. Reproduce offline before changing runtime behavior.

## Specs

S1: "realiza esto Antes de ampliar las evaluaciones, resolvería el fallo del search judge: la última ejecución quedó parcial. Eso no aporta\n un extra por sí solo, pero evita construir nuevas métricas sobre una ejecución incompleta."

## Tasks

T1 | S1 | inline | in_progress | commit: pending | Reproduce failure: saved projection and copied phase-write both pass; original cause unknown. First diagnostic regression targets suppressed filesystem failure, preserving privacy.
T2 | S1 | inline | pending | commit: pending | Add regression tests and narrow correction without weakening evidence or replay guards.
T3 | S1 | independent verification | pending | commit: pending | Run applicable regression checks, document recovery boundaries and verify safe continuation.

## Log

L1 — Original request: realiza esto Antes de ampliar las evaluaciones, resolvería el fallo del search judge: la última ejecución quedó parcial. Eso no aporta
 un extra por sí solo, pero evita construir nuevas métricas sobre una ejecución incompleta.

L2 — Existing run reviewer-docs-20261126 exited2; capture22 has Human output but no judge phase. Projection runs outside judge try block. Nine failed captures lack recorded causes; do not invent their cause or replay paid calls blindly. Preserve uncommitted README/eval.md separation.
