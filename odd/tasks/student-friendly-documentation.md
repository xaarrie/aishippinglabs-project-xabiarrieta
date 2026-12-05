# Student-friendly documentation
Improve readability while preserving each document's language and technical meaning.
Branch: docs/student-friendly-documentation. Delivery: ask-on-risk, local slices by topic; no publishing. Checks: protected Markdown comparison and semantic review; no meaningful executable RED for prose.

## Specs
S1: "revisa toda la documentacion que esta en el readme.md en ingles y toda la que esta relacionada a partir de el en el repositorio."
S2: "También revisa todos los ficheros en castellano *-es.md y adaptala para que sea entendible por humanos como si fueramos estudiantes."
S3: "Tienes toda la fuente de codigo para revisar si tienes dudas."
S4: "la puedes completar o hacer mas especifica donde quieras, lo que quiero es que alguien que lea la documentacion entienda que esta hecho, como esta hecho y porque, con especial atencion a jueces, agentes y framework agentico"
S5: "sobre escribe con el estado actual del codigo, es lo que se va a presentar"
Current guides must replace obsolete behavioral descriptions with source-verified current behavior, rather than preserving contradictory historical passages under notes. Keep historical evaluation results identified as historical; do not imply fresh execution.
Clarification: explanatory additions are authorized when grounded in source. Distinguish observed mechanisms from undocumented historical design motives; do not invent rationale.
Preservation constraints from the activated gen-humanizer skill: retain headings, valid links, code, identifiers and historical evidence. S5 authorizes replacing stale descriptions, conditions, model names and limits in current guides when verified against source; do not preserve obsolete claims as current facts. Preserve existing user changes. Explain uncertainty rather than inventing facts. Historical reports remain unchanged.

## Tasks
T1 | S1-S5 | worker | done | Entry points, documentation/ and installation/ prose; inspect linked scope | 0d62e56
T2 | S1-S5 | worker | done | Current dotnet technical guides and component/test README prose | 8aa93a1
T3 | S1-S5 | parent + independent verifier | done | 555 links/anchors passed; all 17 Spanish files covered; source spot-checks passed | evidence in closing tracking commit

## Log
L1: revisa toda la documentacion que esta en el readme.md en ingles y toda la que esta relacionada a partir de el en el repositorio. También revisa todos los ficheros en castellano *-es.md y adaptala para que sea entendible por humanos como si fueramos estudiantes. Tienes toda la fuente de codigo para revisar si tienes dudas.
L2: Explorer identified approximately 69 editable documents; recursive scope remains to be validated. Historical files excluded: dotnet/docs/flujo-entrada-facts.md and JudgeTestRunner/Search/{Calibration,Capture}/README.md; odd evidence/tasks and measured reports remain unchanged. Existing evaluation JSONL modifications and untracked artifacts belong to user. Expected diff exceeds 400 lines; local slices by topic, publishing undecided. Context backstop routes bounded edits to workers.
L3: First worker made paragraph-only changes in four guides; normalized content comparison passed and scoped diff --check passed. T1 remains incomplete. Six other guides reviewed unchanged; remaining guides not fully reviewed.
L4: la puedes completar o hacer mas especifica donde quieras, lo que quiero es que alguien que lea la documentacion entienda que esta hecho, como esta hecho y porque, con especial atencion a jueces, agentes y framework agentico
L5: Prioritize substantive source-grounded teaching explanations of agents, judges and framework, not cosmetic-only edits. Preserve historical results, code, identifiers, links and existing headings.
L6: T1 reviewed 32 guides with protected-content checks; T2 reviewed 37 with source-backed notes and local destination checks (anchors not checked). Both worker checks passed; no live evaluations run.
L7: sobre escribe con el estado actual del codigo, es lo que se va a presentar
L8: Reopen T1 for current-source consistency and continue T2 replacing obsolete passages, superseding L5 preservation of stale behavioral descriptions. Historical measured evidence remains historical.
L9: Completed 69-guide review; 51 files changed, 260 additions and 259 deletions. Independent verifier mxa8z7gr-g-wwhe passed S1-S5. 555 local links/anchors passed, normalized fenced-content comparison passed with intentional source-verified corrections; excluded historical docs unchanged. Initial structural probe timed out at 30 seconds; replacement bounded link check succeeded. No runtime builds, live models or evaluations run (prose-only); deployed behavior and historical results not reverified.
L10: Local slices: 0d62e56 (32 bilingual guides, 148 changed lines); 8aa93a1 (19 technical guides, 371 changed lines). No push or PR. Existing unrelated JSONL changes preserved. Risk: item 6 (semantic documentation accuracy needs human/source review); independent verifier passed. Delivery strategy remains ask-on-risk; these two commits are slice boundaries, unrelated earlier branch history excluded from this task.
