# .NET readability
Delivery: ask-on-risk; forecast exceeds 400 changed lines. Reviewable slices per project.
Preserve existing unrelated changes and exclude generated artifacts and backups.

## Specs
- S1: "Quiero que vayas proyecto por proyecto y linea por linea de codigo y apliques las mejores practicas de legibilidad con espacios y saltos de linea"
- S2: "y las mejores estructuras de codigo para legibilidad. No cambies funciones ni parametros ni logica de codigo."
- S3: "El codigo debe ser legible para un humano de forma sencilla."
- S4: "Todos los proyectos están orientados a enseñar a otros compañeros asi adapta el formato de codigo y comenta como si fueras un profesor"
- S5: "Proyectos .NET"; "Inglés"
- S6: "eh, he mirado y nos has documentado ni las clases ni las llamadas a funciones"
- S7: "y documenta tambien lsa propiedades de las clases y las constantes y asegurate que los comentarios de clases y funciones tienen el formato /// de .net"

## Tasks
- [x] T1 S1-S7: Review DocumentConversion, worker for XML documentation, commit `e7767fd` (348 changed lines).
- [x] T2 S1-S7: Review AgentFramework, worker (context backstop), commit `ef294a4` (340 changed lines).
- [x] T3 S1-S7: Review BusinessLogic, workers by disjoint source batches, commits `1afa8d7`, `7a0e9cc`, `e5fe2bf`, `23ca962`, `7480e92`, `5aee7ec`.
- [x] T4 S1-S7: Review DataAccessLogic and Database with disjoint workers, commits `2f3482d`, `cd43697`, `b622225`; generated migration files excluded.
- [x] T5 S1-S7: Review Evaluation, EvaluationAgents, EvaluationLabeler and EvaluationWeb, commits `5960656`, `3c09357`, `5b7bfc5`, `b089168`.
- [x] T6 S1-S7: Review FactsInitializer, JudgeTestRunner and Judges, commits `8ae0b99`, `2d516e6`, `75927a7`, `9fa4bdb`.
- [x] T7 S1-S7: Review UI.WebApi maintained server and ClientApp source; commits `72466a5`, `80d0b65`, with compatibility fix `9b3df1f`.
- [x] T8 S1-S7: Review all 165 tracked .NET test sources and verify the offline solution, commits `35fe1e4`, `db5da04`, `b02a68e`, `c5c9bad`.
- [x] T9 S1-S6: Review and verify the Python scenario generator and test module, commit `84fa1e5`. The pre-existing tracked artifact mismatch is outside this readability change.
- [x] T10 S1-S6: Review both maintained notebooks and the synthetic pilot launcher, commits `58720f8`, `2b215aa`. No live execution. S7 applies to C# only.

## Log
- L1: "- Quiero que vayas proyecto por proyecto y linea por linea de codigo y apliques las mejores practicas de legibilidad con espacios y saltos de linea
  y las mejores estructuras de codigo para legibilidad. No cambies funciones ni parametros ni logica de codigo.
- El codigo debe ser legible para un humano de forma sencilla.
- Todos los proyectos están orientados a enseñar a otros compañeros asi adapta el formato de codigo y comenta como si fueras un profesor
  enseñando a un grupo de alumnos"
- L2: "Proyectos .NET"; "Inglés".
- L3: "no seas vago, ponte tareas y revisa todo".
- L4: "eh, he mirado y nos has documentado ni las clases ni las llamadas a funciones".
- L5: "continua hasta finalizar todas las tareas".
- L6: "no me pares para pedir aprobacion, continua salvo que tengas dudas, que no deberias tener, si quieres haz commit por cada proyecto".
- L7: "continua con las tareas hasta el final, no pares para pedirme aprobación y ve haciendo commits segun considers".
- L8: "y documenta tambien lsa propiedades de las clases y las constantes y asegurate que los comentarios de clases y funciones tienen el formato /// de .net".
- L9: T1 prior snapshot: 55/55 focused tests and independent check of code preservation; verifier found one overstatement in the Word inline-escaping comment. S7 requires additional XML documentation before closing T1.
- L10: T1 XML pass: 55/55 focused tests (job-12); verifier confirmed coverage and token preservation (three equivalent brace pairs only). Corrected detector, ZIP, and Word-run descriptions; final scoped `git diff --check` passed. Local slice boundary: `e7767fd`. No behavioral change, so no RED test was applicable.
- L11: T2: 122/122 focused tests (job-13); independent verifier proved exact code-token preservation and XML coverage. Restored the policy summary’s obligation to preserve ambient state; final scoped `git diff --check` passed. Local slice boundary: `ef294a4`. No behavioral change, so no RED test was applicable.
- L12: T3 first batch: 25 files, exact token and directive match, documented declarations checked by independent verifier, 245/245 focused tests (job-14). Corrected five inaccurate descriptions without code changes. Scoped diff check passed. Local slice boundaries `1afa8d7` (1,220 changed lines, framework) and `7a0e9cc` (866, core services); greater than the advisory size because documentation is kept with the corresponding source batch. Remaining BusinessLogic files not yet covered.
- L13: T3 second batch: 29 agent files and 16 guided workflow files edited. Job-15: 2,094 passed, 2 live-model cases skipped. Worker token checks passed. A worker's XML audit stopped on a false default-parameter match; independent Roslyn verification verified code preservation and XML coverage. Resolved the verifier's three wording issues and the nested indentation issue; scoped diff check passed. Local slice boundaries `e5fe2bf` (agents) and `23ca962` (guided workflows).
- L14: T3 final batch: independently verified 24/24 syntax trees and XML coverage; 642/642 focused tests (job-16). Five comment-only clarifications applied after testing; scoped diff check passed. Local boundaries `7480e92` and `5aee7ec`. All 94 inventoried BusinessLogic C# sources covered; no source paths remain dirty under this project.
- L15: T4: 30 authored files reviewed (29 changed); verifier found exact token and directive equality including 33 SQL calls, 13 generated files unchanged, and checked 389 XML declarations. Corrected comment accuracy, final scoped diff check passed. Job-17: 320 passed, 1 PostgreSQL integration test skipped; no migration applied. Local boundaries `2f3482d`, `cd43697`, `b622225`.
- L16: T5: 33 changed files; independent verifier confirmed C# token equality and XML coverage, JS AST equivalence and Razor output preservation (only source offsets/checksums/internal scope IDs differed). Job-18: 304 .NET and 43 JS tests passed; one .NET case skipped. Git emitted EOL notices on three Labeler files. Local boundaries `5960656`, `3c09357`, `5b7bfc5`, `b089168`.
- L17: T6: independently verified 47 sources, 50,696 exact tokens, 523 XML declarations and 702 documented primary parameters. Job-19: 275 passed, three skipped (two PostgreSQL, one live model). Applied four comment corrections and one blank-line fix; final scoped diff check passed. Local boundaries `8ae0b99`, `2d516e6`, `75927a7`, `9fa4bdb`.
- L18: T7: verified 54 source files (14 C#, 40 frontend); fixed misleading comments and expanded two selectors. Job-20: 383 passed, 1 failed because an existing assertion required a one-line cleanup check in ArtifactStorage. Restored that layout without weakening the assertion. Job-21: 384 .NET and 188 client tests passed; no browser tests. Existing bundled wwwroot changes and untracked artifacts excluded. Local boundaries `9b3df1f`, `72466a5`, `80d0b65`.
- L19: T8: 165/165 tracked C# test sources reviewed in four groups; exact token matches reported by workers. Physical diagnostic source line numbers can move naturally with formatting; expressions, diagnostic formats, and opt-in gates are unchanged. Full offline .NET job-22: 5,698 passed, six failed because `SYNTHETIC_PILOT_ROOT` was absent, and two skipped. Job-23 stopped before testing because the checkout CSV did not match the pinned hash. Job-24 uses exact committed CSV bytes in an isolated temp root with the expected SHA-256 and paid modes disabled.
- L20: T9: three maintained scripts and eleven code cells reviewed. Independent worker checks matched non-docstring Python ASTs, all notebook code cell ASTs/tokens, and all metadata and outputs. Job-25: 11/12 Python tests; checkout CSV has CRLF while regenerated canonical CSV uses LF. Job-26 tests the changed Python source beside exact tracked fixtures in a temp root. Neither notebook was executed.
- L21: T8 independent Roslyn audit confirmed 727,734 exact tokens in 165/165 files, XML declaration coverage, unchanged test assertions, and unchanged opt-in gates. Two summaries corrected. Job-24 passed 5,704, skipped 2, failed 0. Live-model and PostgreSQL tests were excluded by filter, paid pilot disabled, client build disabled. Local boundaries `35fe1e4`, `db5da04`, `b02a68e`, `c5c9bad`.
- L22: T9 independent verification confirmed unchanged CLI help, unittest descriptions, and executable ASTs apart from new native introspection docstrings. The same Python test fails in isolated baseline `80d0b65` (11 passed / 1 failed); all three candidate-generated artifacts match baseline-generated bytes exactly. Checked-in artifacts still differ after CRLF normalization, so line endings alone do not explain the failure. Canonical files were not changed; generator and test documentation remain uncommitted. T10 independent checks confirmed executable syntax and notebook outputs/metadata were preserved; local boundaries `58720f8`, `2b215aa`.
- L23: "continua con la tarea qie te qieda".
- L24: T9 isolated runtime verification used identical fixtures generated by the baseline for both variants. All 12 tests passed on each variant. `--help`, `--check`, and `--output-dir` had identical stdout, stderr, and exit status; all three artifacts matched byte-for-byte. No tracked fixture or generator logic changed. The checkout's existing artifact mismatch remains. Local slice boundary `84fa1e5` on `readability/python-scenarios`.
