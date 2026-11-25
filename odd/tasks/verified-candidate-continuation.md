# Continue extraction with supported candidates

## Objective and authorization
User explicitly approved the reduced flow after clarifying that exclusion must remove only unsupported candidates, never the entire extraction. Keep supported candidates pending normal explicit reconciliation; show excluded candidates and reasons; confirm a count-specific discard action. No whole-batch regeneration or paid model calls.

## Scope and non-goals
- Preserve every fully supported finding (`Supported && Issues.Count == 0`) with its original claim/entity data and reconstructed canonical source evidence.
- Keep complete immutable v1 predecessor feedback as exclusion audit, including in the successor frozen input. Do not clear/rewrite history.
- After explicit confirmation, produce an ordinary Generated successor for the retained subset, not active facts. Reconciliation and acceptance remain separate explicit actions.
- Rebind source/answer evidence to successor generation spans using validated original coordinates/lineage. Never reuse generation-bound evidence IDs blindly or treat feedback/questions/discards as evidence.
- Validate whole feedback, actor and source-author permissions, exact generation/source/effective input, timeline revision and clean mutations. Reject stale/concurrent/forged requests safely.
- Only valid Rejected feedback with no clarification questions is eligible. Preserve genuine existing clarification behavior and fail closed on malformed JSON/provider/evidence errors.
- All unsupported: explicit discard may produce the existing Empty outcome with zero proposals, never a silent deletion or technical failure.
- No v2 resolution ledger, conversation redesign, model-policy rewrite, import changes, database migration, automatic activation/acceptance or new dependencies.

## Existing state
- Worktree root is the parent of dotnet; branch feat/entry-extraction-wizard contains extensive pre-existing import/extraction UI changes. Preserve every unrelated tracked/untracked file and existing wwwroot state.
- RDD observed off (global). Native review runs only if user-owned switch is on; do not enable it. Use read-only ASSESS after delegated writes and follow its conservative verification plan.
- No commits requested: do not stage, commit, push or publish. Work-unit commit identities remain pending explicit user authorization.
- The prior two-call live probe is complete; its credential/cost consent is not permission for additional paid runs here. Use deterministic provider-free fixtures.

## Design and review workload
Existing feedback already retains findings, and successor snapshots retain immutable predecessor feedback. Use one explicit discard-unsupported action creating a Generated successor. Add a narrowly authorized, lease-free completion seam; preserve all ordinary worker-lease guards. Never fabricate a worker lease or provider approval. Completion and supersession stay within one serializable transaction.

Scope remains the selected narrow9sourcefiles plus tests/docs. The initial900–1,250line estimate was optimistic: additional deterministic security, HTTP, realSQL fault-injection, privacy and provider-wrapper regressions dominate the increased diff. Record measured counts at closure; never shrink tests/minify to fit an advisory budget. No conversation ledger, migration or extra product feature added.

## Tasks
- [x] T1 (done): Implement trusted business/DAL supported-subset continuation and deterministic security/provenance/concurrency tests.
- [x] T2 (done): Expose scoped authenticated continuation API and bounded per-candidate feedback/capability, with HTTP tests.
- [x] T3 (done): Add explicit count-specific UI discard confirmation, preserved candidate/reason views and uncertain-write recovery; document and run complete regression/browser verification.

- [x] T4 (done): Diagnose the concurrent HTTP regression against actual transaction semantics, preserve meaningful provider-correct coverage, and correct any proven implementation defect before T2 closure.

- [x] T5 (done): Update the hosted-UI structural assertion to the intentional three-argument permission/snapshot binding without weakening guards; rerun full backend verification.

## Acceptance criteria
- Mixed18/1 batch keeps exactly17 backed candidates, excludes only1 unsupported, preserves claim/entity text and canonical evidence; no extractor/verifier/embedding call.
- Unsupported and retained candidate summaries are visible before confirmation; cancel changes nothing. No optimistic hiding or automatic replay of a failed/uncertain write.
- Entire original feedback remains immutable/readable for audit. Successor Generated candidates have contiguous indexes, valid support mapping, AdditionIds and result hash; final acceptance remains manual.
- Invalid/historical/forged evidence, duplicate identity, technical failure, genuine clarification, source edit-and-restore, changed actor permissions, stale generation/revision and concurrent requests fail closed without partial committed state.
- Empty retained set has a clear explicit outcome. All-supported and legacy successful flows remain unchanged.
- No automatic plan/accept/regenerate calls; exactly one user-triggered continuation write, followed by ordinary readback.

## Checks
- Test-first by default: record actual failing behavior before production edits, then GREEN and negative/alternate cases. Never invent RED from file presence.
- Backend focused tests plus complete `dotnet test tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj -p:SkipClientBuild=true --logger "console;verbosity=minimal"` from dotnet. SkipClientBuild must be present to preserve wwwroot.
- Frontend Node24 unit suites; actual Chrome wizard browser scenarios through existing isolated Vite runner, plus import regression and isolated production build where applicable.
- Verification may write only expected ignored bin/obj/TestResults and fixture-owned OS temp roots/processes. No secrets, production DB/config changes, installers or live provider calls.
- Existing PostgreSQL/live-model tests require opt-in environment and remain unverified unless separately authorized. EF InMemory does not prove relational atomicity/CAS.

## Evidence and final result
- Implemented strict provider-free supported-subset successor with preserved immutable predecessor feedback, canonical successor-bound evidence and existing Generated/manual-reconciliation contracts. API body accepts ONLY expectedGenerationId. UI shows backed/questioned findings/reasons, exact-count explicit confirmation, cancel-without-write and one POST followed by canonical GET recovery without replay. No regeneration, provider/embedding/planning/acceptance side effects.
- Final INDEPENDENT backend command with SQL/live gates0 and SkipClientBuild=true:2,150passed/0failed/28skipped;2,178total. T5oldliteral mismatch resolved by+5/-1test-onlyassertions protecting synchronous facts-key/permissionepoch/confirmationinvalidations. No runtime rollback to satisfy tests.
- Independent unchanged-runtime checks:157Nodeunit tests,56wizardChrome scenarios(37existing+19new),15importChrome scenarios, isolated ViteproductionbuildPASS. Browserchecksuse actualReact with APImocks, not live full-stack. Source-onlyfinalassertioncorrectiondidnotinvalidate these earlier observed checks.
- ALL FIVE targeted ACTUALPostgreSQL contracts pass ACROSS bounded runs on unchanged production candidate:concurrentone200/one409+oneSuccessor+replay, rollbackafterSQLsave1, rollbackafterSQLsave2/beforecommit(bothwithretry), raw40001 refresh/rollback, wrapped40P01 refresh/requiredDbUpdateobservation/fullsnapshotrollback/zeroagents. Latest reranonlylastcase1/0/0; earlier4passesremainvalid, not all5rerun together.
- RealSQLfound a missing optionalInvalidOperation->DbUpdate->Postgres40001/40P01 translation. Narrow9line typed predicate preserves unrelated/unknown/repeatedwrapper errors and originalworkerlease/permission/evidence/CASguards;88deterministiccases exercise positive/negative identity. Testobserver corrected to match actual optionalouterwrapper without weakeningSQL/409/rollbackassertions;12callbackcases. Initial InMemoryrace fixture was moved to true transactional provider, not masked with a mutex or relaxed expectations.
- Early externaltestlauncher had PowerShelldottedDbConnectionStringBuilder serialization defect. Synthetic no-network/no-secret check proved it; only temporarylauncher corrected to explicitCLRaccessors with exactRequireConnection prevalidation. Safe testdiagnostics expose onlyallowlistedphase/type/SQLSTATE/line/cleanup, no rawmessages/credentials. AllSQLcleanupcompleted; maintenance-only inventoriesobserved0testprefixdatabases. No appdatabase/tables selected.
- Default28gatedskips are11Postgres+17live-model, NOTpasses. Five new SQLcontracts were separately executed/verified;6olderPostgres+17live-modelcases remain unexecuted. No additional model spending in this implementation.
- NativeASSESS unassessable because pre-existing untracked scope was undeclared; conservative independent-verifier plan completed. User-owned RDD is off; no native reviewlineage/authoritymutation/approval claimed.
- Nonfatalwarnings retained:NodeModuleType, Vitechunks>500kB, GitLF/CRLF. No remainingrequiredcheckfailed. Scoped/globaldiffchecks clean;before/aftergitstatusidentical.
- Existing wwwroot ALLFILES matched exactly the original three-file SHA256 baseline before/after independentchecks: {"assets/index-CMxU_ObY.js": "cba088ed7d68e7f6b10d331e80431ffb1250601725e95d212a7c3d385a0cb4f7", "assets/index-CmZaovo4.css": "d03839ce30c267cb136a38cc38268a6e93c0ee48ade4b8a80eb9b0302c189ecc", "index.html": "103ed38adb4608c492e9512b89c25013a3a2377d823f373e0d7b917aaa7f51e2"}
- Workflow guide: dotnet/docs/verified-candidate-continuation.md. Runtime scope remains9sourcefiles; additionaltests/fixturecoverage explain reviewload beyondinitialforecast. Existing imports/wizard/userdirtychanges preserved.
- Work-unit commits: none; user did not request staging/commits/push. Implementation/tests are complete, Git delivery remains explicit user choice.

## Next step
Implementation complete and independently verified. Rebuild/restart the application normally to generate/serve the new client bundle; existing wwwroot was intentionally preserved during checks. Optional older PostgreSQL/live-model checks require their existing opt-in setup/authorization. No remaining implementation blocker. Commit/publish only if explicitly requested. Parent task file, Engram mirror and todo are synchronized.
