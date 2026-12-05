# Evidencia de evaluación humana y LLM

[English](evaluation-evidence.md) · [Pruebas](agent-testing-es.md)

La persona propietaria confirmó en conversación que revisó y calificó personalmente las entradas Human de extracción y verificación históricas. Es autoría declarada por la persona propietaria, no identidad autenticada de forma independiente ni prueba de revisión ciega. No se realizaron ejecuciones de modelos ni se editaron los artefactos para esta documentación. El [informe histórico traducido](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/findings-es.md) describía una instantánea sin calificar; los JSONL actuales contienen calificaciones.

## Acuerdo sobre parejas capturadas

Fuentes: [extraction.jsonl](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/extraction.jsonl) y [verification.jsonl](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/verification.jsonl). Se empareja por Number y se compara el `Rating` original de Human y LLM, no `Correction`. Cada pareja capturada tiene ambas calificaciones. Las columnas indican Human/LLM; las celdas ausentes valen cero.

| Suite | Capturas / escenarios | Good/Good | Bad/Bad | Good/Bad | Acuerdo | Kappa de Cohen |
|---|---:|---:|---:|---:|---:|---:|
| Extracción | 29 / 30 | 23 | 4 | 2 | 27/29 (93,1 %) | 0,7603305785 |
| Verificación | 45 / 53 | 27 | 18 | 0 | 45/45 (100 %) | 1 |

Los desacuerdos de extracción son los Number **6 y 15** (Human Good, LLM Bad). Ambos registros LLM tienen Correction Good; esas dos correcciones se excluyen del acuerdo. Las explicaciones Human de ambos desacuerdos están vacías, por lo que aquí no se establecen las razones de la diferencia. El informe original identifica un hueco técnico en extracción y, en verificación, seis huecos técnicos y dos casos NoModel; NoModel no equivale automáticamente a fallo ni implica necesariamente una llamada de pago. Estas capturas parciales y seleccionadas no establecen precisión poblacional. Juez y agente comparten modelo; no se ha demostrado que la revisión fuera ciega y las calificaciones Human no establecen una referencia manual independiente.

El acuerdo indica con qué frecuencia coinciden las dos calificaciones registradas en las parejas capturadas. Kappa también tiene en cuenta el acuerdo esperado según la distribución de esas calificaciones; ninguna de las dos medidas demuestra que ambas sean correctas ni cubre los casos sin pareja.

## Reproducir sin llamar al modelo

El siguiente comando de solo lectura requiere Python 3 y se ejecuta desde la raíz. Agrupa por Number y rol, cuenta pares con ambas calificaciones originales Good/Bad e imprime la matriz, acuerdo y números con desacuerdo sin contenido de escenarios. Kappa usa el acuerdo observado `po` y el acuerdo esperado `pe` calculado con los marginales de ambas calificaciones: `(po - pe) / (1 - pe)`.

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

## Limitaciones

La persona revisora Human no ha explicado los motivos de los desacuerdos. La cobertura incompleta y la ausencia de evidencia de revisión ciega deben acompañar cualquier afirmación posterior.
