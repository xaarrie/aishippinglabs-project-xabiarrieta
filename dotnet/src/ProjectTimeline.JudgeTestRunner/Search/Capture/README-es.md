# Capturar ejecuciones de evaluación de búsqueda de hechos

[English](README.md)

> Solo documentación histórica del adaptador interno: JudgeTestRunner ya no expone los comandos siguientes. Use el [ejecutor gestionado](../../README-es.md).

Para ejecuciones gestionadas con ID de prueba, use [search-judge](../Calibration/README-es.md) con `--judge human` para capturar respuestas sin calificar, o su modo LLM predeterminado para capturar las respuestas faltantes y juzgarlas. Ambos usan el backend de búsqueda autorizado de solo lectura de este evaluador.

El flujo explícito del evaluador siguiente ejecuta preguntas CSV secuencialmente mediante `SearchEntriesAgent` de producción, sin puntuación de corrección, reintentos ni cambios de corpus. Las salidas contienen hechos y texto de origen sensibles: manténgalas localmente, fuera del repositorio, y nunca las incluya en commits ni las suba.

## Configuración

Use la convención existente de entorno de FactsInitializer. Configure privadamente en el proceso lanzador:

| Variable | Necesaria para |
| --- | --- |
| `ConnectionStrings__ProjectTimeline` | Todos los modos; conexión PostgreSQL con Host, Database y Username, más autenticación suministrada privadamente |
| `OPENAI_API_KEY` | Solo ejecución; no se requiere ni lee durante descubrimiento/comprobación previa |

No se cargan ni modifican archivos `.env`, appsettings, runsettings ni secretos de usuario. Los valores de conexión y credenciales nunca se imprimen ni escriben en artefactos. Prefiera una cuenta de base de datos restringida a SELECT. Cada operación de base de datos se ejecuta en una transacción PostgreSQL de solo lectura, liberada sin commit; no se inician migraciones, datos iniciales, WebApi, trabajadores ni extracción. Producción vuelve a validar identidad activa persistida, rol y autorización, no ID históricos.

## Inicio rápido (PowerShell, raíz del repositorio)

Compile una vez con la misma ruta aislada de artefactos que las pruebas:

```powershell
dotnet build dotnet/ProjectTimeline.sln -c Release -p:SkipClientBuild=true --artifacts-path dotnet/tests/ProjectTimeline.Tests/bin/search-eval-build
$runner = 'dotnet/tests/ProjectTimeline.Tests/bin/search-eval-build/bin/ProjectTimeline.JudgeTestRunner/release/ProjectTimeline.JudgeTestRunner.dll'
dotnet $runner search-evaluate --list-scopes
```

El descubrimiento imprime solo ID de actor/propietario candidatos autorizados actualmente, ID/código/nombre de proyectos, timelines y cobertura (incluidos cero hechos admisibles). No selecciona un ámbito. Elija ID de esa salida; no reutilice ID históricos a ciegas.

```powershell
$csv = 'C:/Data/formacion/TimelineSpecifications/search_facts_evaluation_scenarios.csv'
$out = Join-Path (Split-Path $csv) ('search-facts-' + [guid]::NewGuid().ToString('N') + '.jsonl')
$scope = @('--actor-id', '<chosen-actor-guid>', '--timeline-id', '<chosen-timeline-guid>', '--expected-project-id', '<chosen-project-guid>')
dotnet $runner search-evaluate --input $csv @scope --output $out --preflight
# Only after inspecting coverage and authorizing paid execution:
dotnet $runner search-evaluate --input $csv @scope --output $out
```

`--preflight` valida todo el CSV, ambas rutas de salida, autorización persistida, asociación timeline/proyecto y cobertura admisible. No hace solicitudes al modelo ni crea archivos de resultado o manifiesto. Se rechazan actores desconocidos/inactivos, ámbitos no autorizados/no coincidentes y cero hechos admisibles. Las extracciones ausentes y revisiones pendientes se registran, nunca se reparan automáticamente.

## Entrada y aislamiento

El CSV es UTF-8 estricto (BOM opcional), con una fila de cabecera única no vacía y una columna `question` exacta. Se conservan comas entrecomilladas, comillas escapadas y CR/LF incrustados. Se conservan el orden de cabeceras, todos los valores de campo decodificados, espacios y preguntas exactas. Cabeceras duplicadas (sin distinguir mayúsculas), registros/preguntas vacíos, comillas mal formadas, campos ausentes o adicionales y preguntas rechazadas por la validación de producción hacen fallar toda la entrada antes de ejecutar. Los valores vacíos de metadatos son válidos y se conservan. Los ordinales son filas lógicas de escenario desde uno, no números de línea física; se admite cualquier cantidad positiva de escenarios.

Solo `question` llega a Search; categoría/tipo/otros campos no pueden controlar rutas, opciones ni ámbito. Cada fila crea un DbContext, agente, tracker y sesión de coste nuevos. Producción usa `gpt-4o-mini` y los mismos presupuestos de operación, con etapas aisladas de planificación tipada y síntesis sin herramientas. El servidor realiza un lote de búsqueda directa y una recuperación agregada completa de fuentes cuando se emitieron hechos; ningún modelo copia ni selecciona ID de fuente. Sin hechos admisibles se omite el modelo, y un plan sin emisiones omite recuperación/síntesis. Un rechazo tipado de aplicación devuelve `Refused / SafeRefusal` fijo, no prosa arbitraria del modelo; el rechazo nativo del proveedor sigue siendo un error. Se desactivan memoria de archivo del harness, skills, proveedores de modo/tareas y búsqueda web. No se inicializan exportadores/host de telemetría y se desactiva la telemetría de contenido sensible del SDK. Ejecute sin instrumentación automática externa que exporte independientemente contenido del proceso.

## Contrato de salida local (versión de esquema 1)

- `--output` debe ser un `.jsonl` nuevo junto a la entrada. Se comprueban tanto este como `<output>.manifest.json` y se reservan mediante `CreateNew` antes de llamar al modelo. Los artefactos existentes nunca se sobrescriben ni reanudan. Una carrera de reserva puede dejar un archivo reservado vacío; use otro nombre.
- Cada línea JSONL se vacía a disco antes de la fila siguiente. Incluye ID de ejecución/escenario, SHA-256 de bytes de origen, campos/pregunta/ordinal originales ordenados, ámbito/rol observado y cobertura, inicio/fin UTC y milisegundos transcurridos monotónicos, resultado, `TimelineFactInformationResponse` tipada completa, mensajes devueltos, instantánea de coste y tipo/código de error seguro. Los resultados fallidos/cancelados no tienen respuesta. Un `Partial`, `Empty`, `InsufficientEvidence` o `Refused` devuelto es una respuesta, no una excepción de ejecución ni veredicto de corrección. `Refused / SafeRefusal` tiene texto fijo del servidor y hechos/citas/contextos de origen vacíos; conserve esa distinción al reconciliar resultados.
- Un decorador `ICustomAgent` propiedad del ejecutor reenvía la sobrecarga explícita de ejecución estructurada y **acumula los mensajes devueltos entre planificación y síntesis**, incluso entre llamadas `Init` de etapas. Captura texto, nombres/argumentos de funciones de compatibilidad y resultados similares a JSON **antes del acceso diferido al resultado tipado**; esto sobrevive a fallos posteriores de síntesis/procedencia. Search de producción tiene cero herramientas registradas para el modelo, de modo que la recuperación directa del servidor se representa en la respuesta/evidencia final y entrada de síntesis, no mediante mensajes de herramienta fabricados. Un adaptador estructurado/validador de hoja puede rechazar antes de que llegue una respuesta al decorador; esa etapa fallida no tiene mensajes devueltos capturados, mientras que un plan anterior completo permanece capturado. Se excluyen representaciones SDK sin procesar, propiedades adicionales, cabeceras y objetos de excepción. Se marcan tipos de contenido no admitidos; los objetos de carga no admitidos pasan a null. La interfaz no expone mensajes en curso: fallos/cancelación a mitad del agente pueden perder mensajes parciales. No es una transcripción de red ni captura de respuesta cruda del proveedor.
- Las instantáneas de coste son observaciones/estimaciones de producción, no facturas. El uso/coste desconocido permanece null o explícitamente incompleto; una instantánea null significa que no había evidencia de sesión disponible. El manifiesto conserva sesiones de coste observadas por fila sin inventar totales del proveedor.
- El manifiesto adyacente incluye esquema/ID de ejecución, hash/ruta de origen, ámbito/cobertura/modelo iniciales, tiempos UTC, recuentos devueltos/fallidos/cancelados/persistidos/no iniciados y sesiones de coste. Empieza en `Interrupted` y pasa a `Completed` solo cuando todas las filas terminales son duraderas. `Completed` puede incluir fallos de filas. Se actualiza tras cada línea; tras un fallo abrupto el JSONL es autoritativo y la contabilidad del manifiesto puede ir por detrás (o una reescritura del manifiesto puede estar incompleta). Reconcilie antes de evaluar; no hay reanudación ni reintento automático.

## Diagnósticos de citas solo con ID

Las sesiones de producción también emiten `citationDiagnostics` opcionales, capturados tras la operación y la liberación de la sesión para filas devueltas, fallidas y canceladas. Las sesiones heredadas usan null por defecto y omiten este campo; no se pueden reconstruir ID históricos ausentes.

- `available`: ID de hechos copiados, EvidenceIds de contexto, EntryIds explícitamente omitidos, recuentos distintos exactos y truncamiento de evidencia de las **proyecciones reales de entrada de síntesis**, registrados antes de sintetizar. Es null cuando nunca se capturó la disponibilidad de síntesis.
- `observed`: conjuntos separados de GUID citados de hechos/contexto, recuentos de ocurrencias/distintos de GUID válidos, conjuntos/recuentos desconocidos y recuentos de GUID inválidos. La admisión de hoja observa ambos arrays antes del rechazo por pertenencia/contenido; los agentes tipados inyectados tienen una alternativa. La validación repetida reemplaza observaciones, no las incrementa. JSON/sobres mal formados o arrays de citas ausentes/ambiguos dejan la observación no disponible (null), no vacía.
- Cada lista de ID diagnósticos conserva como máximo 128 GUID ordenados, con recuentos exactos sin recortar y `diagnosticClipped`. Los catálogos inmutables reales de pertenencia/enums del esquema **nunca se recortan**. No entran en esta instantánea cadenas inválidas crudas, texto de pregunta/evidencia/modelo ni detalles de excepción. Los mensajes devueltos mantienen el contrato separado de contenido sensible anterior.
- `finalValidationAttempted` significa que se intentó la validación final del **ledger**; `finalLedger` existe solo después de que tuvo éxito. El rechazo temprano de hoja no tiene intento de validación final ni conjuntos finales vacíos fabricados. `publicationAttempted`/`published` distinguen la construcción de la respuesta final del éxito. No se añade validación/lectura adicional.

La síntesis usa enums GUID nuevos y separados para ID de hechos proyectados y EvidenceIds de contexto. Un catálogo vacío mantiene un array obligatorio con elementos GUID tipados y `maxItems: 0`, nunca `enum: []`; la validación de hoja exige `[]` independientemente. La pertenencia de GUID analizados acepta equivalentes en formato D con mayúsculas, mientras los enums emitidos son canónicos. Las guardas de respuesta final permanecen sin cambios. Las pruebas offline de protocolo no establecen aceptación del proveedor en vivo ni calidad semántica de la respuesta.

## Diagnósticos seguros de fallos

El campo opcional `agentFailure` de fila clasifica ahora la **excepción externa terminal de la fila**, incluidas construcción/liberación de sesión, análisis diferido de resultado tipado, revalidación final del ledger y rechazo de síntesis. Las traducciones Search/herramienta conservan internamente las excepciones internas originales; solo proyecciones seguras entran en los artefactos. El decorador sigue relanzando la misma excepción y proporciona evidencia complementaria, sin sustituir el fallo final del dominio. Las filas exitosas omiten `agentFailure`; las filas/diagnósticos antiguos sin los campos aditivos siguen siendo legibles. Las causas históricas ausentes no pueden recuperarse retroactivamente.

Los contratos de error HTTP públicos no cambian: se conservan `error` normalizado, precedencia de captura, presupuestos y reintentos. El resultado aditivo de aplicación `Refused / SafeRefusal` solo se representa como respuesta validada, nunca convirtiendo una excepción de ejecución. HTTP sigue devolviendo los cuerpos/estados fijos originales (403 acceso, 404 ámbito, 409 conflicto de evidencia, 504 plazo, 499 cancelación de solicitud, 502 respuesta inválida); los campos diagnósticos son solo del evaluador, no adiciones a errores HTTP públicos.

| Campo | Vocabulario fijo de salida |
| --- | --- |
| `category` | `Research`, `Synthesis`, `Timeout`, `Evidence`, `Budget`, `Scope`, `Authorization`, `Database`, `Argument`, `InvalidOperation`, `Unsupported`, `HttpProvider`, `Transport`, `Cancellation`, `JsonSchemaParse`, `StructuredResponse`, `Other` |
| `exceptionType` | Etiquetas fijas de dominio/framework en `AgentFailureDiagnostic.cs`, nunca nombres de tipo de ejecución; las subclases de dominio preceden a las bases genéricas |
| `reason` | Códigos de investigación permitidos, enum de rechazo de síntesis, motivos de presupuesto/seguridad de ámbito o diagnósticos fijos de respuesta estructurada (`ResponseSchema`, `ResponseEnvelope`, `ResponseRefused`, `ResponseTruncated`, `ResponseLimit`); motivos presentes desconocidos pasan a `Other`, los no disponibles permanecen null |
| `executionStage` | `Coverage`, `Initialization`, `Model`, `ResultParsing`, `Retrieval`, `Revalidation`, `Synthesis`; `Session` cuando no se observó una frontera Search más precisa |
| `causalChain` | Hasta ocho clasificaciones seguras de exterior a interior, incluido el motivo y metadatos HTTP/proveedor de cada nodo |
| `agentObservation` | Clasificación complementaria opcional del decorador cuando no está ya representada en la cadena terminal |
| `httpStatus` | Estado HTTP 100–599 suministrado por una excepción de cliente/HTTP; de lo contrario null |
| `providerCode` | `invalid_api_key`, `insufficient_quota`, `rate_limit_exceeded`, `model_not_found`; códigos presentes desconocidos pasan a `Other`, los no disponibles permanecen null |

La clasificación principal es la primera excepción reconocida dentro de ocho nodos `InnerException` (solo la primera rama agregada); la cadena acotada también conserva clasificaciones internas. Por tanto, una envoltura terminal de dominio prevalece sobre una observación de cancelación del bucle SDK. Los códigos de proveedor proceden solo de `error.code` del contenido almacenado en búfer de una respuesta SDK existente: máximo 16 KiB, profundidad JSON 16. Contenido ausente/liberado/no almacenado, mal formado o mayor/más profundo deja el código null. No hay inferencia del texto de mensajes, lectura de streams, transporte nuevo, exportador de trazas, solicitud adicional ni reintento. Los mensajes, cuerpos, cabeceras, URI, pilas y objetos de excepción nunca se conservan en el diagnóstico; el JSON de respuesta solo se inspecciona transitoriamente para seleccionar un código fijo.

Esto es evidencia de la frontera del fallo, no un veredicto de causa raíz ni prueba de solicitud/uso físico. Las causas desconocidas permanecen `Other`; la etapa registra dónde apareció el fallo terminal, no necesariamente dónde se originó su causa interna. Un `null` JSON del modelo puede fallar en el análisis diferido del SDK antes de ejecutar predicados de síntesis. La captura de mensajes en curso/crudos sigue sin estar disponible. El texto de fuente/modelo devuelto sigue capturándose como antes, sin ocultarlo por la proyección diagnóstica. Conserve los artefactos anteriores y autorice por separado cualquier nueva ejecución con nombre único; no se añade repetición automática.

Los errores ordinarios de filas se persisten y la ejecución continúa. La pérdida de autorización/ámbito, ausencia de corpus admisible o fallo de base de datos interrumpe tras persistir el fallo activo. Ctrl+C persiste la cancelación activa sin usar su token cancelado para la salida y después se detiene; se cuentan las filas no iniciadas. Los fallos de salida/serialización detienen inmediatamente para evitar trabajo de pago no registrado. No se serializa texto arbitrario de excepciones. Códigos de salida: `0` comprobación previa/descubrimiento exitosos o todas las filas devueltas, `1` argumentos/entrada/configuración inválidos, `2` fallo/interrupción de ejecución, `130` cancelación explícita. Una terminación de proceso no capturable no puede finalizar la contabilidad.
