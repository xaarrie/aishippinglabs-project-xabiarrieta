# Linux application and database containers

Complete Docker-related evaluation preparation; original search failures and unrelated edits remain preserved.
Risk: items2/5 (bootstrap/secret boundaries, deployment/dependencies). Delivery ask-on-risk; forecast500–800 authored lines plus generated locks, split runtime/bootstrap and orchestration/locking commits.

## Specs

S1: "continua, debe ser en contenedores linux tanto para la aplicación como para la parte de la base de datos debes dejar implementado todos los puntos de docker pendientes en la evaluacion"
S2: "Preparar archivos y validar después"
Acceptance scope: IMP02/03 Linux app+pgvector PostgreSQL, readiness, persistent database/attachments/recovery and opt-in idempotent synthetic project/primary-timeline demonstration data (no entries or provider jobs). IMP04 safe make up/down/test/judge/logs; paid judge explicitly opt-in, no destructive volume removal. Docker-related IMP06 SDK/NuGet/npm isolation/locking. CI delivery, manual evaluation and provider calls are excluded. No Docker proof or checked completion without observed runtime evidence.

S3: "añade a las tareas documentar todo el tema de docker como arrancarlo etc... a partir de los readme en ingles y castellano"

## Tasks

T1 | S1-S2 | writer | done (scoped runtime and Make verified; clean physical host untested) | commits: cfff3c9, 12830f5 | Linux Compose lifecycle, readiness and opt-in safe project/primary-timeline demo seed, offline tests and bilingual operation docs. Reuse DatabaseSetup migration/role/admin helpers, preserve default bootstrap behavior and authentication permissions.
T2 | S1-S2 | writer parallel independent | done | commit: 74d1ea6 | SDK/NuGet lock restore inputs and isolation docs; no Dockerfile edits. Confirm existing offline tests and restore flags; no dependency upgrades beyond necessary lock resolution.
T3 | S1-S2 | parent | done (scoped integration and Make verified; clean physical host untested) | implementation commit: 12830f5 | Integrate Dockerfile with locked restore, run public checks and independent security/deployment verifier; reviewable commits.
T4 | S1-S2 | parent | done | commit: 12830f5 | Reconcile eval checkboxes and actual verification limits. Linux build/login/restart and scoped Make evidence are recorded; clean physical-host reproduction remains untested.

T5 | S3 | parent | done (documentation and link targets checked) | commit: pending | Document Docker prerequisites, configuration, startup/shutdown, testing, persistence and troubleshooting in English and Spanish, discoverable from README.md and README-es.md; distinguish verified behavior from pending checks.

T6 | S1-S2 | parent | done | commit: pending | Verify GNU Make entrypoints and clean exported setup with new synthetic configuration, no private credential reads, no paid calls. Preserve isolated volumes.

## Log

L11: T6 implementation/docs commit554a2a4 (462 additions/2 deletions: one cohesive verification helper with its tests and bilingual usage; kept together rather than split tests), acceptance evidence commit7d0dc80. Final parent focused Python check9passed; independent security/environment review no blockers. No push/merge. IMP04 paid execution remains intentionally unverified. Publishing must select these bounded slices, not the branch's unrelated historical divergence.

L8: Parent reports job-13 exit 0, overall PASS on revision 965d0d6's 491-file manifest export with fresh project and volumes: judge refusal exit 2, up/readiness/login/demo passed, bounded logs captured app and DB (intentional termination exit 1), test exit 0 (5,806 passed, 27 skipped, 0 failed), down/up preserved demo IDs and final down exit 0; volumes retained. No paid judge. Earlier job10–12 failures and corrections remain in [Make evidence](../evidence/linux-make-verification.md). Export is not a full checkout or clean physical host; paid judge success remains untested. Bilingual guides and evaluation reflect these limits.

L9: continua. Reopen remaining Make/clean-setup acceptance. Winget identifies GnuWin32.Make3.81 with installer SHA256; installation job9 running. Clean export/new volumes is distinct from a clean physical host. No existing secret files or container environment credentials may be read or copied under current session boundary.

L8: Verified implementation commits: c04060d (T3 nullable compilation), 8b97e51 (T1/T3 Linux artifact separator validation and bearer-only upload fix). Final docs/evidence slice includes T4/T5 and this record. Parent job6 fresh build/test exit0:5806passed27skipped0failed; job7 authorized down/up exit0, public login and unchanged demo IDs, preserved volumes and stopped containers. No push/merge. Make and clean physical-host proof remain unavailable; paid judge deliberately not run.

L7: Parent reports fresh build and offline suite job-6 exit 0: 5,806 passed, 27 skipped, 0 failed. Fresh Compose project initialized an empty database and passed public readiness/login/demo checks; initial harness stalled after startup without an exit status. User-authorized job-7 `down` exit 0 and `up --no-build --wait` exit 0 retained demo IDs; containers stopped and volumes retained. Combined `up --build --wait` passed earlier against retained volumes. GNU Make was unavailable; no Make target or paid judge was executed, and clean physical-host reproduction remains unverified. T1/T3 done for scoped runtime outcomes, not full IMP-02/03/04 acceptance. T5 bilingual guides and relevant link targets checked. See [runtime evidence](../evidence/linux-docker-runtime-20261129.md).

L6: añade a las tareas documentar todo el tema de docker como arrancarlo etc... a partir de los readme en ingles y castellano

L5: User resumed: "ya ienes docker instalado, instala docker-compose y continua". Docker29.9.3/Compose5.7.1 available, engine linux/desktop-linux. GNU Make unavailable; direct Docker equivalents used. Runtime build job-2 failed with CS8604 at SearchEntriesAgent330/332 and CS8618 at JudgeAgent28/116/124/137; tests not reached. Resume T3 with minimal nullable-flow annotations preserving runtime contracts. User permits current test credentials; isolate database and retain volumes. No paid calls.

L1: continua, debe ser en contenedores linux tanto para la aplicación como para la parte de la base de datos debes dejar implementado todos los puntos de docker pendientes en la evaluacion
L3: Implementation candidates integrated; demo uses only atomic ProjectService project+primarytimeline (no entries/jobs). SDK10.0.404 +14 locks restored/locked verified(job22), SDK/runtime manifests Linuxamd64 HTTP200(job25). Focused21passed(job24); first suite5791pass27skip6fail(job26) due synthetic fixture root missing. With root specified, WindowsCRLF would violate original SHA; canonicalLF exactly matches Gitblob and pinnedhash, attributes fixed without semantic data change. Fullsuite job27 running. Independent static verifier fixed findings: literal487-file context inventory prevents directory-negation leaks, named CSVfixtures only and labeler resources included; final scoped review no blockers. ActualDocker/Compose/Make unavailable. No paid calls or external DB mutations.
L4: Final focused job28:9passed0failed0skipped (readiness CheckAsync exception path, demo auth guards, unchanged bootstrap). Full job27:5799passed27skipped1failed: unchanged labeler migration test, safe diagnostic IOException0x80070020 Windows sharing32. LabelStore/test unchanged vs21877cd. No retry/exclusion/lock weakening; full suite not green. Docker/Compose/Make unavailable, so operational proof blocked. Preparation implementation complete; do not claim runtime completion. Tests were source-first in child but first executed after implementation (no observed behavior RED); initial fixture failure and subsequent corrected passes retained. Slice74d1ea6 SDK/locks; cfff3c9 runtime/bootstrap198authored lines; 12830f5 orchestration/context/docs slice: approximately394 authored changed lines plus generated context inventory (487 literal files), excluded from authored budget. Original unrelated edits untouched.
L2: Existing branch feat/dotnet-containerization at21877cd, isolated image preparation. User accepted offline preparation while Docker/Podman commands unavailable127. Parallel writers: complete runtime/orchestration behavior and independent locked dependency restoration; disjoint edit surfaces, each several minutes. No host installation, database mutation, paid calls, push or merge authorized by this task. Source settings contain credentials: never print/copy values, keep excluded from image.
