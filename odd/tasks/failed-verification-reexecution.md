# Phased failed-case reexecution
Stage1 completed; stage2 partial. Stage3 authorizes the remaining14 failed search cases in a fresh snapshot. Preserve all historical data and Human ratings.
Risk: item 2 (credential handling). One capture and judgment per selected case, no automatic retries or budget increases.

## Specs
S1: "adelante" — approval of the preceding recommendation: first stage only, verification cases 1 and 202, capture and judgment per case.
S2: "Preparar una nueva ejecución de los fallidos" — prior planning selection; remaining regeneration/search cases are not authorized by first-stage approval.

S3: "continua"; selected "Etapa 2: cuatro casos" — "Captura y juicio de regeneración 2 y search 1, 14 y 41. Search requiere comprobar antes el ámbito autorizado y el acceso de solo lectura." Existing limits, fresh runs and no retries were explicit in the question.

S4: "continua con todos los casos fallidos" — remaining search cases 6,7,8,11,14,16,17,18,19,21,25,26,30,34; one new capture/judgment per case, existing limits and no automatic retries. Already resolved cases are excluded.

## Tasks
T1 | S1 | parent | done: job103 selected1/202 exactly, offline parsed/materialized both; build/check exit0 | commit 63cc8b2
T2 | S1-S2 | parent + bounded safety verifier | done: job104exit0, two Answer results/LLMGood/Humanunrated; historical49files unchanged | commit 63cc8b2

T3 | S3 | parent + explorer | done: exact selected corpus and current scope authorization/readonly preflight PASS | commit 6d03900 (bounded stage2 evidence; unresolved case14 retained)
T4 | S3 | parent + safety verifier | dropped: historical stage2 partial; remainingcase14 transferred to T5 with new approval | commit 6d03900 (bounded stage2 evidence; unresolved case14 retained)

T5 | S4 | parent + safety verifier | blocked: one-shot completed;5Good/9capturefailures, further calls require new approval | commit f86b733 (partial execution evidence)

## Log
L1: User: "adelante". Preceding recommendation explicitly limited execution to verification 1 and202; no reattempts, no historical overwrite, Human stays manual/unrated. Financial estimate unavailable; no invented monetary cap. Defaults retained.
L2: Public source confirms managed snapshots freeze root CSVs; three required files exist in historical snapshot. Selection uses a NEW root with only exact selected verification rows, never edits old snapshot/hashes. FactScenarioMaterializer uses untracked synthetic objects, no DB. Explorer for prior proposal unavailable; bounded parent reads confirmed mechanism.

L3: Job103 build/check0 verified fresh exact cases1/202 parsed/materialized and credentials present without network. Static verifier mx4l036m-3y-idhm cleared launcher delta conditional on exact filtered root. Job104 rechecked exactly2rows with IDs1/202 and absence of snapshot/markers, then launched ONE capture+judge batch. NO automatic retry on failure or uncertainty. Root Evaluations/verification-recheck-20261201-1145; runID verification-pair. Old historical files hashed before invocation for after-run preservation check. Search/regeneration not invoked.

L4: Job104 exit0 without retry. Case1 target Answer/Approved; case202 Answer/Rejected (semantic rejection, not technical failure); both Failure=null and LLMGood. Human ratings null; each pair has identical Input/Response. All49historical files and pathset match pre-run hashes. Job105 trace download exit0/13records, traceba959dec2dd5448e4db9a5cd8814875c. No assertion that this proves universal model reliability or complete exported provider-call coverage. Newresults Evaluations/verification-recheck-20261201-1145/verification-pair/verification. Search/regeneration notrun. Rawdata/traces/hashes remainlocal, onlysafe structuralresult committed.

L5: User: "continua"; selected "Etapa 2: cuatro casos" — "Captura y juicio de regeneración 2 y search 1, 14 y 41. Search requiere comprobar antes el ámbito autorizado y el acceso de solo lectura." Question explicitly retained current limits, fresh roots, no retries. Remaining13search are NOT authorized. Explorer mx4l7z6w-3z-ps07 maps public APIs/scope recovery/read-only preflight, without models/network/DB/private reads. No stage2 execution yet.

L6: Fresh stage2 root Evaluations/stage2-recheck-20261201-1205 with separate regeneration/search subroots. Initial Python search filter stopped on legacy wrappedCSV header before writing rows; corrected per existing parser, preserving outer cells. Job106 realEvaluationScenarioCsv exact parsed equalityPASS regeneration2/search1,14,41. Job107 all3helper builds0errors; regeneration input/expected mapping and configcheckPASS, no models/DB. Historical49files hashed. Regeneration static review mx4lcl7y-41-hebx clear conditionalonexactsubset; job108 launched ONE regeneration2 capture+judge afterfreshmarker/snapshot checks. Never retry. SearchLauncher review mx4lejfp-42-4k04 running; reads onlyhistoricalscope in program, verifiescurrentauthorization/readonly viaProductionBackend beforemodels; noDBcheckyet.

L7: Regeneration job108exit0; case2 Humanunrated/LLMGood with identical Input/Response. Job109 downloaded13records, traced1c18a6a64ef75a109bc86fc452dbf9f. All49historical files unchanged. Regeneration is complete; searchstillawaits independent scope/readonly review and actual readonly preflight, no searchmodels invoked.

L8: Static search review mx4lejfp-42-4k04 conditionally clear: current scope authorization and PostgreSQL SET TRANSACTION READ ONLY enforced for inspection/capture. Connection identity cannot be proven historical. Job110 launched after exact3case CSV/header-only-other/freshroot checks; InspectAsync must succeed beforemodels. No retries on failure/uncertainty. Search checkmode notoffline (unused). Await job110 result.

L9: Job110exit2 aftersuccessful authorization/readonly DBpreflight. Search1/41 Completed/FailureCodenull, LLMGood; Humanunrated with identical Input/Response. Case14 Failed/CaptureFailed, no Human/LLM pair fabricated. Historical49files/pathset unchanged. Job111 downloaded21records tracec2601cfc2daa9fa4967e5a93bd261b5b. Bounded staticdiagnosis mx4lji7s-43-1ybh running; no retries/new models/DB. Etapa2 remains partial duecase14.

L10: Read-only diagnosis mx4lji7s-43-1ybh: CaptureFailed is generic fallback for capture/serialization exceptions (SearchManagedRunner.cs181-199); inspected trace metadata exposes no exception.type or HTTPstatus and cannot identify rootcause. No additionalmodels/DB/network/sourcechanges. Stage2partial, case14 unresolved, one-shotlimit exhausted. Remaining13search unauthorized. Rawtrace/data remainlocal; safe launcher/result evidence only. Independent review wasstatic, not rebuilt independently. Risk:item2 credentialhandling; program-onlyconfiguration and readonlybackend reviews passed. No push/merge.

L11: Evidence slice6d03900 contains221insertions/2deletions, only launchers/safe result/taskdoc. No rawtrace/credentials/history committed; existingbranch unrelatedhistory unchanged. No publishing. Final stage2 result remainspartial, not complete.

L12: User: "continua con todos los casos fallidos". Prior process-packaging request waswrongchat andstopped withoutchanges. Newapprovalcovers remaining14search includingnewcase14attempt, not implicitreplayoldroots. Diagnosticcode verified124focused/6032full49skip/33independentsuppliedDLL; prior120stimeoutpreserved. Newlauncherwilluse search-failure-diagnostics build, not oldercontent build.

L13: Job117 helperbuild and realCSVparser exact14rowsPASS; parenthash binding confirms newdiagnostic DLLs. Staticverifier mx4n5nec-49-m528clear conditionalonparentchecks. Job118 launched ONE invocation in Evaluations/stage3-search-20261201-125611 afterexactsubset/header-onlyothers/freshsnapshot/absentmarkers/previousrootshashes checks. Scopeauthorization/readonlyInspect required beforemodels; currentcasebudgetsunchanged. Noautomaticretry on failure/uncertainty. Results pending.

L14: Job118exit2, all14attempted. Completed14/19/21/25/34:5Humanunrated/LLMGood identicalpairs. Failed6/7/11/16/17/18/26/30 BudgetExceeded; stageResultParsing6/7/11/16/26 andModel17/18/30. Case8CaptureFailed: Synthesis atModel withinnerStructuredResponse/ResponseSchema. No unproven timeout/calllimit diagnosis inferred. Threepriorroots byte/pathset unchanged. Job119download161records trace9338134c8090243bf8979cb06f487c39. Limits exhausted, no automaticretry. Overallremaining9failures; resultpartial.

L15: Reviewable workunits:07f5166 sanitizeddiagnostics114insertions3deletions; f86b733 stage3evidence373insertions2deletions. Rawtraces/results staylocal; source/evidencecommits only. No push/merge. Finalresultpartial9remainingfailures.
