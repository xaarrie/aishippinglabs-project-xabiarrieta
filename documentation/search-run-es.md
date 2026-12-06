# Resultados de las pruebas del agente de búsqueda

[English](search-run.md) · [Las siete suites](judge-runs-es.md) · [Comparación de valoraciones](evaluation-evidence-es.md)

Una prueba de búsqueda plantea al agente una pregunta congelada, captura su respuesta y registra la valoración de un juez modelo. Después se pueden comparar las valoraciones guardadas Human y LLM. Esta guía separa el propósito de la prueba de lo que realmente guardó la [suite search solicitada bajo JsonFiles](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/).

## Ejemplo: una entrega prevista

Este ejemplo es ilustrativo: no es un escenario ni una salida guardada. Imaginá que la evidencia disponible dice «La entrega está prevista para el viernes» y que la pregunta es «¿Cuándo está prevista la entrega?».

1. **Respuesta sustentada:** «La entrega está prevista para el viernes», con una cita al hecho que la sustenta, conserva la incertidumbre de un plan. El juez valora la respuesta capturada en su escenario; este ejemplo no garantiza una calificación Good.
2. **Afirmación incorrecta:** «La entrega ocurrió el viernes» convierte un plan en un hecho realizado que la evidencia no establece. El juez solo puede valorar ese problema si se capturó una respuesta.
3. **Fallo antes de responder:** Si el agente evaluado falla antes de devolver una respuesta, no hay respuesta que valorar. Ese fallo operativo no es por sí mismo una etiqueta de calidad Good o Bad.

Una cita es evidencia para inspeccionar, no prueba de que la fuente sea verdadera. `Human` nombra el rol que contiene la respuesta capturada y su valoración guardada; no identifica quién puso la etiqueta. El juez LLM separado valora la respuesta capturada y registra su propia calificación. Los archivos no establecen autoría ni revisión ciega.

## Resultados realmente guardados

La suite tiene 50 [preguntas congeladas](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search_facts_evaluation_scenarios.csv), 47 respuestas capturadas y 47 registros del juez. **47/50 es cobertura de captura**, no una tasa de calidad: las capturas ausentes no tienen respuesta que valorar. Hay 47 parejas con ambas valoraciones originales Good/Bad; **46/47 es acuerdo** entre las valoraciones guardadas de esas parejas, no precisión ni prueba de que alguna sea correcta.

## Qué se guardó

- [Human](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/human.jsonl): respuestas y etiquetas Human guardadas, 42 Good y 5 Bad.
- [LLM](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/llm.jsonl): valoraciones del juez, 43 Good y 4 Bad. Correction es null en todos los registros.
- [Comparación](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/comparison.jsonl): vista derivada; los archivos canónicos de rol determinan las etiquetas guardadas.
- [Manifiesto](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/run.log.json) y [.run-state](../Evaluations/JsonFiles/all-judges-20261202-134033-7250c6/search/.run-state/): el segundo debe reproducirse para conocer el estado lógico de las fases. El log físico por sí solo está incompleto.

El diario lógico registra 47 fases objetivo completadas, dos fallidas (14 y 46) y ninguna fase objetivo para el 10. Las 47 capturas completadas tienen fase de juez completada. Una captura fallida o ausente no equivale a Bad. La [tabla de acuerdo](evaluation-evidence-es.md#acuerdo-entre-parejas-guardadas) explica emparejamiento, huecos y límites; el [resumen](judge-runs-es.md#huecos-e-inspección) explica la inspección de solo lectura. No uses `OpenAsync` ni `ReadAsync` sobre los originales: pueden recuperar o regenerar archivos.

## Ejecución anterior, no este resultado

La ejecución histórica [reviewer-docs-20261126](../Evaluations/reviewer-docs-20261126/search/) terminó con código 2 tras unos 2 minutos y 23 segundos; guardó 13 respuestas, 12 juicios y ninguna valoración Human. Fallaron nueve capturas objetivo indicadas y otra captura no tenía fase de juez. La consola ocultó los detalles de excepción. Es otro paquete: sus resultados parciales no describen esta ejecución ni establecen la causa del fallo. Reintentar con otro identificador puede generar costes; aquí no se implica ningún reintento ni reparación.
