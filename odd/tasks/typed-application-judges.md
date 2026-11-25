# Typed Application Judges and Teaching Readability
Objective: consolidate application judges in a dedicated project and review teaching readability.
Branch: refactor/typed-application-judges; delivery: ask-on-risk; checks: dotnet test with SkipClientBuild=true, offline only.

## Specs
S1: "Quiero que los jueces esten en un mismo proyecto." "Con carpetas separadas para cada uno." Decision: "Proyecto exclusivo de jueces".
S2: "Muy importante: no quiero que las peticiones y retornos del agente se traten con json." "Quiero clases tipadas y quiero que use los metodos genericos <T> del framework agentico de LocalAgent etc..." "si cambian los requisitos cambiará la clase."
S3: "reune todos menos los que son del framework, la api si RunAsync<T> es el que debes hacer pero ahi serializa la clase a json si quieres antes de mandarla (debes trabajar con clases)"
S6: "Clases cerradas por cada caso de uso (recomendado)" — selected over free-text evidence. Accepted consequence: unknown structures are rejected; new use cases require changing typed classes, not recursive JSON-value DTOs.
S4: "Además haz una limpia de los proyectos que ya no son necesarios" "Enumeramelos y dime porque y los trabajamos juntos"
S5: "El codigo debe ser legible para un humano de forma sencilla." "Necesito que esto lo repases en todos los proyectos" "Todos los proyectos están orientados a enseñar a otros compañeros asi adapta el formato de codigo y los comentarios"

## Tasks
T1 | S1-S3 | worker (context backstop), independent verifier | done | 4dc5d63; independent review found named-argument regression, corrected with 4/4 boundary tests GREEN; 5624 suite pass/1 skip before narrow fix.
T2 | S1-S3 | worker (context backstop) | done | 2e0ffac; dedicated typed GuidedPair, worker251 focused/5627suite pass1skip, independent247+2probes pass.
T3 | S1-S3 | worker (context backstop) | pending | Implemented;500 focused pass; independent no migration defect; full-suite I/O failures unresolved, commit pending.
T4 | S1-S3,S6 | worker (context backstop) | pending | Engines implemented;116 focused and selected wire differential pass; static review favorable, independent execution unavailable. Suite File.Move failure unresolved; commit pending.
T5 | S4 | explorer read-only | done (proposal only) | Inventory: 16 csproj, 15 solution members. Candidates enumerated to user; no removal authorized.
T6 | S5 | worker (context backstop) | done (representative review) | Build clean; 118 focused .NET tests, 183 frontend tests, Python AST equivalent, 12/12 Roslyn token comparisons matched. Standalone readability slice 679722b (15 files, 269 authored lines); judge-specific formatting remains with pending T3/T4.
T7 | S1-S6 | independent verifier | blocked | Once-only instrumented Windows run on exact uncommitted candidate: 6 passed, 6 successful moves, no failing HRESULT or attributes captured. Await diagnostic evidence from a failing suite run; no automatic retry.

## Log
L1 Original request:
Aqui van tres tareas

# Para los 3 jueces
- Quiero que los jueces esten en un mismo proyecto.
- Con carpetas separadas para cada uno.
- Muy importante: no quiero que las peticiones y retornos del agente se traten con json.
- Quiero clases tipadas y quiero que use los metodos genericos <T> del framework agentico de LocalAgent etc...
si cambian los requisitos cambiará la clase.

#Limpieza proyectos 
- Además haz una limpia de los proyectos que ya no son necesarios
- Enumeramelos y dime porque y los trabajamos juntos

#Formato de codigo en todos los proyectos
- El codigo debe ser legible para un humano de forma sencilla. 
- Necesito que esto lo repases en todos los proyectos
- Todos los proyectos están orientados a enseñar a otros compañeros asi adapta el formato de codigo y 
los comentarios

L2 User clarification: "reune todos menos los que son del framework, la api si RunAsync<T> es el que debes hacer pero ahi serializa la clase a json si quieres antes de mandarla (debes trabajar con clases)"
L3 User chose "Proyecto exclusivo de jueces" over folders inside BusinessLogic.
L4 Exploration identified five application judges: guided pair, reconciliation, isolated reconciliation, comparison and search response. Framework JudgeAgent is excluded. New dependency direction requires neutral framework extraction or inversion; CustomOpenAIClient currently depends on domain helpers. Preserve validation, admission, budgets, telemetry and tool ownership. Risk items 2 and 3; independent verification required.
L5 Baseline job-1 exited 1 before tests: frontend build replaced index-Cx2Atm2h.js after static asset evaluation. Three tracked wwwroot files changed and the previously untracked generated asset disappeared. No restore/delete attempted. Job-2 runs same focused tests with existing SkipClientBuild=true switch; outcome pending.
L14 T4 casing/null correction:3RED then116GREEN; selected baseline comparison/search fixtures byte/semantic identical. Latest suite5629pass1skip1fail SearchComparisonIntegrationTests private-provider-error File.Move UnauthorizedAccess at EvaluationFileStore114. Repeated publication failure class remains unresolved; no further blind suite retries. Independent verifier static favorable, setup execution unavailable/exhausted. T6 proceeds independently; no T3/T4 completion claim.
L13 T4 engines and closed comparison/search DTOs implemented. Focused114pass includes actual UTF8 limit regression after serializer correction. Last suite5620pass1skip2fail: UTF8 regression corrected/focused pass; web403 isolated1pass cause unknown. No suite rerun yet. Independent verifier setup failed Python escaping then Windows argv length; setup limit exhausted, static review continues, do not claim independent tests passed.
L12 User selected "Clases cerradas por cada caso de uso (recomendado)" after being informed existing comparison accepts arbitrary JSON context/response. Explicitly accepted typing search/extraction/validation and rejecting unsupported structures. T4 must preserve known case evidence, not arbitrary JSON compatibility; no recursive generic-value workaround.
L11 T3 implemented typed reconciliation/regeneration and adapters;500 focused passed. Suite1:5627pass1skip1fail SearchComparisonInputTests null UnauthorizedAccess File.Move; isolated11pass. Suite2:5637pass1skip1fail SearchComparisonIntegrationTests generic I/O diagnostic; independent isolated1pass. Cause unresolved; independent exact3prompts/3schemas preserved and no migration blocker. Do not mark T3 complete; no blind suite retries. T4 independent engine migration proceeds; final verification must reconcile pending I/O evidence.
L10 T2 commit 2e0ffac (311 authored lines; cumulative707 since feature base). Independent verification found no defects, prompt/schema exact match,247 focused and2 candidate/baseline probes passed. Scratch preparation initially failed path separator/compile then corrected; not RED. Offline suite5627pass1symlinkskip from worker. T3 starts.
L9 T1 commit 4dc5d63 (396 authored lines, slice boundary). Independent verifier: 10 safeguard tests and event probes PASS; named constructor argument baseline exit0/candidate CS1739 corrected by restoring _provider, pinned regression and parent 4/4 GREEN. Earlier verifier NETSDK1004/NETSDK1060 environment failures are not passes. Risk items 2/3 independently checked. Feature base is 5a326d69e3e24022f66fd80b773f00e74c04d0de; origin/main contains unrelated historical differences, not this feature's authored count. T2 starts; physical contract placement remains teaching cleanup.
L8 Cleanup inventory: retain DocumentConversion, AgentFramework, BusinessLogic, DataAccessLogic, Database, Evaluation, FactsEvaluator, FactsInitializer, SearchFactsEvaluator, SearchFactsJudge CLI, UI.WebApi and Tests. EvaluationAgents is a conditional removal candidate AFTER judge migration; FactsEvaluator/SearchFactsJudge/tests still reference it. EvaluationWeb versus EvaluationLabeler overlap is unproven; retain both pending workflow decision. Historical evals/search-agent-prompt-iteration-20261102T231101Z-f1468fb6/replay-20261102T231930Z-75d2ae90/judge-harness/UnlabeledJudge.csproj is an owner decision for reproducibility, not safe automatic cleanup. Root Python project and React/Vite frontend remain teaching scope. No deletion performed.
L7 Job-2 baseline passed 337/337. Worker extracted neutral contracts and runtime with host policy; focused 118 passed, offline suite 5624 passed and 1 skipped (Windows symlink privilege). Contracts temporarily linked from original paths; no project removal. Independent verifier active: isolated check failed NETSDK1004 before tests, directed to existing workspace assets. Potential public constructor named-argument compatibility issue under review. No task marked complete.
L6 Preserve all pre-existing dirty/untracked files. No paid model calls, database changes, project deletion, publishing or broad restores. Forecast exceeds 400 authored changed lines; local coherent slices T1-T4 and T6, publication decision deferred.
