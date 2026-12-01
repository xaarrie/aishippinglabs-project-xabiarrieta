# All-agent scenarios after storage isolation
Run all seven managed scenario suites once in a fresh root, capturing and judging the same answers; Human ratings remain manual.
Risk: item 2 (application-only credential loading and read-only search authorization). Preserve prior runs; no automatic paid retries, push or merge.

## Specs
S1: "vale quiero que pases todos los escenarios de todos los agentes"

## Tasks
T1 | S1 | parent + independent launcher review | done:145rows frozen, build187PASS, publichelpPASS, modelkeypresence and readonlyscope/config preflightPASS; independentstatic review satisfied with parent pause-on-nonzero policy | commit pending
T2 | S1 | parent | in_progress: invoke each suite once sequentially in fresh root; pause on any nonzero for diagnosis, never retry | commit pending
T3 | S1 | parent | pending: verify paired answers, manual ratings, failures and scenario cleanup; report paths and limits | commit pending

## Log
L1: User: "vale quiero que pases todos los escenarios de todos los agentes".
L2: New authorization covers a new all-agent run, not recovery or alteration of old roots. Reuse the previously authorized read-only search scope via existing launcher pattern; only application loads private config, never print/persist credentials. Seven current CSV counts verified using csv.DictReader: extraction30, validation53, search50, reconciliation3, isolated-reconciliation3, regeneration3, guided-pair3;145 total. Source contains no-model validation cases, so call totals may differ. Initial counting one-liner failed Python syntax before reading; corrected bounded script succeeded.
L4: Job187 exit0: build0warnings/errors,7CSV145rows frozen and hashed, exact buildDLL hashes recorded. Root Evaluations/all-agents-isolated-20261201-203511-f6b54c; testId all-agents. Configuration/modelkeypresence and read-only DB authorization passed,0modelcalls. Static reviewer mx55kzkk-5i-y25p found exit2 ambiguity: parent driver stops on EVERYnonzero and validates metadata before continuing; no automatic retries. Exclusive per-suite attempt markers, immutable freshroot selection and hashes protect historicalroots. Explicit capture-policy environment override retained; defaultDevelopment tracing as priorruns. Deferred human requests: review LocalCustomAgent.RunAsync<T> and then audit similarJSON/generic patterns, only after this execution.
L3: Read-only map mx55gnlm-5h-lig7 plus parent spot-check of existing SearchLauncher.cs. Adapt launcher to exact suite allowlist, per-suite exclusive attempt markers and metadata, shared fresh test identity, conditional search flags. Preserve environment precedence and sanitized console handling. No private config opened by agent; no paid calls yet. Source code validated in final isolation suite6112PASS/49skip.
