# Investigación de información: búsquedas por lotes

## Contrato

El `SearchEntriesAgent` actual registra `search_accepted_facts` como su herramienta de modelo de solo lectura. El modelo puede hacer varias búsquedas de una sola expresión en una operación. Se valida cada expresión, se autoriza y acota la búsqueda y solo los facts realmente entregados al modelo entran en el registro de citas. La respuesta final cita esos facts; se rechazan las citas de contexto. El modelo seleccionado es `AgentModelPolicy.ChatModel`. Con un cliente de embeddings, la recuperación puede combinar resultados léxicos y semánticos; de lo contrario usa búsqueda léxica.

`search_facts_batch(queries, limit = 10)`, `fetch_source_entry(entryIds)` y `FetchEmittedSourcesAsync()` siguen siendo API de compatibilidad; no son las herramientas registradas en el bucle de modelo actual. El lote valida todas las expresiones proporcionadas, agrupa los resultados por expresión y puede reutilizar consultas normalizadas equivalentes dentro del mismo lote. La API de obtención de fuentes valida el conjunto completo de ID de entrada distintos derivados de los facts entregados antes de devolver contextos de fuente acotados. Un contexto no es por sí mismo prueba de un fact.

## Cierre seguro

El control independiente cuenta los intentos de herramienta y búsqueda antes de permitir más trabajo, incluidos los enlaces mal formados. El servidor valida de nuevo la autorización actual, la revisión y los facts entregados antes de emitir una respuesta. Un error fatal de herramienta se conserva aunque el SDK lo capture. El modelo no puede citar un fact desconocido o no devuelto; una respuesta tampoco puede citar un contexto de fuente.

Los límites predeterminados por operación son 20 llamadas al proveedor, 20 intentos de herramienta, cuatro búsquedas intentadas (o un límite de herramienta menor), 10 resultados por búsqueda, 40 facts distintos, 32.000 caracteres de evidencia serializada, 1.500 tokens de salida por llamada al modelo y 60 segundos. Agotar el presupuesto no es un resultado vacío satisfactorio. Si se alcanza el límite de llamadas al proveedor antes de la respuesta final, el servidor puede devolver la evidencia disponible revalidada sin una narración inacabada. Si no hay facts elegibles se omite la creación del agente remoto.

Esta descripción sigue `SearchEntriesAgent.cs`, `TimelineFactInformationTools.cs` y `TimelineFactResearchOptions.cs`; no establece una configuración desplegada ni la calidad del modelo en producción.

## Verificación histórica (comportamiento sustituido)

La evidencia siguiente registra una implementación adaptativa anterior y su punto de control posterior, no una verificación reciente del bucle de búsqueda actual. La verificación independiente sigue siendo responsabilidad del responsable.

### Ejecuciones anteriores

Todos los comandos usaron `--no-restore --configuration Release -p:SkipClientBuild=true`. No se habilitó la opción de proveedor real ni PostgreSQL.

- Comando RED: `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~TimelineFactResearchBatchTests|FullyQualifiedName~Actual_SDK_query_exhaustion"` — 5 fallidos, 0 aprobados: default4, falta de herramienta de lotes, agotamiento prematuro de consultas y falta de cierre del SDK.
- Mismo comando tras la implementación inicial — 4 aprobados, 1 fallido: los resultados vacíos en caché lanzaban una excepción incorrectamente tras el agotamiento. Corregido sin ocultar el agotamiento.
- Comando focalizado: `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~TimelineFactResearch|FullyQualifiedName~TimelineFactInformation"` — progresión: 121 aprobados/7 fallidos (expectativas antiguas de herramienta, valores predeterminados y cierre), después 139, 142 y 143 aprobados, sin omisiones en las ejecuciones aprobadas.
- Comando completo requerido: `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true` — inicialmente 1295 aprobados/1 fallido/23 omitidos; finalmente 1299 aprobados/1 fallido/23 omitidos (1323 en total). El único fallo es el no relacionado identificado por el responsable `TimelineFactReviewToolsTests.Invalid_batches_fail_before_any_backend_work(kind: "oversize")`; permanece sin modificar. Las omisiones son pruebas de proveedor real y PostgreSQL.

La cobertura incluye límites de ocho consultas, rechazo de la novena sin caché, repeticiones normalizadas y claves de límite efectivo, almacenamiento de resultados vacíos frente a intentos fallidos, lotes solapados, contabilización agregada de evidencia y exclusión por lista permitida, autoridad de caché actual y comprobaciones de fuente, retención permanente de errores fatales tras la restauración, cierre real del SDK para lotes y consultas individuales con y sin evidencia, rechazo de evidencia parcial obsoleta, recuperación anterior de ID desconocido y comportamiento de ámbito y cancelación.

Limitaciones: no se intentó medir latencia real ni ejecutar PostgreSQL. Evitar la consulta clasificada del backend se deriva de la rama de acierto en caché; las pruebas verifican los débitos de consulta y el comportamiento en lugar de instrumentar el número de ejecuciones SQL. La revisión independiente del candidato y la lista de tareas ODD siguen siendo responsabilidad del responsable; la suite completa no está en verde por el fallo nombrado fuera de alcance.
