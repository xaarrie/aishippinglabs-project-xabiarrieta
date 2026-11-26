# Linux application and database containers

Complete Docker-related evaluation preparation; original search failures and unrelated edits remain preserved.
Risk: items2/5 (bootstrap/secret boundaries, deployment/dependencies). Delivery ask-on-risk; forecast500–800 authored lines plus generated locks, split runtime/bootstrap and orchestration/locking commits.

## Specs

S1: "continua, debe ser en contenedores linux tanto para la aplicación como para la parte de la base de datos debes dejar implementado todos los puntos de docker pendientes en la evaluacion"
S2: "Preparar archivos y validar después"
Acceptance scope: IMP02/03 Linux app+pgvector PostgreSQL, readiness, persistent database/attachments/recovery and opt-in idempotent synthetic project/primary-timeline demonstration data (no entries or provider jobs). IMP04 safe make up/down/test/judge/logs; paid judge explicitly opt-in, no destructive volume removal. Docker-related IMP06 SDK/NuGet/npm isolation/locking. CI delivery, manual evaluation and provider calls are excluded. No Docker proof or checked completion without observed runtime evidence.

## Tasks

T1 | S1-S2 | writer | blocked (operational proof) | commits: cfff3c9, 12830f5 | Linux Compose lifecycle, readiness and opt-in safe project/primary-timeline demo seed, offline tests and bilingual operation docs. Reuse DatabaseSetup migration/role/admin helpers, preserve default bootstrap behavior and authentication permissions.
T2 | S1-S2 | writer parallel independent | done | commit: 74d1ea6 | SDK/NuGet lock restore inputs and isolation docs; no Dockerfile edits. Confirm existing offline tests and restore flags; no dependency upgrades beyond necessary lock resolution.
T3 | S1-S2 | parent | blocked | implementation commit: 12830f5 | Integrate Dockerfile with locked restore, run public checks and independent security/deployment verifier; reviewable commits.
T4 | S1-S2 | parent | done | commit: 12830f5 | Reconcile eval checkboxes and actual verification limits. Container engine unavailable: real build/login/restart proof awaits external host.

## Log

L1: continua, debe ser en contenedores linux tanto para la aplicación como para la parte de la base de datos debes dejar implementado todos los puntos de docker pendientes en la evaluacion
L3: Implementation candidates integrated; demo uses only atomic ProjectService project+primarytimeline (no entries/jobs). SDK10.0.404 +14 locks restored/locked verified(job22), SDK/runtime manifests Linuxamd64 HTTP200(job25). Focused21passed(job24); first suite5791pass27skip6fail(job26) due synthetic fixture root missing. With root specified, WindowsCRLF would violate original SHA; canonicalLF exactly matches Gitblob and pinnedhash, attributes fixed without semantic data change. Fullsuite job27 running. Independent static verifier fixed findings: literal487-file context inventory prevents directory-negation leaks, named CSVfixtures only and labeler resources included; final scoped review no blockers. ActualDocker/Compose/Make unavailable. No paid calls or external DB mutations.
L4: Final focused job28:9passed0failed0skipped (readiness CheckAsync exception path, demo auth guards, unchanged bootstrap). Full job27:5799passed27skipped1failed: unchanged labeler migration test, safe diagnostic IOException0x80070020 Windows sharing32. LabelStore/test unchanged vs21877cd. No retry/exclusion/lock weakening; full suite not green. Docker/Compose/Make unavailable, so operational proof blocked. Preparation implementation complete; do not claim runtime completion. Tests were source-first in child but first executed after implementation (no observed behavior RED); initial fixture failure and subsequent corrected passes retained. Slice74d1ea6 SDK/locks; cfff3c9 runtime/bootstrap198authored lines; 12830f5 orchestration/context/docs slice: approximately394 authored changed lines plus generated context inventory (487 literal files), excluded from authored budget. Original unrelated edits untouched.
L2: Existing branch feat/dotnet-containerization at21877cd, isolated image preparation. User accepted offline preparation while Docker/Podman commands unavailable127. Parallel writers: complete runtime/orchestration behavior and independent locked dependency restoration; disjoint edit surfaces, each several minutes. No host installation, database mutation, paid calls, push or merge authorized by this task. Source settings contain credentials: never print/copy values, keep excluded from image.
