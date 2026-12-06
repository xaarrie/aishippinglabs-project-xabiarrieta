# Juez de búsqueda: ejecución guardada solicitada

[English](search-run.md) · [Las siete suites](judge-runs-es.md) · [Comparación de valoraciones](evaluation-evidence-es.md)

La [suite search solicitada bajo JsonFiles](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/) tiene 50 [preguntas congeladas](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search_facts_evaluation_scenarios.csv), 47 respuestas capturadas y 47 registros del juez. Hay 47 parejas valoradas: 46 coinciden en sus valoraciones originales Good/Bad. Es acuerdo entre parejas disponibles, no precisión.

## Qué se guardó

- [Human](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/human.jsonl): respuestas y etiquetas Human guardadas, 42 Good y 5 Bad.
- [LLM](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/llm.jsonl): valoraciones del juez, 43 Good y 4 Bad. Correction es null en todos los registros.
- [Comparación](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/comparison.jsonl): vista derivada; los archivos canónicos de rol determinan las etiquetas guardadas.
- [Manifiesto](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/run.log.json) y [.run-state](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/.run-state/): el segundo debe reproducirse para conocer el estado lógico de las fases. El log físico por sí solo está incompleto.

El diario lógico registra 47 fases objetivo completadas, dos fallidas (14 y 46) y ninguna fase objetivo para el 10. Las 47 capturas completadas tienen fase de juez completada. Una captura fallida o ausente no equivale a Bad. La [tabla de acuerdo](evaluation-evidence-es.md#acuerdo-entre-parejas-guardadas) explica emparejamiento, huecos y límites; el [resumen](judge-runs-es.md#huecos-e-inspección) explica la inspección de solo lectura. No uses `OpenAsync` ni `ReadAsync` sobre los originales: pueden recuperar o regenerar archivos.

## Ejecución anterior, no este resultado

La ejecución histórica [reviewer-docs-20261126](../Evaluations/reviewer-docs-20261126/search/) terminó con código 2 tras unos 2 minutos y 23 segundos; guardó 13 respuestas, 12 juicios y ninguna valoración Human. Fallaron nueve capturas objetivo indicadas y otra captura no tenía fase de juez. La consola ocultó los detalles de excepción. Es otro paquete: sus resultados parciales no describen esta ejecución ni establecen la causa del fallo. Reintentar con otro identificador puede generar costes; aquí no se implica ningún reintento ni reparación.
