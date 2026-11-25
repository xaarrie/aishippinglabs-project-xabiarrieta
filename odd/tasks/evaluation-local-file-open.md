# Evaluation JSONL directory configuration

## Objective
Use C:/Data/formacion/aishippinglabs-project-xabiarrieta/Evaluations/JsonFiles for generated evaluation JSONL and web file ingestion, configurable through the web and producer/judge settings rather than a startup working-directory choice.

## Problem and rationale
The user superseded the earlier manual absolute-file selection approach with a configured JSONL folder. Existing rooted file browsing and original-file annotation persistence should be reused, not replaced with uploads or browser file handles. The four executable configuration surfaces are now implemented and independently verified.

## Scope and constraints
- Configure EvaluationWeb to browse the chosen JSONL folder when launched from any working directory, without requiring a --root argument each time.
- Configure the commands that actually produce Human/LLM comparison JSONL to write into the same chosen folder; preserve explicit existing CLI overrides where appropriate.
- Preserve containment, loopback/origin/CSRF checks, link/sidecar safeguards, optimistic version checks and immutable LLM original ratings.
- Preserve all pre-existing dirty/untracked files and existing evaluation data; no real model/database calls, dependency installation, harness changes, staging, commits, push or PR.
- One writer at a time, bounded tasks with tests and guide updates. Ask before materially oversized expansion.
- RDD is off globally; ASSESS remains read-only verification planning after delegated writes.
- No commit was explicitly requested; record that limitation instead of inventing commit evidence.

## Tasks
- [x] T1 (done): Shared settings and web integration verified by writer RED/GREEN, independent 55-pass .NET rerun, Node21, parent spot-check, and real Chrome configured-folder/original-file autosave checks.
- [x] T2 (done): Three canonical Human/LLM producer/judge settings integrated and independently verified:89focused.NETpass/1knownskip,11offline regressionpass, three other-CWD CLI help processes and parent CLI spot-check.
- T3 (cancelled by user): CSV discovery/generation is no longer required; the user supplied the scenario CSVs in Evaluations. Reuse them without modification. Search functionality is not being removed.
- [x] T4 (done): Read-only retry passed55/failed0/skipped1 with 323 unchanged input hashes; observed blocker cleared, historical cause/ownership unknown. No unrelated fixes.

## Acceptance and checks
1. From another working directory, run the web by absolute .csproj path without --root; its settings select Evaluations/JsonFiles and JSONL files can be opened and annotated in place.
2. Relevant producer/judge settings direct newly generated comparison JSONL into that configured folder for Human/LLM workflows; explicit CLI outputs remain usable.
3. No JSONL data is invented, no live model run is implied, and original datasets/results are not overwritten.
4. Directory/path security, autosave and conflict regressions remain covered.
5. Use meaningful deterministic RED/GREEN where applicable. The .NET test project references a WebApi client build; avoid unrelated artifact writes with an explicitly scoped runner using --no-restore -p:SkipClientBuild=true.
6. Follow native ASSESS risk-based verification after the writer returns; perform applicable browser/functional checks and one parent spot-check. Record unavailable/skipped checks honestly.

## Progress and evidence
- Initial explorer mapped mandatory --root, embedded assets, rooted file API and original-file persistence.
- Earlier user choice 'Pegar la ruta completa' was superseded by the later explicit configured-folder requirement before source implementation.
- Earlier writer mwg8wcrv-2-2fmi changed zero source lines and ran no RED/GREEN. Its command-approval prompt pertains to the superseded implementation and is not pending authorization for the new design.
- An interrupted bookkeeping write updated the local progress but not mirror #2929; this revision reconciles the compatible copies and preserves that evidence.
- Config/producer scout mwg91j43-3-5ngi completed read-only: EvaluationWeb, SearchFactsEvaluator, SearchFactsJudge and FactsEvaluator do not load directory settings. Canonical file routing is distinct from legacy search outputs.
- Accepted design: shared Evaluation:JsonFilesDirectory, stable application-directory settings discovery, CLI root/absolute-file precedence, configured-directory resolution for canonical relative filenames, unchanged no-settings legacy behavior.
- Preserve opt-in --comparison-output, existing mandatory filename/source-report flags, legacy adjacent output and all storage protections. Use distinct deployed settings names to avoid multi-project test-output collisions.
- T1 writer mwg97hhw-4-i8dn returned implemented: 260 incremental lines (+245/-15), shared settings loader, web config/precedence and deployment, focused tests/guide, and empty Evaluations/JsonFiles/.gitkeep. T2 producers untouched.
- T1 RED: 37 passed / 1 intended deployment failure / 1 skipped. Final GREEN: 55 passed / 0 failed / 1 Windows symlink-privilege skip; Node 21 passed. Transient CA1507 corrected in new code.
- ASSESS returned unassessable because pre-existing untracked scope is undeclared; RDD off, treat as high risk, independent verifier required. T1 independent checks and parent spot-check are now complete as recorded below.
- Separate CSV exploration found evaluations/ already contains search, extraction and fact-validation scenario CSVs. User confirmed those supplied files and asked to remove the search/discovery task; no CSV files or search functionality will be deleted or regenerated.
- Independent verifier mwg9j7p7-5-lqd0: PARTIAL. Chrome157 launched web from unrelated temp CWD without --root, listed configured folder and saved only Human#1 Explanation in a unique 10-entry fixture. Version SHA-256 and immutable entries checked. Rejections: stale409, missingCSRF400, LLMRating400, Response400, traversal400, foreignOrigin403; zero page errors. Owned fixtures/locks/processes cleaned, ports free.
- Independent .NET command failed before test execution with unrelated CS1061 at TimelineFactGuidedToolConversationTests.cs:5866 (missing TimelineFactGuidedOutputId.LocalIndex). Node21 passed independently and parent Node21 spot-check passed.
- Inventory changed outside this feature during verification. Parent read-only incident snapshot confirms two unrelated guided test files are untracked and current diagnostic line has shifted; advertised sessions do not establish a live owner. No unrelated files were modified by our agents. Source writes were paused until the focused stability retry; that retry now passed.
- T4 verifier mwg9s4p5-6-060l reran exactly once: 55 passed / 0 failed / 1 known Windows symlink-privilege skip. Inventory323 files: added0/removed0/hash changes0. ManifestSHA256 a8c2f972bc2d7655baa0645b30dec238e15ee24dd651cea513770115068c7621; evidence Temp/evaluation-t4-stability-cvrEfk/before.json and after.json. Observed blocker cleared; root cause/owner unknown.
- T1 closed on observed functional/regression outcomes; no commit because not explicitly authorized. T2 is the only active work unit.
- T2 writer mwg9x2n4-7-mfx3 stopped before edits/tests over temp-artifact permissions. User explicitly selected A, authorizing only /tmp/evaluation-t2-producer-settings-58d1f394/{before.json,after.json,delta.patch}. Parent owns those runtime writes; writer retains the original repository-relative source allowlist.
- Parent created approved before.json before T2 source edits and after.json/delta.patch after writer completion: all16surfaces captured with existence/SHA256/base64,267incremental lines(+240/-27). Artifacts are in Temp/evaluation-t2-producer-settings-58d1f394; no other snapshot artifacts authorized.
- T2 writer mwga88t8-8-3t78 returned implemented,267incremental lines(+240/-27) across16files. Three producer settings/qualified deployment and lazy app-base loading; only canonical JSONL names use resolver. Shared/web code and all user datasets unchanged.
- T2 test-first: deployment RED3expected failures; routing RED6additional failures. Final focused GREEN89pass/0fail/1known Windows privilege skip, plus11inspected offline regression passes. New empty-batch test corrected to fake HTTP and zero-request assertion; no production workaround.
- Post-T2 ASSESS again unassessable from existing undeclared untracked scope; returned independentVerifier=true, writerSelfVerification=true. Independent checks and parent CLI spot-check have now passed as recorded below.
- Final verifier mwgapy34-9-da8h PASS: exact focused89pass/0fail/1skip and offline11pass/0fail/0skip; three producer help DLLs exited0 from unrelated CWD with credentials omitted. Qualified deployed settings match source beside apps and in test output. No scoped defects.
- Final stability:328source/settings/build inputs SHA256274a4d40334df3db7b55c25cf0e9f8a9d0f7753949cd4934f6b75394b842acc8;16scope SHA2565004851b5f6823ddecb3392914e02cb3a39e031d6e351e0926bccb61846afb68 matched after.json;155data files SHA2565e5558cd04fb28b32a94744b9fb15b5d5d97b57c27863d70741849e482183a8f. All inventories had0added/0removed/0changed.
- Parent final spot-check: from /tmp, dotnet absolute FactsEvaluator/bin/Debug/net10.0/ProjectTimeline.FactsEvaluator.dll --help with OPENAI_API_KEY and ConnectionStrings__ProjectTimeline removed:exit0. Guide launch/settings instructions read back.
- T1,T2,T4 complete;T3cancelled by user. No known unresolved functional blocker. All owned processes/fixtures cleaned; user CSV/JSONL preserved.
- Publish, optional missing-file process probes and live model/database/full-suite runs remain unrun. Review mode: off globally. Commit: not created; not authorized.

## Next step
User can launch EvaluationWeb by absolute .csproj path without --root and open http://127.0.0.1:7733; place real canonical JSONL under Evaluations/JsonFiles. Edit each executable's source appsettings.json Evaluation:JsonFilesDirectory and rebuild (or edit its qualified deployed settings) to change location. Producer canonical filename flags remain required; relative names use settings. Live generation, publication and any commit remain separate user decisions.
