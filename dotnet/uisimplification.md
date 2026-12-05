# Simplificación de la UI: una línea temporal y búsqueda general conversacional

## 1. Objetivo y alcance

Cada proyecto debe presentar **una única línea temporal** y permitir consultar sus datos desde una pantalla general de búsqueda agéntica, exclusivamente textual y con contexto de conversación.

La búsqueda lateral de la lista de entradas se mantiene. Ambas pantallas reutilizan `SearchEntriesAgent`; no se crea un segundo agente con reglas o permisos diferentes.

Este documento especifica el comportamiento acordado, las tareas y sus criterios de aceptación. **No significa que todas las tareas estén implementadas ni desplegadas.** El estado registrado se detalla en la sección 5.

### Decisiones acordadas

- Mantener la estructura actual de base de datos, las relaciones y todos los datos existentes.
- Crear automáticamente una línea temporal principal para cada proyecto nuevo.
- Resolver de forma segura la línea principal de proyectos existentes; pedir una elección inicial solo cuando haya ambigüedad.
- Retirar de la UI las opciones de gestionar varias líneas temporales por proyecto.
- Elegir únicamente el proyecto en la búsqueda general; su línea principal determina el alcance.
- Mantener el historial de preguntas y respuestas y enviarlo en cada nueva pregunta para permitir repreguntas.
- No incorporar micrófono, dictado, reconocimiento de voz ni controles de entrada por voz.

## 2. Una línea temporal por proyecto

### 2.1. Resolución de la línea principal

La línea visible y consultable se identifica mediante `PrimaryTimelineId`. No se debe elegir silenciosamente la primera línea de una lista.

| Situación | Comportamiento requerido |
|---|---|
| Proyecto nuevo | Crear su línea temporal y asignarla como principal dentro de la misma operación lógica. |
| Proyecto existente con principal válida | Conservarla y utilizarla. |
| Sin principal y con una única línea | Adoptar esa línea como principal. |
| Sin principal y sin líneas | Crear una línea y asignarla como principal. |
| Sin principal y con varias líneas | Mostrar una selección inicial explícita entre las líneas del proyecto. No preseleccionar una arbitrariamente. |
| Referencia principal inválida o ajena | No mostrar ni consultar datos ajenos; resolver o bloquear con un error controlado según el caso. |
| Usuario con solo lectura | Puede utilizar una principal ya configurada. No puede crearla ni asignarla; la UI explica que hace falta un usuario con permisos de escritura. |

La elección inicial no es un selector permanente de líneas temporales. Una vez resuelta, el proyecto presenta solo su línea principal.

Las líneas secundarias históricas, sus entradas y sus relaciones se conservan. Ocultarlas en la UI no equivale a eliminarlas ni a revocar automáticamente accesos previamente autorizados.

### 2.2. Cambios de interfaz

- Mostrar una única sección de entradas, sin iterar y renderizar todas las líneas del proyecto.
- Retirar las pantallas y acciones de creación, listado, selección habitual y eliminación de múltiples líneas temporales.
- Retirar el selector de línea principal del formulario habitual de edición de proyecto.
- Conservar `primaryTimelineId` al guardar otros campos del proyecto; omitirlo o enviarlo nulo no debe borrar una asignación existente.
- Reutilizar el componente de entradas y su búsqueda lateral, sin reescribir los flujos de extracción o reconciliación.
- Ofrecer estados de carga, configuración inicial, permiso insuficiente, error y reintento.
- Cancelar peticiones y descartar respuestas obsoletas al cambiar de proyecto o desmontar la pantalla. Proteger tanto la resolución como la carga posterior de metadatos.

### 2.3. Compatibilidad

- Las antiguas rutas de gestión de líneas pueden conducir al workspace del proyecto, sin permitir crear otra línea desde la UI.
- Conservar los identificadores y enlaces directos autorizados a entradas existentes, incluidas las de líneas secundarias históricas. No redirigir una entrada secundaria hacia otra entrada de la principal.
- Mantener el modelo relacional y los contratos heredados necesarios para compatibilidad.
- La regla de una línea es una simplificación del producto y de su UI, **no una nueva restricción de cardinalidad en la base de datos**. No se debe afirmar que la API heredada o el esquema impiden por sí mismos almacenar varias líneas.

### 2.4. Contrato de resolución implementado

`POST /api/projects/{projectId}/timeline/resolve`

Acepta cuerpo vacío, `{}` o una elección inicial explícita:

```json
{"timelineId":"<uuid>"}
```

Respuesta correcta:

```json
{"projectId":"<uuid>","timelineId":"<uuid>"}
```

| Resultado | Respuesta |
|---|---|
| Resolución correcta o ya resuelta | `200` con proyecto y línea principal. |
| Varias candidatas sin elección | `409`, `error: timeline_selection_required`, con `candidates: [{id, code, name}]`. |
| Elección inválida o ajena al proyecto | `400`, `invalid_timeline_selection`. |
| Identidad no válida | `401`. |
| Sin acceso o sin permiso para inicializar | `403`, `project_access_denied` o `project_write_required`. |
| Intento de cambiar una principal ya resuelta | `409`, `timeline_already_resolved`. |
| Conflicto concurrente al resolver | `409`, `timeline_resolution_conflict`; presentar una recuperación controlada, sin bucles automáticos. |

La resolución debe validar identidad y permisos persistidos, ser idempotente y no borrar líneas. La creación y asignación deben ser transaccionales cuando se usa una base relacional.

## 3. Búsqueda general conversacional

### 3.1. Recorrido de usuario

1. Abrir la búsqueda general desde la navegación global.
2. Elegir un proyecto autorizado.
3. Resolver su línea principal con el mismo mecanismo que utiliza el workspace. Si requiere configuración inicial, completar ese paso antes de consultar.
4. Escribir una pregunta y enviarla.
5. Mostrar la respuesta con sus resultados y referencias verificadas.
6. Escribir una repregunta; enviar la nueva pregunta junto con todos los turnos anteriores completados de esa conversación.
7. Permitir iniciar una nueva conversación. Cambiar de proyecto limpia el contexto anterior y cancela o invalida sus peticiones pendientes.

### 3.2. Historial y presentación

- Conservar mensajes de usuario y respuestas del agente durante la conversación de la pantalla.
- El contexto debe permitir referirse a los datos obtenidos anteriormente, no limitarse a reenviar la última pregunta aislada.
- El historial enviado debe corresponder al proyecto y la línea activos; no mezclar conversaciones de proyectos distintos.
- No registrar como respuesta correcta una petición fallida, cancelada o descartada por cambio de contexto.
- Mantener los turnos completados al producirse un error recuperable y permitir reintentar sin duplicarlos.
- Definir límites explícitos de tamaño y número de mensajes. Al alcanzarlos, explicar la situación y ofrecer una nueva conversación; no truncar silenciosamente el contexto.
- La persistencia entre recargas o sesiones no forma parte de este alcance. El historial se mantiene en memoria durante la conversación.
- Mostrar estados de envío, resultados, ausencia de evidencia, error y cancelación.
- Ofrecer navegación por teclado y presentación adaptable a pantallas pequeñas.
- No añadir entrada por voz.

### 3.3. Encaje con el agente existente

Mantener el recorrido actual y añadir contexto conversacional:

```text
Proyecto → línea principal autorizada
    → pregunta actual + historial validado
    → planificación con SearchEntriesAgent
    → recuperación de evidencia controlada por el servidor
    → síntesis con pregunta, historial y evidencia recién obtenida
    → validación de citas y respuesta
```

El agente debe interpretar qué información buscar a partir de la pregunta y sus antecedentes. La recuperación sigue pasando por el código y las herramientas existentes; el cliente no decide qué datos quedan autorizados.

Requisitos del backend:

- Añadir un contrato POST para pregunta e historial, conservando el GET utilizado por la búsqueda lateral y la invocación sin historial.
- Validar formato, roles `user`/`assistant`, orden, contenido y límites antes de invocar al proveedor.
- No aceptar mensajes `system` ni instrucciones privilegiadas suministradas como historial por el cliente.
- Incorporar el historial como **contexto no confiable** tanto en planificación como en síntesis.
- Recuperar y validar evidencia en cada turno. Una respuesta o cita anterior no acredita por sí misma que el dato siga vigente o autorizado.
- Mantener las comprobaciones de proyecto, línea, revisión, vigencia de facts y citas de la operación actual.
- Propagar cancelación y conservar la gestión categorizada de errores.

El esquema exacto del nuevo POST conversacional queda por implementar; no debe confundirse con un endpoint ya disponible.

## 4. División de tareas y criterios de aceptación

### T1 — Provisión y resolución de la línea única

**Entrega:** creación automática para proyectos nuevos y resolución autorizada de los existentes.

- [x] Crear y asignar la principal al crear el proyecto.
- [x] Resolver proyectos con cero, una o varias líneas según las reglas anteriores.
- [x] Rechazar elecciones ajenas, cambios contradictorios y escrituras sin permiso.
- [x] Conservar líneas históricas y la principal al editar el proyecto.
- [x] Verificar idempotencia y concurrencia dentro de la cobertura disponible.
- [ ] Validar transacciones y concurrencia entre procesos contra PostgreSQL real; las pruebas InMemory no lo demuestran.

**Superficies principales:** `src/ProjectTimeline.BusinessLogic/Services.cs`, `ProjectTimelineProvisioning.cs`, `src/ProjectTimeline.UI.WebApi/Program.cs`, `ProjectTimelineEndpoints.cs` y pruebas de provisión/persistencia.

### T2 — Presentación de una sola línea en la UI

**Entrega:** un workspace sin gestión habitual de múltiples líneas y con configuración inicial segura.

- [x] Mostrar una sola instancia de las entradas de la línea principal.
- [x] Retirar el selector habitual de principal y las acciones de gestión múltiple.
- [x] Preservar la principal en el formulario de edición de proyecto.
- [x] Integrar configuración inicial, permisos, errores y reintentos.
- [x] Proteger resolución y metadatos frente a respuestas obsoletas.
- [x] Mantener búsqueda lateral y enlaces directos compatibles.
- [ ] Completar la evaluación y verificación independiente de esta unidad antes de cerrarla.

**Superficies principales:** `src/ProjectTimeline.UI.WebApi/ClientApp/src/App.jsx`, `projectTimeline.js`, `ProjectTimelineSetup.jsx`, pruebas JS, `tests/projectTimeline.browser.mjs` y `tests/ProjectTimeline.Tests/HostedUiTests.cs`.

**Reutilización para T4:** `createProjectTimelineResolver`, `useProjectTimeline(projectId)` y el componente `ProjectTimelineSetup`.

### T3 — Contexto conversacional en el agente y la API

**Entrega:** repreguntas contextualizadas utilizando el mismo agente que la búsqueda lateral.

- [ ] Definir el modelo de turnos y los límites de entrada.
- [ ] Añadir el POST conversacional sin romper el GET existente.
- [ ] Validar historial antes de utilizar el proveedor.
- [ ] Pasar contexto no confiable a planificación y síntesis.
- [ ] Recuperar evidencia y validar citas de nuevo en cada turno.
- [ ] Cubrir roles falsificados, entrada excesiva, permisos, cancelación y compatibilidad sin historial.

**Superficies previstas:** `src/ProjectTimeline.BusinessLogic/Agents/SearchEntriesAgent.cs`, un modelo de turnos en `Agents/AgentModels/`, `src/ProjectTimeline.UI.WebApi/TimelineFactInformationEndpoints.cs` y pruebas de conversación/contratos.

### T4 — Pantalla general de búsqueda textual

**Entrega:** selección de proyecto, preguntas, respuestas y repreguntas desde la navegación global.

- [ ] Añadir ruta, enlace de navegación y pantalla de búsqueda.
- [ ] Reutilizar la resolución de línea principal de T2.
- [ ] Mantener y mostrar la conversación; enviar todos sus turnos completados con cada pregunta.
- [ ] Reutilizar normalización y presentación de resultados/citas existentes.
- [ ] Añadir nueva conversación, gestión de errores y prevención de envíos duplicados.
- [ ] Cancelar y descartar respuestas antiguas al cambiar de proyecto.
- [ ] Verificar teclado, vista móvil y ausencia de controles de voz.

**Superficies previstas:** `src/ProjectTimeline.UI.WebApi/ClientApp/src/GlobalSearch.jsx`, `globalSearch.js`, sus pruebas, integración acotada en `App.jsx`, estilos específicos y `tests/globalSearch.browser.mjs`.

### T5 — Verificación de integración y documentación

**Entrega:** evidencia reproducible del recorrido completo y limitaciones explícitas.

- [ ] Ejecutar las pruebas focalizadas del backend y la suite JS aplicable.
- [ ] Verificar en navegador resolución, dos turnos, cambio de proyecto, errores y búsqueda lateral.
- [ ] Ejecutar el build Release y el build frontend con salida temporal, sin sobrescribir `wwwroot`.
- [ ] Separar pruebas con APIs simuladas de pruebas con backend, proveedor y PostgreSQL reales.
- [ ] Documentar los checks fallidos, no ejecutados o pendientes; no presentar una prueba offline como validación de un despliegue.

Dependencias: **T1 → T2; T2 y T3 → T4; todas → T5**. No ejecutar escritores simultáneos sobre el mismo árbol de trabajo.

## 5. Estado registrado y evidencia disponible

| Unidad | Estado | Evidencia |
|---|---|---|
| T1 | Implementada y verificada de forma independiente dentro de la cobertura disponible. | 37/37 pruebas .NET, reproducidas por verificador independiente; sin defectos bloqueantes identificados. |
| T2 | Implementada; evaluación y verificación independiente pendientes. | El escritor reportó 55/55 pruebas JS, 44/44 .NET y 19/19 escenarios React/Vite/Chrome con APIs simuladas. |
| T3 | Pendiente. | No hay implementación ni comprobaciones observadas en esta sesión. |
| T4 | Pendiente. | No hay implementación ni comprobaciones observadas en esta sesión. |
| T5 | Pendiente. | No se ha completado la verificación integral. |

Las pruebas de T1 usan TestServer/InMemory: no acreditan rollback real de PostgreSQL ni serialización entre procesos. Las de navegador de T2 utilizan React y Chrome reales con APIs simuladas: no acreditan integración con un backend desplegado. Estos resultados corresponden al momento de esas ejecuciones, no garantizan que cambios posteriores de otras tareas sigan pasando.

No se ha realizado commit ni publicación como parte de estas unidades. El seguimiento operativo está en [`../odd/tasks/global-agentic-search.md`](../odd/tasks/global-agentic-search.md).

## 6. Comprobaciones previstas

Desde `dotnet/`, usando las dependencias existentes:

```bash
# Provisión y persistencia: ejecutado en T1.
dotnet test tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj \
  --no-restore --configuration Release -p:SkipClientBuild=true \
  --filter 'FullyQualifiedName~ProjectTimelineProvisioningTests|FullyQualifiedName~ApiPersistenceTests'

# Resolución en la UI y regresión de búsqueda lateral: ejecutado por el escritor de T2.
node --test src/ProjectTimeline.UI.WebApi/ClientApp/src/projectTimeline.test.js \
  src/ProjectTimeline.UI.WebApi/ClientApp/src/timelineSearch.test.js

# Integración: pendiente de ejecución como cierre de la funcionalidad.
node --test src/ProjectTimeline.UI.WebApi/ClientApp/src/*.test.js
dotnet build ProjectTimeline.sln --no-restore \
  --configuration Release -p:SkipClientBuild=true
```

Los nuevos tests conversacionales y del buscador global se añadirán a estas comprobaciones cuando existan. Los runners de navegador se ejecutan desde `src/ProjectTimeline.UI.WebApi/ClientApp`, con Playwright y Chrome disponibles y caché temporal. El build frontend debe dirigir su salida a una carpeta temporal: el build por defecto puede reemplazar los assets publicados en `wwwroot`.

Para cambios de comportamiento con pruebas deterministas ejecutables, observar primero el fallo esperado y después su corrección. Para cambios exclusivamente documentales, comprobar contenido, rutas y coherencia; no inventar evidencia RED/GREEN.

## 7. Trabajo separado: recuperación híbrida y grafos

La pantalla conversacional y la simplificación de líneas **no requieren por sí mismas cambiar el esquema de facts ni el motor de recuperación**.

La exploración de esta funcionalidad encontró full-text activo y embeddings almacenados, pero sin recuperación vectorial en el camino inspeccionado. La especificación separada de búsqueda híbrida/grafo está en [`grafsearchrequiremenest-es.md`](grafsearchrequiremenest-es.md). Ese documento define su alcance y condiciones; esta entrega no instala extensiones, crea grafos ni modifica el ranking.

Tampoco se incluye aquí la retirada de snapshots ni la implementación del motor de reconciliación guiada. Son trabajos separados que deben coordinarse antes de modificar superficies compartidas como `Services.cs`, `Program.cs` o `App.jsx`.
