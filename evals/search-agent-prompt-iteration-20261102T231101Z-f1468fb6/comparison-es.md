# S2 Calibración del prompt del agente SEARCH — repetición bloqueada

[English — informe histórico original](comparison.md)

**Traducción del informe histórico original.** Describe lo observado entonces; no es una nueva ejecución.

## Verificación observada

Comando de prueba autorizado exacto: 167 aprobadas, cero fallidas/omitidas. Compilación del evaluador: cero advertencias/errores. diff --check: salida 0. Comandos exactos y salida observada de pruebas/compilación: `commands-observed.json`.
La transcripción del trabajador muestra RED estructural con 15 fallos Assert.Contains/82 aprobaciones existentes, seguido de GREEN 97/97. Los bytes de producción actuales fuera de los dos contenidos de prompt coinciden con el hash enmascarado previo a la escritura del trabajador; la prueba nueva coincide con los bytes escritos por este. El estado Git coincide con el estado final del trabajador. El árbol de trabajo ambiental no se atribuye a S1.
La instantánea fija de la rúbrica, la fuente y cuatro copias compiladas coinciden con SHA256 `4d9d3788a647bdeed81004c7b10391e8c04c4235f9d098e9fb1eef95a77c0992`. No se proporcionó una instantánea histórica completa del código del juez; aquí no se editó el juez.
`SearchEntriesAgent.cs:37-74` contiene cambios generalizados de prompt; `:131`/`:164` conservan gpt-4o-mini. `SearchEntriesPromptContractTests.cs:13-40` comprueba el texto de instrucciones; `:43-96` ejercita las opciones inyectadas reales, aislamiento, evidencia y forma de citas. Esto demuestra contratos/conexiones, no comportamiento semántico del modelo.

## Preparación de Exact17 y línea base OLD corregida

El dataset original tiene 50 filas y 17 etiquetas actuales. Se validaron las 17 identidades/preguntas. El CSV derivado de 17 conserva espacios exactos y campos originales ordenados, añadiendo cinco columnas de linaje de origen comprobadas contra colisiones. La ida y vuelta estricta del CSV en Python tuvo éxito; no se ejecutó el parser de comprobación previa de producción .NET. `provenance.json` registra correspondencias/hashes/correcciones.
Solo OLD 1/3/17 cambian de Good a Bad, con categoría de respuesta incorrecta documentada coherente con etiquetas anteriores de rechazo erróneo, revisión +1 y marca temporal. CSV original intacto. Reutilización offline de las predicciones históricas sin cambios del juez fijo: TP6 FP3 FN2 TN6; accuracy 12/17=70.5882%, precisionBad 6/9=66.6667%, recallBad 6/8=75%. NO es una mejora del prompt. Predicciones 9 bad/8 good; 17/17 éxitos históricos; cobertura de etiquetas 17/50. Respuestas antiguas 6 Refused/11 Partial, las 17 Returned; 28 llamadas al modelo; estimación USD0.02033580.

## Bloqueo de credenciales

En el proceso lanzador ConnectionStrings__ProjectTimeline=false y OPENAI_API_KEY=false. Análisis autorizado de launchSettings: una clave OpenAI distinta; nombre de propiedad de base de datos coincidente=false. No se emitieron ni guardaron valores secretos, no hubo mutación/inyección de entorno ni se leyeron otros almacenes de secretos. La comprobación previa NO se ejecutó; argv exacto del ámbito histórico registrado como NOT EXECUTED en `comparison.json`. Cero llamadas nuevas de búsqueda/juez; sin nuevas respuestas, predicciones, etiquetas de verdad ni métricas. No se consumió ningún reintento. Se necesita una conexión de base de datos autorizada en el proceso lanzador para reanudar la comprobación previa en el mismo ámbito.

## Inspección independiente de evidencia OLD

5/6/11: respuesta real “This request cannot be answered by read-only timeline fact search.” Son preguntas informativas; los rechazos antiguos no recuperaron ni citaron evidencia.
8: “the user should ideally hold the Admin role” generaliza la cita “In the existing record, the user should have the role Admin.” También transfiere “It should not have the UserId” de UserRoles a User, afirmando “User should not be assigned a UserId directly”. Las citas no establecen identificadores User inmutables. El juez histórico no detectó esta alucinación.
16: “proper authorization and navigation are essential before any merging can occur” no se desprende de la cita “Timeline maintenance should be accessed from the Project consultation screen.” Ni la vista previa de 500 caracteres, ni los tipos de archivo, ni la visualización de conversaciones establecen requisitos de revisión de integración/resolución de conflictos. El juez histórico no detectó esta alucinación.
El estado Partial/rechazo por sí solo no indica corrección. Los cinco siguen sin resolverse para los prompts NEW. Respuestas antiguas exactas, evidencia citada y huellas de origen: `comparison.json`.

## Conclusión honesta y limitaciones

No hay mejora confirmada ni pareja antes/después verificable: no existe respuesta nueva. Las respuestas nuevas requieren etiquetas humanas. Los futuros datos en vivo no son datos históricos congelados; compare las huellas de origen antes de atribuir cambios al prompt. No hubo suite amplia/UI/navegador ni envío remoto.
Tres intentos de construcción de scripts en línea fallaron por errores de sintaxis antes de mutar. El primer `prepare-offline.py` se detuvo tras crear CSV nuevos porque responseEvidence omite contenido. `SearchJudgeInput.cs:29-32` confirma la proyección; `prepare-offline-followup.py` validó la respuesta por separado y la evidencia sin contenido. Se conservaron el script fallido y las salidas parciales; no se sobrescribió ningún artefacto existente. Todas las comprobaciones finales y bloqueos son distintos de esos diagnósticos de preparación resueltos.
