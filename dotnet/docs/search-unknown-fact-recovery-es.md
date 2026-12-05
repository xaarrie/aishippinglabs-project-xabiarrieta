# Tratamiento de ID desconocidos: recuperación retirada

## Comportamiento actual de búsqueda

`SearchEntriesAgent` proporciona al modelo la herramienta de solo lectura `search_accepted_facts`, no herramientas de obtención de fuentes o detalles. El modelo recibe ID de facts de respuestas satisfactorias de herramientas y debe citar solo los presentes en el registro de entregas de la operación. Antes de publicar, el servidor revalida el registro y rechaza citas de facts desconocidos, citas duplicadas y cualquier cita de contexto. No repara ni sustituye un ID inventado.

Los intentos de herramienta y búsqueda están acotados; se cuentan los fallos de enlace y recuperación. Los errores fatales de herramientas se conservan aunque el SDK los capture. Las API de compatibilidad `search_facts_batch` y `fetch_source_entry` permanecen separadas de este bucle de modelo; no otorgan al modelo un margen de recuperación para ID desconocidos. Véanse `SearchEntriesAgent.cs`, `TimelineFactInformationTools.cs` y `TimelineFactResearchOptions.cs`. Son observaciones del código fuente, no prueba del comportamiento desplegado.

## Comportamiento histórico (sustituido)

Las secciones restantes registran el antiguo protocolo de corrección adaptativa y su verificación observada, no el comportamiento actual.

### Comportamiento anterior

Solo pueden obtenerse los ID de facts que `search_facts` ya haya entregado en la operación actual. Los ID desconocidos nunca amplían esa lista permitida. No desencadenan una consulta de fact ni de fuente.

Las antiguas herramientas orientadas al SDK devolvían un `RecoverableError` JSON con código `UnknownFactId` para un ID de fuente o detalle desconocido. El mensaje pide al modelo usar un ID de fact entregado, no un ID de entrada o contexto. No contiene el ID enviado, fact, texto de fuente, fingerprint ni detalles de excepción. No es un resultado de búsqueda vacío.

Dos errores de ID desconocido son recuperables por operación. Cuentan para los presupuestos existentes de llamadas a herramientas y salida serializada. Se requiere una obtención satisfactoria con un ID entregado antes de publicar la salida final. Buscar solamente o ignorar el error no elimina ese requisito. Un tercer error de ID desconocido hace fallar permanentemente la validación final, aunque una obtención posterior tenga éxito o se alcance el límite de llamadas al proveedor.

Los argumentos mal formados y otros fallos de herramientas no relacionados con el presupuesto siguen siendo fatales. Los errores fatales de herramientas se conservan porque el SDK puede capturar excepciones y continuar. Las respuestas parciales existentes solo por presupuesto no cambian. Siguen aplicándose la autorización final, el ámbito, la revisión, la vigencia del fact, los fingerprints de fuente, la cancelación y las listas permitidas de citas. Los métodos públicos directos de herramientas siguen lanzando excepciones para ID desconocidos; la recuperación se sitúa en el límite de invocación del SDK.

## Evidencia sin conexión

El `LocalCustomHarnessAgent` real y el bucle de herramientas del SDK se ejecutaron con un `IChatClient` guionizado y el fixture EF en memoria existente. No se usó una base de datos de producción ni un proveedor de modelos. Las opciones de modelo real y PostgreSQL estaban desactivadas.

Antes del cambio de código, los dos casos de recuperación fallaron. En el siguiente turno del modelo, `FunctionResultContent.Exception` contenía `TimelineFactResearchException`, con `UnknownFactId` para la obtención de fuente y `UnknownOrInvalidFactIds` para la obtención de detalle. Este SDK captura excepciones ordinarias de herramientas y continúa; una excepción por sí sola no garantiza que se aborte la búsqueda. Esto no establece el origen del ID problemático real ni reproduce la solicitud exacta del usuario en la interfaz.

Tras el cambio, ambos casos pasaron: la búsqueda entregó un ID genuino, una obtención desconocida produjo un error saneado, el modelo reintentó con el ID entregado y se validaron las citas finales.

Comandos ejecutados:

- `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true --filter FullyQualifiedName~Unknown_ID_is_a_sanitized_recoverable_result`
  - RED: dos fallidos, cero aprobados (ejecutado dos veces; la segunda ejecución mostró la excepción del SDK en la aserción).
  - GREEN: dos aprobados, cero fallidos.
- `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~TimelineFactResearchToolsTests|FullyQualifiedName~TimelineFactResearchTests|FullyQualifiedName~TimelineFactInformationTests|FullyQualifiedName~TimelineFactUnknownIdRecoveryTests"`
  - Primera ejecución: 115 aprobados, uno fallido. La prueba de enlace mal formado aún esperaba un registro publicable después de un error fatal. Se actualizó su expectativa para exigir el fallo.
  - Ejecución final: 116 aprobados, cero fallidos u omitidos.
  - Cubre recuperación de fuente/detalle, recuperación antes de buscar, contabilización de salida/llamadas, ausencia de datos no entregados en errores, uso indebido repetido, errores ignorados con y sin evidencia, citas finales inventadas, errores fatales tras restaurar el estado, flujos válidos existentes, ámbito/autorización/revisión/evidencia obsoleta, plazos y cancelación.
- `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true`
  - 1266 aprobados, siete fallidos, 23 omitidos; 1296 en total.
  - Fallo conocido: `TimelineFactReviewToolsTests.Invalid_batches_fail_before_any_backend_work(kind: "oversize")` esperaba una excepción de argumento.
  - Fallos adicionales: `TimelineFactSearchTests.Search_and_fetch_exclude_ineffective_or_out_of_scope_facts` para `foreignTimeline`, `futureReview`, `foreignProject`, `invalid`, `pendingReview` y `future`. Cada uno esperaba el texto de mensaje `authorized effective scope` pero recibió un mensaje de validación de evidencia de invalidación. Estas rutas no se editaron; su fallo antes de la edición no se midió en esta tarea.

## Corrección del verificador

La primera implementación no conservaba los fallos lanzados dentro del manejador de recuperación de ID desconocidos. Su comprobación de autorización podía fallar, el SDK podía capturar esa excepción y, al restaurarse acceso/ámbito/revisión, el registro anterior podía superar la validación final. Seis casos nuevos con el SDK real reprodujeron esto: tanto las obtenciones de fuente como de detalle con ID desconocidos tuvieron éxito incorrectamente después de cada restauración del estado.

En ese punto de control, la retención de fallos rodeaba toda la invocación saneada, incluido el manejador de recuperación. Los fallos no relacionados con presupuesto siguen siendo fatales después de restaurar el estado. La propagación de cancelación y el tratamiento parcial existente solo por presupuesto no cambian. Una prueba concurrente de ID desconocidos de fuente/detalle también confirma la contabilización exacta de llamadas/salida, el margen compartido de dos errores, la corrección obligatoria y el fallo permanente al tercer ID desconocido incluso después de una corrección satisfactoria.

Los seis fixtures de pruebas de ámbito incluyen ahora una evaluación semántica correctamente vinculada usando el helper existente de reconciliación de contexto. Su aserción exacta `authorized effective scope` no cambia; ahora llegan a la protección de ámbito prevista en lugar de la protección anterior por evaluación ausente. No cambiaron las reglas de ámbito de producción.

Comandos de corrección:

- `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~Fatal_tool_error_cannot_be_ignored_even_if_current_state_is_restored|FullyQualifiedName~Search_and_fetch_exclude_ineffective_or_out_of_scope_facts"`
  - RED antes de corregir código y fixtures: 12 fallidos, cuatro aprobados. Seis casos nuevos de estado restaurado no devolvieron excepción; seis casos de ámbito existentes fallaron en la protección por evaluación ausente.
  - GREEN tras las correcciones: 16 aprobados, cero fallidos u omitidos.
- `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~TimelineFactResearchToolsTests|FullyQualifiedName~TimelineFactResearchTests|FullyQualifiedName~TimelineFactInformationTests|FullyQualifiedName~Search_and_fetch_exclude_ineffective_or_out_of_scope_facts"`
  - 129 aprobados, cero fallidos u omitidos: los 116 casos originales, seis casos nuevos de estado restaurado, un caso de concurrencia y seis casos de ámbito.
- `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true`
  - 1279 aprobados, uno fallido, 23 omitidos; 1303 en total. Solo sigue fallando la aserción conocida de lote de revisión sobredimensionado. Las opciones de modelo real y PostgreSQL estaban desactivadas; se omitieron sus 23 pruebas.

## Límites

El origen del ID problemático real sigue siendo desconocido. Estas pruebas deterministas históricas demostraron la recuperación en el antiguo bucle del SDK; no prueban cómo responderá un modelo real. No se realizaron llamadas reales, reinicio de la aplicación, migraciones, cambios en assets de interfaz ni del harness compartido, staging ni commits. El fallo conocido restante del lote de revisión sobredimensionado no se ha modificado y sigue impidiendo una suite completamente en verde.
