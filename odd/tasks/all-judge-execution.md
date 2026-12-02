# All-suite judge execution
Run all seven existing scenario suites under one fresh identity; keep Human labels manual.
Run ID: all-judges-20261130-134624. Preserve all previous outputs; no automatic retries.

## Specs
S1: "queria ejecutar todos, haz un nuevo paso ejecutando todos"
S2: User selected "El mismo alcance de la ejecución anterior de search" with read-only web database access.

## Tasks
T1 | S1 | parent | partial: six suites attempted; validation and regeneration technical gaps | no code commit
T2 | S1-S2 | parent | partial: host search attempted50,34pairs,16failed; no retries | no source change
T3 | S1 | parent | done:124unratedHuman+124LLM across7suites; identical pairedInput/Response | local artifacts

## Log
L5: User directed "pero a ver, ejecuta el proyecto de jueces no la web". No configCLI changes made (worker admission rejected overlapping generated build surfaces). Parent job35 compiled temporary.NET launcher which program-loads appsettingsconnection in memory, setschildprocessenv and invokes dotnetrun JudgeTestRunner --no-build search withlaunchSettings key. No web/Docker start or credentialprinting/persistence. Search ran5min exit2:34pairs,16capturefailures. Metadata14BudgetExceeded (1,6,7,8,11,16,17,18,19,21,25,26,30,34),2genericCaptureFailed(14,41). Parent verified7suite counts30/49/34/3/3/2/3=124pairs,Humanallunrated,Input/Responseidentical and248comparisonrows. Verification NoModel6/15; technicalfailures1/202;regenerationfailed2. Newpaidretries requireownerdecision; noautomaticreruns. Logfire continues independently.
L4: Job27 timedout before container;job32 emptybindcreate timeout;user authorizedsecondrestart job33passed. Job34 boundedcreate succeeded, searchpreflight exited2 beforecalls: missing ConnectionStrings__ProjectTimeline. User selected "En appsettings.json de la web" after proposal to program-load connection from appsettings and key from launchSettings without printing/persisting credentials. Add explicit connection-config-file input rather than implicit filesystem discovery; preserve environment precedence and sanitize errors. Existing sixsuite results unchanged.
L1: "queria ejecutar todos, haz un nuevo paso ejecutando todos"
L2: Job26 completed six suite invocations: extraction0,validation2,reconciliation0,isolated-reconciliation0,regeneration2,guided-pair0. Validation InvalidResponse/InvalidEvidence for1,202; regeneration TargetFailure2. No paid retries. Independently parsed artifacts: extraction30pairs,verification49pairs,reconciliation3,isolated3,regeneration2,guided3; all Human unrated and eachLLM Input/Response identical to its Human entry. Verification corpus also contains NoModel cases; exact counts pending final metadata inspection.
L3: Search scope recovered from diagnostic historical run metadata after explicit user authorization. Job27 uses same run ID and program-only read-only mounted launchSettings configuration, no agent secret inspection.
