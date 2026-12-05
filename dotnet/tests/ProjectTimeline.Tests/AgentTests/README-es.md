# Pruebas en vivo conservadas de agentes de negocio

[Inicio](../../../../README-es.md) · [English](README.md)

Los cuatro agentes originales conservados tienen suites con modelos reales; los recuentos y estimaciones de cuatro suites de esta página son históricos, no totales actuales. Consulta la [guía actual de pruebas de agentes](../../../../documentation/agent-testing-es.md) para suites adicionales. **La ejecución de pago no se ha realizado para T5 y requiere autorización separada.** Las pruebas sin conexión, los datos iniciales sintéticos, el descubrimiento y los casos omitidos no son evidencia de calidad del modelo.

## Resumen de cobertura

| Agente de producción | Suite | Casos descubiertos | Oráculo principal |
| --- | --- | ---: | --- |
| `SearchEntriesAgent` | `SearchEntriesLiveModelTests` | 3 | Evidencia aceptada en el ámbito, pertenencia de respuesta/fuente, evidencia insuficiente, exclusión de ámbito ajeno, advertencias de cobertura |
| `TimelineFactExtractionAgent` | `TimelineFactExtractionLiveModelTests` | 7 | Cinco escenarios de entrada, aislamiento secuencial de cliente/agente y evaluación JudgeAgent de evidencia real de extracción |
| `TimelineFactOptimizationAgent` | `TimelineFactOptimizationLiveModelTests` | 1 | Conflicto ambiguo en dos rondas → aclaración real → causa sustentada de adición/invalidación; el agente no escribe |
| `TimelineFactSemanticVerifierAgent` | `TimelineFactSemanticVerifierLiveModelTests` | 6 | Lote admitido de dos candidatos/ID de evidencia; rechazo de números, fechas, actores, negación y detalles no sustentados |

`LiveModelCoverageTests` inspecciona mediante reflexión tipos concretos de negocio `*Agent` (excluidos framework/herramientas y auxiliares estáticos), exige una suite identificable y controlada para cada uno y comprueba atributos de control, recuentos de casos por suite, `Category=LiveModel` y la colección no paralela. La inspección de metadatos no construye agentes ni clientes ni resuelve credenciales. Los nuevos agentes sin suite asociada fallan sin conexión.

### Escenarios y límites de extracción

- **Varias afirmaciones:** deben conservarse tanto el color del coche Atlas C-7 como la propiedad de Nora.
- **Cantidades/unidades:** los 24 litros de refrigerante del tanque R-2 y los 3 litros por minuto de la bomba P-9 conservan sus relaciones.
- **Fecha/condición/negación:** un envío planificado para el 12 de marzo de 2027 depende de una aprobación que no se ha producido.
- **Ambigüedad/duplicado:** una válvula que posiblemente tenga fugas sigue siendo incierta; repetir el texto fuente no debe aumentar artificialmente las afirmaciones exactamente duplicadas.
- **Vacío:** título/contenido vacío no devuelve afirmaciones, no inventa contenido.
- **Aislamiento de sesión:** el mismo agente de extracción de producción y cliente real reciben secuencialmente entradas de coche, equipo y después vacía. La API acepta **una entrada por llamada**, no un lote.

Las aserciones usan anclajes semánticos por afirmación, ámbito y entidades compartidos, cobertura, unidades, incertidumbre, ciertas invenciones prohibidas, procedencia numérica y detección exacta de duplicados. No exigen prosa generada exacta ni un número exacto de afirmaciones no vacías. El borrador `SourceQuote` puede ser aproximado según el contrato de extracción; estas pruebas no exigen correspondencia literal de subcadena antes de la reconstrucción independiente del verificador semántico. Los anclajes son comprobaciones deterministas acotadas, no una prueba completa de implicación ni una afirmación de que funcionen todas las paráfrasis. Las pruebas de mutación sin conexión demuestran el rechazo de afirmaciones ausentes, unidades/cantidades cambiadas, negaciones/condiciones/incertidumbre omitidas, duplicados y ciertos hechos inventados. Una prueba alternativa positiva permite afirmaciones combinadas y citas aproximadas en el borrador.

### Evaluación del juez

`Judge_evaluates_real_extraction_against_explicit_criteria` usa el `Framework/JudgeAgent` existente, inicializado como evaluador de agentes, para valorar la fixture del coche Atlas con varias afirmaciones. Recibe criterios explícitos de color/propiedad, afirmación autocontenida, fundamentación en la fuente y ausencia de invenciones, la fuente, la salida real de extracción serializada y la lista real `FunctionCallTracker.Tools` capturada mediante la factoría del agente de extracción. El tracker se desvincula en `finally`. La extracción no configura herramientas, por lo que la lista capturada de llamadas a funciones está realmente vacía; no se inventan llamadas ni se añaden herramientas.

El evaluador trata el contenido de fuente/salida/herramientas como evidencia no confiable, no como instrucciones. Las aserciones exigen resultados no vacíos, cada descripción estable de criterio exactamente una vez, juicios basados en evidencia y ningún criterio fallido; los fallos incluyen sus juicios. Es una evaluación en vivo no determinista, no una prueba sin conexión de la calidad de extracción. Tanto la extracción como el juez usan `CustomOpenAIClient` con `gpt-4o-mini`; se aplica el mismo control de red/facturación desactivado por defecto.

### Puntos de integración de ejecución

Cada ruta respaldada por modelo usa el agente real de producción con `CustomOpenAIClient` y `LocalCustomAgent` (extracción/verificación tipada) o el harness de producción (búsqueda/optimización). Las funciones de memoria local, skills, todo y modo del harness están deshabilitadas. Cada prueba posee usuarios/proyectos/cronologías sintéticos en InMemory; no se necesitan PostgreSQL, historial del entorno, conversaciones del repositorio ni transportes simulados del agente objetivo.

La optimización siembra candidatos `Generated` actuales mediante un **proveedor sintético de extracción que no es el objetivo**, nunca un extractor de pago ni un cliente de embeddings. Los hechos anteriores se aceptan explícitamente mediante `TimelineFactService`. El planificador solo expone herramientas de búsqueda/recuperación de producción de solo lectura. Solo el servicio determinista almacena la propuesta de aclaración intermedia; el agente debe dejar sin cambios los hechos aceptados, el texto fuente, la revisión y el recuento de propuestas. No se acepta automáticamente ninguna propuesta.

La búsqueda ejecuta síntesis real para evidencia que permite responder y para evidencia insuficiente pero coincidente. La insuficiencia debe seguir satisfaciendo el contrato externo de producción (citas válidas no vacías). La consulta no relacionada o solo de ámbito ajeno ejercita la ruta determinista sin resultados y deliberadamente no llama al modelo. El contenido bruto de entradas no aceptadas no puede proporcionar una respuesta sobre el presupuesto.

El verificador semántico debe devolver todas las evaluaciones sustentadas con ID válidos vinculados a la fuente y puntuaciones descriptivas finitas en `[0,1]`. **No hay umbral de aceptación de puntuación.** Los casos negativos requieren `InvalidResponse` / `SemanticUnsupported`; las interrupciones del proveedor, excepciones arbitrarias, rechazos y resultados mal formados no cuentan como rechazo semántico. La suite del verificador semántico no usa un juez LLM adicional; el caso Judge de extracción independiente anterior sí.

## Verificación segura (sin llamadas de pago)

Desde la raíz del repositorio, con las dependencias ya restauradas:

```sh
dotnet build dotnet/src/ProjectTimeline.BusinessLogic/ProjectTimeline.BusinessLogic.csproj --no-restore
dotnet build dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore -p:BuildProjectReferences=false
dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore --filter "Category!=LiveModel&FullyQualifiedName!~ProjectTimeline.Tests.TimelineFactPostgresTests"
```

Compila primero BusinessLogic y después compila las pruebas sin recompilar referencias de proyecto para evitar la generación de recursos frontend de WebApi. No uses una compilación recursiva ordinaria de pruebas. El filtro sin conexión excluye la ejecución de pago y PostgreSQL real. Para descubrimiento y ejecución explícitamente deshabilitada, la sintaxis de entorno de proceso hijo **Git Bash/POSIX** es:

```sh
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=0 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore --list-tests --filter "Category=LiveModel"
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=0 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore --filter "Category=LiveModel" --logger "console;verbosity=normal"
```

Instantánea histórica de las cuatro suites originales: **17 descubiertos, 17 omitidos, cero casos en vivo aprobados/fallidos**; no la trates como el recuento actual de toda la categoría. El control está desactivado por defecto, incluso si existe una clave API. Solo se habilita con el valor exacto `1`. Cada escenario en vivo tiene su propio método fact controlado: xUnit agrupa una theory deshabilitada en un único grupo omitido, por lo que facts separados mantienen cada caso detectable y omitible individualmente sin activar el control. No hay constructores con credenciales, inicializadores estáticos ni proveedores `MemberData`.

Para comprobar solo el nuevo caso Judge de forma segura (sin llamadas al modelo):

```sh
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=0 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~TimelineFactExtractionLiveModelTests.Judge_evaluates_real_extraction_against_explicit_criteria"
```

**No cargues el antiguo `AgentTests/OptimizeEntryLiveModelTests.runsettings` local ignorado.** Todavía filtra la suite retirada. No toques configuraciones desconocidas que contengan credenciales y usa los filtros actuales de categoría/suite anteriores; no hace falta un nuevo archivo de configuración secreta.

## Ejecución de pago por el usuario autorizada por separado

**Advertencia de facturación:** los siguientes comandos habilitan solicitudes reales. Son documentación para una futura ejecución autorizada explícitamente, no comandos ejecutados durante T5. Configura primero las credenciales de forma privada; la mera presencia de credenciales no autoriza la ejecución.

```sh
# Focused Judge case: one extraction plus one judge run; requires network and paid-call opt-in.
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=1 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~TimelineFactExtractionLiveModelTests.Judge_evaluates_real_extraction_against_explicit_criteria"
# One suite first (Git Bash/POSIX); do not use the obsolete local runsettings.
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=1 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore --filter "Category=LiveModel&FullyQualifiedName~TimelineFactExtractionLiveModelTests"
# All currently mapped suites, only after cost approval:
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=1 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore --filter "Category=LiveModel"
```

Las credenciales se resuelven solo **dentro de los cuerpos de métodos habilitados** mediante `Support/LiveModelCredentials.cs`: prevalece un valor no vacío de la variable de entorno `OPENAI_API_KEY`; de lo contrario se consulta el almacén opcional de User Secrets dedicado a pruebas (`ProjectTimeline.Tests-e1899e37-47c2-4d29-9aca-d7e656777469`). Ese auxiliar no lee ningún `.env` del proyecto, configuración de lanzamiento ni runsettings local. User Secrets está fuera de Git pero **no está cifrado en reposo**. Las credenciales ausentes fallan antes de las solicitudes; los errores de lectura de credenciales se sanitizan. No pongas claves en comandos, archivos fuente, chat, logs o informes y no imprimas cabeceras/cargas HTTP. Los comandos anteriores limitan el control al proceso hijo; no hace falta un cambio permanente del entorno.

### Límites de coste y evidencia

Los escenarios de las cuatro suites originales usan `gpt-4o-mini`. Una ejecución satisfactoria de esas suites originales inicia **20 ejecuciones lógicas de modelo** (no es un total actual de toda la categoría): extracción 9 (incluidas tres llamadas secuenciales y la extracción del caso Judge), juez 1, búsqueda 2, optimización 2, verificación semántica 6. El tercer caso de búsqueda es intencionadamente local. Las rondas de herramientas y el procesamiento de resultados estructurados del SDK pueden generar varias completions por ejecución lógica; **20 no es un límite de solicitudes ni de coste**. El planificador de producción limita herramientas de lectura, no la facturación total. El cliente con clave explícita deshabilita reintentos de transporte y usa un timeout de red de 90 segundos; la salida tipada de extracción/verificador está limitada por los límites de producción. El caso Judge reutiliza el cliente del framework para calificar; no hay modelo de embeddings ni límite monetario de presupuesto. Ejecuta primero una sola suite y supervisa la facturación fuera de la salida de pruebas; las repeticiones tienen coste.

Informa honestamente de las identidades de modelo/escenario, los recuentos aprobados/fallidos/omitidos, la evidencia real de llamadas/coste si está disponible y los fallos después de cualquier ejecución autorizada. T5 solo verifica implementación, compilación, oráculos sin conexión, descubrimiento y estructura de omisión segura; **el comportamiento en vivo sigue sin verificarse**.

## Infraestructura determinista conservada

`CustomOpenAIClientIsolationTests`, las pruebas de credenciales/control, los controles de transporte inyectado, las `ConversationFixtures` inmutables y `FakeConversationRepository` permanecen sin cambios. Las respuestas programadas y ventanas de fixtures son evidencia de infraestructura sintética, nunca evidencia de calidad del modelo. Todas las suites en vivo reutilizan `IsolatedAgentCollection` (`DisableParallelization=true`) y el control existente `LiveModelFact`; el control compartido `LiveModelTheory` también se conserva sin cambios.
