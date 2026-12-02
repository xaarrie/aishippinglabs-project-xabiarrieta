# Offline evaluation recovery
Recover only already-generated results into a new isolated copy of the all-agent run.
Keep the original byte-identical; no model, database, network, or historical-run mutation.

## Specs
S1: "continua"

## Tasks
T1 [done] S1 — prepare guarded recovery helper, exclusive copied run and preservation manifest; route: parent/worker; commit: 24ee779,87f2d3c.
T2 [done] S1 — verify helper independently and recover stored publications through public storage APIs; route: parent/verifier; commit: 87f2d3c.
T3 [done] S1 — verify recovered pairs, pending gaps and original preservation; route: parent; commit: 24ee779.

## Log
L1: "continua"
L2: Approval follows explanation recommending recovery in a NEW COPY, not new model calls. Original: Evaluations/all-agents-isolated-20261201-203511-f6b54c/all-agents. Preserve testId all-agents inside a fresh parent root.
L3: Readonly57children:52completepairs (extraction105/107/306, search35/39/41,46verification),2NoModel verification6/15, emptyverification304, search17storedjudge/missingLLM, search20PendingLLMbyteidenticalondisk/oldemptyhash. Extraction104storedjudgeEntrymatchesHuman;101/106storedHumanEntry withReport butnojudge. Exactcorpushashes/owneridentities checked; no observedbaseline/rowconflicts. Guardedruntimevalidation remainsrequired.
L4: Recovery scope: consolidate completechildren plusNoModel6/15; resolve search20Pending withpublicAPI; restore extraction101/106Human withpersistedReport,104LLM andsearch17LLM withstoredjudgment/provenance checks. Do not invent ratings or responses. Retainempty304 andallfailures. Remainingpaidwork2judges and12capturesNOTAUTHORIZED.
L5: Use EvaluationTestRun.OpenAsync only on copy: it mutates pending/comparison. InspectScenarioAsync then ConsolidateScenarioAsync, no rawmetadataedits. Fact phaseEntry uses EvaluationJsonl.Deserialize; PublishCaseWithEvidenceAsync forHuman report, PublishCaseAsync forLLM. Search17 must pass savedscope and SearchComparisonInput.FromHuman, responseidentity/rating/explanation guards before publication. Stop on first failure; never retry modelwork.
L6: Risk: item2 (path/provenance guard on recovery helper). Copy must be exclusive, disjoint, no reparsepoints, hash-verified before writes and originalhashes checked after. No production sourcechanges, push ormerge.

L7: Tooling build passed0warnings/errors; parent and independent argument guards reject original/missing arguments. Independent mx5trfpv-5z-4v7a found no blockers; 2/2 rejection probes passed on supplied artifacts, no independent build or actual recovery. Operational helper reuses tested public APIs; no behavioral RED claimed. Early worker ran absent-project checks (exit1) before implementation; later corrected. A mistyped worker build created artifacts outside the workspace under C:/Data/formacion/aishippinglabs-project-xababiarrieta/dotnet/.verification-artifacts/offline-evaluation-recovery/build; existence confirmed, left untouched because full ownership/deletion authority was not established. No evaluation there was recovered.
L8: Parent prepare.py exit0: exclusive copy Evaluations/offline-recovery-b9cc3ae5b62d43f5bef42952db47f788/all-agents,391 files hash-identical; original unchanged. Added known worker.lock to copy allowlist. Parent recovery job196 running against copy only; original paths never passed to writing APIs.

L9: Job196 exit1 at consolidate verification102 UnauthorizedAccessException after15 successful consolidations (1,2,3,4,5,7,8,9,10,11,12,13,14,16,101). Source391files unchanged; copiedaggregateHuman16/LLM15, noPending/noScenario102, child102pairintact. ExactOSactor unknown. Added explicit --resume bound to parent-produced workingFiles hashes and verified completed checkpoints; never bypass original hashes/publicAPIguards. Independent scoped review mx5u5jxr-61-nffk no blockers, missingresume-manifest rejection passed. Parent verified all256 originalentries preserved,15checkpointowners/results/phases, and bound301 currentcopyfiles. Job197 launched against samecopy with --resume; no paidcalls.

L10: Job197 exit1: eight more verification cases consolidated through151, then UnauthorizedAccess at152. Parent validated23owned checkpoints, all256originalentries preserved and391sourcefilehashes unchanged; updated explicit resume working inventory253files, preserving prior resume manifest. Added only closed Operation/TargetFile/NativeCode diagnostics (no exception payloads), build198exit0/0warnings/errors. Job199 running against same verified copy; no claim that OS fault is fixed.

L11: Job199 exit1 after20more cases, now43verified verification checkpoints. Failure301 precisely AtomicReplace run.log.json/native5; OSactor stillunknown. Parent verified391source hashes/all256originalentries/43checkpointowners-results-phases before rebinding133copyfiles; priorresume manifest retained. Job200 continues remaining data through unchangedpublicAPI, no model calls. This is guarded progress recovery, not an IO root-cause fix.

L12: Job200 exit0 completed allremaining recovery/publicAPI cleanup. Independent read-only verify.py exit0: sourceunchanged391files; alloldentries/manualratings preserved;131Human/129LLM,129matchingpairs,2Human-only (extraction101/106),12capturegaps,2NoModel, onlyverification304child retained. No model/database/network calls. Priorfailedjobs196/197/199 preserved; OSfaultnotfixed. Verification is separate read-only logic executed byparent, not a second-agent actualdata run.

L13: Closed with observed successful recovery and read-only verification. Reviewable slices: 24ee779 (250lines snapshot/verifier/evidence),87f2d3c (385lines guardedhelper/docs). These are isolated work-unit boundaries, not a proposal to publish the entire preexisting branch. No push/merge. Python bytecode created for this task removed; outside typo-workspace build artifacts remain untouched. Remaining live work needs separate authorization. Risk: item2 (recovery path/provenance guards), independent reviews and rejection probes passed; independentbuild notperformed. Full production suite notrerun for this isolated operational helper; prior6144PASS/49skip belongs to typed-response simplification, not this recovery.
