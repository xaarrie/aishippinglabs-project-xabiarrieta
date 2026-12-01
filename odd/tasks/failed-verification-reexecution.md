# Failed verification reexecution
Run only historical verification cases 1 and 202 in a fresh snapshot; preserve all historical data and Human ratings.
Risk: item 2 (credential handling). One capture and judgment per selected case, no automatic retries or budget increases.

## Specs
S1: "adelante" — approval of the preceding recommendation: first stage only, verification cases 1 and 202, capture and judgment per case.
S2: "Preparar una nueva ejecución de los fallidos" — prior planning selection; remaining regeneration/search cases are not authorized by first-stage approval.

## Tasks
T1 | S1 | parent | done: job103 selected1/202 exactly, offline parsed/materialized both; build/check exit0 | commit pending
T2 | S1-S2 | parent + bounded safety verifier | done: job104exit0, two Answer results/LLMGood/Humanunrated; historical49files unchanged | commit pending

## Log
L1: User: "adelante". Preceding recommendation explicitly limited execution to verification 1 and202; no reattempts, no historical overwrite, Human stays manual/unrated. Financial estimate unavailable; no invented monetary cap. Defaults retained.
L2: Public source confirms managed snapshots freeze root CSVs; three required files exist in historical snapshot. Selection uses a NEW root with only exact selected verification rows, never edits old snapshot/hashes. FactScenarioMaterializer uses untracked synthetic objects, no DB. Explorer for prior proposal unavailable; bounded parent reads confirmed mechanism.

L3: Job103 build/check0 verified fresh exact cases1/202 parsed/materialized and credentials present without network. Static verifier mx4l036m-3y-idhm cleared launcher delta conditional on exact filtered root. Job104 rechecked exactly2rows with IDs1/202 and absence of snapshot/markers, then launched ONE capture+judge batch. NO automatic retry on failure or uncertainty. Root Evaluations/verification-recheck-20261201-1145; runID verification-pair. Old historical files hashed before invocation for after-run preservation check. Search/regeneration not invoked.

L4: Job104 exit0 without retry. Case1 target Answer/Approved; case202 Answer/Rejected (semantic rejection, not technical failure); both Failure=null and LLMGood. Human ratings null; each pair has identical Input/Response. All49historical files and pathset match pre-run hashes. Job105 trace download exit0/13records, traceba959dec2dd5448e4db9a5cd8814875c. No assertion that this proves universal model reliability or complete exported provider-call coverage. Newresults Evaluations/verification-recheck-20261201-1145/verification-pair/verification. Search/regeneration notrun. Rawdata/traces/hashes remainlocal, onlysafe structuralresult committed.
