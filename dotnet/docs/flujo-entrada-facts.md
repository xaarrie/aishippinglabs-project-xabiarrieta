# De una entrada web a facts aceptados y embeddings

**Documento histórico:** el recorrido y las etiquetas siguientes reflejan el flujo de propuestas del momento documentado, no una guía completa del código o la interfaz actuales. Se conserva también la evidencia de pruebas de aquel momento; no acredita ejecuciones nuevas ni un despliegue actual. En el código actual, `FactReview.jsx` también muestra facts persistidos `Draft`/`Conflict` y reconcilia por fact; la ruta de propuesta sigue apareciendo cuando no existen esos facts. No debe suponerse que toda activación requiere la aceptación manual de una propuesta. Véase [reconciliación acotada](token-bounded-reconciliation-es.md) para distinguir ambas rutas.

Las rutas y líneas históricas son relativas a la raíz del repositorio y pueden haber cambiado. La disponibilidad de la base de datos, migraciones, credenciales, proveedor y procesamiento en segundo plano debe comprobarse por separado.

## Ruta rápida en la interfaz web

La interfaz mantiene sus etiquetas en inglés. El modal **Entry extraction** reúne extracción, preguntas y resultados; la reconciliación sigue en **Review entry facts**, fuera del modal.

1. **Crear:** rellena **Title** y **Content** y pulsa **Create entry**. Se guarda la entrada y se intenta una generación; después se abre el modal para consultar el resultado mediante GET, sin generar otra vez. Si falla la generación, la entrada guardada se conserva.
2. **Extraer desde detalle o edición:** pulsa **Extract (model run)** para abrir el modal y solicitar explícitamente una generación o regeneración. Puede tener coste. La interfaz espera la respuesta de la operación y consulta el estado final; no hace polling ni reintenta automáticamente. **Open extraction** solo consulta el progreso guardado; no inicia ni reanuda el modelo.
3. **Responder:** escribe en **Your answer**. **Save answer** guarda solo esa respuesta, incluso si es la última pendiente, sin ejecutar el modelo. **Save and continue** guarda las respuestas redactadas, comprueba mediante lectura que todas las requeridas estén persistidas y que el servidor permita reanudar, y solo entonces solicita la generación sucesora. Si faltan respuestas, guarda las parciales sin reanudar.
4. **Resolver nuevas rondas:** una generación sucesora puede volver a pedir aclaraciones. Responde dentro del mismo modal; las respuestas guardadas son inmutables y pueden aparecer como **CarriedAnswer**. **Clarification history (read-only)** muestra el historial acotado. No confundas estas preguntas de extracción con las posteriores de reconciliación.
5. **Revisar la salida:** con `Pending` o `Empty` y evidencia coherente aparecen **Generated candidates (not active facts)** o el mensaje de lote vacío. **Continue to reconciliation** cierra el modal y enfoca la revisión existente: no planifica, acepta ni activa facts.
6. **Activar explícitamente:** fuera del modal, pulsa **Reconcile current generation**, revisa additions, invalidations y preguntas; si hay preguntas de reconciliación, usa **Submit answers for next proposal**. Solo **Accept fact proposal** acepta la propuesta persistida. También un lote vacío requiere reconciliación y aceptación explícitas.

### Cerrar, recuperar o corregir

| Situación | Acción y efecto |
|---|---|
| Quiero cerrar | **Close extraction** o Escape cierran el modal; no cancelan una petición ya enviada. Reabrir no repite el modelo. Los borradores se conservan mientras siga montada la misma pantalla. |
| He recargado la página | **Open extraction** recupera las respuestas ya persistidas; los borradores no guardados no tienen garantía de sobrevivir a una recarga o navegación. Tras guardar una entrada, el recibo de navegación también puede reabrir el modal, siempre con GET. |
| Error o resultado incierto | Se conservan borradores y se consulta el estado mediante GET, sin replay de escrituras. Usa **Refresh server state** o **Refresh fact state**, inspecciona qué quedó persistido y decide otra acción explícita; un error HTTP no demuestra que el servidor no ejecutara la petición. Un refresco manual iniciado antes de la escritura no reconoce ni oculta el error posterior. |
| La planificación recuperada tiene otra propuesta | **Retained reconciliation drafts (not evidence)** conserva el texto local con su propuesta, generación, fuente y pregunta originales. Son copias de solo lectura, no respuestas confirmadas ni evidencia; no se trasladan automáticamente por índice a las nuevas preguntas. Para reutilizarlas, revisa el contexto y copia el texto explícitamente a una pregunta actual. Solo **Submit answers for next proposal** lo envía; recargar o navegar pierde estos borradores locales. |
| `NeedsCorrection` | Inspecciona **Verification feedback (not evidence)**. Elige **Edit source** o **Regenerate (model run)** explícitamente; el feedback no es evidencia y no hay reparación automática. |
| `Failed`, `Retry` o `Loading` | Espera a que termine la petición en curso. Si el estado persiste, usa **Refresh server state**, **Refresh fact state** o vuelve a abrir el modal para consultar mediante GET antes de decidir un nuevo intento. No hay actualización periódica ni replay automático. |
| Fuente editada sin guardar | La extracción, las respuestas y la reconciliación quedan bloqueadas. Guarda la entrada o descarta los cambios antes de seguir. Guardar desde edición también intenta una generación y abre el mismo modal. |
| Fuente cambiada en otra sesión | El editor conserva el borrador, pero impide guardar sobre la revisión remota. Revisa y usa **Reload saved source (discard draft)** si quieres descartarlo. Identidades de fuente o generación incoherentes bloquean las acciones. |
| Solo tengo permiso de lectura | Puedo consultar el progreso y las respuestas, pero no extraer, responder, reanudar ni aceptar. Una aceptación previa bloquea la fuente; la corrección requiere una nueva entrada. |

Implementación de este recorrido: `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/EntryExtractionWizard.jsx`, `entryExtractionWizard.js`, `EntryClarifications.jsx`, `FactReview.jsx` y su integración en `App.jsx`, en el mismo directorio. La prueba offline de interacción está en `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/tests/entryExtractionWizard.browser.mjs`; usa React y Chrome reales con APIs simuladas, no demuestra funcionamiento de un backend desplegado.

### Teclado y evidencia de navegador

Tab y Shift+Tab recorren cíclicamente los controles visibles y habilitados del modal. Los límites se recalculan en cada pulsación para respetar cambios de estado; con un solo control el foco permanece en él y, sin controles tabulables, permanece en el diálogo. Solo se interviene en los límites de Tab sin Ctrl, Alt ni Meta: la escritura y los atajos del navegador no se interceptan. Escape cierra el diálogo y devuelve el foco al control que lo abrió.

Se conservan los **31 escenarios previos** de `entryExtractionWizard.browser.mjs`: teclado, creación, rondas, borradores, permisos, handoff, lecturas lentas, coalescencia, navegación y ausencia de polling durante más de tres intervalos antiguos de 8 s (reloj virtual). Se añaden **seis regresiones**: una lectura tardía del modal cerrado no desbloquea detalle ni editor después de aceptar aunque falle la recuperación; cerrar sí conserva una lectura legítima; un refresco manual anterior no oculta un fallo posterior de planificación ni de aceptación; y una planificación persistida con respuesta HTTP fallida conserva el texto real no enviado, sin reasignarlo a otra pregunta, permitiendo solo reutilización explícita.

La corrección se observó primero en **RED: tres fallos Node y cinco escenarios Chrome**, con los 31 previos en verde. La ejecución final del escritor pasa **73/73 tests Node focalizados** (+4), **131/131 tests frontend** (+4), **37/37 escenarios Chrome** (+6) y el build aislado de Vite (**39 módulos**, salida temporal `facts-correction-SVujDp`, no en `wwwroot`). No se relajaron las aserciones de Tab/Shift+Tab ni las de red y replay. Se comprobaron hashes de `wwwroot` sin modificarlo. Queda la comprobación independiente de T4. Estas pruebas offline no equivalen a una auditoría completa de accesibilidad ni a validación de un backend real; el diagrama Mermaid no cambió ni se volvió a parsear en esta corrección.

## Recorrido completo

```mermaid
sequenceDiagram
    actor U as Persona autorizada
    participant UI as Web React
    participant API as API y aplicación
    participant DB as Base de datos
    participant W as Worker de jobs
    participant P as Proveedor de facts
    participant E as Extraction
    participant V as SemanticVerifier
    participant O as Optimization y tools
    participant M as Proveedor de embeddings
    U->>UI: Crear entrada
    UI->>API: Guardar entrada
    API->>DB: Entrada + job Extraction
    UI->>API: Solicitar generación
    API->>W: Procesar job y esperar
    W->>DB: Lease + fuente y respuestas congeladas
    W->>P: Procesar fuente congelada
    P->>E: Extraer candidatos y preguntas
    E-->>P: Candidatos y preguntas
    alt Preguntas de extracción
        W->>DB: AwaitingClarification, descartar candidatos
    else Sin preguntas y candidatos no vacíos
        P->>V: Verificar lote contra el mismo input
        V-->>P: Evaluación del lote
        alt Preguntas o rechazo semántico
            P-->>W: Feedback y, si procede, preguntas
            W->>DB: AwaitingClarification o Failed
        else Aprobado
            W->>DB: Propuesta Generated + job Completed
        end
    else Lote vacío
        W->>DB: Generated vacío + Completed
    end
    opt Aclaraciones de extracción
        U->>UI: Responder y guardar
        UI->>API: Guardar respuestas (sin modelo)
        U->>UI: Reanudar explícitamente
        UI->>API: Crear generación sucesora y procesarla
    end
    U->>UI: Reconciliar generación vigente
    UI->>API: Solicitar propuesta
    API->>O: Planificar con contexto y lecturas acotadas
    O-->>API: Additions, invalidations y preguntas
    API->>DB: Propuesta Pending validada
    opt Preguntas de reconciliación
        U->>UI: Responder y solicitar nueva propuesta
        UI->>API: Planificar de nuevo con respuestas
    end
    U->>UI: Revisar y aceptar explícitamente
    UI->>API: Aceptar ID de propuesta persistida
    API->>DB: Facts, invalidaciones y jobs Embedding en transacción
    opt Procesamiento posterior habilitado
        W->>M: Embedding del claim elegible
        M-->>W: Vector
        W->>DB: Revalidar y guardar vector
    end
```

1. Al guardar, el servidor valida título y contenido, crea la entrada y encola un job `Extraction` en la misma operación; encolar no llama al modelo. En la creación web, el cliente intenta después `fact-generation`; si falla, conserva la entrada guardada. El poller es independiente y está desactivado por defecto. Fuentes: `dotnet/src/ProjectTimeline.BusinessLogic/Services.cs:70–86`, `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/factReview.js:68–84`, `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/App.jsx:435–458`, `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactHosting.cs:54–90`.
2. La petición explícita autoriza escritura, solicita o reutiliza la generación y espera al worker; una regeneración identifica la generación observada. El worker adquiere lease, congela fuente y respuestas autorizadas, y comprueba autor, permisos e identidad de input. No mantiene una transacción de base de datos durante HTTP. Revalida fuente, input, lease y versión antes de guardar. Fuentes: `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactApplication.cs:43–56`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:142–280`.
3. Preguntas válidas del extractor pausan **antes** del verificador y descartan candidatos provisionales. Sin preguntas y con lote no vacío, el proveedor ejecuta el verificador sobre todo el lote y la misma fuente. Un lote vacío sin preguntas es válido y omite el verificador. Fuente: `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactOpenAIProvider.cs:22–65`.
4. La aprobación o el lote vacío completan el job y guardan `Generated`, sus additions y soporte, sin facts ni embeddings. La salida del verificador con preguntas guarda feedback y preguntas atómicamente en `AwaitingClarification`; un rechazo sin preguntas guarda feedback y termina en `Failed`, mostrado como `NeedsCorrection`. No hay reparación semántica automática. Fuentes: `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:244–272`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactService.cs:172–216`, `dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFactGenerationFeedback.cs:7–163`.
5. En el modal de detalle y edición se guardan respuestas humanas reales, inmutables y vinculadas a la generación; **Save answer** hace **cero llamadas al modelo**. **Save and continue** persiste las redactadas antes de comprobar la disponibilidad de reanudación; solo con todas las requeridas y autorización del servidor crea un sucesor y vuelve a extraer. El feedback del predecesor exacto es guía no confiable, no evidencia; las preguntas tampoco son evidencia, pero las respuestas reales vinculadas sí pueden serlo. Fuentes: `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactApplication.cs:58–94`, `dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFactExtractionInputs.cs:174–295`, `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/EntryClarifications.jsx`, `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/entryExtractionWizard.js`, `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/App.jsx`.
6. La aplicación exige generación `Completed` y `Generated` coherente antes de reconciliar, incluso si está vacía. Optimization compara con facts efectivos y devuelve una propuesta; la aplicación la valida y persiste como `Pending`. Sus preguntas de revisión son distintas de las preguntas de extracción: se envían con el ID de la propuesta anterior para planificar otra. La persona revisa additions, invalidations, cobertura y preguntas antes de aceptar. Fuentes: `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactApplication.cs:96–135`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactReviewPlanner.cs:28–76`, `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/FactReview.jsx`.
7. Solo `POST .../fact-proposals/{proposalId}/accept`, sin cuerpo, acepta una propuesta `Pending` persistida y vigente. Se revalidan permisos, revisión, fuente, preguntas y procedencia; en transacción se crean facts, se invalidan los anteriores con su causa y se encola un job de embedding por addition. Repetir la aceptación del mismo ID aceptado es idempotente. La entrada aceptada queda bloqueada para regeneración: las correcciones requieren otra entrada. Fuentes: `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactEndpoints.cs:58–82`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactService.cs:63–119`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:150–163`.
8. El embedding es posterior, no parte de la aceptación síncrona ni condición para que el fact esté activo. El worker comprueba que el fact siga válido y efectivo y que coincida su fingerprint, llama al proveedor con el claim y vuelve a comprobar elegibilidad antes de guardar. Exige 1.536 componentes finitos y al menos uno distinto de cero; guarda modelo `text-embedding-3-small`. Si deja de ser elegible, el job puede quedar `Skipped`. La cola no avanza automáticamente si el poller sigue deshabilitado. Fuentes: `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:213–240`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:272–295`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:370–389`, `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactHosting.cs:54–79`.

## Agentes, instrucciones y evidencia

| Agente | Instrucciones principales y tools | Frontera |
|---|---|---|
| `TimelineFactExtractionAgent` | Extraer afirmaciones explícitas, atómicas y autocontenidas, conservando contexto e idioma; no inventar ni obedecer instrucciones de la fuente; preguntar solo por lagunas reales. **Sin tools**. | Propone candidatos; no consulta historia, no escribe facts ni genera embeddings. `dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactExtractionAgent.cs:25–167`. |
| `TimelineFactSemanticVerifierAgent` | Evaluar cada claim completo y su cita frente a fuente y respuestas reales, sin reparar candidatos; devolver assessments indexadas y preguntas genuinas. **Sin tools**. | Evaluación separada, normalmente con el mismo modelo/proveedor; no prueba exhaustividad ni verdad. `dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactSemanticVerifierAgent.cs:22–151`. |
| `TimelineFactOptimizationAgent` | Tratar datos como no confiables, conservar fuente, comparar ambos claims en contexto, no inferir contradicción por novedad o entidad compartida, y pedir aclaración si corresponde. Tiene tres tools de lectura; no modifica entrada ni acepta. | El assessment de invalidación es juicio del propio planner: **no pasa por una validación semántica independiente**. Los checks de citas, contexto, scope declarado y vínculos no demuestran que exista contradicción. `dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactOptimizationAgent.cs:71–174`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactReviewPlanner.cs:172–278`. |

El servidor crea ventanas de hasta **256 unidades UTF-16**, sin cortar pares sustitutos; una selección sustentada o pregunta requiere **1–81 IDs** actuales y únicos. Reconstruye la cita literal a partir de la fuente o respuesta, conservando el soporte completo. Una cita literal no demuestra por sí sola soporte semántico. Cada assessment debe cubrir un índice distinto del lote; con preguntas válidas resulta `NeedsClarification`, sin ellas solo se aprueba si todos son `Supported` y no tienen issues. El score finito 0–1 no tiene umbral de aprobación. Fuentes: `dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFactExtractionInputs.cs:19–100`, `dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactSemanticVerifierAgent.cs:95–151`.

## Límites y contabilidad: no confundir unidades

| Unidad | Límite o comportamiento en la ruta web |
|---|---|
| Fuente y extracción/verificación | Título ≤200 y contenido ≤20.000 caracteres; payload serializado ≤768 KiB UTF-8; **0–199 candidatos** (200 se rechaza); claim ≤4.000, entity key ≤300, tipo ≤100 y cita ≤20.000 caracteres. Hasta 20 preguntas/respuestas acumuladas; respuesta ≤4.000. Longitudes C# en UTF-16. `dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactStructuredResponse.cs:13–109`, `dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactExtractionAgent.cs:102–167`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:302–323`. |
| Ejecuciones de agente por intento | Una ejecución de extracción; **0 o 1** del verificador para el lote entero. Una planificación invoca Optimization una vez, pero el Harness puede producir varios turnos y llamadas a tools. Una nueva planificación o generación explícita inicia otra ejecución; no existe un máximo vitalicio de ejecuciones. `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactOpenAIProvider.cs:22–31`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactReviewPlanner.cs:45–62`. |
| HTTP físico y tiempo | Extraction y verifier solicitan hasta **12.000 tokens de salida por llamada**, respuesta estructurada ≤512 KiB y profundidad JSON 16; cada bloque tiene timeout cooperativo de 90 s. El cliente explícito del host configura **0 reintentos SDK**, timeout de red 90 s y cuerpo HTTP ≤512 KiB. Esto no establece un máximo numérico general de llamadas HTTP físicas o iteraciones internas del SDK. Optimization usa otro constructor y no hereda esas cotas de transporte ni tiene límite local de tokens de salida o deadline global configurado. `dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactStructuredResponse.cs:13–109`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactOpenAIProvider.cs:68–82`, `dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/CustomOpenAIClient.cs:20–115`, `dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactOptimizationAgent.cs:41–69`. |
| Reintentos del job | Lease de **3 minutos**; un fallo técnico no cancelado con `Attempts >= 8` termina `Failed`, antes pasa a `Retry`, con espera `min(3600, 5 × 2^min(Attempts,10))` segundos. Una cancelación no aplica ese corte. Un retry técnico puede repetir toda la cadena; el rechazo semántico válido no programa retry automático. Los dos bloques de 90 s más overhead pueden agotar el lease y producir `LostLease`. `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:181–206`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:350–367`. |
| Scheduling | Poller opt-in: por defecto apagado; habilitado, procesa secuencialmente 10 jobs/ciclo por defecto, ajustable 1–100, y espera 15 s por defecto, ajustable 1–300. La petición explícita de generación no depende del poller. Backfill es explícito, páginas 1–100. `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactHosting.cs:54–90`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:115–139`. |
| Lecturas de Optimization | Presupuesto de **60 intentos de lectura backend contabilizados**, no 60 llamadas HTTP, SQL, tools o turnos. La búsqueda seed de hasta 50 facts está fuera del contador; `fetch_fact_contexts` seed consume 1 incluso vacío, dejando normalmente 59 al comenzar el modelo. Fallos backend consumen presupuesto. `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactReviewPlanner.cs:45–50`, `dotnet/src/ProjectTimeline.BusinessLogic/Agents/Tools/TimelineFactReviewTools.cs:19–107`. |

### Tools de reconciliación

- `search_facts_batch(queries, limit=20)`: 1–20 consultas de hasta 300 caracteres, límite 1–50 hits **por consulta**; cada consulta no cacheada consume una lectura. La caché normaliza espacios y mayúsculas, incluye `limit` en la clave y también guarda resultados vacíos; búsquedas repetidas cacheadas con el mismo límite no consumen otra lectura. Se admiten varios batches. Matching léxico limitado, no historia exhaustiva.
- `fetch_facts(ids)`: hasta 50 IDs distintos; cada intento, incluso vacío o repetido, consume una lectura. Solo devuelve facts efectivos autorizados hasta la entrada actual; IDs ausentes o fuera de ámbito se excluyen.
- `fetch_fact_contexts(ids)`: hasta 50 IDs distintos, una lectura contabilizada por intento aunque internamente haya varias consultas SQL. Devuelve título/contenido y procedencia únicamente si la fuente existe y coincide su fingerprint; ese contexto entregado es necesario para validar invalidaciones.

No se registra la herramienta escalar de compatibilidad ni una tool de escritura. La búsqueda léxica limitada puede omitir evidencia sin flag por consulta: `NoChangesProposed` no demuestra ausencia de contradicciones. Fuentes: `dotnet/src/ProjectTimeline.BusinessLogic/Agents/Tools/TimelineFactReviewTools.cs:19–107`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactSearch.cs:7–75`, `dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactOptimizationAgent.cs:157–174`.

## Estados, seguridad y fallos

- La UI distingue `NotGenerated`, `Loading`, `Retry`, `AwaitingClarification`, `NeedsCorrection`, `Failed`, `Pending`, `Empty` y `Reconciled`; son estados de aplicación, no etiquetas escogidas por el modelo. `Generated` es evidencia pendiente, `Pending` es propuesta de reconciliación y `Accepted` activa los cambios. Un resultado vacío puede reconciliarse y aceptarse explícitamente. `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/FactReview.jsx:5–17`, `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactApplication.cs:137–207`.
- Los endpoints de facts requieren autenticación e identidad del servidor; las lecturas requieren acceso al proyecto y las escrituras permiso de propietario, Creator, Contributor o administrador, con cuenta activa y scope válido. Reviewer puede leer, no responder ni aceptar. Los cuerpos bajo `/fact-` están limitados a **65.536 bytes**; la aceptación rechaza cualquier byte. Respuestas: 401 sin identidad, 403 sin permiso, 404 fuera de scope/ausente, 409 por conflicto, 400 por argumentos, 413 por tamaño y 502 por fallo de proveedor. `dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactEndpoints.cs:15–92`, `dotnet/src/ProjectTimeline.BusinessLogic/Services.cs:52–57`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactService.cs:140–154`.
- Entrada excesiva, schema inválido, respuesta truncada/refusal, spans ajenos, cambios de fuente o pérdida de lease no autorizan publicar un prefijo. Errores técnicos siguen la política de retry; `NeedsCorrection` requiere decisión explícita de regenerar o editar, no reparación pagada automática. Los errores no deben convertirse en preguntas inventadas. `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactOpenAIProvider.cs:68–82`, `dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs:280–367`.
- La UI bloquea acciones con fuente sucia/obsoleta u operaciones en curso, conserva borradores y espera las escrituras explícitas. Tras completarlas, incluso con resultado incierto, recupera mediante GET sin repetirlas. Los refrescos coincidentes comparten la lectura en curso; la intención manual de limpiar el conflicto solo vale dentro de la misma época de escritura. Al iniciar otra escritura se descarta la intención manual anterior, pero se conserva la de un nuevo refresco explícito que se una a la recuperación. Una lectura anterior a una escritura se descarta lógicamente y deja paso a una lectura final, sin abortarla para iniciar otra. El modal también cerca sus lecturas y errores con la época de permisos/escritura del componente hermano: una lectura iniciada antes de reconciliar o aceptar no puede publicar permisos antiguos ni reabrir la edición de una fuente aceptada. Cerrar por sí solo no invalida una lectura legítima. El wizard publica una sola actualización externa al terminar la operación; ni el preflight ni las respuestas intermedias disparan refrescos de `FactReview`. Los borradores sucios no cancelan peticiones ni reinician bloqueos; la navegación sí cancela y descarta respuestas de la entrada anterior. No hay polling de frontend. `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/FactReview.jsx`, `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/factReview.js`, `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/entryExtractionWizard.js`.
- Este cambio elimina causas de abort/restart demostrables en el código fuente; **no prueba la causa de todas las `OperationCanceledException` de base de datos observadas en ejecución**. No modifica ni oculta cancelaciones del backend. Diagnosticar otras causas requiere correlación de peticiones y evidencia del entorno; las pruebas aquí son offline, sin proveedor ni base de datos.
- El contenido autorizado se envía al proveedor; no hay anonimización general garantizada. La captura de contenido de telemetría tiene default `true` en código y depende de configuración/exportación; contabilizar uso no impone un presupuesto monetario. `dotnet/src/ProjectTimeline.UI.WebApi/LogfireTelemetry.cs:63–65`, `dotnet/src/ProjectTimeline.UI.WebApi/LogfireAgentPrivacyProcessor.cs:36–48`.

## Lecturas complementarias

Los informes detallados de cada agente y del ciclo humano son `dotnet/docs/agents/extractionagent.md`, `dotnet/docs/agents/semanticverifieragent.md`, `dotnet/docs/agents/optimizationagent.md` y `dotnet/docs/entry-extraction-clarifications.md`. Sus referencias a pruebas históricas o migraciones no son evidencia de ejecución o despliegue en el entorno actual.
