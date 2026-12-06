# Application-oriented database and latest judge evidence
Explain the database and latest evaluation package in English and Spanish. Branch: docs/database-latest-judge-guides.
Checks: source-backed schema/field coverage, read-only reproducible aggregate checks, bilingual fidelity and link validation. Delivery: ask-on-risk, local topic slices; no publishing.

## Specs
S1: "En los de bases de datos hay muchos campos y tablas pero no sabemos para que valen en el contexto de la aplicación. Es decir, como se relacionan con la misma. En database.md y la version española"
S2: "En la parte de base de datos quiero los campos en listado y una explicación de para que valen dentro de la aplicacion."
S3: "Lo mismo para las tablas quiero una descripcion detallada de para que se usa en la aplicacion Añadelo como tarea"
S4: "Otra tarea a añadir en cuanto a las evidencias rehazlas en castellano e ingles para todos los agentes Search-run.md y porque faltan para el resto de jueces y sus enlaces desde el readme.md principal"
S5: "Rehaz la evidencia de evaluacion evaluation-evidence.md humana con los resultados del ultimo paquete  y tambien en castelllano."
S6: "C:\Data\formacion\aishippinglabs-project-xabiarrieta\Evaluations\JsonFiles\all-judges-20261202-134033-7250c6"
S7: "continua"
Constraints: preserve existing user data and unrelated changes, including 14 modified JSONL files and previously rewritten timeline-facts guides. No paid calls, data recovery or mutation. Distinguish current saved ratings, journal state, captured output, technical failures and historical evidence. Do not invent human authorship, ground truth, deployment evidence or successful tests. Same-language reader links with explicit language switches allowed.

## Tasks
T1 | S1-S3 | worker | done | Rewrite database guide pair with each field listed and application usage | e9aec3f, 6f78249
T2 | S4-S6 | worker | done | Explain all seven judge suites and latest human evidence; update README links | e3ed0ce
T3 | S1-S7 | parent + verifier | done | Verify schema coverage, aggregates, preserved input hashes, language and links; local commits | verifier mxbn65yf-1e-bla3 approved; closure commit holds log

## Log
L1: User queued database field-list/application-purpose explanations, all-judge evidence and latest human evaluation guides, then authorized execution with "continua". Verbatim requirement fragments retained above.
L2: Source package has seven suites: extraction, verification, search, guided-pair, isolated-reconciliation, reconciliation, regeneration. A similarly named package outside JsonFiles is NOT the requested source. Physical run.log may lag journal replay; establish read-only state before metrics. Existing reports describe older packages. DB unit owns only database pair; evidence unit owns run/evaluation guides and README pair. Existing timeline-facts changes belong to prior verified task and remain unstaged. Expected change exceeds 400 lines; slices by guide topic. Prose has no meaningful semantic RED; reproducible numerical and structural checks still required. Risk: item 6, semantic explanations/metrics need independent verification.
L3: DB worker completed21 tables/198 persisted scalar instances, all field bullets in both languages; scoped diff check and54 links passed. Initial CRLF inventory parsing issue fixed in checker; no data mutation. Evidence worker covered7 suites, recomputed ratings and journal state,155 links passed. All1140 package files preserved with manifest digest623491d9b827f3700bcc83a526e5cf36516627c14ff28193511bd7b69eb56d74 (SHA256 over sorted Path relative POSIX path + space + file SHA256 + LF, UTF8).
L4: Independent verifier confirmed DB inventory,211 links, matrices/kappas and1077 contiguous hash-valid journal frames. Found Spanish reproduction link silently entering English; replaced with complete local identical runnable code plus Spanish explanation. Final check pending. Failed parent reply used unavailable query ID; recovered actual task ID from task list and delivered q1 reply successfully, no repository changes from failed call.
L5: Final independent verdict S1-S7 met. All7 rating tables and code blocks reproduced (EN/ES identical),1077 journal frames validated,21 tables/198 scalar instances matched,211 links valid. All1140 input files match original digest. Exploratory Role-key probe failed exit1; corrected actual JudgeType key check passed. Every final probe exit0; no runtime/live tests (documentation only). No remaining blockers. Semantic review sampled actual services and mappings.
L6: Local review slices: e9aec3f English dictionary305 changed lines; 6f78249 Spanish dictionary305; e3ed0ce evidence/readme270. No merge/push. Existing timeline-facts example rewrite remains uncommitted as prior task; dirty14 JSONL and unrelated files untouched. Risk item6 independently verified. Delivery shape ask-on-risk, slice boundaries above.
