# Saved human and model ratings

[Español](evaluation-evidence-es.md) · [All judge runs](judge-runs.md) · [Search run](search-run.md)

These are the saved labels in the requested [JsonFiles package](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/), not a new model run. `Human` is the role name; the files do not establish authorship, independence or blind review. The Human row contains a captured target response and its saved rating; the LLM row contains the judge's rating. Neither is ground truth.

## Agreement on saved pairs

Pair canonical `human.jsonl` and `llm.jsonl` by `Number`, retaining only pairs with both original `Rating` values Good or Bad. Matrix columns are Human/LLM, in order GG, GB, BG, BB. `Correction` is a separate annotation, never a substitute for the original rating. All LLM Corrections in this snapshot are null. Agreement is matching original ratings / eligible pairs; Cohen's kappa is undefined when expected agreement is 1.

Read each matrix cell as **Human first / LLM second**: GG means both Good; GB means Human Good and LLM Bad; BG means Human Bad and LLM Good; BB means both Bad. For example, an illustrative Human Good / LLM Bad pair contributes one to GB, not to agreement. This is not a result from the package.

An **unrated record** exists but has no Good/Bad rating; a **missing record** does not exist for that role and scenario. Neither forms an eligible rated pair, and neither is implicitly Bad.

| Suite | Scenarios | Human / LLM records | Rated pairs | GG / GB / BG / BB | Agreement | Kappa |
|---|---:|---:|---:|---|---:|---:|
| extraction | 30 | 30 / 30 | 30 | 26 / 0 / 0 / 4 | 30/30 (100%) | 1 |
| verification | 53 | 51 / 51 | 37 | 37 / 0 / 0 / 0 | 37/37 (100%) | undefined |
| search | 50 | 47 / 47 | 47 | 42 / 0 / 1 / 4 | 46/47 (97.9%) | 0.8773 |
| guided-pair | 3 | 3 / 3 | 3 | 2 / 1 / 0 / 0 | 2/3 (66.7%) | 0 |
| isolated-reconciliation | 3 | 3 / 3 | 3 | 3 / 0 / 0 / 0 | 3/3 (100%) | undefined |
| reconciliation | 3 | 3 / 3 | 3 | 2 / 1 / 0 / 0 | 2/3 (66.7%) | 0 |
| regeneration | 3 | 2 / 2 | 2 | 1 / 0 / 0 / 1 | 2/2 (100%) | 1 |

**Illustrative kappa:** imagine 10 rated pairs where both roles give five Good and five Bad, and agree on eight pairs. Observed agreement is 0.8; agreement expected from these marginals is 0.5, so kappa is 0.6. Kappa describes agreement beyond that expected from the label distributions, not correctness. If expected agreement is 1, its denominator is zero and kappa is undefined. These example numbers are not package results.

Verification has 14 Human records without a rating and two scenarios without role records; its logical target phases say `NoModel`, not automatically a failure. Search has two failed target captures and one scenario with no target phase; regeneration has one failed target. No duplicate Number/role rows were found in any of the three JSONL files per suite. Missing capture or label is not a Bad rating. Small and selected samples make these descriptive agreements, not accuracy or population estimates.

The comparison is a derived projection; use the current canonical role files for labels. Journal phase entries document operational outcomes and can contain earlier copies, not replacements for user-edited canonical Human labels. The physical `run.log.json` is only the manifest: the hash-chained `.run-state` journal carries later logical sections. Source: [journal replay](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.Journal.cs), [inspection](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.ScenarioInspection.cs), and [read/recovery behavior](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.cs). `ReadAsync` and `OpenAsync` can recover or regenerate; do not use them to inspect these originals.

## Reproduce the rating table without model calls

From the repository root, Python 3 reads only the role files, checks duplicates and prints aggregate counts. Corpus denominators and operational gaps require the frozen CSVs and journal separately; see [all runs](judge-runs.md).

```sh
python - <<'PY'
import json, collections
from pathlib import Path
p = Path('Evaluations/JsonFiles/all-judges-20261202-134033-7250c6')
for suite in ('extraction', 'verification', 'search', 'guided-pair',
              'isolated-reconciliation', 'reconciliation', 'regeneration'):
    roles = []
    for role in ('human', 'llm'):
        rows = [json.loads(x) for x in (p / suite / (role + '.jsonl')).read_text(encoding='utf-8-sig').splitlines() if x.strip()]
        assert len(rows) == len({x['Number'] for x in rows})
        roles.append({x['Number']: x for x in rows})
    h, l = roles
    pairs = [(h[n]['Rating'], l[n]['Rating']) for n in h.keys() & l.keys()
             if h[n]['Rating'] in ('Good', 'Bad') and l[n]['Rating'] in ('Good', 'Bad')]
    matrix = collections.Counter(pairs); n = len(pairs)
    agree = sum(a == b for a, b in pairs)
    pe = sum(sum(a == c for a, b in pairs) * sum(b == c for a, b in pairs)
             for c in ('Good', 'Bad')) / n**2 if n else 1
    kappa = (agree / n - pe) / (1 - pe) if n and pe != 1 else None
    print(suite, 'records', len(h), len(l), 'pairs', n,
          'GG GB BG BB', *(matrix[x] for x in (('Good','Good'), ('Good','Bad'), ('Bad','Good'), ('Bad','Bad'))),
          'agree', agree, 'kappa', kappa,
          'LLM corrections', sum(x['Correction'] is not None for x in l.values()))
PY
```

## Historical evidence

The earlier [findings](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/findings.md) concern a different package and described an unrated snapshot. Historical extraction had one technical gap; verification had six technical gaps and two NoModel cases. They are not results of the requested package. Agreement does not show whether either label is correct; conditions of review and explanations for disagreements are not established by these aggregates.
