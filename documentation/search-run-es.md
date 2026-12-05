# Search judge: resultado parcial
[README](../README-es.md) · [English](search-run.md)

La ejecución `reviewer-docs-20261126` utilizó `Evaluations/search_facts_evaluation_scenarios.csv` y el único timeline autorizado con datos de la base web de prueba. Terminó con **código 2** tras aproximadamente 2 minutos y 23 segundos: `Input/output or execution failed; inspect any reserved reports. No exception details are logged.`

## Archivos generados

- [Human JSONL](../Evaluations/reviewer-docs-20261126/search/human.jsonl): **13** respuestas; ninguna valorada todavía por una persona.
- [LLM JSONL](../Evaluations/reviewer-docs-20261126/search/llm.jsonl): **12** juicios, todos Good.
- [Comparación](../Evaluations/reviewer-docs-20261126/search/comparison.jsonl): **25** entradas, 12 pares completos y una respuesta solo Human.
- [Registro](../Evaluations/reviewer-docs-20261126/search/run.log.json): estados y procedencia.
- [CSV congelado](../Evaluations/reviewer-docs-20261126/search_facts_evaluation_scenarios.csv).

Fallaron las capturas 1, 6, 8, 12, 16, 17, 18, 19 y 21. La captura 22 terminó, pero no tiene fase de juicio registrada. No se afirma que el corpus completo haya terminado. **12 Good no significa 100 % de precisión:** faltan capturas, un juicio y valoraciones humanas.

Una captura es una respuesta obtenida del agente evaluado; un juicio es la valoración de una respuesta capturada. Si falta una captura o un juicio, hay un hueco en el registro, no una calificación automática de calidad.

## Ver sin gastar en API

```sh
dotnet run --project dotnet/src/ProjectTimeline.EvaluationWeb --no-launch-profile -- --root Evaluations/reviewer-docs-20261126
```

Abrí http://127.0.0.1:7733, entrá en `search` y abrí `comparison.jsonl`. Copiá los archivos antes de anotar si querés preservar evidencia original.

## Límite del diagnóstico

La consola oculta detalles de excepciones. Inspeccionar [SearchManagedRunner](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/SearchManagedRunner.cs) y [SearchJudgeConsole](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/SearchJudgeConsole.cs) permite conocer las fases, no la causa subyacente. Las capturas fallidas/iniciadas no se repiten silenciosamente con el mismo identificador; usar otro puede repetir gasto. No se hicieron reintentos ciegos ni reparaciones de archivos. Completar la evaluación requiere diagnosticar el fallo de ejecución; se conservan los resultados parciales.
