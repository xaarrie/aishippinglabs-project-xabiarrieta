# JudgeTestRunner

[Inicio](../../../README-es.md) · [English](README.md)

Desde la raíz del repositorio, consulta la ayuda sin conexión:

```sh
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- --help
```

Elige una suite y un ID de prueba nuevo. El ejecutor captura una respuesta por caso, crea una entrada Human sin calificar para revisión **manual** y juzga esa misma respuesta capturada para la entrada LLM. Nunca realiza la calificación Human por ti.

Considera la captura y el juicio como pasos separados: el agente objetivo produce una respuesta y un juez evalúa esa respuesta guardada frente al escenario. Comparar las calificaciones humanas y del LLM solo es útil después de que una persona haya proporcionado una calificación humana; una entrada sin calificar no es un veredicto negativo. La evaluación de un juez es otra salida de modelo, no una prueba de que la respuesta sea cierta. Los fallos técnicos pueden dejar huecos en vez de una calificación de calidad.

El `JudgeAgent` del framework es un evaluador independiente usado por las pruebas de agentes, no el verificador semántico de producción. Construye un prompt a partir de criterios, la salida anterior y los nombres y argumentos formateados de las llamadas a herramientas, y solicita comentarios estructurados. Se crea sin herramientas propias. Sus comentarios incluyen juicios por criterio y una evaluación global; deben leerse junto con su evidencia, no tratarse como garantía independiente de corrección.

| Suite | CSV de escenarios bajo `Evaluations/` |
| --- | --- |
| `extraction` | `extraction_evaluation_scenarios.csv` |
| `validation` | `fact_validation_evaluation_scenarios.csv` |
| `search` | `search_facts_evaluation_scenarios.csv` |
| `reconciliation` | `reconciliation_judgment_scenarios.csv` |
| `isolated-reconciliation` | `isolated_reconciliation_scenarios.csv` |
| `regeneration` | `regeneration_scenarios.csv` |
| `guided-pair` | `guided_pair_judgment_scenarios.csv` |

Define `OPENAI_API_KEY` en el entorno de lanzamiento, o pasa `--config-file <path-to-web-config.json>` para cargar explícitamente la misma configuración JSON que la aplicación web. El archivo puede proporcionar `OPENAI_API_KEY` y la clave anidada `ConnectionStrings:ProjectTimeline`; las variables de entorno prevalecen y la segunda se asigna a `ConnectionStrings__ProjectTimeline`. Como alternativa, pasa un `launchSettings.json` explícito: la aplicación selecciona el único perfil cuyo `environmentVariables` contiene `OPENAI_API_KEY` y lee `ConnectionStrings__ProjectTimeline` del mismo perfil si está presente. Se rechazan varios perfiles que contengan la clave por ser ambiguos, incluso si sus valores coinciden; no se elige ningún perfil. Si no existe tal perfil, la clave sigue ausente salvo que la proporcione el entorno. Solo la aplicación lee el archivo. Nunca incluyas valores de credenciales en argumentos o salida. Por ejemplo:

```sh
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- reconciliation --test-id example --config-file "<path-to-web-config.json>"
```

La extracción y la validación no necesitan ámbito de búsqueda ni base de datos. Para búsqueda, sustituye los ID ilustrativos por tu ámbito autorizado; las respuestas ausentes requieren una conexión autorizada de solo lectura a la base de datos. Obtén un ámbito autorizado de tu administrador de bases de datos.

```sh
# Evaluations/extraction_evaluation_scenarios.csv
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- extraction --test-id example --evaluations-root Evaluations
# Evaluations/fact_validation_evaluation_scenarios.csv
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- validation --test-id example --evaluations-root Evaluations
# Evaluations/search_facts_evaluation_scenarios.csv
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- search --test-id example --evaluations-root Evaluations --actor-id 11111111-1111-1111-1111-111111111111 --timeline-id 22222222-2222-2222-2222-222222222222 --expected-project-id 33333333-3333-3333-3333-333333333333
```

## Referencias de evidencia de verificación

El verificador semántico recibe referencias cortas de evidencia limitadas a una invocación. Las referencias de evaluación y aclaración se resuelven mediante búsqueda exacta antes de las comprobaciones existentes de procedencia. Las referencias de otra invocación y los ID alterados o abreviados siguen siendo inválidos; no se reparan. Los ID canónicos exactos pertenecientes al origen actual siguen aceptándose por compatibilidad.

Los resultados públicos de verificación, las respuestas de evaluación y los comentarios persistidos conservan los ID canónicos completos. El callback original de transmisión permanece sin cambios en `FactAttemptCapture` y en la telemetría nativa; las filas de informe satisfactorias conservan su contrato existente de no copiar diagnósticos. La semántica de respuesta de extracción y las barreras de admisión de callbacks permanecen sin cambios. En cambio, la captura nativa bruta de solicitudes/respuestas, cuando está habilitada, registra las referencias reales de transmisión: no compares directamente los ID cortos de un callback bruto con los ID canónicos de evidencia almacenada. Los presupuestos, la política de reintentos y los archivos históricos de evaluación no cambian. Las pruebas sin conexión verifican vinculación y compatibilidad; no demuestran una mejora de la tasa de éxito de modelos en vivo.

## Trazado opcional de Logfire

El trazado está deshabilitado salvo que se proporcionen tanto `Logfire__Endpoint` como `Logfire__Token`. Usa un token de **escritura** bruto de Logfire y un endpoint HTTPS `/v1/traces` de la UE o EE. UU. `Logfire__ServiceName` es opcional; acepta letras ASCII, dígitos, puntos, guiones y guiones bajos. No se usa una clave de lectura para exportar ni consultar. Las variables de entorno prevalecen sobre `Logfire:Endpoint`, `Logfire:Token` y `Logfire:ServiceName` de un archivo JSON proporcionado explícitamente. Para un perfil de lanzamiento seleccionado, usa `Logfire__Endpoint`, `Logfire__Token` (o `LOGFIRE_TOKEN`) y `Logfire__ServiceName` en ese perfil. La configuración raíz de Logfire prevalece sobre la del perfil. El ejecutor no descubre implícitamente otro archivo: proporciona los demás valores en el entorno cuando el único archivo explícito no los contenga.

Define `DOTNET_ENVIRONMENT=Development` en el proceso de lanzamiento para capturar prompts de sistema/usuario, llamadas y argumentos de herramientas, resultados de herramientas y respuestas de asistente/sesión. Development usa el límite compartido de exportación que sanitiza credenciales y falla de forma segura, y límites elevados del SDK solo para datos sintéticos. Se pasa explícitamente una política inmutable a las factorías de destino y juez; no se usa un interruptor de captura global al proceso.

La captura de contenido está activada por defecto en Development. Define `Logfire__CaptureAgentContent=false` para desactivarla; los demás entornos mantienen deshabilitada la captura mediante este ejecutor incluso cuando el ajuste es true. El archivo de configuración explícito también acepta `Logfire.CaptureAgentContent` en la raíz (booleano o cadena booleana) o `Logfire__CaptureAgentContent` del perfil seleccionado (cadena); el entorno prevalece sobre la raíz y esta sobre el perfil. Los valores booleanos inválidos fallan antes del despacho sin mostrar el valor. Esto no lee `DOTNET_ENVIRONMENT` del archivo de configuración ni migra ejecuciones históricas.

Los atributos nativos `gen_ai.system_instructions`, `gen_ai.input.messages`, `gen_ai.output.messages` y los atributos de nombre/argumentos/resultado del span `execute_tool` transportan el contenido. Sigue los enlaces a padres desde la sesión o la fase de captura/juicio. Se ocultan las credenciales configuradas y los patrones de credenciales reconocidos; no es un detector general de contenido empresarial sensible arbitrario. Los valores predeterminados existentes sin captura para adaptadores independientes de hechos/comparación/búsqueda no cambian salvo que se proporcione una política explícita. El ejecutor emite spans de ejecución, suite, caso y fase de captura/juicio; el ID de ejecución se genera, no es el ID de prueba. El proveedor se vacía y libera al completar, fallar o cancelar. La exportación es de mejor esfuerzo y no reintenta una invocación del juez ni cambia los resultados guardados.

La raíz predeterminada es `./Evaluations`. El modo de juez gestionado reutiliza las respuestas capturadas y captura las que faltan antes de juzgar. La primera invocación congela todos los CSV para el ID de prueba; los ejecutores subyacentes son responsables de los artefactos y la comprobación previa. Códigos de salida: 0 éxito, 2 argumentos inválidos o fallo técnico, 130 cancelación. Una selección ausente o desconocida muestra un diagnóstico y la ayuda sin ejecutar una suite.

Los fallos del sistema de archivos en búsqueda gestionada devuelven salida 2 con `reason=IO`, un código de error nativo numérico y una etiqueta de operación de la lista permitida (`Unknown` cuando no está disponible). No se imprimen mensajes de excepción, rutas ni datos arbitrarios de excepción. Los resultados anteriores se conservan; no hay reintento automático. Este diagnóstico no establece la causa de ejecuciones antiguas que solo registraron fallos genéricos.

Las nuevas ejecuciones gestionadas conservan `run.log.json` como manifiesto estable y almacenan el estado actual en registros inmutables bajo `.run-state/`. Usa `EvaluationTestRun.ReadLogSnapshotAsync` o `ReadLogSectionAsync` para inspeccionar el estado lógico; leer solo el manifiesto no muestra las fases posteriores. Las ejecuciones v1 heredadas conservan su comportamiento mutable de `run.log.json`.

Los nuevos fallos de captura de búsqueda gestionada conservan un `FailureCode` opcional en el estado lógico de ejecución: `BudgetExceeded`, `Timeout`, `RateLimited`, `InvalidResponse`, `Unavailable` para excepciones normalizadas del proveedor, o `CaptureFailed` en los demás casos. Nunca se guardan mensajes de excepción ni datos de diagnóstico arbitrarios. Los nuevos fallos también conservan un `FailureDiagnostic` opcional construido con el mapeador existente de diagnósticos permitidos: categoría, tipo de excepción conocido, cadena causal acotada y códigos HTTP/del proveedor/del dominio reconocidos cuando están disponibles. `ExecutionStage` se incluye solo cuando la operación lo atribuye; una etapa desconocida se omite, nunca se adivina. No se conservan mensajes de excepción, trazas de pila, nombres de tipos arbitrarios ni cargas útiles. Los registros históricos no se enriquecen retroactivamente.

La salida pública de fallo sigue siendo `CaptureFailed`; reabrir cualquier intento fallido sigue requiriendo un nuevo ID de prueba y nunca repite la llamada. Los registros históricos sin este campo siguen siendo válidos y sus causas siguen siendo desconocidas. La salida 2 también puede significar que la suite terminó con huecos de captura, no necesariamente una interrupción fatal.

Los subcomandos heredados `search-evaluate` y `search-judge`, los archivos arbitrarios de entrada/comparación y los modos de calibración no están expuestos por este ejecutor. Los datos históricos permanecen intactos.

## Diagnósticos de fallos de publicación de búsqueda

La búsqueda gestionada emite un evento de actividad `search.execution.failure` de mejor esfuerzo sin cambiar los mensajes de consola ni los códigos de salida. Los campos usan vocabularios cerrados: categoría (`IO`, `AccessDenied`, `Other`), fase (`HumanPublication`, `LlmPublication`, `Unknown`), operación atómica de la lista permitida, un código nativo numérico opcional y destino (`Human`, `Llm`, `RunLog`, `Unknown`). Solo los nombres de archivo conocidos exactos se asignan a un destino; las rutas y valores inesperados se asignan a `Unknown`. Los eventos anteriores sin destino siguen siendo legibles como `Unknown`. La cancelación no se notifica como fallo de publicación. Nunca se incluyen mensajes de excepción, rutas, cargas útiles ni metadatos arbitrarios de excepción.

Un listener debe observar las actividades de caso y suite, no solo la raíz. `SearchExecutionFailureDiagnostic.Observe` valida los campos del evento y aísla los fallos del observador. El lanzador puntual bajo `odd/evidence/facts-only-search/` conserva el primer evento validado como metadato opcional de invocación `failureDiagnostic`; nunca persiste los flujos de consola capturados. Sin una actividad que escuche, los diagnósticos no están disponibles en lugar de inventarse. Los metadatos históricos de invocación sin este campo siguen siendo válidos.

Estos diagnósticos no reparan publicaciones pendientes, cambian las escrituras atómicas ni la recuperación, reintentan proveedores ni repiten evaluaciones. Un archivo de rol pendiente puede contener sus nuevos bytes mientras el registro de transacciones todavía contiene el hash anterior; conserva ese estado hasta una recuperación autorizada por separado.
