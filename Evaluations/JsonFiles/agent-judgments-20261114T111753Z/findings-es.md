# Conjuntos de datos de los agentes actuales generados con huecos de cobertura explícitos

[English — informe histórico original](findings.md)

**Traducción del informe histórico original.** Describe la instantánea de entonces; no es una nueva ejecución ni modifica la evidencia original.

**Cobertura parcial, no una ejecución fallida por conectividad.** El extractor de producción y el verificador semántico, sin cambios, se ejecutaron mediante la CLI FactsEvaluator existente con `gpt-4o-mini` para agentes evaluados y jueces. Ambos archivos JSONL principales contienen respuestas reales capturadas y emparejadas con juicios automáticos. La revisión humana seguía pendiente: las 74 entradas Human principales tenían Rating/Correction null y Explanation vacío. Quedaba pendiente un ASSESS independiente de solo lectura por el coordinador.

## Resultados principales

| Suite | Filas esperadas | Parejas Human/LLM capturadas | LLM Good | LLM Bad | LLM sin calificar | Huecos técnicos | NoModel |
|---|---:|---:|---:|---:|---:|---:|---:|
| Extracción | 30 | 29 | 23 | 6 | 0 | 1 | 0 |
| Verificación | 53 | 45 | 27 | 18 | 0 | 6 | 2 |

- Archivos principales: `extraction.jsonl` (58 entradas), `verification.jsonl` (90 entradas).
- Procedencia exacta: `extraction.target-report.json` -> `extraction.judge-report.json`; `verification.target-report.json` -> `verification.judge-report.json`.
- Todas las capturas se juzgaron sin regenerar respuestas del agente. Los jueces solo cambiaron entradas LLM en los mismos archivos canónicos. Pasaron las comprobaciones de hashes congelados de entradas Human completas, igualdad de Response, metadatos, identidades/digests de ejecución, identidad de CSV y hashes exactos de informes fuente.
- Number ausente en extracción: **301**.
- Numbers ausentes en verificación: **6, 9, 15, 151, 157, 204, 205, 212**. No se insertaron respuestas fabricadas ni calificaciones Bad para las filas ausentes.

## Evidencia de ejecución

La compilación autorizada sin restauración terminó correctamente sin advertencias ni errores. Los argumentos absolutos exactos de los procesos hijos, horas de inicio/fin, PID/código de salida, referencias al inventario de entrada/fuente/binarios, hashes y recuentos están en `run-manifest.json` y `command-plan.json`.

| Etapa de comando en primer plano | Salida | Capturas/juicios |
|---|---:|---:|
| Piloto extract, Number 305 | 0 | 1 |
| Piloto judge-extract | 0 | 1 |
| Piloto validate, Number 303 | 0 | 1 |
| Piloto judge-validate | 0 | 1 |
| extract completo | 2 | 29/30 |
| judge-extract completo | 0 | 29/29 |
| validate completo | 2 | 45/53 |
| judge-validate completo | 0 | 45/45 |

Los pilotos de `pilot/` son **subconjuntos de una fila, no resultados completos**. Se copiaron sin cambios cabeceras, celdas y Numbers de los CSV, con fuente de extracción no vacía y fuente/candidatos de verificación no vacíos. Ambas capturas del agente tuvieron una llamada de retorno admitida, ambos jueces devolvieron Bad y ninguna tuvo fallo técnico. No se modificaron el límite predeterminado de 60 segundos por fila ni la configuración de reintentos existente. No se comunicaron fallos de autenticación, red, cuota, disponibilidad del proveedor ni tiempo de espera. No se repitieron, reanudaron ni reintentaron comandos de pago. Los nueve procesos hijos de compilación/evaluación finalizaron en primer plano y fueron recogidos. Las llamadas de retorno observadas del agente más las filas de jueces suman 159 incluyendo pilotos; los informes no indican tokens o coste facturable real.

## Huecos técnicos

- Extracción **301**: `InvalidResponse / InvalidEvidence`; una pregunta diagnóstica tiene un ID de evidencia ausente de sus fragmentos de ejecución congelados.
- Verificación **9**: `InvalidResponse / InvalidEvidence`; una evaluación diagnóstica tiene un ID de evidencia ausente de sus fragmentos de ejecución.
- Verificación **151, 157, 204, 205, 212**: `InvalidResponse / MalformedAssessment`; cada respuesta diagnóstica añade un índice de evaluación más allá de los candidatos suministrados (un candidato con índices 0,1; Number 212 tiene dos candidatos con índices 0,1,2).
- Verificación **6, 15**: `NoModel`, no fallos del proveedor. Las listas vacías de candidatos cortocircuitan el verificador de producción, con cero llamadas de retorno y sin respuesta canónica. Sus resultados de producción permanecen en el informe del agente.

Ambos informes parciales del agente están Completed y Published, con todos los escenarios de entrada representados de forma diagnóstica. La comprobación previa del juez existente acepta sus subconjuntos exactos de Answer capturados y los vincula al mismo CSV y digest del contenido Human. Los archivos auxiliares previos al juicio parcial documentan esta decisión. El texto/JSON diagnóstico no se convierte en datos Human canónicos cuando falla la admisión de producción.

## Hallazgos de calidad y límites del juez

Son **juicios automáticos del modelo, no mediciones humanas de precisión**. El agente y el juez usan el mismo modelo; Good no establece corrección y Bad no establece un defecto del agente.

- Posibles huecos de extracción: **302** omitió una pregunta de aclaración sobre el propietario ausente; **305** omitió una pregunta para resolver el pronombre ambiguo «her». **303** mezcló el propietario aclarado con la afirmación obsoleta de que no se había registrado la propiedad.
- Una comparación mecánica de los indicadores de soporte de verificación capturados con las expectativas originales de la semilla encuentra discrepancias en **207, 208, 303, 305**: se admiten afirmaciones sin respaldo, negadas o ambiguas o se rechaza una aclaración guardada. Number 303 falla en el piloto y en la captura completa. Requieren adjudicación humana, no nueva generación.
- Faltan etiquetas de problemas esperadas en **155, 156, 158, 206, 207, 208, 209, 211, 305**. Es una comparación directa con la rúbrica semilla, no una puntuación semántica completa; los contrastes exactos están en `quality-observations.json`.
- Dudas sobre la fiabilidad del juez: extracción **5** está marcada Bad por indicar que la pantalla de entrada completa muestra el texto completo, aunque la rúbrica lo exige explícitamente y la respuesta lo cita. Extracción **6, 15** se penalizan por respuestas vacías aunque sus rúbricas de entrada vacía o solo título no exigen hechos y prohíben inventar detalles.
- Verificación **213** recibe una explicación Bad que interpreta «candidates» como candidatos políticos/de selección. **16, 306** reciben penalizaciones similares por supuestamente no tratar candidatos pese a devolver evaluaciones estructuradas con el indicador esperado supported=true. **7, 10, 14** muestran posibles exigencias de completitud propias de extracción aplicadas a verificación por candidato. Catorce filas Bad de verificación coinciden sin embargo con todos los indicadores de soporte esperados; esto por sí solo no demuestra que esas filas sean totalmente correctas.
- La cobertura se limita a este corpus fijo de escenarios. Las filas técnicas excluidas y los casos NoModel no tienen calificación de calidad, por lo que la distribución Good/Bad está condicionada a las filas capturadas. El acuerdo humano, precisión/recobrado y métricas de corrección no son significativos antes de las anotaciones.

## Conservación e integridad

`identity.before.json` e `identity.after.json` coinciden en **68** rutas de fuente/proyecto/hash de configuración/entrada, incluidos todos los archivos C# de BusinessLogic/Agents y entradas de FactsEvaluator/EvaluationAgents/Evaluation. Nunca se copió contenido de configuración. `dll.before.json` y `dll.after.json` coinciden en **36** DLL compiladas. No se modificaron fuente, prompts, ajustes de modelo, CSV originales ni resultados existentes.

- SHA256 del CSV de extracción: `44f28fe62b3847de92e956b31093fb677f055d3f38448acab28c63f6d560fef9`.
- SHA256 del CSV de verificación: `cd937d96dd5c92847a52ef344b3a588f2b924e286c354b3252bf4e6713c40496`.
- SHA256 del inventario de fuente/entrada: `a82e1a0e7f3dfefd8ec09aa586e25c02cda8eb101dd0cfc49110c02a5a62dec5`.
- SHA256 del inventario de DLL compiladas: `ef1e5ce9c21bc5b410237762ae5be6d8c5912b35de8b94742bcc91e91a5807e6`.
- SHA256 de FactsEvaluator DLL: `4319c5dd1074ce5b7e7594af61f818aa57a727f024110fcb9d02377b4bb4acc2`.

Pasaron el análisis JSON/JSONL, las comprobaciones de propiedades duplicadas, identidades únicas Number/juez, conservación de categoría/tipo y de entradas Human completas, Responses emparejadas, llamadas de retorno admitidas, vínculos a informes fuente, conservación de identidades de ejecución y cobertura de fragmentos UTF-16 de fuente/aclaración. Las búsquedas exactas de credenciales y cadenas similares a claves no encontraron valores secretos en los artefactos. La credencial del perfil web nombrado solo se analizó dentro del ejecutor y solo se pasó en el entorno del proceso hijo evaluador, nunca como argumento ni en prompts.

El manifiesto registra transparentemente dos problemas de verificación offline: una aserción inicial esperaba incorrectamente una captura correcta duplicada en un campo de informe exclusivamente diagnóstico; después un comando en línea demasiado largo se truncó durante el transporte y falló al analizar Python antes de ejecutarse. Las comprobaciones acotadas corregidas pasaron sin repetir llamadas de pago. No aplica RED/GREEN de pruebas unitarias a la generación de datos con una CLI existente; no se escribió código fuente, de prueba ni de configuración.

## Próximo paso

Verificar independientemente `integrity-checks.json`, `quality-observations.json`, informes de procedencia y JSONL canónicos **en solo lectura y sin más llamadas de pago**, y después anotar las filas Human. Conservar los nueve huecos de cobertura y las dudas sobre juez/rúbrica en vez de tratar las calificaciones automáticas como verdad final.
