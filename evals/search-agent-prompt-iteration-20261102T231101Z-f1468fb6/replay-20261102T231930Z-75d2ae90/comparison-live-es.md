# Resultado en vivo S2: calibración del prompt del agente SEARCH, juez fijo

[English — informe histórico original](comparison-live.md)

**Traducción del informe histórico original.** Describe resultados históricos, no una nueva ejecución.

## Autorización y ejecución

Se cambiaron los prompts de planificación/síntesis de SEARCH, NO el prompt del juez. Modelo gpt-4o-mini sin cambios. No hubo ediciones de fuente/configuración/ODD, commits, agentes anidados, inicio de servicios, escrituras de base de datos ni envío remoto.
`Program.cs:19-21` nombra ConnectionStrings:ProjectTimeline. El appsettings.json autorizado tiene una conexión coincidente de base de datos de aplicación; el launchSettings.json autorizado tiene una clave OpenAI distinta. Inyección de entorno solo al proceso hijo; entorno del padre sin cambios. No se mostraron ni guardaron credenciales. Archivos de credenciales sin cambios; búsqueda de secretos en artefactos con cero coincidencias.
Comprobación previa salida 0: actor histórico exacto 0e6047b4-385d-4d7c-bbcf-4926e7c8fc70, timeline 76ba87c5-71a4-4bf6-a87b-d1a40a3ec86c, proyecto 8d3559af-77d8-476d-b763-5f085889861d; 8 entradas/40 hechos aceptados válidos. El evaluador real analizó 17 filas. La copia de entrada es idéntica en bytes, como exige la regla de ruta adyacente.
`ProductionBackend.cs:22-29`: NoTracking, SET TRANSACTION READ ONLY, nunca commit. Una repetición secuencial, sin reintentos, límite de 1800 segundos; 82.78 segundos, salida 2: 17 persistidos, 16 Returned/1 Failed, 0 cancelados/no iniciados. Estados Research 14 Partial/1 Complete/1 Refused/1 NoResponse. Caso 16 SynthesisUnavailable/DuplicateContextCitations tras 2 llamadas; no se publicó respuesta.
Búsqueda: 33 llamadas, 160144 tokens de entrada/6499 de salida, estimación USD0.02792100. Caso 11 usó una llamada de rechazo. Uso/coste completos.

## Juez fijo sin etiquetas y límite de las métricas

Un harness .NET generado referencia el juez compilado existente y llama a Dataset.Load, SearchJudgeInput.FromRecord, SearchResponseJudge.CreateOpenAI/JudgeAsync. Sin etiquetas humanas sintéticas ni copiadas. Compilación del harness con 0 advertencias/errores; fuentes de paquetes vaciadas, solo ensamblados existentes. Una pasada: 16 predicciones generadas satisfactoriamente=13 good/3 bad (7,11,13); 1 error NoAnswer (16), sin llamada al proveedor por respuesta ausente. Juez: 16 llamadas, 112954 tokens de entrada/1673 de salida, estimación USD0.01794690; 25.28 segundos, salida 0. Sin reintentos.
En conjunto 49 llamadas al proveedor, estimación USD0.04586790, no una factura. Accuracy/precision/recall NEW no están disponibles hasta el etiquetado humano. La línea base OLD corregida sigue por separado como TP6 FP3 FN2 TN6, accuracy 12/17, precisionBad 6/9, recallBad 6/8. El reetiquetado OLD 1/3/17 no es mejora del prompt.

## Antes/después verificado: ordinal de origen 5

Pregunta: Which actions should the initial maintenance grid provide for creating, editing, consulting, and deleting records?
Antes: “This request cannot be answered by read-only timeline fact search.”
Fragmento exacto posterior: “The user can navigate to an existing record from the grid to update (edit) it.”
Cita decisiva de origen: “From the grid you can delete a record or navigate to one to update it”. El hecho aceptado 383cf24f-e833-406b-8bc5-3639730d1149 lo respalda directamente. La respuesta nueva también cubre botón de creación, consulta de datos existentes y eliminación, respaldados por 5f663b21-1774-49f7-b87d-29bdb4535987 y 0e45e929-4a41-4da9-9c39-af89c4130cc5. Entrada de contexto 4/evidenceId de3884e6-7e9a-44b4-87eb-0680d6e61401; huella B15944497A661C61588851191ACCC3D26C16DF00184C68AC84C3F1D328FDD244. Véanse JSONL original:5 y nuevo output.jsonl:5. Comprobado independientemente; no se toma el good del juez como prueba.
Cambio generalizado: las preguntas descriptivas CRUD/de especificación son informativas, no solicitudes de ejecución; se requieren implicación exacta y respuestas parciales respaldadas. Una mejora observada en búsqueda completa, no corrección universal ni mejora del prompt del juez.

## Cuestiones sin resolver y regresiones

6 ahora responde, pero inventa ausencia de opciones de creación/edición en la cuadrícula de consulta; la cuadrícula citada sí ofrece acciones. El good del juez no lo detecta.
8 sigue infiriendo UserId inmutable a partir de que UserRoles carece de UserId, mezclando entidades/restricciones. La generalización del estado Admin persiste. El good del juez vuelve a pasarlo por alto.
11 repite el rechazo antiguo. 16 falla la validación de citas en ejecución: no hay respuesta publicada, no es una corrección semántica; regresión de entrega frente a la respuesta anterior devuelta pero alucinada.
9 elimina la incertidumbre explícita previa sobre IsAdmin pese a que los hechos citados no establecen su significado: regresión en el tratamiento de la incertidumbre.
7/12/14/15 conservan afirmaciones de permiso/entidad/cardinalidad sin respaldo. Las respuestas antiguas eran igualmente problemáticas; las etiquetas Good antiguas por sí solas no establecen nuevas regresiones. 13 elimina una afirmación Admin-only sin respaldo, pero sigue extrapolando el mantenimiento genérico a la gestión de participantes.
Cinco de seis rechazos anteriores ahora publican respuestas, no necesariamente correctas. Partial/estado no es calidad. Las notas de revisión independiente no son anotaciones humanas de verdad; respuestas/citas exactas en `independent-evidence-review.json`.

## Conservación y límites

Se mantienen las 17 uniones exactas de pregunta/campo/identidad/ámbito; todos los nuevos ID de ejecución/escenario son diferentes. Los 40 registros de hechos observados coinciden sin cambios; las huellas de las 7 entradas de contexto coincidentes no cambiaron. La base de datos en vivo no son datos históricos congelados: diferencias de consulta y variación estocástica impiden atribuir la causa únicamente al prompt.
Dataset/etiquetas originales, CSV preparados/corregidos, fuente/pruebas, fuente del juez y archivos de credenciales sin cambios. La instantánea/fuente de la rúbrica fija y cuatro copias compiladas conservan `4d9d3788a647bdeed81004c7b10391e8c04c4235f9d098e9fb1eef95a77c0992`. No se repitieron las 167 pruebas/compilación anteriores; no se ejecutaron suite amplia/UI/navegador. Informes anteriores/marcadores/diagnósticos intactos. Los argv/resultados exactos están en `preflight.json`, `paid-search-attempt.json`, `paid-judge-attempt.json`, `command-evidence.json` y archivos de resultados de proceso. No se intentó ningún reintento/corrección de pago.
