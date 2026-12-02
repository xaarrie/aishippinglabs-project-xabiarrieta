# Full search validation after independent logs
Run all regular search scenarios once in a new isolated run, producing unrated Human captures and LLM judgments.
Risk: item2 (credential/scope/provenance boundary); delivery ask-on-risk, no push/merge.

## Specs
S1: "vale, pues haz un bloque de pruebas de todos los escenarios, tanto para humano como para LLM a ver si lo hemos solucionado ya"

## Tasks
T1 [done] S1 — prepare current-build bounded launcher, frozen complete corpus and preservation inventory; independently verify the one-shot boundary; route: worker/verifier; commit: 09cb5f0,72673dd.
T2 [blocked] S1 — execute full search capture and judgment once in a fresh root; preserve failures, no automatic paid retries; route: parent; commit: e8239c4 (execution/audit evidence).
T3 [done] S1 — verify Human/LLM pairing, ratings, v2 log state, publication failures and historical preservation; record honest outcome; route: parent; commit: e8239c4 (execution/audit evidence).

## Log
L1: "vale, pues haz un bloque de pruebas de todos los escenarios, tanto para humano como para LLM a ver si lo hemos solucionado ya"
L2: Direct context is the user's question whether ALL SEARCH cases were rerun. Scope is regular full search corpus, not all seven agent families. Parent explained fresh root, one attempt per scenario, Human ratings empty, paired LLM judgment, no mutation of previous results. This newly authorizes model calls for this block only; old exhausted runs are not resumed.
L3: Current base80af3a4 includes independent-run-log implementatione75c204. Fulloffline6161PASS/49skip,138focused and22differentialcomparisons; staticindependentno blockers, independentsearchruntimefixturegap disclosed. Realrun required to observe publication behavior; no promiseallOSerrorsfixed.
L4: Explorer mx61vouh-6d-q15p found existinglaunchers readhistoricalsearch-scope fromrawrun.log andoldverifier assumesmutablelog. Newhelper mustuseversion-aware/source-hash-bound scope import and logicalsnapshot for NEW v2 verification. Do not OpenAsync historicalroot because it canwrite. Legacyv1 scope may be read-onlydeserialized onlyaftercheckingv1 + frozenhash. Actualcasecount recheck expectedIDs1..50 fromevals/search_facts_evaluation_scenarios.csv. PreservealloldEvalrunfiles bytewise. No modelcalls/DBconnections duringhelper preparation; parent alone invokes authorizedrun.
L5: Credentials loaded onlybyapplication runtime fromalreadyconfiguredsources; agentsneverread/print/copyprivateconfigs, keys orconnections. No secret-bearinggeneratedconfigfiles. Retain sanitized diagnostics and standardconfiguredtelemetry only. No DBwrites, no arbitrarybudgetincreases, no automatic modelretries, no overwriting outputroot, no unrelatedsourcechanges. Forecast helper/evidence roughly300-500lines; work-unit commits onlyaftercheckedoutcomes.

L6: Worker probe verifiedexactinternal ForFile(string) reflection andnewrunReadLogSnapshot/InspectScenario withoutrecovery:26retained-child files and20pending-publication filesunchanged. Parentapproved narrowreflectiononlynewroot (no productionAPIchange). Unifieddispatcher rejects --judge; useprovenexistingLLMdefault whichcapturesHumanthenjudges. Probehelpercompletebutactualprepare/run/verify stillmissing; no livecalls/preparationyet. Nextboundedunit implementsactuallauncher ratherthanmoreprobes.

L7: Launcher/prepare/Verify now implemented and built0warnings/errors; offlineguardtestsPASS includinglegacyCSV normalization andhistoryinventory checks. Parent confirmedactualregularcorpus50IDs1..50 andallfields preserved; sourceSHA3f7410fcc394868a44fa3db854ff208a3e7eb120839d36f2806f741ad1afb5bc, frozenSHA4b8cbc53679ed9ea2b80e68daf92dfa5a6d18a5d87e8b087e04a7dad66098311. Independentreviewmx63m7q1-6k-ibhp running:staticno concreteblockers,guardsPASSonce; syntheticexporterprobeawaitscompletion. ParentexplicitlyauthorizedreadonlypublicCSVcopy andfixedhistoricalscope-loghash forprobe, nohistorymutation orprivateaccess. Noactualpreparation/model/DBcalls yet.

L8: Independentreviewer exporteractualsyntheticprobePASS:validpartial exit0/34filesunchanged; invalidunratedLLM exit1/sanitized42filesunchanged; ownexclusivefixturedeletedandabsenceconfirmed. GuardtestsPASSonce; source/DLL unchanged. Staticno blockers. Parentpreparejob203 launched, no modelcalls yet.

L9: Prepare203exit0 created Evaluations/search-post-journal-a97ebc283e8c49aa8fd155d121f78167 with50frozenrows,47boundruntimeDLLs,1004priorcoveredfiles. Actualone-shot Launcher job204 RUNNING againstthatroot; permanentreservationprecedesallservices. No automaticretry. Preparation/launchslice09cb5f0(433lines),readonlyverification/probes72673dd(272lines); no productioncodechanges/push/merge. Finalresultunknownuntiljobexitandreadonlyaudit.

L10: Job204exit2 after10m48s, trace4697971dbc4e852f2a0aa1e2770d2b5b. All50casesattempted/checkpointed. Readonlyaudit205exit0 andhistoryexit0:45Humanunrated/45LLM/45matchingpairs,41Good/4Bad; missing14,20,42,44,45;0retainedchildren,0Pending,231validjournalframes;1004historicalcoveredfilesunchanged(noadded/deleted/changed). Explorer mx653bzf-6l-p6ch confirmscapture14/20/44MissingCitations,42ResultParsing(no recordedreason),45ModelwithinnerResponseSchema. No newpublicationfailureobserved; allgeneratedpairsconsolidated. T2partial/blocked: newauthorizationrequiredforanyrepeat; T3auditcomplete, notall50resultpairs. Evidence odd/evidence/search-post-journal/result.json. No automaticretry/recovery/modelcalls. Risk:item2 boundary independentlyverified; no universalOSfixclaim.
