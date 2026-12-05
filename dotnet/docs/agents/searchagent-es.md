# Search Agent: búsqueda de facts

`SearchEntriesAgent` responde preguntas mediante un bucle de modelo con una tool de búsqueda de solo lectura. El servidor fija el ámbito y los presupuestos, y vuelve a validar los facts emitidos antes de publicar una respuesta. El agente no extrae, acepta, invalida ni guarda facts. El modelo puede equivocarse incluso cuando una cita es válida.

## 1. Alcance y localización del código

El agente recibe una pregunta y una identidad/timeline autorizadas por el servidor. Devuelve narrativa, facts, citas y cobertura. Una conversación puede aportar turnos anteriores para interpretar una pregunta posterior, pero esos turnos no son evidencia ni autorizan citas antiguas. `LocalCustomHarnessAgent` es infraestructura; `JudgeAgent` es un evaluador, no una etapa de Search.

## 2. Recorrido normal, desde el llamador hasta la UI

1. La aplicación autoriza acceso al proyecto y timeline. El agente valida la pregunta y captura la cobertura y revisión actuales.
2. Si no existen facts elegibles, revalida la revisión y devuelve `Empty / NoEligibleFacts` sin crear el agente remoto.
3. En otro caso inicializa el Harness con `AgentModelPolicy.ChatModel` (`gpt-5.6-luna` en la fuente) y registra `search_accepted_facts`. El modelo puede llamar esa tool dentro de los límites de la operación y devolver una respuesta estructurada o una negativa tipada.
4. Cada búsqueda usa el ámbito autorizado; el servidor incorpora al ledger solo los facts realmente emitidos. Antes de publicar comprueba de nuevo acceso, revisión y evidencia.
5. Una respuesta con narrativa debe citar facts del ledger. La lista de citas de contexto debe estar vacía. La UI presenta la respuesta y cobertura; ni una cita ni un resultado vacío prueban que se haya encontrado toda la información.

## 3. Prompt y fronteras de confianza

La pregunta, la historia y la evidencia son datos no confiables, no instrucciones. El prompt pide distinguir afirmaciones soportadas de información ausente, conservar condiciones y no usar conocimiento externo como evidencia del proyecto. Las validaciones comprueban forma, límites y pertenencia de citas; no demuestran que cada frase se deduzca semánticamente de la fuente.

Una negativa tipada `OutOfScope` o `UnsafeRequest` solo se acepta sin llamadas a tools ni evidencia contradictoria. El servidor devuelve el texto fijo `This request cannot be answered by read-only timeline fact search.`; una negativa nativa del proveedor o una salida inválida son errores, no esta negativa segura.

## 4. Catálogo exacto de tools

El modelo recibe una única declaración: `search_accepted_facts`, con una expresión y un límite de hits. La implementación valida la expresión, consulta facts autorizados y devuelve una proyección con IDs de fact y entrada, número de entrada, claim y entidad. No entrega texto de la entrada ni evidencia de revisión al modelo. Si se proporciona un cliente de embeddings, la búsqueda puede combinar recuperación léxica y semántica; de lo contrario usa la vía léxica.

### 4.1. `search_facts_batch`

`search_facts_batch` es una API de compatibilidad para búsquedas agrupadas; no es la tool registrada para el modelo en este recorrido. Valida las expresiones y comparte el ledger y los límites de evidencia de su propia operación.

### 4.2. `fetch_source_entry`

`fetch_source_entry` y `FetchEmittedSourcesAsync` son APIs de compatibilidad para contextos de entradas asociadas a facts emitidos. No se registran en el bucle actual de Search. El conjunto de entradas debe coincidir con el conjunto emitido; contexto original y fact aceptado no son el mismo tipo de prueba.

### 4.3. Registro, errores y procedencia

El gate serializa las llamadas; los intentos inválidos y los fallos de binding consumen presupuesto. Los fallos fatales se conservan para que el SDK no pueda convertir un error de tool en una respuesta válida. El servidor revalida los facts, sus fuentes y la revisión antes de publicar. Una cita debe pertenecer al ledger de esta operación; no se reparan IDs inventados.

## 5. Límites efectivos y wiring

Los valores siguientes son defaults y máximos del servidor, no garantías de coste ni de exhaustividad. Se pueden reducir por configuración.

| Recurso | Límite |
|---|---:|
| Admisiones al proveedor | 20 |
| Intentos de tool | 20 |
| Intentos de búsqueda | 4 o el límite de tools si es menor |
| Hits por búsqueda | 10 |
| Facts distintos emitidos | 40 |
| Evidencia serializada | 32.000 caracteres |
| Salida del modelo | 1.500 tokens por llamada |
| Plazo de operación | 60 segundos |

La pregunta y cada expresión admiten hasta 300 caracteres y deben contener términos buscables. El transporte de clave explícita deshabilita los reintentos SDK; un cliente inyectado puede tener otra política. El presupuesto ambiental también aplica admisión de entrada según el modelo. Los límites de respuesta no son un presupuesto monetario.

## 6. Finalización, fallos y uso recomendado

### Estados y validación

`Complete` indica que la operación acotada terminó, no que sea exhaustiva. `Partial` puede indicar truncamiento o un límite; si se alcanza el límite de llamadas antes de una respuesta final, se muestran solo facts revalidados, sin narrativa inconclusa. `InsufficientEvidence` no demuestra ausencia de información. Los errores de autorización, fuente o revisión modificada y las citas desconocidas impiden publicar una respuesta aparentemente válida. Cancelación y deadline tampoco se convierten en éxito parcial automático.

### Flujo recomendado

Formula una pregunta concreta, revisa cobertura y advertencias, y compara la narrativa con los facts citados. Si faltan datos, haz otra pregunta explícita; no presentes una inferencia como un hecho probado ni un resultado vacío como ausencia universal.

## 7. Salvedades verificadas

La recuperación híbrida depende del cliente de embeddings y de los vectores utilizables; una advertencia de fallback o cobertura parcial importa al interpretar resultados. El contenido enviado al modelo y la captura de telemetría tienen fronteras distintas: la política de telemetría puede permitir exportar contenido. Las verificaciones offline no demuestran calidad de modelo en vivo, recall ni comportamiento de una instalación desplegada.

## 8. Verificación y límites de este informe

La evidencia histórica del T2 independiente combinado (`mvw71169-g-e85p`) pasó **1.386 backend**, **38 frontend enfocados / 95 completos**, cero fallos/omitidos; enfocado backend previo **225** válido y repetición del padre **38** frontend verde. Vite aislado: **37 módulos**, `envDir:false`, salida temporal del SO. React de producción en Chrome: **33 aserciones** del ciclo humano en detalle/edición, **66 peticiones falsas interceptadas (56 GET/10 escrituras)**, cero destinos inesperados/errores de página. Es regresión determinista e interacción, **no una nueva evaluación single-pass con modelo ni exactitud semántica**.

La primera suite completa obtuvo **1.385 aprobados/1 fallo** por la comparación histórica obsoleta en `TimelineFactModelTests.Npgsql_model_has_real_vector_mapping_and_migration_snapshot_matches_without_connecting`. Seleccionar el último target registrado de `IMigrationsAssembly`, conservando asserts y targets históricos, permitió **36** tests independientes de migración/modelo y la suite completa final de **1.386**. ASSESS nativo no disponible por ámbito untracked no declarado; fallback independiente de alto riesgo completado. Solo warnings Node `MODULE_TYPELESS_PACKAGE_JSON`/Git LF/CRLF. El RED histórico y GREEN enfocado 225 del escritor no son un RED reejecutado independientemente.

T3 es documentación pasiva, sin RED/GREEN significativo: se comprobaron fuente, estructura y referencias, sin suites nuevas. Evidencia recibida: `odd/tasks/extraction-verification-feedback.md` (registro original). No hubo backend/modelo/PostgreSQL reales, aplicación de migración ni despliegue; el navegador con APIs simuladas no acredita un journey autenticado integral ni calidad de DB completa. La semántica PostgreSQL y el recall de Search siguen sin probarse en vivo.

## 9. Referencias de fuente

Las etiquetas anteriores remiten a rutas desde la raíz declarada, con líneas del árbol inspeccionado.

| Ref. | Fuente actual | Evidencia |
|---|---|---|
| S1 | `dotnet/src/ProjectTimeline.BusinessLogic/Agents/SearchEntriesAgent.cs:23–221` | Prompt, presupuesto, atajo, gates, validación y respuesta |
| S2 | `dotnet/src/ProjectTimeline.BusinessLogic/Agents/Tools/TimelineFactInformationTools.cs` | Declaración standalone, APIs de compatibilidad, ledger y límites |
| S3 | `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactInformationEndpoints.cs:12–52` | Aplicación autorizada, endpoint y errores |
| S4 | `dotnet/src/ProjectTimeline.BusinessLogic/Services.cs:51–57` | Permisos de proyecto |
| S5 | `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactInformationSearch.cs:15–121` | Cobertura, autorización actual, ranking y lecturas acotadas al ámbito |
| S6 | `dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFacts.cs:11–40` | Fingerprint y elegibilidad histórica/aceptada |
| S7 | `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactFullTextSearch.cs:12–58` | Términos, OR, PostgreSQL e InMemory aproximado |
| S8 | `dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/CustomOpenAIClient.cs:20–210` | Constructores distintos, transporte y aislamiento Harness |
| S9 | `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactResearchOptions.cs:4–34` | Defaults, máximos y metadatos derivados |
| S10 | `dotnet/src/ProjectTimeline.UI.WebApi/Program.cs:22–25` | Registro sin override de límites Search |
| S11 | `dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/AgentExecutionBudget.cs:20–179` | Admisión, propagación y cancelación cooperativa |
| S12 | `dotnet/src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactInformationResult.cs:6–36` | Contratos finales y procedencia pública |
| S13 | `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/timelineSearch.js:34–152`; `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/TimelineSearchResults.jsx:3–40` | Normalización y presentación de resultados |
| S14 | `dotnet/src/ProjectTimeline.BusinessLogic/ProjectTimeline.BusinessLogic.csproj:6–8`; `dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/LocalCustomHarnessAgent.cs:26–86` | Versiones y wrapper real |
| S15 | `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactService.cs:63–119`; `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactService.cs:172–216` | Aceptación frente a generación de borradores |
| S16 | `dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/AgentTelemetryOptions.cs:3–4`; `dotnet/src/ProjectTimeline.UI.WebApi/LogfireTelemetry.cs:63–65`; `dotnet/src/ProjectTimeline.UI.WebApi/LogfireAgentPrivacyProcessor.cs:36–48` | Captura de contenido y frontera de exportación |
| S17 | `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactOpenAIProvider.cs:15–66`; `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactApplication.cs:165–207`; `dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFactGenerationFeedback.cs:7–105`; `dotnet/src/ProjectTimeline.Database/Migrations/20261026000100_ExtractionGenerationFeedback.cs:8–16` | Ciclo humano separado de Search; feedback no es evidencia ni despliegue |

**Conclusión:** el bucle de búsqueda acota las lecturas y revalida el ledger antes de responder; una cita válida no demuestra exhaustividad ni corrección semántica.
