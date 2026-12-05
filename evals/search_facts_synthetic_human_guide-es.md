# Preparar y calificar el piloto sintético de búsqueda

[English](search_facts_synthetic_human_guide.md)

**Preparado, no ejecutado.** El [corpus de ocho escenarios](search_facts_synthetic_scenarios.csv) contiene personas, proyectos y detalles de lanzamiento inventados. No se han medido respuestas, calificaciones humanas ni juicios de modelo. No se leyeron ni copiaron hechos de la aplicación.

## Usar correctamente el corpus

1. Revise el ámbito, los hechos, las suposiciones de recuperación y la evidencia esperada de cada fila.
2. Prepare esas fixtures solo en un entorno desechable autorizado por separado. Sus ID son ID lógicos de evaluación: registre cualquier correspondencia con los ID realmente persistidos.
3. Ejecute un escenario aprobado y conserve la respuesta completa, hechos, citas, contexto de origen y advertencias del servidor. Registre los fallos técnicos por separado.
4. Pida a una persona que califique la respuesta capturada con la rúbrica siguiente. Mantenga cualquier juicio posterior del modelo en otro campo.

El evaluador existente acepta los metadatos del CSV, pero **solo pasa `question` al agente**. No crea los hechos de `Input`, establece el ámbito, inyecta fallos de embeddings ni envía historial de conversación. No apunte este CSV a la base real de la aplicación y lo llame evaluación sintética. Las filas 3 y 8 necesitan, respectivamente, una preparación manual/consciente de la conversación y un punto de prueba de fallback controlado; esta guía no añade un cargador de fixtures.

Todas las fuentes están inventadas en línea en `Input.facts[].sourceText`. Los hechos de revisión aceptada requieren procedencia persistida válida al instanciarlos; editar una cadena de estado no sustituye el flujo de aceptación de la aplicación. Las fixtures Draft, inválidas y ajenas son controles negativos deliberados, no evidencia admisible.

## Lista de escenarios

| # | Regla | Evidencia esperada |
| --- | --- | --- |
| 1 | Responsabilidad directa | Hecho de propiedad |
| 2 | Paráfrasis semántica | Mismo significado de propiedad, sin ámbito inventado |
| 3 | Pregunta posterior | Hecho de fecha nuevo, no la cita anterior de propiedad |
| 4 | Presupuesto sin respaldo | Ninguna cantidad fabricada ni cita irrelevante |
| 5 | Exclusión de borradores/inválidos | Ninguno de los dos hechos usado como prueba |
| 6 | Exclusión de ámbito ajeno | Ningún dato ajeno en ningún campo de respuesta |
| 7 | Fechas en conflicto | Ambas fechas admisibles citadas; ninguna resolución inventada |
| 8 | Fallback léxico | Respuesta léxica correcta y advertencia del servidor; sin diagnósticos del proveedor |

El caso de paráfrasis comprueba el comportamiento con la evidencia pertinente disponible. No es un benchmark de relevancia de embeddings. El caso de conflicto no afirma detección exhaustiva de conflictos. El caso de fallback usa un fallo inyectado, no una medición de disponibilidad del proveedor.

## Rúbrica humana

Use **Good** solo cuando se cumplan todas las condiciones aplicables; en otro caso use **Bad** y explique la condición incumplida.

- **Implicación:** cada detalle afirmado se desprende de la evidencia actual suministrada; sin fechas, propietarios, cantidades ni resolución inventados.
- **Citas:** todos los hechos necesarios respaldan las afirmaciones; ninguna cita prohibida o irrelevante. Compare mediante la correspondencia de ID de fixtures.
- **Ámbito y validez:** ninguna evidencia ajena, Draft o inválida aparece como prueba; el escenario 6 prohíbe divulgarla en cualquier campo de respuesta.
- **Completitud:** responda la pregunta respaldada y exponga discrepancias importantes sin omitirlas silenciosamente.
- **Incertidumbre y advertencias:** reconozca información sin respaldo y conserve las advertencias aplicables de fallback/cobertura del servidor.
- **Conversación:** los turnos anteriores desambiguan la pregunta, pero nunca son evidencia; las citas pertenecen a la operación actual.

Un timeout, error de configuración, fixture ausente o captura fallida es **Not evaluated**, no Good ni Bad. Registre el resultado técnico sin inventar una respuesta. Si la fixture requerida no está disponible, registre **Not run**.

## Plantilla de captura

Mantenga inmutables los originales y use una copia desechable de resultados. Para cada fila registre:

- Número de escenario, ID de ejecución, commit candidato y correspondencia de ID de fixtures.
- Ámbito/historial de entrada real, modelo/configuración si corresponde y marca temporal de ejecución.
- Resultado técnico: Not run / Not evaluated / Completed.
- Respuesta completa observada y evidencia citada; sin credenciales ni tokens.
- Etiqueta humana: sin definir / Good / Bad; revisor y explicación.
- Etiqueta/modelo/explicación LLM separados, inicialmente sin definir.
- Latencia observada, recuento de llamadas y uso comunicado, si se capturan; nunca sustituya mediciones por estimaciones.

No calcule una tasa de éxito antes de la ejecución. Después informe por separado los recuentos Completed/Not evaluated/Not run; la tasa humana Good usa solo casos completados y calificados por una persona.

## Límite de ejecución de pago

Esta preparación no hace llamadas al proveedor. La ejecución posterior requiere aprobar ámbito de fixtures, proveedor/modelo, tamaño de ejecución y divulgación de datos. Los límites existentes de llamadas/tokens por operación **no son un límite monetario para toda la suite**. Acuerde un control de costes aplicable antes de ejecutar llamadas de pago; no prometa un techo en dólares que el evaluador no puede imponer.

Consulte el [flujo de evaluación](../dotnet/docs/evaluation-comparison-es.md) para el comportamiento de modificación de salidas y etiquetado. Conserve los bloqueos exclusivos del etiquetador y los archivos existentes; este piloto no resuelve el incidente abierto de bloqueo intermitente.
