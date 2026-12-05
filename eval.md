# Evaluation evidence and provisional rubric
[Español](eval-es.md) · [Home](README.md) · [Tests](documentation/agent-testing.md) · [Monitoring](documentation/monitoring.md)

This is an evidence-based **estimate, not the reviewers' award**. The rubric's eight base maxima sum to **18** (2+2+3+2+2+3+2+2); bonuses sum to **14** (evaluation 4, monitoring 3, practices 7), for a possible **32** if all checklist points are additive. An illustrative **conditional estimate is 13–17/32**: base **11–15/18** plus **2/14** candidate bonus points. This assumes the candidate awards in the tables, treats organization as 0–2 because the rubric explicitly specifies Python while the application is .NET, monitoring as 1–2, and reproducibility as 0–1. It assigns no points to unproven bonuses, not a prediction that they are impossible. If reviewers reject other candidates, the score can be lower; this is not a guaranteed range or final award. The exact rubric is in [the task specification](odd/tasks/peer-review-guide.md).

Read the score as a conditional interpretation of the rubric, not a test result. In the tables, a candidate is a possible award for a reviewer to decide; unproven means the available evidence does not establish that claim.

## Observed artifacts, not a fresh benchmark

[Historical fact-run findings](Evaluations/JsonFiles/agent-judgments-20261114T111753Z/findings.md) report extractor and verifier targets and judges using `gpt-4o-mini`:

| Suite | Scenarios | Captured Human/LLM pairs | Automatic Good / Bad | Uncaptured |
|---|---:|---:|---:|---:|
| Extraction | 30 | 29 | 23 / 6 | 1 technical gap |
| Verification | 53 | 45 | 27 / 18 | 6 technical gaps, 2 NoModel |

These are conditional counts on captured answers, not accuracy. The report described 74 Human entries as unrated at that time; the current files contain owner-declared Human ratings and [qualified agreement](documentation/evaluation-evidence.md); judge and target share a model and documented judge errors exist. The [results and source reports](Evaluations/JsonFiles/agent-judgments-20261114T111753Z/) preserve case-level provenance. Later Input enrichment reconstructed CSV context without rerunning models; see [lineage](dotnet/docs/evaluation-comparison.md). The historical commands are not the current CLI. The requested [search run](documentation/search-run.md) exited 2: 13 Human captures, 12 LLM Good judgments, nine failed captures through case 22. It is partial, not a successful benchmark.

Fact seeds are generated deterministically from sanitized project specifications, contradiction variants and synthetic edge cases, with exclusion ranges and hashes in the [coverage ledger](evals/fact_evaluation_coverage.md); generation alone does not prove a wholly hand-crafted ground truth or independent human labels. The synthetic search pilot (`evals/runs/synthetic-search-pilot/pilot-20261122-03/completed.json`, local-only) records 8 searches completed, 8 judge attempts, 8 unrated Human and 8 rated LLM; it is not human agreement or representative production quality. The fact-run findings and JSONL linked above are tracked repository artifacts. The synthetic pilot summary is currently **local and untracked**, so its link will not resolve in a fresh clone unless that artifact is explicitly added or provided separately; do not rely on it as clone-accessible evidence.

## Rubric assessment

| Criterion | Max | Provisional evidence / estimate and gap |
|---|---:|---|
| Problem | 2 | **2 candidate**: [README](README.md) explains fragmented knowledge and supported answers. |
| Knowledge base/retrieval | 2 | **1 demonstrated; 2 unproven**: PostgreSQL and retrieval exist; no established comparison proves the best approach is deployed. [Search](documentation/search-agent.md). |
| Agents and LLM | 3 | **3 candidate**: search and review expose multiple tools, subject to authorization; [framework](documentation/agent-framework.md). |
| Code organization | 2 | **Reviewer decision**: clear .NET structure, but rubric explicitly names a Python project; do not assert Python-specific 2. [Map](README.md). |
| Agent testing | 2 | **2 candidate**: unit and judge workflows documented in [tests](documentation/agent-testing.md); paid live suite not newly executed. |
| Evaluation | 3 | **2 candidate, 3 unproven**: automatic judgments against seeded expectations and run instructions exist; robust ground-truth independence and parameter-tuning evidence need reviewer scrutiny. |
| Monitoring | 2 | **1–2 conditional**: trace export and dashboard instructions exist, but actual delivery/access and README-level complete process not verified; [monitoring](documentation/monitoring.md). |
| Reproducibility | 2 | **At most 1 currently evidenced**: the [backup](installation/README.md) was created and restored successfully (11 entries, 134 facts); clean-machine startup, account handoff and external attachments remain unverified. [README status](README.md). |

### Bonus checklist

| Bonus | Max | Evidence / gap |
|---|---:|---|
| Hand-crafted ground truth | 2 | **Unproven**: deterministic authored/derived seeds include synthetic cases, but independent hand-label provenance for all claimed truth needs confirmation. |
| Manual evaluation | 2 | **Partial, award undecided**: owner-declared Human ratings and agreement are documented, but disagreement reasons and publication remain outstanding. [Evidence](documentation/evaluation-evidence.md). |
| User feedback | 1 | **1 candidate**: application feedback paths exist; verify deployed collection and documentation. [Monitoring](documentation/monitoring.md). |
| Automatically convert logs to ground truth and evaluate | 2 | **Unproven**: no end-to-end pipeline established. |
| Containerization for all dependencies | 1 | **1 candidate**: container builds and the Linux app/pgvector stack ran from a clean manifest export without a host SDK; external model services remain external. [Evidence](odd/evidence/linux-make-verification.md). |
| Compose starts entire system | 2 | **2 candidate**: `make up` builds and starts the app/database via Compose; fresh-volume login and demo reads passed, and down/up preserved IDs. This was a manifest subset, not a full checkout or clean physical host. [Evidence](odd/evidence/linux-make-verification.md). |
| Makefile | 1 | **1 candidate, reviewer decision**: [Makefile](Makefile) lifecycle, tests and judge refusal guard passed in [job-13](odd/evidence/linux-make-verification.md); paid judge execution was not tested. This candidate is not included in the conservative estimate above. |
| Dependency management/virtual environment | 1 | **1 candidate**: [uv project](pyproject.toml) and [lock](uv.lock); primary application is .NET. |
| CI/CD tests/evaluations/deployment | 2 | **Unproven**: no verified pipeline evidence. |

Priority gaps: complete clean-machine reproduction and restored-account handoff; document independent human ground truth and explain existing rating disagreements; verify deployed dashboard access and privacy; demonstrate retrieval comparison and tuning if claiming higher marks; diagnose the partial search run before further paid execution. The root README links these findings.

## Results available without an API key

The requested search run generated **13 Human answers and 12 LLM judgments**, but exited **2** and is incomplete. All 12 recorded judgments are Good; this is **not an accuracy estimate**. Human labels remain unset. Open the linked comparison file using the evaluation viewer; see [exact instructions](documentation/search-run.md).

Historical extraction: 23 Good / 6 Bad among 29 captured cases. Historical verification: 27 Good / 18 Bad among 45 captured cases. These are model judgments, not full-dataset accuracy. For the subsequent owner-declared Human ratings and agreement limitations, see [evidence](documentation/evaluation-evidence.md).

The installation backup was restored successfully on the existing host into a new database: **11 entries, 134 facts**. A fresh-machine application startup and restored-account handoff remain unverified. Attachments are external to the database archive.

## Self-evaluation and remaining limitations

Estimated rubric score: **13–17/32**, conditional on reviewer interpretation and demonstrated dashboard/reproducibility evidence; see the criterion-by-criterion [assessment](eval.md). Do not award unproven bonuses for human ground truth, completed manual evaluation, retrieval tuning, log-to-dataset automation or CI. Docker candidates are not included in this conservative estimate.

The guides provide source-linked contracts and a 21-table schema dictionary. They are not a formal proof of every application workflow restriction. The requested search evaluation remains partial because of a runtime failure with suppressed diagnostics. No retries were used to conceal that result. Screenshots/demo video and dashboard images are still to be supplied; Mermaid diagrams are embedded directly in Markdown, so draw.io is not required.

The rubric explicitly mentions a Python project. Reviewers should assess the .NET implementation transparently rather than assume that Python-specific credit applies. Hybrid retrieval is implemented, but implementation alone does not prove it is the best-performing approach.


### Search recovery follow-up

Diagnostic continuation `Evaluations/search-judge-diagnostic-20261126/reviewer-docs-20261126/search/` reached all 50 capture attempts: 36 completed captures have 36 completed LLM judgments (72 comparison rows), while 14 captures failed. Exit 2 reflects these gaps; the earlier fatal interruption did not recur. Original artifacts are preserved. First-chance exceptions are not per-case diagnoses and cannot explain historical failures retrospectively. IMP-01 remains open: the original fatal cause is unproven and this selected subset is not an accuracy estimate. Future failed captures now retain a closed-vocabulary provider reason without storing exception messages or replaying prior attempts.

## Improvement backlog

Agreed task list for incremental work. Check items only when supported by verified evidence; potential points are not added to the current score. Recording the backlog does not authorize implementing every item immediately.

### Priority 0 — Resolve partial execution

- [ ] **IMP-01 — Fix the search judge failure (in progress).** Reproduce it, add a regression, correct it without weakening guards and verify safe recovery. Preserve original results and do not expand the dataset. **Done when:** regression checks pass and execution status is documented without treating technical failures as Bad ratings. No direct bonus points.

### Priority 1 — Reproducibility and automation

Docker implementation: [Linux stack instructions](installation/containers.md), app/PostgreSQL-pgvector Compose services, readiness, persistent volumes, optional demo, Make targets and [locked dependencies](installation/dependencies.md) are implemented. [Linux runtime evidence](odd/evidence/linux-docker-runtime-20261129.md) records attachment persistence. Parent-reported [job-13](odd/evidence/linux-make-verification.md) passed from a 491-file manifest export and fresh volumes: Make build/start, login/demo, bounded logs, test and down/up persistence. The earlier fresh harness timeout remains recorded. No paid evaluation or historical database restore is automatic; the judge refusal guard passed but paid execution was not tested. Test: exit 0, 5,806 passed, 27 skipped, zero failed. This was not a full checkout or clean physical host. Recovery reset, comprehensive secret-content/layer audit and concurrent initialization remain unverified.

- [x] **IMP-02 — Containerize application and dependencies (+1).** Multi-stage React/ASP.NET Core build and PostgreSQL with pgvector. **Done when:** reproducible build and operation require no host SDK beyond container tooling. A committed manifest export built and ran using containerized SDKs; clean physical-host reproduction was not tested.
- [x] **IMP-03 — Complete Compose startup (+2).** Application/database, readiness checks, initialization and demonstration data. **Done when:** `docker compose up --build` supports login and sample queries on a clean setup; secrets remain outside Git, test access is documented and external attachments are addressed. Job-13 passed Make's Compose build/start using a fresh manifest export and volumes, synthetic private configuration, login and demo reads; two attachment paths passed separately. This was not a full checkout or clean physical host.
- [ ] **IMP-04 — Makefile (+1).** Provide `make up`, `make down`, `make test`, `make judge`, `make logs`. **Done when:** documented commands pass; paid calls are explicit and data is never implicitly deleted. Up, down, test, bounded logs and the refusal guard were observed; the opt-in paid judge execution was not run. The stricter all-commands-pass criterion remains open.
- [ ] **IMP-05 — Build and test CI (+2).** Build .NET/React and run offline tests on PRs; paid evaluations only through manual invocation with protected secrets. **Done when:** an actual pipeline passes without developer credentials or a developer database.
- [x] **IMP-06 — Reproducible dependencies and isolation (+1 subject to interpretation).** Pin SDK with `global.json`, NuGet/npm versions and locks, and document container isolation. **Done when:** locked restoration is reproducible and the reviewer can assess equivalence. NuGet is not a virtual environment; do not double-count the existing uv candidate point.

### Priority 2 — Human evaluation evidence

- [ ] **IMP-07 — Hand-crafted ground truth (+2).** Version questions, expected answers, sources, insufficient-evidence cases and authorship provenance. **Done when:** a person validates traceable expectations rather than treating model answers as truth.
- [ ] **IMP-08 — Complete manual evaluation (+2; partial).** Owner-declared Human ratings and qualified metrics are [documented](documentation/evaluation-evidence.md); the Human reasons for the two disagreements and publication remain outstanding. **Done when:** Human labels, coverage and qualified metrics are saved and published and errors/disagreements explained; viewer capability alone does not count.

### Priority 3 — Monitoring and continuous improvement

- [ ] **IMP-09 — Verifiable answer feedback (+1).** Link question, answer, execution, rating and comment. **Done when:** collection and retrieval are demonstrated, distinct from fact clarifications. Do not add the point again if already awarded.
- [ ] **IMP-10 — Convert logs into evaluation cases (+2).** Select, filter/anonymize and export runs into candidate cases for human review and later evaluation. **Done when:** a reproducible end-to-end log-to-versioned-dataset-to-results flow exists without automatically promoting agent responses to ground truth.

**Order/dependencies:** IMP-01 before further evaluations; IMP-02 before IMP-03; IMP-07 remains necessary for independent ground truth, not for the qualified captured-pair agreement documented in IMP-08; IMP-09 helps select cases for IMP-10. The rubric has at most 14 bonus points; this list does not imply 14 additional points beyond current candidates.
