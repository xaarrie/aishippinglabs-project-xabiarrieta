# Synthetic search pilot execution

Execute the eight prepared synthetic cases with real search/judge models; human ratings stay unset.
No application data or real PostgreSQL access. Fixture vectors are simulated, not an embedding-quality benchmark.

## Specs
S1: "vale, ejecuta la evaluacion humana/llm y ya hare la calificacion"
S2: "tienes configuracion en el resto de judges, no garantiza un tope pero solo realiza los test de esos escenarios y tenemos limites de ejecucion no?"
S3: "adelante"
S4: "si" — accepts the proposed new paid evaluation after the offline Luna migration.

## Tasks
T1 [done] S1-S3 — inline isolated adapter, fixture preflight and independent safety check; commit pending.
T2 [done] S1-S4 — new Luna run of 8 cases, at most one judge call per returned response, unchanged operation caps, immutable prior outputs and unset human labels; commit pending.

## Log
L1: "vale, ejecuta la evaluacion humana/llm y ya hare la calificacion"
L2: "tienes configuracion en el resto de judges, no garantiza un tope pero solo realiza los test de esos escenarios y tenemos limites de ejecucion no?"
L3: "adelante"
L4: Existing evaluator cannot load CSV fixture state/history and is lexical-only; use narrow test adapter calling SearchEntriesAgent directly with per-case InMemory and vector seam. Existing CustomOpenAIClient and comparison judge default gpt-4o-mini; zero SDK retries. No real DB, extraction, embedding API, app settings, or application startup. Existing credential resolver selects environment then dedicated test User Secrets, without outputting values. Full dirty worktree preserved; evaluate current source rather than claiming old commit-only equivalence. Risk: item 2 (credential-bearing live execution adapter); independent read-only review before paid launch. No model reruns; technical fixture/build preflight is offline.

L5: Offlinejob89 fixturepreflight1PASS; independentreview mwrjieqw found6issues corrected, followup mwrjnppj reporting+telemetry fixes corrected. Final mwrjqrea source-ready; job90 72PASS1expectedliveSKIP; job91 finalcompile1PASS1expectedliveSKIP. Existing production files untouched.
L6: Livejob92 exit1, exact8searchoperations, rows1-4/7-8 TimelineFactInformationSynthesisException; rows5/6 deterministicEmptyNoEligibleFacts with0modelcalls each. Twojudgeattempts/published, nojudgefailure, humanratingsunset. Judgeadvisorylabels bothBad despite scenarioexpectations allow empty; preserve disagreement forhuman. No qualitysuccess claim, paidrequest counts for failedsearch notcaptured. Outputs evals/runs/synthetic-search-pilot/pilot-20261122-01; noautomaticrerun. T2blockedpendinghumanbounded continuation for diagnosis/correction and failed-case rerun. Protectedfacts/applicationDBuntouched. Failedtechnicalrunsnotgradedasanswers.

L7: Human asks «porque han fallado los que han fallado», then «continua» accepts offlineintegrationdiagnosis. Added OfflineSdkSearchProbe realSDK/mockHTTP. Job93 1PASS confirms transportreached+structuredrefusal; job94 2PASS includes toolcall/search/citedanswer. No providertraffic, credentials, productionfix or livecauseproved. Originalsixexceptions lostinnerreason/stage; cannot recoverhistoricalcause fromfixtures. T2stillblockedawaitingauthorization forfailedcase rerun withsafe improveddiagnostics. Do not mislabel simulatorPASS as livefix.

L8: Asked «¿Autorizás repetir los seis casos fallidos con diagnóstico mejorado, conservando los resultados anteriores y los mismos límites de ejecución?» Human «si». Authorizes rows1-4,7-8 only, samecaps, originalartifactsimmutable. Added --failed-cases launch mode, v2onlygate(oldbinarycannotrunall8), safe stage/Reason/exceptiontypes/HTTPstatus and fixedschemaflags no rawmessage. Job95compilefailed malformedstringescapes beforepaidcalls; correctedJSONassertions. Independent mwrkm39x defects corrected mwrkonzx source-ready. Job96build/4offlinePASS1expectedSKIP. Job97running pilot-20261122-02 --failed-cases; no thirdattempt authorized. Existinghumanratingsunchanged.

L9: Job97exit1: allsixrowsfailedModel stage with inner AgentInputBudgetException; noHTTPstatus or synthesisReason. This narrows failures to local input-budget/strict-request validation, not proven monetarycap/providerJSONschema or pre-firstHTTP. AgentInputBudgetException.Reason enum(InputLimit/UnsupportedRequest/InvalidRequest) was NOT captured, so exactrejectreason remainsunknown. Explorer mwrkq6la: searchdoesnotoptinputtokenbudget but strictsnapshotvalidatesgraph independently; continuationmayfail afterpriorHTTPsuccess. OfflineSDKfixtures passing do not coverallliveresponseshapes. No thirdpaidrun. Originaloutputs preserved; future correction needs safeReason+boundary/turn diagnostic and offlinesyntheticSDKshapes, no weakeningguard.

L10: User «entonces porque esta AgentInputBudgetException, mira porque pasa». Offlinejob98:6SDKshapeprobes3PASS3FAIL. annotations:[] alone reproduces UnsupportedRequest after1mockHTTP beforesecond; extra toolproperty same; reasoning_content givesProviderException; ordinarymetadata and baselinecasespass. Exactwhitelist RawCompletion/RequireKeys AgentRequestTokenCounter.cs257-282 omitsannotations. Concrete structuralfailure reproduced, notinputtokenoverflow. Cannotprovehistoricalsixlivehadannotations becausepayloadsnotretained. No model/budget/productionchange or paidcall. Diagnosticfailuresleftvisiblependingfixauthorization.

L11: User "si" accepts the immediately preceding proposal that a new paid evaluation needs explicit authorization. Run the existing eight synthetic cases once under Luna with existing caps, no application/SQL/embedding calls, no automatic model retries, no human ratings. Previous runs remain immutable. Production migration commits96ee916/a8a673e/6dae1ce passed5674offline tests; pilot adapter still explicitly selected oldmodel and stale manifest labels. Correct those local pilot settings to central policy and verify offline before launch. This authorization supersedes the prior no-third-run restriction for this new run only, not arbitrary repeats.

L12: Offlinejob124 failed compilation because paused WebApi/VS locked output DLLs; no paid traffic. Recovered without stopping/resuming application: job125 BuildProjectReferences=false15PASS1liveSKIP. Independent mwroq1tl READYconditional preflight; existing caps and fresh pilot-20261122-03 confirmed. User separately reports paused isolated reconciliation error and says "alinealo". Read-only DTE confirmed Accepted/string reason with empty arrays; model guidance omitted null requirement. Added explicit conditional guidance to prompt/schema description, no validator/type changes; actual wire assertions REDjob1262FAIL6PASS, GREENjob12794PASS. Full offlinejob128 pending before paid run. No third paid run yet; previous artifacts preserved.

L13: Full offlinejob128 exit0:5674PASS49SKIP0FAIL. Guidance alignment verified offline; paused application unchanged and may still use old code. Authorized new paid eight-case Luna run launched as job129 with python evals/run_synthetic_search_pilot.py pilot-20261122-03, no automatic retry. Await completion before judging outcomes or marking T2 done.

L14: Job129 exit0, pilot-20261122-03 completed:8planned/8searchCompleted/0searchFailed,8judgeAttempts/0judgeFailed,8published, publicationFailure null,8humanUnrated. Judgeattempts each Rating0 (EvaluationRating.Good), advisory not human truth. No retry. This closes automated T2; broader human evaluation and final evidence estimate await human ratings. Fixtures use simulated vectors, not real embedding-quality evidence. Output comparison.jsonl preserved alongside previous two runs; application/pausedVS unchanged.
