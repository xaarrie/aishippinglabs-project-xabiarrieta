# Human and LLM evaluation evidence

[Español](evaluation-evidence-es.md) · [Rubric and estimate](../eval.md) · [Testing](agent-testing.md)

The owner confirmed in conversation that they personally reviewed and rated the Human entries in the historical extraction and verification files. This is owner-declared authorship, not independently authenticated identity or proof of blind review. No model runs or artifact edits were made for this documentation. The earlier [findings report](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/findings.md) described an unrated historical snapshot; the current JSONL files contain ratings.

## Captured-pair agreement

Sources: [extraction.jsonl](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/extraction.jsonl) and [verification.jsonl](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/verification.jsonl). Pair by Number and compare the original Human and LLM `Rating`, not `Correction`. Each captured pair has both ratings. Rows below are Human/LLM; missing matrix cells are zero.

| Suite | Captured / scenarios | Good/Good | Bad/Bad | Good/Bad | Agreement | Cohen's kappa |
|---|---:|---:|---:|---:|---:|---:|
| Extraction | 29 / 30 | 23 | 4 | 2 | 27/29 (93.1%) | 0.7603305785 |
| Verification | 45 / 53 | 27 | 18 | 0 | 45/45 (100%) | 1 |

Extraction disagreements are Numbers **6 and 15** (Human Good, LLM Bad). Both LLM records have Correction Good; these two corrections are excluded from agreement. The Human explanations for those two disagreements are empty, so the reasons for the differing judgments are not established here. The original report lists one technical extraction gap and, for verification, six technical gaps and two NoModel cases; NoModel is not automatically a failure and need not imply a paid call. These incomplete, selected captures cannot establish population accuracy. Judge and target share a model; the review was not established as blind, and the Human ratings do not establish independent manually authored ground truth (IMP-07).

Agreement answers how often the two recorded ratings match on the captured pairs. Kappa also accounts for agreement expected from the distribution of their ratings; neither measure shows that both ratings are correct or covers cases without a pair.

## Reproduce without a model call

From the repository root, the following reads only the two existing JSONL files and prints aggregate counts and disagreement Numbers, not scenario content. It requires Python 3. Kappa uses observed agreement `po` and chance agreement `pe` from both rating marginals: `(po - pe) / (1 - pe)`.

```sh
python - <<'PY'
import collections, json
from pathlib import Path
root = Path('Evaluations/JsonFiles/agent-judgments-20261114T111753Z')
for suite in ('extraction', 'verification'):
    groups = collections.defaultdict(dict)
    for line in (root / (suite + '.jsonl')).read_text(encoding='utf-8').splitlines():
        if line.strip():
            row = json.loads(line)
            assert row['JudgeType'] not in groups[row['Number']]
            groups[row['Number']][row['JudgeType']] = row
    pairs = [(n, g['Human']['Rating'], g['LLM']['Rating'])
             for n, g in groups.items() if 'Human' in g and 'LLM' in g
             and g['Human']['Rating'] in ('Good', 'Bad') and g['LLM']['Rating'] in ('Good', 'Bad')]
    matrix = collections.Counter((h, l) for _, h, l in pairs)
    total = len(pairs)
    agree = sum(h == l for _, h, l in pairs)
    po = agree / total
    pe = sum(sum(h == c for _, h, l in pairs) * sum(l == c for _, h, l in pairs)
             for c in ('Good', 'Bad')) / total**2
    print(suite, 'pairs', total, 'matrix', dict(matrix), 'agree', agree,
          'percent', 100 * po, 'kappa', (po - pe) / (1 - pe),
          'disagreements', [n for n, h, l in pairs if h != l])
PY
```

## IMP-08 status

The saved ratings, coverage and qualified metrics are documented here, but **IMP-08 remains open**: the disagreement reasons have not been explained by the Human reviewer and publication of this documentation has not been established. The incomplete scenario coverage and unverified blind-review conditions must accompany any later claim. A reviewer decides any rubric award; no score is awarded by this page.
