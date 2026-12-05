# Reconciliación acotada por tokens y revisión manual

La sección aislada por fact describe una ruta distinta de la del planificador de propuestas. Las secciones del planificador de propuestas
y sus mediciones conservan evidencia de puntos de control históricos, no una validación integrada actual.
El código actual del optimizador selecciona `AgentModelPolicy.ChatModel`, actualmente `gpt-5.6-luna`
(`dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactOptimizationAgent.cs` y
`dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/AgentModelPolicy.cs`). Las cifras históricas de capacidad
y calibración del modelo indicadas abajo no deben aplicarse a ese modelo sin nueva evidencia.

## Reconciliación aislada por fact

Los Drafts y las aclaraciones de facts usan el mismo bucle de búsqueda y juicio acotado a la entrada, separado del planificador de propuestas descrito más abajo. Una aclaración primero regenera su fact actual a partir de la explicación y la fuente actuales, conservando su ID; la afirmación regenerada guía la búsqueda. Cada ejecución comienza con estado nuevo de agente y herramientas, sin reproducir conversaciones ni historiales de respuestas anteriores. Las comprobaciones existentes de auditoría y fuente/versión permanecen en el servidor.

El modelo puede intentar como máximo cuatro búsquedas, incluidos intentos inválidos. Cada una devuelve como máximo diez facts Accepted efectivos, con un máximo de 40 facts distintos por operación. Solo pueden seleccionarse ID realmente devueltos y cada resultado se revalida antes de la transacción protegida existente. La búsqueda léxica acotada no es exhaustiva. Los fallos de proveedor, herramientas y presupuesto no autorizan la aceptación.

## Planificador de propuestas separado

El planificador congela la fuente, identidades de extracción, respuestas reales e historial efectivo; comprueba previamente los lotes relacionados; ejecuta **conversaciones secuenciales independientes**; valida cada prueba original; y ensambla un borrador. Las intenciones conocidas y competidoras de destino/sustitución reciben ahora una adjudicación acotada y limitada a selección antes de la revalidación final.

## Ruta de revisión

1. Genera los candidatos actuales y solicita la reconciliación. La planificación nunca activa facts.
2. Los componentes resueltos conservan solo las operaciones válidas seleccionadas. Los componentes no resueltos eliminan sustituciones, invalidaciones y el cierre de dependencias disputados, conservando el subconjunto no disputado y preguntas veraces sin responder sobre las intenciones.
3. Inspecciona la propuesta pendiente única. Las preguntas sin responder bloquean **Accept manual antes de cualquier modificación de facts activos**; un subconjunto ejecutable no autoriza a aceptar una parte.
4. Envía respuestas humanas reales indexadas y vuelve a planificar. Las respuestas siguen siendo evidencia literal, no autoridad de resolución. La incertidumbre persistente produce preguntas de seguimiento distintas sin responder, no respuestas humanas escritas por el modelo.
5. Acepta explícitamente una propuesta lista. Siguen aplicándose las protecciones existentes de aceptación atómica, permisos, revisión, fuente y procedencia.

R1 proporciona admisión por solicitud y transporte de revisión con cero reintentos; R2 proporciona una instantánea congelada y prueba literal acotada; R3 proporciona lotes independientes y ensamblaje que prioriza los originales. La adjudicación usa esos mismos recursos de operación y no cambia esquemas públicos, SQL ni registros duraderos. El cierre de relaciones conocidas **no es descubrimiento exhaustivo de contradicciones semánticas**.

## Activación explícita alrededor de una operación

El planificador de revisión inicia un presupuesto de ejecución compartido mediante `AgentModelPolicy.InputBudget()`, que proporciona un techo máximo de entrada separado. El ejemplo siguiente ilustra un ámbito genérico propiedad del llamador, no los valores configurados del planificador de revisión. Véanse `TimelineFactReviewPlanner.cs` y `AgentModelPolicy.cs`.

Usa un agente creado por `CustomOpenAIClient.CreateAgent` o `CreateHarnessAgent`. La inicialización puede preceder al ámbito de operación:

```csharp
using var operation = AgentExecutionBudget.Start(
    new AgentExecutionBudgetOptions(6, 4096, TimeSpan.FromSeconds(60))
    {
        InputBudget = new AgentInputBudgetOptions(
            ContextWindowTokens: 32768, SafetyMarginTokens: 2048)
    }, requestCancellation);

var response = await agent.RunAsync(prompt, operation.Token);
operation.ThrowIfStopped(); // Check again before publishing an operation result.
```

Elige la ventana de contexto del modelo configurado; no se descubre a partir del proveedor. `InputBudget` es null por defecto, conservando los llamadores existentes. Cuando se construye explícitamente, sus valores predeterminados son 32.768 unidades de contexto y 2.048 de seguridad. La salida se reserva por separado mediante el `MaxOutputTokens` efectivo de la solicitud, limitado por el presupuesto de ejecución que lo contiene. Las reservas inválidas se rechazan al iniciar el ámbito, antes de sustituir su ámbito padre ambiental.

La admisión requiere:

```text
counted request + effective output allowance + safety margin <= context window
```

La política también puede especificar un techo separado solo de entrada. La admisión aplica ese techo además de la regla de ventana de contexto anterior; la reserva de salida sigue aplicándose. Se puede inyectar un `IAgentRequestTokenCounter` de confianza mediante `AgentInputBudgetOptions.Counter`, incluidos contadores deterministas en pruebas. Esas implementaciones son responsables del contrato de límite superior y contenido soportado; no deben devolver estimaciones medias ni ignorar silenciosamente campos no soportados. Los contadores son infraestructura de confianza, no callbacks no confiables: no deben modificar ni retener los grafos de solicitud suministrados para el cómputo.

## Qué contabiliza la política predeterminada

La política sin conexión serializa una proyección soportada de la solicitud a un flujo de cómputo. Cobra **seis unidades por byte UTF-8 serializado**, más 1.024 unidades por solicitud, 256 por mensaje, 128 por elemento de contenido, 256 por herramienta y 256 por un formato de respuesta especificado. Seis es un margen intencionadamente pesimista para escape JSON/adaptador, no un promedio de bytes por token ni una medición de tokenizador. Esta política infrautiliza considerablemente el contexto nominal del modelo, especialmente con Unicode y esquemas.

La proyección contabilizada incluye:

- Cada mensaje, rol, autor, identificador, marca temporal, elemento de texto, nombre de función/identificador de llamada, argumentos y resultado. También cuentan las instrucciones y los costes de protocolo de mensajes vacíos.
- Nombres y descripciones de herramientas de función, esquemas de entrada y esquemas de retorno disponibles; esquema/nombre/descripción de respuesta; modo de herramienta y nombre de función requerido.
- Ajustes de modelo/salida, parámetros de muestreo, penalizaciones, semilla, secuencias de parada, llamadas múltiples a herramientas y flags explícitos de segundo plano false.
- Metadatos tipados de atribución de solicitudes de Agent Framework, incluido su identificador de fuente.
- El **JSON persistido completo** de objetos reconocidos de ida y vuelta OpenAI `ChatCompletion` y `ChatToolCall`, además de sus proyecciones genéricas de contenido. El adaptador los conserva en continuaciones reales, así que ignorarlos crearía una vía de elusión. Solo se admiten las formas JSON de texto/función soportadas explícitamente; se rechazan campos de mensaje desconocidos y audio.

Esta es una política conservadora de bytes serializados para solicitudes de chat de texto/función soportadas, **no tokens exactos del proveedor** ni un límite universal para una expansión arbitraria en el proveedor. No inicializa un tokenizador, descarga archivos de vocabulario ni usa la estimación de bytes UTF-8/4 de `CompactionMessageIndex`. No se habilita compactación o truncamiento automático de evidencia con pérdida. Las referencias salientes sin pérdida del planificador se describen más abajo.

## Límite de soporte con fallo seguro

Los valores de función soportados son elementos JSON, null, cadenas, booleanos, primitivas numéricas estándar y contenedores exactos `Dictionary<string, object?>`, `List<object?>` y `object[]` recursivamente, con profundidad máxima de 32. Se soportan resultados de herramientas del SDK ya representados como elementos JSON. El contador no invoca getters de objetos arbitrarios, serializadores personalizados, `ToString` ni factorías de opciones sin procesar.

Las solicitudes no soportadas fallan antes de que el intento rechazado entre en el seguimiento de proveedor/uso:

| Entrada no soportada | Motivo |
| --- | --- |
| Imágenes, audio, archivos, contenido de razonamiento, anotaciones, clases de contenido desconocidas | Sin límite de bytes de texto para su coste de contexto |
| ID de conversación, respuestas en segundo plano, tokens de continuación | Pueden referirse a contexto oculto en el servidor |
| Opciones de razonamiento, extensiones desconocidas/no vacías de opciones/contenido/herramientas, opciones de chat derivadas | Sin contrato de serialización soportado, salvo el único descriptor de formato exacto indicado abajo |
| Representaciones sin procesar desconocidas, metadatos de mensaje desconocidos, atribución tipada mal formada | Podrían eludir la proyección genérica contabilizada |
| Excepciones de función u objetos arbitrarios de resultado/argumentos de función | Evitar transmitir excepciones y serialización personalizada no acotada |

La atribución tipada conocida del SDK es la única extensión de mensaje admitida. Una actualización del SDK que añada propiedades a `ChatOptions` debe actualizar la política explícita; una prueba de inventario de propiedades impide omisiones silenciosas. Los casos de política no soportados producen `UnsupportedRequest`; los valores inválidos, fallos de enumeración o de contador producen un `InvalidRequest` saneado; el desbordamiento produce `InputLimit`. Las excepciones de admisión contienen solo un motivo estable, sin contenido de solicitud, credenciales ni excepción interna. Los controles existentes de telemetría/privacidad del host siguen siendo necesarios para middleware previo y fallos del proveedor.

## Orden, ciclo de vida y uso

El pipeline ordinario de factoría sigue siendo admisión de respuesta -> admisión de ejecución/entrada -> seguimiento de uso -> proveedor, por debajo del bucle de invocación de funciones del SDK. La ruta de formato estricto exacto además posee y valida su grafo de solicitud antes de la admisión de ejecución/entrada; su emisor inferior solo serializa el descriptor ya contabilizado. Para una solicitud activada explícitamente, limita la salida, materializa una vez la secuencia de mensajes, contabiliza esa misma lista, comprueba la cancelación y solo entonces reserva una llamada al proveedor y la transmite. Una continuación rechazada no devuelve el uso previo del proveedor y puede ocurrir después de que su herramienta ya se haya ejecutado. El streaming no está soportado explícitamente dentro de un presupuesto de ejecución.

Los ámbitos fluyen por `ExecutionContext`, no por el historial de conversación. Las operaciones independientes y los ámbitos anidados tienen límites independientes; al liberar un ámbito anidado se restaura su padre. Reutiliza **un ámbito exterior** entre conversaciones independientes para compartir su límite finito de llamadas al proveedor y su plazo. Iniciar un ámbito nuevo por cada lote restablecería esos límites de toda la operación. La cancelación/liberación cierra los ámbitos heredados y las respuestas tardías no pueden publicar éxito tras el plazo de ejecución. Los wrappers locales cancelables existentes propagan la cancelación del ámbito a las herramientas; los llamadores directos de agentes del SDK deben pasar ellos mismos el token de operación.

`GetChatClient(model)` sigue siendo el punto de compatibilidad para el adaptador sin procesar/cliente inyectado. La admisión se aplica a las factorías de agentes con seguimiento, no a llamadas directas arbitrarias a ese adaptador sin procesar. Los clientes inyectados deben usar por sí mismos un transporte compatible con reintentos deshabilitados; este límite no puede controlar los reintentos privados ni las transformaciones de un cliente interno.

El alojamiento de revisión usa ahora `CreateReviewClient`, que selecciona el transporte acotado existente con clave explícita, con recuento de reintentos del SDK cero, tiempo de espera de red de 90 segundos y las comprobaciones existentes de tamaño de respuesta/envelope. La revisión sigue seleccionando `OPENAI_API_KEY` del entorno, como antes; la selección de configuración/credenciales de extracción y el comportamiento del constructor con clave explícita no cambian. Los clientes heredados basados en entorno usados por otros agentes no cambian. R1 por sí solo no habilitó la admisión del planificador; Stage B es ahora responsable del ámbito exterior específico de revisión.

## Límite de verificación

Las pruebas focalizadas sin conexión ejercitan el desbordamiento de primera solicitud/componente, continuaciones reales del SDK simple/Harness, el adaptador OpenAI real mediante un manejador HTTP en memoria, salida estructurada soportada, Unicode, contenido/opciones/campos ocultos sin procesar no soportados, cancelación, ausencia de transmisión de uso, ámbitos anidados/paralelos/obsoletos, límites compartidos de llamadas/plazo y comportamiento de cero reintentos de revisión ante HTTP 503. No se necesita modelo real, base de datos, tokenizador ni servicio de red.

## Formato estricto exacto de revisión (R3 Stage A)

`CustomOpenAIClient.StrictJsonSchemaOptions(schema, name, description)` crea opciones con un descriptor único sellado, inmutable y solo de datos. Posee el esquema original completo independientemente del `JsonDocument` del llamador, además del nombre, descripción y `strict=true`. El descriptor es el único formato de respuesta: un formato declarativo simultáneo, cualquier factoría sin procesar del llamador, descriptor falsificado o extensión desconocida falla de forma segura. El contador cobra la representación serializada nativa completa del formato de respuesta, incluido el escape, en lugar de confiar en un delegado opaco.

El adaptador instalado omite la propiedad strict en el `ForJsonSchema` declarativo ordinario. Su interruptor de strict para todo el adaptador establece esa propiedad, pero mueve límites de arrays/cadenas, patrones, formatos UUID y valores predeterminados a las descripciones. Esas rutas **no son equivalentes**. En su lugar, Stage A usa el hook de opciones nativas del adaptador instalado únicamente como emisor propiedad del framework: crea opciones nativas nuevas que establecen solo el formato de respuesta estricto original exacto, elimina el formato declarativo y no establece strict para todo el adaptador. El emisor puro consulta solo datos inmutables del descriptor, nunca opciones, mensajes, estado ambiental ni callbacks del llamador. Las factorías sin procesar del llamador siguen prohibidas en la admisión; no hay excepción para factorías sin procesar ni elusión del SDK del proveedor. Extracción/verificación/búsqueda conservan sus contratos separados existentes.

Antes de contabilizar, esta ruta copia privadamente los mensajes soportados, argumentos/resultados anidados, opciones, declaraciones de herramientas, valores JSON, atribución tipada del SDK y objetos reconocidos de ida y vuelta de completion/tool-call nativos. El cómputo y el envío comparten ese grafo privado. Solo se soportan los cuatro roles estándar de mensaje y los tipos de función/declaración de la factoría SDK; se rechazan getters de herramientas personalizados y wrappers de declaraciones. Las herramientas invocables originales permanecen en el bucle SDK por encima de la hoja; las declaraciones copiadas solo sirven para serializar el protocolo. La mutación o liberación de datos del llamador después del cómputo no puede cambiar la solicitud transmitida. La validación de la instantánea y la cancelación preceden al uso tanto en la rama ordinaria como en la rama inyectada con uso ya contabilizado, incluso cuando la admisión de entrada está desactivada. Las demás rutas conservan su comportamiento anterior.

La ruta estricta tiene una cuota adicional de copia lógica de 1 MiB, que cobra cadenas/bytes JSON y sobrecoste por nodo; no es una garantía de tamaño del heap ni de tokens. Los valores/proyecciones anidados están limitados a profundidad 32. El JSON del esquema del descriptor está limitado a 128 KiB, el nombre a 64 letras ASCII/dígitos/guion bajo/guion y la descripción opcional a 4.096 caracteres. Los desbordamientos, JSON liberado o profundo y formas no soportadas fallan en vez de truncarse. Los formatos estrictos exactos soportan factorías con seguimiento basadas en tareas, no streaming ni uso directo sin procesar de `GetChatClient`.

Las capturas reales de HTTP Harness/OpenAI sin conexión demuestran igualdad exacta del esquema (campos requeridos, objetos cerrados, todas las restricciones originales de arrays/cadenas, patrones, formatos UUID y valores predeterminados), nombre/descripción y `strict=true`. Las solicitudes iniciales del agente nativo de optimización y de continuación real de herramienta pasan el contador conservador real y se cobran una vez cada una. Las solicitudes iniciales/de esquema/de continuación demasiado grandes y la cancelación externa no producen envíos HTTP adicionales ni transmisión de uso. Las pruebas de mutación cubren valores anidados, JSON de esquema/herramienta liberado, opciones mutables, datos nativos de ida y vuelta y atribución en ambas ramas de seguimiento. Las respuestas mal formadas, duplicadas, con campos desconocidos, rechazadas, truncadas, profundas o demasiado grandes conservan las protecciones de admisión. Estas son pruebas de serialización/seguridad, **no evidencia de aceptación del proveedor ni calidad semántica**; no se llamó a ningún modelo de pago.

### Capacidad de revisión calibrada (Stage B)

En Stage B la revisión estaba fijada a **gpt-4o-mini**. Su [capacidad oficial](https://developers.openai.com/api/docs/models/gpt-4o-mini) registrada era de 128.000 tokens de contexto / 16.384 de salida máxima; el modelo estaba obsoleto y ese trabajo no lo migró. La ventana histórica de política específica de revisión era de 128.000 unidades; los valores genéricos R1 eran 32.768. Las unidades de política son deliberadamente conservadoras, **no tokens exactos del proveedor**.

Con las instrucciones de proyección compacta y el registro de la herramienta de expansión actual, la solicitud vacía `{}` del Harness nativo instalado mide **81.696 unidades de política** (receta Stage B anterior: 79.860). La salida de 4.096 más seguridad de 2.048 requiere 87.840 unidades; Stage B además deja al menos 12.288 unidades de margen para continuación al empaquetar. Los envelopes literales reales, preguntas y respuestas, propuestas anteriores y ámbitos históricos requeridos se miden por separado y cuestan más. La calibración de envelope vacío no demuestra que entradas o continuaciones arbitrarias quepan.

## Entradas de revisión inmutables (R2)

`TimelineFactReviewSnapshot.CaptureAsync` captura la fuente actual, revisión, cobertura, identidad/resultado de extracción generada, ID duraderos de additions candidatas y JSON de soporte/entrada, respuestas reales proporcionadas, evidencia de aclaración almacenada y metadatos de facts efectivos. Las colecciones se copian en vistas de solo lectura; ninguna entidad bajo seguimiento ni lista de respuestas propiedad del llamador se convierte en la línea base del modelo. Los metadatos efectivos incluyen procedencia y evidencia de aclaración almacenada, no todos los cuerpos históricos de título/contenido de entrada.

La captura realiza una nueva comprobación de coherencia antes de la primera llamada al modelo. La revalidación compara identidades exactas de generación/resultado/candidatos incluso para revisiones solo de preguntas sin respuestas de extracción importadas, incluidas transiciones entre generación ausente y presente. El estado de la fuente se compara por separado porque el fingerprint de fuente existente no lo incluye. Se vuelven a comprobar identidad de fuente, permiso activo de lectura/escritura del actor, revisión esperada, propuesta anterior almacenada, linaje de respuestas reales de extracción y facts efectivos antes de devolver un plan. Ninguna transacción larga de base de datos abarca una llamada al modelo; las protecciones existentes de preparar/aceptar siguen siendo el límite de persistencia.

Las búsquedas de planificación usan `TimelineFactSearch.Freeze(snapshot)`, no una nueva línea base de facts efectivos para cada consulta. La clasificación congelada es un recuento determinista de lexemas coincidentes, seguido de número de entrada descendente e ID de fact; no es la clasificación de texto completo de PostgreSQL. Las búsquedas ordinarias no congeladas conservan su ruta de proveedor existente. Ni la clasificación ni un límite de resultados garantizan cobertura completa de contradicciones históricas.

## Catálogo literal y entrega (R2)

El título/contenido histórico se lee de forma diferida solo para los facts efectivos solicitados. Cada lectura comprueba autorización, cronología, metadatos y fingerprint. Las cadenas verificadas se congelan en un catálogo propiedad de la operación; una fuente modificada no puede sustituir el contenido en caché. Los contextos históricos requeridos se revalidan antes de publicar. Un contexto ausente u obsoleto devuelve `Scope=Unavailable`, no un documento vacío completo.

`fetch_fact_contexts(ids, passageStart = -1, passageCount = 16)` sigue siendo la herramienta de contexto histórico. Stage B añade una herramienta distinta de expansión de fuente actual:

| Campo de respuesta | Significado |
| --- | --- |
| `ContextId` | Referencia estable de contexto de fact; el `ClarificationEvidenceReference` histórico se resuelve a este ID |
| `Passages` | Pasajes literales atribuidos a campo/respuesta con ID estables, desplazamientos y longitudes UTF-16 |
| `Scope=Partial` | Solo una parte del ámbito histórico ha llegado a esta conversación |
| `Scope=Complete` | Esta conversación ha recibido todos los pasajes originales de título/contenido y respuestas reales |
| `Scope=Unavailable` | No se pudo verificar el contexto histórico; nunca es evidencia de contradicción |
| `Delivery=AlreadyDelivered` | Hace referencia a mensajes anteriores de esta conversación, no de otra |
| `TotalPassages`, `NextPassageStart` | Tamaño del catálogo por fact y primer pasaje aún no entregado |

Los cuerpos pequeños se proporcionan literalmente en `Title`/`Content` cuando aún no se ha entregado ninguna parte de ese cuerpo. Sus metadatos de pasaje referencian esos campos exactos sin repetir su texto. En otro caso solo los pasajes literales recién entregados llevan texto. La recuperación predeterminada de documentos grandes selecciona contexto acotado vecino a la cita. La expansión explícita usa `passageStart >= 0` y un `passageCount` acotado; sigue `NextPassageStart` hasta completar si se requiere el ámbito completo de comparación. La paginación explícita también se aplica a documentos pequeños. Ninguna subcadena arbitraria se representa como cuerpo completo y ningún resumen sustituye el texto original.

Los pasajes reutilizan el codec literal de spans de DAL de 256 unidades UTF-16, seguro ante pares sustitutos, bajo un espacio de nombres exclusivo de revisión. Los ID incluyen entrada/fingerprint, campo/desplazamiento y atribución de respuesta cuando corresponde; las identidades de extracción no cambian. Los pasajes adyacentes reconstruyen literalmente citas que cruzan límites. Las preguntas históricas sin respuestas reales no son evidencia de respuesta. Las citas de entrada y de respuesta no pueden sustituirse entre sí.

`TimelineFactReviewEvidence` posee el contenido/caché inmutable compartido y el presupuesto de lectura. Cada llamada a `CreateConversation()` crea un registro independiente de pasajes entregados. Otra vista debe recibir su propio texto aunque el catálogo compartido ya esté poblado. La entrega solo se confirma después de que toda la respuesta supere los límites de serialización. Se conservan los mensajes existentes de llamada/resultado de herramienta; la deduplicación no elimina mensajes de protocolo.

Una invalidación sigue requiriendo un ámbito histórico completo entregado, una sustitución respaldada con índice explícito de addition y la evaluación semántica original vinculada del mismo ámbito. Un fragmento de cita entregado no establece el ámbito completo. Las citas originales de sustitución seleccionadas por el modelo se validan antes de reutilizar citas canónicas de extracción. La ambigüedad semántica genuina puede producir preguntas; la salida mal formada, la prueba requerida ausente y los fallos técnicos nunca se convierten en preguntas.

## Límites explícitos de recursos (R2)

Son límites de **bytes** UTF-8 serializados, no límites de tokens del proveedor ni límites exactos del heap CLR. Los valores JSON deben caber tanto en la serialización predeterminada como en camelCase de SDK/web. Los límites pueden reducirse mediante `TimelineFactReviewOptions` propiedad del servidor, no ampliarse mediante argumentos del modelo.

| Opción o contrato | Predeterminado / máximo absoluto |
| --- | --- |
| Facts efectivos en la captura | 4.096 |
| Proyección de captura serializada | 8 MiB |
| Documento de fuente histórica serializado | 1 MiB |
| Datos serializados reservados para el catálogo | 8 MiB |
| Un valor JSON de resultado de herramienta | 128 KiB |
| Preferencia de cuerpo completo pequeño | 2.048 unidades UTF-16, incluidas respuestas reales |
| Pasajes de expansión explícita por fact | 16 |
| Intentos compartidos contabilizados de lectura de herramientas | 60 |
| Consultas por lote de búsqueda / resultados por consulta | 20 / 50; sigue aplicándose el presupuesto compartido de cuatro intentos de búsqueda |
| Candidatos generados / additions de salida / invalidaciones / preguntas | 200 / 200 / 50 / 100 |

El desbordamiento de captura rechaza explícitamente la operación; un límite `Take` nunca se presenta como instantánea completa. El desbordamiento de herramienta/catálogo falla en lugar de reducir recuentos de resultados o truncar evidencia. El límite de respuesta se aplica al valor JSON del resultado de herramienta antes de envolverlo en un mensaje al proveedor; la entrada actual, instrucciones, esquema, herramientas, mensajes acumulados y reservas de protocolo/salida también pasan la admisión real de hoja de Stage B.

Una lectura contabilizada es una consulta de herramienta sin caché o un intento de obtener fact/contexto, incluida la expansión explícita y los intentos fallidos, no cada comando SQL interno. Un límite separado permite cuatro intentos de búsqueda en toda la operación, incluidas búsquedas iniciales, en caché e inválidas. Las consultas en caché evitan otra lectura del backend pero siguen consumiendo intentos de búsqueda. Estos recuentos finitos no garantizan cobertura y puede ser imposible entregar completamente un contexto grande dentro de ellos.

Cada cuerpo de herramienta registra su primera excepción en el estado de fallo terminal propiedad de la operación, incluidos errores de validación, límite de bytes, presupuesto, backend y cancelación. `ThrowIfFailed()` vuelve a lanzar ese fallo aunque el despacho del SDK o un agente inyectado lo haya capturado. Crear otra conversación no puede borrarlo. Las lecturas diagnósticas posteriores no pueden restaurar la posibilidad de publicar. Un contexto parcial/no disponible esperado es dato normal, no una operación automáticamente contaminada. El planificador comprueba el fallo inmediatamente después del agente y antes de devolver; las excepciones del proveedor y la cancelación de solicitud siguen propagándose. Cada nuevo `PlanAsync` crea una operación y presupuesto nuevos.

## Puntos compartidos de operación; no volver a capturar por lote

Las API existentes son:

```csharp
var snapshot = await TimelineFactReviewSnapshot.CaptureAsync(
    db, search, previousProposalId, answers, options, ct);
var frozenSearch = search.Freeze(snapshot);
var evidence = new TimelineFactReviewEvidence(frozenSearch, db, snapshot.Options, ct);
var conversation = evidence.CreateConversation();
```

Las llamadas independientes comparten esta instancia de instantánea/evidencia, catálogo/caché, estado de primer fallo y presupuesto de lectura, pero tienen vistas de entrega separadas e historiales Harness nuevos. El trabajo de DbContext acotado es secuencial. El planificador comprueba `conversation.ThrowIfFailed()` después de cada ejecución (incluidas las fallidas) y antes de llamadas posteriores/ensamblaje. Antes de publicar revalida evidencia, instantánea y linaje de respuestas de extracción y luego comprueba fallo terminal, cancelación y presupuesto exterior de ejecución.

## Preparación, empaquetado y ejecución (R3 Stage B)

`TimelineFactOptimizationAgent.Prepare` posee una receta: modelo/perfil fijado, instrucciones, declaraciones de herramientas realmente invocables, esquema exacto inmutable, límite de salida y envelope literal serializado. `MeasureAsync` ejecuta esa misma solicitud mediante un Harness nativo aislado y el contador real instalado. Su contador de operación **siempre rechaza antes de Reserve/uso**; un cliente que incondicionalmente no envía es una segunda protección. La medición rechaza un contador de operación ausente o no coincidente. Nunca inicializa ni ejecuta un fake tipado inyectado, resuelve credenciales predeterminadas ni envía HTTP, y desactiva la telemetría nativa de captura de contenido durante la medición. El reempaquetado es local, no un reintento de pago.

Una operación permite **32 solicitudes subyacentes al proveedor en total / cinco minutos de trabajo compartido / 4.096 de salida por llamada / 2.048 de seguridad**. Las continuaciones de herramientas del SDK y la adjudicación consumen el mismo presupuesto de 32 llamadas; ninguna inicia un ámbito de reemplazo. Las llamadas no garantizan un coste monetario. Ninguna llamada fallida al modelo se reintenta ni se reenvía con un lote menor.

`TimelineFactReviewBatchPlanner` parte de los ID duraderos de `snapshot.Generation.Candidates`. Los componentes conectan conservadoramente afirmaciones léxicas relacionadas, pasajes literales compartidos de candidatos/vecinos y destinos históricos solapados, no igualdad de claves de entidad ni pertenencia a toda una entrada fuente. Varios componentes se empaquetan juntos cuando sus solicitudes medidas caben. Cada candidato congelado se asigna y procesa una vez; esto demuestra consideración de la entrada, **no independencia semántica ni descubrimiento exhaustivo de contradicciones históricas**.

Los envelopes ya no repiten todo el contenido actual para cada lote. Los pasajes literales de candidatos/vecinos propiedad del servidor llevan identidades estables con hash que vinculan fuente/fingerprint/campo/respuesta/desplazamientos UTF-16. Las preguntas y respuestas reales y los datos de propuestas anteriores siguen incluidos y medidos. `expand_current_source(passageStart, passageCount)` proporciona evidencia actual explícita y acotada; nunca se etiqueta erróneamente como obtención histórica. La entrada congelada completa sigue disponible para validación. Una revisión heredada sin candidatos incluye su fuente completa o rechaza explícitamente antes de cualquier llamada al proveedor.

### Proyección saliente sin pérdida y compatibilidad

Solo se compacta el envelope saliente privado. La instantánea inmutable, propuesta almacenada, procedencia de fuente/respuesta y pruebas de entrega por conversación propiedad del servidor no cambian.

| Proyección | Contrato de reconstrucción |
| --- | --- |
| `clarification_evidence` | `[]` vacío o una tabla etiquetada `columns`/`rows` que conserva en orden cada registro distinto de preguntas y respuestas. Las columnas opcionales de generación de extracción/ID de respuesta están presentes siempre que alguna fila tenga linaje; de lo contrario esos ID son null, como en los registros originales. |
| `answer_texts` | Las celdas Answer numéricas indexan cadenas literales exactas, deduplicadas ordinalmente. Una referencia de texto `SubmittedAnswerIndex` resuelve `user_answers[index].Answer`, sin cambiar la identidad de pregunta ni la procedencia de ninguna fila. |
| `previous_proposal.questions` | Nombre explícito de catálogo e índices de fila ordenados, no un cuerpo de historial repetido. El ID de propuesta, las additions y los índices de causa de invalidación permanecen intactos. Los `user_answers` indexados conservan su significado de envío existente. |
| Pasajes Answer actuales | `ClarificationIndex` resuelve la respuesta correspondiente, recortada por `Start`/`Length` UTF-16 sin cambios; el ID estable del pasaje y la atribución permanecen intactos. |
| `seed_contexts` | `FactIndex` vincula `seed_facts`. Los `Passages` de primera aparición, aplanados en orden de contexto, forman un catálogo literal. Los `PassageIndices` ordenados de cada fact reconstruyen su contexto original completo, incluidos pasajes compartidos y referencias de respuesta. `ContextId`, ámbito, entrega y metadatos de cobertura no cambian. |
| Origen de `seed_facts` | Solo `CreationReviewId` permanece explícitamente null para un fact de origen directo. Se conservan `ExtractionJobId` no nulo y todos los demás metadatos de origen; la omisión de null no se deshabilita globalmente. |

Las pruebas deterministas reconstruyen los 54 registros históricos de preguntas y respuestas a través de todas las rondas más la revisión final, conservan espacios/Unicode e ID inmutables de respuestas de extracción y reconstruyen los metadatos originales de pasajes y el ámbito completo ordenado de cada fact en conversaciones independientes. Las capturas HTTP nativas conservan la carga compacta exacta medida, el esquema estricto y los mensajes retenidos de continuación del SDK; la medición no añade reserva, envío ni uso del proveedor.

| Fixture de compatibilidad de la receta instalada | Unidades máximas de política de entrada | Incluida salida + seguridad + reserva de continuación de 12.288 |
| --- | ---: | ---: |
| 54 rondas más revisión final | 106.536 | 124.968 |
| Corrección compartida de múltiples facts de API | 109.488 | 127.920 |
| Dos facts históricos compartidos | 106.944 | 125.376 |
| Un fact histórico con respuestas atribuidas | 106.950 | 125.382 |

Son mediciones conservadoras de política, no tokens exactos del proveedor ni garantía general de capacidad. La corrección de API solo tiene **80 unidades por encima de las reservas obligatorias**. Un fixture mayor de dos facts con respuestas históricas adicionales sigue rechazándose antes de invocar al agente; no se trunca ni reintenta. Historiales mayores, componentes atómicos o continuaciones acumuladas aún pueden fallar de forma segura. Estos fixtures de compatibilidad no cambian por la adjudicación. No establecen calidad semántica de un proveedor real ni sustituyen la verificación independiente.

Los ámbitos históricos iniciales conocidos se preparan completamente, deduplicando cuerpos/pasajes literales, antes de cualquier envío al modelo. Si la preparación, un componente relacionado atómico o el contexto completo requerido no caben, la operación falla sin llamar al proveedor. La preparación inicial usa los límites de captura/catálogo y la admisión real de entrada, no un límite de bytes de resultado de herramienta. Cada conversación inicial activada sigue consumiendo una lectura compartida. Una entrega histórica parcial/no disponible no puede autorizar una invalidación.

Las asignaciones de respuesta para continuación se derivan de la capacidad restante medida de la solicitud después de salida, seguridad y una reserva separada de 12.288 unidades para asistente/función/protocolo. Las respuestas entregadas consumen la asignación de esa conversación. La expansión actual reduce localmente el número de páginas para que quepa; la paginación histórica usa un límite MIN derivado. No se aumentan los máximos existentes de 16 pasajes/60 lecturas/20 consultas/50 resultados y bytes. Cada continuación real acumulada del SDK se vuelve a contabilizar, incluidos argumentos/resultados de funciones y metadatos de completion sin procesar. Un desbordamiento dinámico inesperado es un fallo grave de hoja, sin envío adicional al proveedor ni reempaquetado de pago. La asignación no promete que quepan llamadas dinámicas arbitrarias a herramientas.

### Referencias de respuesta de decisión propia

La conversación de decisión propia puede solicitar `base` para recibir `original` literal y un `current.selectionRef` vinculado al candidato completo y los pasajes ya presentes en su `evidence.selection` inicial; el tipo, ID de retorno y fingerprint de fuente de current permanecen literales. El servidor reconstruye esta proyección y la compara con el retorno current completo autenticado. Se siguen admitiendo lecturas separadas de original/current. Después de recibir `current` (por separado o mediante `base`), puede solicitar `compact-response:<response-id>`. Su respuesta `owned-response-refs-v1` conserva la respuesta completa: `sourceRef: current` reconstruye la referencia exacta de fuente actual a partir del ID retenido del candidato actual; `activeOutputIndex` resuelve el ID exacto de salida, ID de respuesta y addition desde el `evidence.activeOutputs` inicial; `currentPassageIndex` reconstruye un origen Current desde el pasaje actual ya entregado, incluidos candidato, fingerprint, campo, referencia de respuesta, desplazamiento, longitud y texto literal. Un `guidedAnswerIndex` reconstruye un origen GUIDED idéntico solo a partir de la entrada `answers` retenida de la misma conversación; un digest vincula ese array exacto de respuestas. Las demás salidas y orígenes permanecen literales. Los índices son referencias de transporte, nunca identidades nuevas de evidencia.

El servidor verifica que la carga inicial de usuario y el resultado anterior de la herramienta current permanezcan en esta conversación exacta, vincula el ID de retorno current y reconstruye la proyección compacta para compararla con la respuesta completa autenticada antes de entregarla. Las referencias ausentes, ajenas u obsoletas fallan de forma segura; las secciones requeridas original/current/answer/response e históricas aún deben llegar al modelo antes de un veredicto. El JSON compacto real y cada solicitud nativa acumulada se contabilizan bajo los mismos límites existentes. Este protocolo propio de comunicación está separado del codec offline de marco compartido; ni una preparación en caché ni otra conversación cuentan como entrega. Las entradas grandes aún pueden rechazarse sin truncamiento.

## Ensamblaje que prioriza originales y adjudicación acotada

`TimelineFactReviewAssembler` valida primero **cada lote original**: soporte y entrega de citas de fuente/respuesta, índices de evaluación/causa, destinos efectivos autorizados, fingerprints y ámbito histórico completo local a la conversación. Solo después puede reutilizar una cita canónica con el mismo origen de campo/respuesta, deduplicar additions exactas compatibles con procedencia idéntica y asignar `(batchId, localAdditionIndex)` a un índice global determinista. Se reasignan tanto las causas de invalidación como las evaluaciones transitorias; las respuestas originales no cambian. Las afirmaciones iguales de distintas fuentes/respuestas permanecen diferenciadas; una procedencia ambigua no autoriza la deduplicación.

Las preguntas almacenadas y las respuestas reales inmutables se combinan una vez. Los límites globales son 200 additions, 50 invalidaciones y 100 preguntas; cada pregunta tiene como máximo 2.000 caracteres y cada respuesta 4.000. **`JsonSerializer.Serialize(questions).Length <= 20000` se aplica solo al array de preguntas**, no a todo el Draft ni al recuento de bytes UTF-8. Una intención veraz que no cabe falla de forma segura; nada se trunca ni se mueve a un registro oculto.

### Selección, no evidencia reescrita

Cada componente de conflicto conocido recibe una conversación nueva de adjudicación sobre la misma instantánea congelada, catálogo/presupuesto de lectura compartido, estado de fallo persistente, contador y operación de cinco minutos/32 solicitudes. Recibe cada alternativa original e ID de intención, evidencia literal original y su propio ámbito histórico Complete entregado. El registro de entrega de otro lote no es prueba para esta conversación. Las respuestas seleccionan Keep/Reject/Defer y Apply/Reject/Defer; no pueden redactar citas, motivos, evaluaciones, procedencia ni respuestas.

Los ID exactos y las comprobaciones relacionales por componente preceden a la reconstrucción. Las invalidaciones aplicadas deben tener causas conservadas y no pueden competir por un mismo destino. Los duplicados canónicos compatibles deben coincidir. Un mapa de reconstrucción reasigna conjuntamente causas y evaluaciones conservadas; las citas originales de evaluación nunca se vuelven a vincular a citas canónicas sustituidas. Los planes sin conflictos no añaden llamadas de adjudicación.

| Resultado | Comportamiento de publicación |
| --- | --- |
| Selección válida resuelta | Conservar operaciones seleccionadas y procedencia, después ejecutar toda la revalidación final; sigue requiriéndose aceptación manual. |
| Selección válida no resuelta | Eliminar todo el cierre de dependencias disputadas, conservar cada sustitución/destino/intención aplazados como preguntas sin responder y preservar el trabajo no afectado. |
| Margen de proveedor exactamente cero antes de un intento opcional | Aplazar sin respuesta y sin intento al proveedor, solo tras trabajo base válido y comprobaciones de estado terminal. |
| Fallo intentado de admisión/reserva/lectura/proveedor/JSON/herramienta, cancelación o plazo | Error grave: sin revisión parcial pendiente ni borrador de aclaración inventado, sin reintento. |
| Cambió la fuente, revisión, permisos, generación/resultado/estado/identidad duradera, respuesta real o prueba histórica requerida | La revalidación final rechaza la publicación. No se instala una nueva línea base. |

Solo después de la adjudicación el planificador revalida la evidencia requerida, la instantánea exacta y la procedencia de respuestas de reconciliación y vuelve a comprobar fallo terminal/cancelación/presupuesto. La aplicación realiza su **único PrepareAsync existente**. No hay escrituras por componente ni activación automática.

### Evidencia y garantías restantes

Los fixtures sintéticos de HTTP/agentes nativos e InMemory ejercitan revisiones públicas resueltas/no resueltas/mixtas, citas canónicas seleccionadas con pruebas originales, aceptación manual bloqueada, seguimientos con respuestas reales indexadas y casos obsoletos/técnicos sin publicación. Un fixture mayor de historial respondido superó la admisión; el fixture menor que empieza con preguntas demuestra una ruta que cabe, no ajuste universal. Los recuentos existentes de llamadas sin conflicto, tamaños calibrados de protocolo y las 54 rondas de preguntas y respuestas siguen protegidos.

Verificación del autor de Stage C (puertas PostgreSQL/agente real `0`, `--no-restore -p:SkipClientBuild=true`, secuencial): integración focalizada **180 aprobadas / 0 fallidas / 0 omitidas**; protecciones restantes **448 / 0 / 0**; backend completo **2.524 / 0 / 28** (2.552 en total). Las 28 omisiones son 11 casos PostgreSQL y 17 de agente real, no aprobaciones. El comando completo se ejecutó una vez después de que pasaran ambas puertas focalizadas.

Estas son pruebas históricas de seguridad estructural e integración, no evidencia de calidad de proveedor real, aislamiento SQL real, navegador ni pila completa. El punto de control Stage C usó gpt-4o-mini obsoleto y sus reservas de entonces; no afirmó una migración de modelo, cobertura exhaustiva del historial ni finalización de toda la funcionalidad. Sigue siendo necesaria la evaluación independiente a cargo del responsable.
