# SDK typed contract ownership

Remove duplicated raw SDK metadata contracts in the shared request pipeline.
Preserve typed business/tool validation, authorization, scoped evidence and execution/input bounds. No live model rerun or model change.

## Specs
S1: "la clase que se le manda al sdk manda, y pasa tambien en la reconciliacion, lo acabo de probar"
S2: "porque las tools tambien recibiran una clase que es con la que interactuan, keep it simple"
S3: "si adelante"

## Tasks
T1 [done] S1-S2 — inline reproduce search and reconciliation SDK metadata rejection offline; commit 370f436.
T2 [done] S1-S3 — inline simplify shared typed SDK representation handling and retain resource bounds; commit 370f436.
T3 [done] S1-S3 — focused/suite/differential checks and independent verification; commit 370f436.

## Log
L1: "la clase que se le manda al sdk manda, y pasa tambien en la reconciliacion, lo acabo de probar"
L2: "porque las tools tambien recibiran una clase que es con la que interactuan, keep it simple"
L3: "si adelante"
L4: Prior job98 annotations:[] produced UnsupportedRequest afterfirstmockHTTP in search; historical live responsefields notcaptured. RawCompletion/RawToolCall duplicate SDK field schemas. AgentRequestTokenCounter.cs currently clean; preserve unrelateddirtyproductionwork. Risk: item 2 and item 3 (shared request guard and counting consumed by other agents). Modelgpt-luna/budgetincrease unresolved and excluded. No weakening businessschemas, scopes, invocationcaps, deadlines, boundedcopy or configuredinputbudget. No paidcalls.

L5: Job99 RED reproduced both actualSDK search and isolatedreconciliation withtypedmetadata:2FAIL(metadata),2PASS(controls), afterfirstmockHTTP. T1satisfied. T2 removesRawCompletion/RawToolCall fieldallowlists only; typedSDKserialization,copy/depth/cancellation/count bounds and business/toolvalidation remainunchanged.

L6: Job100 focused217cases:216PASS1FAIL obsoletefuture_reference rejection expectation; newsearch/reconciliationcasesPASSunchangedfromRED. Adjusted that case to require2calls/accounting and retainedunsupportedAudio rejection. Added twoopaqueSDKmetadatacountgrowthtests and acceptedfact presence inreconciliation evidence. Independent mwrll82g no productionblocker sourceS1-S3met pendingruntime; recommendedtestsadded. Priorpilot reasoning_content diagnostic nowassertspreexistingProviderException instead of demandingadmission; no productionguardweakened. Job101focused+full offline suitesrunning, all paid/PGgatesoff.

L7: Job101 exit0 focused227PASS1SKIP/full5646PASS49SKIP0FAIL (gatedlive/PG andWindowssymlinkprivilege). Independent mwrluo3b inspectedlogs+source and declaresS1-S3metoffline. No liveproof or historicalbaselineequivalence. NoCLIcommand/optionchange; intentionallysharedSDKmetadata semantics perS1-S2, otheragentbudget/responseguards covered by suite. Commit370f436 boundaryf23f568..370f436 fourfiles179+/42-; cleanproductioncounteronly3+/41-, no unrelateddirtycontentcommitted. Tests+docs accompany fix. Risk:item2,item3 independentlyreviewed. Priorjob99REDand100obsoleteexpectationfailurepreserved. Allthreefix tasksdone. Originalevaluationtaskstillblockeduntil separatelyauthorizedlive rerun andhumanratings; noautomaticthirdpaidrun.
