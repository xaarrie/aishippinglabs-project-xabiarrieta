# Evaluation evidence and provisional rubric
[Español](evaluation-evidence-es.md) · [Home](../README.md) · [Tests](agent-testing.md) · [Monitoring](monitoring.md)

This is an evidence-based **estimate, not the reviewers' award**. The rubric's eight base maxima sum to **18** (2+2+3+2+2+3+2+2); bonuses sum to **14** (evaluation 4, monitoring 3, practices 7), for a possible **32** if all checklist points are additive. An illustrative **conditional estimate is 13–17/32**: base **11–15/18** plus **2/14** candidate bonus points. This assumes the candidate awards in the tables, treats organization as 0–2 because the rubric explicitly specifies Python while the application is .NET, monitoring as 1–2, and reproducibility as 0–1. It assigns no points to unproven bonuses, not a prediction that they are impossible. If reviewers reject other candidates, the score can be lower; this is not a guaranteed range or final award. The exact rubric is in [the task specification](../odd/tasks/peer-review-guide.md).

## Observed artifacts, not a fresh benchmark

[Historical fact-run findings](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/findings.md) report extractor and verifier targets and judges using `gpt-4o-mini`:

| Suite | Scenarios | Captured Human/LLM pairs | Automatic Good / Bad | Uncaptured |
|---|---:|---:|---:|---:|
| Extraction | 30 | 29 | 23 / 6 | 1 technical gap |
| Verification | 53 | 45 | 27 / 18 | 6 technical gaps, 2 NoModel |

These are conditional counts on captured answers, not accuracy. The 74 Human entries were unrated in that report, so no human agreement is established; judge and target share a model and documented judge errors exist. The [results and source reports](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/) preserve case-level provenance. Later Input enrichment reconstructed CSV context without rerunning models; see [lineage](../dotnet/docs/evaluation-comparison.md). The historical commands are not the current CLI. The requested [search run](search-run.md) exited 2: 13 Human captures, 12 LLM Good judgments, nine failed captures through case 22. It is partial, not a successful benchmark.

Fact seeds are generated deterministically from sanitized project specifications, contradiction variants and synthetic edge cases, with exclusion ranges and hashes in the [coverage ledger](../evals/fact_evaluation_coverage.md); generation alone does not prove a wholly hand-crafted ground truth or independent human labels. The synthetic search pilot (`evals/runs/synthetic-search-pilot/pilot-20261122-03/completed.json`, local-only) records 8 searches completed, 8 judge attempts, 8 unrated Human and 8 rated LLM; it is not human agreement or representative production quality. The fact-run findings and JSONL linked above are tracked repository artifacts. The synthetic pilot summary is currently **local and untracked**, so its link will not resolve in a fresh clone unless that artifact is explicitly added or provided separately; do not rely on it as clone-accessible evidence.

## Rubric assessment

| Criterion | Max | Provisional evidence / estimate and gap |
|---|---:|---|
| Problem | 2 | **2 candidate**: [README](../README.md) explains fragmented knowledge and supported answers. |
| Knowledge base/retrieval | 2 | **1 demonstrated; 2 unproven**: PostgreSQL and retrieval exist; no established comparison proves the best approach is deployed. [Search](search-agent.md). |
| Agents and LLM | 3 | **3 candidate**: search and review expose multiple tools, subject to authorization; [framework](agent-framework.md). |
| Code organization | 2 | **Reviewer decision**: clear .NET structure, but rubric explicitly names a Python project; do not assert Python-specific 2. [Map](../README.md). |
| Agent testing | 2 | **2 candidate**: unit and judge workflows documented in [tests](agent-testing.md); paid live suite not newly executed. |
| Evaluation | 3 | **2 candidate, 3 unproven**: automatic judgments against seeded expectations and run instructions exist; robust ground-truth independence and parameter-tuning evidence need reviewer scrutiny. |
| Monitoring | 2 | **1–2 conditional**: trace export and dashboard instructions exist, but actual delivery/access and README-level complete process not verified; [monitoring](monitoring.md). |
| Reproducibility | 2 | **At most 1 currently evidenced**: the [backup](../installation/README.md) was created and restored successfully (11 entries, 134 facts); clean-machine startup, account handoff and external attachments remain unverified. [README status](../README.md). |

### Bonus checklist

| Bonus | Max | Evidence / gap |
|---|---:|---|
| Hand-crafted ground truth | 2 | **Unproven**: deterministic authored/derived seeds include synthetic cases, but independent hand-label provenance for all claimed truth needs confirmation. |
| Manual evaluation | 2 | **Unproven**: historical Human ratings were empty; viewer capability alone is not completed evaluation. |
| User feedback | 1 | **1 candidate**: application feedback paths exist; verify deployed collection and documentation. [Monitoring](monitoring.md). |
| Automatically convert logs to ground truth and evaluate | 2 | **Unproven**: no end-to-end pipeline established. |
| Containerization for all dependencies | 1 | **Unproven**: all dependencies and configurations not verified. |
| Compose starts entire system | 2 | **Unproven**: full startup not verified. |
| Makefile | 1 | **Unproven**: no verified project Makefile evidence. |
| Dependency management/virtual environment | 1 | **1 candidate**: [uv project](../pyproject.toml) and [lock](../uv.lock); primary application is .NET. |
| CI/CD tests/evaluations/deployment | 2 | **Unproven**: no verified pipeline evidence. |

Priority gaps: complete clean-machine reproduction and restored-account handoff; document independent human ground truth and annotate existing captures; verify deployed dashboard access and privacy; demonstrate retrieval comparison and tuning if claiming higher marks; diagnose the partial search run before further paid execution. The root README links these findings.
