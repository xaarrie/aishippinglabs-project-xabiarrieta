# Valoraciones Human y del modelo guardadas

[English](evaluation-evidence.md) · [Todas las ejecuciones](judge-runs-es.md) · [Búsqueda](search-run-es.md)

Estas son las etiquetas guardadas en el [paquete JsonFiles solicitado](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/), no una nueva ejecución. `Human` es el nombre del rol; los archivos no establecen autoría, independencia ni revisión ciega. La fila Human contiene la respuesta capturada y su valoración guardada; la fila LLM contiene la valoración del juez. Ninguna es una verdad de referencia.

## Acuerdo entre parejas guardadas

Se emparejan los archivos canónicos `human.jsonl` y `llm.jsonl` por `Number`; solo cuentan parejas con ambos `Rating` originales Good o Bad. Las columnas de la matriz indican Human/LLM, en orden GG, GB, BG, BB. `Correction` es una anotación separada, no sustituye la valoración original. Todas las correcciones LLM de esta instantánea son null. El acuerdo es el número de coincidencias / parejas elegibles; kappa de Cohen no está definido cuando el acuerdo esperado es 1.

Leé cada celda de la matriz como **Human primero / LLM después**: GG significa ambos Good; GB, Human Good y LLM Bad; BG, Human Bad y LLM Good; BB, ambos Bad. Por ejemplo, una pareja ilustrativa Human Good / LLM Bad suma uno a GB, no al acuerdo. No es un resultado del paquete.

Un **registro sin valoración** existe, pero no tiene calificación Good/Bad; un **registro ausente** no existe para ese rol y escenario. Ninguno forma una pareja valorada elegible ni equivale implícitamente a Bad.

| Suite | Escenarios | Registros Human / LLM | Parejas valoradas | GG / GB / BG / BB | Acuerdo | Kappa |
|---|---:|---:|---:|---|---:|---:|
| extraction | 30 | 30 / 30 | 30 | 26 / 0 / 0 / 4 | 30/30 (100 %) | 1 |
| verification | 53 | 51 / 51 | 37 | 37 / 0 / 0 / 0 | 37/37 (100 %) | no definido |
| search | 50 | 47 / 47 | 47 | 42 / 0 / 1 / 4 | 46/47 (97,9 %) | 0,8773 |
| guided-pair | 3 | 3 / 3 | 3 | 2 / 1 / 0 / 0 | 2/3 (66,7 %) | 0 |
| isolated-reconciliation | 3 | 3 / 3 | 3 | 3 / 0 / 0 / 0 | 3/3 (100 %) | no definido |
| reconciliation | 3 | 3 / 3 | 3 | 2 / 1 / 0 / 0 | 2/3 (66,7 %) | 0 |
| regeneration | 3 | 2 / 2 | 2 | 1 / 0 / 0 / 1 | 2/2 (100 %) | 1 |

**Kappa ilustrativo:** imaginá 10 parejas valoradas en las que cada rol asigna cinco Good y cinco Bad y coinciden en ocho parejas. El acuerdo observado es 0,8; el esperado a partir de esos marginales es 0,5, por lo que kappa es 0,6. Kappa describe el acuerdo por encima del esperado según las distribuciones de etiquetas, no su corrección. Si el acuerdo esperado es 1, el denominador es cero y kappa no está definido. Estas cifras de ejemplo no son resultados del paquete.

Verification tiene 14 registros Human sin valoración y dos escenarios sin registros de rol; sus fases lógicas indican `NoModel`, que no significa automáticamente fallo. Search tiene dos capturas objetivo fallidas y un escenario sin fase objetivo; regeneration tiene una captura fallida. No se encontraron duplicados Number/rol en ninguno de los tres JSONL de cada suite. Una captura o etiqueta ausente no equivale a Bad. Las muestras pequeñas y seleccionadas dan acuerdos descriptivos, no precisión ni estimaciones poblacionales.

La comparación es una proyección derivada; para las etiquetas se usan los archivos canónicos actuales de cada rol. Las fases del diario documentan resultados operativos y pueden contener copias anteriores; no sustituyen las etiquetas Human editadas por el usuario. El `run.log.json` físico es solo el manifiesto: el diario encadenado por hashes `.run-state` contiene secciones lógicas posteriores. Fuentes: [reproducción del diario](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.Journal.cs), [inspección](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.ScenarioInspection.cs) y [lectura y recuperación](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.cs). `ReadAsync` y `OpenAsync` pueden recuperar o regenerar; no los uses para inspeccionar estos originales.

## Reproducir sin modelos

Desde la raíz del repositorio, este código Python 3 de solo lectura imprime recuentos agregados y comprueba duplicados en los archivos de rol. Los denominadores y huecos operativos requieren además los CSV congelados y el diario; consultá [todas las ejecuciones](judge-runs-es.md). Kappa usa `(po - pe)/(1 - pe)`, con `po` acuerdo observado y `pe` acuerdo esperado según los marginales.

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

## Evidencia histórica

El [informe anterior](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/findings-es.md) corresponde a otro paquete y describía una instantánea sin calificar. La extracción histórica tenía un hueco técnico; verificación tenía seis huecos técnicos y dos casos NoModel. No son resultados del paquete solicitado. El acuerdo no prueba que una etiqueta sea correcta; los agregados no establecen las condiciones de revisión ni los motivos de desacuerdo.
