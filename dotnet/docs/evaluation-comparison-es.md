# Archivos tipados de comparación de evaluaciones

[Inicio](../../README-es.md) · [English](evaluation-comparison.md)

`ProjectTimeline.Evaluation` es una biblioteca .NET 10 independiente de proveedores y bases de datos, sin dependencias de paquetes. Usa sus factorías tipadas de entradas, serializador JSONL, almacén de archivos versionado, lector CSV de escenarios y métricas emparejadas. `ProjectTimeline.EvaluationWeb` es la UI local independiente de comparación; las integraciones de evaluadores permanecen separadas.

El flujo es **capturar una vez → juzgar la misma respuesta → anotar y comparar**. El lado Human contiene la respuesta original del objetivo, inicialmente sin calificar; el lado LLM copia esa respuesta y añade un juicio del modelo. `JudgeType` identifica estos dos lados; `ScenarioType` clasifica el escenario. Empareja por el `Number` declarado en el CSV, nunca por el ordinal de fila de un ejecutor. `Response` conserva el JSON estructurado original (o un envoltorio de texto `{"Text":"..."}`), no un resultado de dominio publicado ni un diagnóstico técnico. La reconciliación y los cambios de UI/agentes de producción quedan fuera del alcance.

## Inicio rápido: lanzar la UI independiente de comparación

Los comandos suponen un SDK .NET 10 instalado y restauraciones ya en caché. Compila desde la **raíz del repositorio**; después el lanzamiento con proyecto absoluto siguiente funciona desde **cualquier directorio de trabajo**, sin `--root`. Cada comando `--no-build` requiere una compilación actual de ese proyecto.

```bash
dotnet build dotnet/src/ProjectTimeline.EvaluationWeb/ProjectTimeline.EvaluationWeb.csproj --no-restore
# Run this from another directory if desired:
dotnet run --no-build --no-restore --no-launch-profile --project "C:/Data/formacion/aishippinglabs-project-xabiarrieta/dotnet/src/ProjectTimeline.EvaluationWeb/ProjectTimeline.EvaluationWeb.csproj"
```

Abre **http://127.0.0.1:7733**. El archivo fuente `dotnet/src/ProjectTimeline.EvaluationWeb/appsettings.json` selecciona la carpeta solicitada:

```json
{
  "Evaluation": {
    "JsonFilesDirectory": "C:/Data/formacion/aishippinglabs-project-xabiarrieta/Evaluations/JsonFiles"
  }
}
```

La compilación/publicación lo copia como **`ProjectTimeline.EvaluationWeb.appsettings.json`** junto a la aplicación. El arranque lee únicamente ese archivo local de aplicación mediante `AppContext.BaseDirectory`, no un archivo de configuración del directorio de trabajo del proceso/repositorio. Los directorios relativos configurados se resuelven respecto a esa misma base de aplicación. Los nombres desplegados separados por ejecutable evitan colisiones cuando las pruebas referencian varias aplicaciones.

`--root` sustituye el directorio configurado; para una fixture desechable u otra suite:

```bash
dotnet run --no-build --no-restore --no-launch-profile --project "C:/Data/formacion/aishippinglabs-project-xabiarrieta/dotnet/src/ProjectTimeline.EvaluationWeb/ProjectTimeline.EvaluationWeb.csproj" -- --root "C:/local/evaluation-suites" --port 7744
```

La raíz seleccionada debe existir. Si faltan configuración/clave se requiere `--root`; la web nunca recurre al directorio de trabajo actual. JSON inválido, un ajuste de tipo incorrecto/null o un directorio vacío fallan claramente. `--port` vale 7733 por defecto y cambia solo el puerto loopback; `--help` muestra el uso sin cargar configuración. Los argumentos desconocidos/duplicados y puertos inválidos siguen fallando. El host arranca sin archivo seleccionado, servicios de la aplicación de producción, proveedores de modelos, base de datos, configuración automática de entorno ni secretos de usuario. Su única referencia de proyecto es `ProjectTimeline.Evaluation`. Los recursos están incrustados; no hace falta instalar ni compilar con npm.

La API compartida es `EvaluationDirectorySettings.Load(absoluteApplicationBase, settingsFileName)`, con `JsonFilesDirectory` y `ResolveCanonicalPath(path)`. Las rutas canónicas absolutas explícitas permanecen absolutas; los nombres relativos se resuelven bajo el directorio configurado. Sin configuración/clave, la resolución de rutas canónicas de productores conserva el comportamiento existente relativo al directorio actual. Esto solo selecciona rutas, no la política de almacenamiento/sobrescritura; consulta [Configuración compartida del directorio canónico](#configuración-compartida-del-directorio-canónico).

1. Explora la raíz configurada, abre un subdirectorio o introduce un **directorio relativo** separado por barras y elige **Browse**. **Parent directory** nunca sube por encima de la raíz configurada.
2. Elige un archivo `.jsonl` existente. Es el archivo original local del servidor, no una copia subida ni un `fakepath` del navegador. Un JSONL vacío es válido; los archivos mal formados muestran un error sin reescribirse.
3. Edita **Rating** de Human, **Correction** de LLM o cualquiera de los campos **Explanation**. Los demás campos de anotación están deshabilitados; respuestas y metadatos no tienen API de edición. Los cambios se guardan automáticamente tras 450 ms de inactividad.
4. Espera a **Saved** antes de cerrar. El cambio de directorio/archivo está deshabilitado durante la espera, solicitudes y errores no guardados conservados. Los filtros y controles compartidos del árbol no descartan borradores. Las confirmaciones de guardado nunca reconstruyen los campos de texto ni mueven el foco.

La raíz puede contener directorios anidados y archivos JSONL. Se rechazan rutas absolutas, componentes `.`/`..`, barras inversas, flujos alternativos, nombres de dispositivo reservados y archivos que no sean JSONL. Los directorios y archivos enlazados/de reanálisis se omiten de los listados y se rechazan en solicitudes directas; la raíz configurada y sus antecesores también deben estar libres de enlaces. Los archivos auxiliares `.lock` enlazados o que son directorios se rechazan antes de usar la biblioteca. Los archivos seleccionados ausentes no se crean. Todas las escrituras usan `EvaluationFileStore.EditAnnotationAsync`, la ruta seleccionada y su versión esperada; no se expone editor JSON bruto ni endpoint de reemplazo. Las lecturas también crean el archivo auxiliar persistente `.lock` de la biblioteca, por lo que los directorios seleccionados deben permitir escritura.

### Recuperación del guardado automático

- Una cola única serializa las escrituras de todas las tarjetas, agrupa borradores más recientes y avanza la versión devuelta después de cada guardado satisfactorio. El texto escrito durante una solicitud no se borra al confirmarla.
- Los fallos de E/S/red/validación conservan los borradores completos de anotación en memoria y muestran **Retry retained drafts**. El panel de borradores conservados permite copiar el texto exacto. El reintento renueva primero la sesión contra falsificación de solicitudes.
- Un conflicto de versión nunca reintenta automáticamente contra una versión más reciente. Elige **Reload latest (keep drafts)**: se leen los últimos metadatos/respuestas/calificaciones, se superponen los borradores locales editables y el guardado permanece pausado. Revisa y después elige explícitamente **Retry retained drafts** para aplicar esos borradores a la nueva versión. Esto puede reemplazar intencionadamente anotaciones modificadas externamente. Una entrada eliminada permanece en el panel de borradores y falla visiblemente hasta resolverse o descartarse explícitamente.
- Ambas acciones de recarga cancelan la espera **antes** de leer la instantánea y bloquean guardado, recargas repetidas y cambio de archivo hasta completarse. La recarga se deshabilita/rechaza mientras hay un POST de guardado activo, antes de cualquier GET o instalación de instantánea. Los controles de edición están deshabilitados durante la recarga; cualquier entrada tardía se conserva y superpone, no se elimina como confirmada. Las entradas y la versión de guardado avanzan juntas antes de las notificaciones de estado/renderizado.
- **Discard drafts and reload** requiere confirmación y descarta solo las revisiones de borrador confirmadas después de cargar correctamente la última instantánea. La entrada más reciente recibida durante ese GET permanece como borrador pausado. Los errores de recarga/red conservan las entradas/versión/borradores anteriores y el guardado automático pausado; ninguna recarga fallida informa **Saved** ni escribe silenciosamente. Una recarga fallida por conflicto sigue requiriendo una recarga satisfactoria antes de reintentar. Un aviso al salir del navegador protege las ediciones pendientes, pero cerrar o fallar una pestaña aún puede perder borradores en memoria; no se usan localStorage, baliza en segundo plano ni persistencia sin conexión.

### Lectura de la comparación

Las filas se emparejan por Number y ordenan ascendentemente; un juez ausente conserva una celda vacía. Los filtros Category y ScenarioType coinciden con cualquiera de las tarjetas (ambos predicados de metadatos deben coincidir con la misma tarjeta); Number es exacto. Las métricas se recalculan a partir de los pares filtrados completos usando los campos Rating originales, nunca Correction, con `n/a` para denominadores cero y un recuento de calificaciones emparejadas. Las ediciones de Rating de Human afectan a esas métricas; las de Correction de LLM no.

Cada tarjeta muestra **Input (read-only)** encima del Response original. Las cadenas Input nativas se muestran como texto plano literal, conservando saltos de línea y texto parecido a marcado sin comillas ni escapes JSON. Input ausente/null/cadena vacía tiene cuerpo en blanco; `0` y `false` permanecen visibles. Objetos y arrays usan el árbol JSON expandible existente, incluidos `{}` / `[]` para contenedores vacíos. Las claves de contexto fuente no se filtran ni se tratan como campos de anotación. Input no tiene editor ni API de mutación y sobrevive a los guardados automáticos de anotaciones. Los archivos heredados siguen siendo legibles con contexto vacío; los cuatro archivos de `agent-judgments-20261114T111753Z` tienen ahora un [enriquecimiento de Input sin conexión](#enriquecimiento-de-input-sin-conexión-de-la-ejecución-existente) documentado por separado.

Los objetos/arrays Input y Response tienen botones de expansión accesibles. La expansión se comparte por ruta estructural entre **todas** las tarjetas, incluidas rutas coincidentes reveladas después, pero Input y Response usan espacios de nombres raíz distintos: alternar uno nunca alterna el otro. Los índices de array y claves de objeto son distintos; las claves arbitrarias no pueden colisionar mediante `/` u otros delimitadores. Los controles de árbol no reconstruyen tarjetas ni restablecen borradores, filtros o contexto de instantánea. Las respuestas primitivas/null y envoltorios `{ "Text": "..." }` se muestran sin interpretación. Todo el contenido de archivo se inserta mediante APIs DOM de texto plano, nunca HTML. En escritorio Human está a la izquierda y LLM a la derecha; las pantallas estrechas apilan las tarjetas con sus etiquetas de juez.

Para comprobaciones de navegador, limita `.tree[data-context="input"]` o `.tree[data-context="response"]` dentro de `.card[data-judge]`. Sus botones de árbol exponen `data-path` y `aria-expanded`; el texto Input usa `.tree-leaf`, mientras que Input vacío no tiene hijos. La verificación real en navegador de seguridad, expansión, foco y diseño adaptable es independiente de las comprobaciones HTTP/Node.

### API HTTP y salvaguardas locales

| Solicitud | Resultado |
|---|---|
| `GET /api/session` | `{ "token": "..." }` más cookie contra falsificación HttpOnly, SameSite=Strict. Las claves son efímeras; no hay archivos de claves en el directorio de usuario. |
| `GET /api/directory?path=nested` | `{ path, parent, directories: [{ name, path }], files: [{ name, path }] }`; ruta vacía indica raíz. No se devuelve la raíz absoluta. |
| `GET /api/snapshot?file=nested/suite.jsonl` | `{ file, version, entries }`; DTO de entradas tipadas camelCase, fecha canónica y valores enum de cadena, JSON Response opaco. |
| `POST /api/annotations` | Mismo DTO de instantánea tras una edición tipada de anotación. Requiere `Origin` del mismo origen, cookie, `Content-Type: application/json` y `X-Evaluation-CSRF: <token>`. |

Cuerpo de solicitud Human (usa la versión exacta de la instantánea):

```json
{"file":"nested/suite.jsonl","version":"<snapshot-version>","number":1,"judgeType":"Human","rating":"Bad","explanation":"Missing evidence"}
```

Para LLM, envía `"judgeType":"LLM","correction":"Good"` en lugar de Rating. Null/cadena vacía borra la anotación editable. Las propiedades JSON desconocidas (incluido Response), valores enum inválidos, ediciones de rol prohibidas y explicaciones null fallan con 400; archivos/identidades ausentes devuelven 404, versiones obsoletas 409, JSONL mal formado 422, acceso denegado 403 y fallos de E/S de archivo 503. Los errores son `{ "error": "..." }`, no sobrescrituras silenciosas. Las solicitudes tienen un límite de cuerpo de 1 MiB.

El host solo escucha en loopback IPv4 y rechaza pares no loopback, nombres/puertos Host no reconocidos, Origins externos/null y Fetch Metadata entre sitios. También se acepta acceso mediante `localhost` en el puerto configurado cuando se resuelve a IPv4. No se habilita CORS ni confianza en cabeceras reenviadas. CSP restringe scripts/estilos/conexiones al propio origen y deniega marcos, código inline, objetos y formularios; las respuestas son no-store/nosniff. Es una herramienta local de un solo usuario, no autenticación ni un servicio expuesto a internet. Elige una raíz confiable: la protección rechaza enlaces observados pero no aísla un proceso local malicioso que compita con reemplazos del sistema de archivos, alias hardlink o escrituras no cooperantes entre la comprobación final y el renombrado. Siguen aplicándose las limitaciones de persistencia de la biblioteca indicadas abajo.

### Fixture sintética y puntos de verificación

`evals/examples/evaluation-comparison.jsonl` contiene únicamente datos explícitamente sintéticos: filas emparejadas, ambos casos de lado ausente, envoltorios de texto, objetos tipados/anidados, arrays, contenedores vacíos, primitivos, null, cadenas que parecen marcado y Unicode. Inicialmente tiene cuatro pares calificados: exactitud 50%, precisión 50%, exhaustividad 50%. Para comprobaciones de mutación/navegador, cópialo a una raíz desechable de **directorio de salida**, nunca uses archivos de evaluación o etiquetas reales. Inicia contra esa raíz con el comando anterior (y `--port` opcional).

Comprobaciones focalizadas:

```bash
dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore -p:SkipClientBuild=true --filter 'FullyQualifiedName~EvaluationProducerSettingsTests|FullyQualifiedName~EvaluationDirectorySettingsTests|FullyQualifiedName~EvaluationComparisonWebTests|FullyQualifiedName~FactEvaluatorCommandTests'
node --test dotnet/src/ProjectTimeline.EvaluationWeb/tests/*.test.mjs
```

Las pruebas de configuración proporcionan bases de aplicación aisladas sin cambiar el directorio actual/entorno; las pruebas HTTP usan TestHost y directorios sintéticos únicos bajo la salida de pruebas, nunca proveedores en vivo ni JSONL real. La prueba real de enlace simbólico/reanálisis se omite explícitamente cuando Windows deniega la creación de la fixture por falta del privilegio de enlace simbólico; las pruebas ordinarias de rechazo de rutas, directorio auxiliar y conexiones no loopback sí se ejecutan. Las pruebas integradas de Node cubren emparejamiento/filtrado/métricas, estado estructural del árbol, espera/agrupación, ediciones en curso, fallos y recuperación explícita de conflictos. Promesas GET/POST y temporizadores controlados ejercitan el ciclo de vida compartido `AutosaveQueue.reloadLatest(read, install, { discard })` de la aplicación: lecturas retenidas, rechazo con guardado activo, recarga repetida, lecturas fallidas, descarte confirmado y borradores más recientes. Su instalador asigna sincrónicamente las entradas preparadas; devuelve false sin recuperar ni instalar cuando otro guardado/recarga posee la cola. La verificación real en navegador es independiente: estas pruebas no demuestran foco, diseño ni interacciones renderizados en navegador. Usa un navegador actual compatible con módulos, Fetch y `AbortSignal.timeout` (Chromium/Firefox/Safari actuales). No se requieren solicitudes externas/CDN.

Puntos de automatización del navegador: `#directory-path`, `#browse-form`, `button[data-directory]`, `button[data-file]`, `#selected-file`, `#status` (`data-error`), `#category-filter`, `#scenario-filter`, `#number-filter`, `#metrics`, `.paired-row[data-number]`, `.card[data-judge]`, `#human-1-rating`, `#llm-1-correction`, `#human-1-explanation` (ID análogos para otros Number), `.tree button[data-path]` con `aria-expanded`, `#retry`, `#reload`, `#discard` y `#retained-drafts`. Las solicitudes retrasadas deliberadamente deben conservar el texto/foco más reciente del textarea; una edición sintética externa debe producir 409 y conservar borradores durante **Reload latest**, sin escribir hasta un reintento explícito.

## Configuración compartida del directorio canónico

Los siguientes ajustes describen las aplicaciones independientes y los adaptadores históricos de búsqueda; el JudgeTestRunner gestionado usa en cambio su `--evaluations-root`. Las aplicaciones incluyen `dotnet/src/ProjectTimeline.<application>/appsettings.json` con el mismo `Evaluation:JsonFilesDirectory` mostrado arriba. La compilación/publicación despliega cada uno como `ProjectTimeline.<application>.appsettings.json` junto a su propia aplicación, evitando colisiones en la salida compartida de pruebas. El arranque carga desde `AppContext.BaseDirectory`; los directorios relativos configurados usan esa base estable, nunca el directorio actual. Todas las rutas de ayuda retornan antes de leer configuración o credenciales.

| Aplicación | Aplicación del ajuste |
|---|---|
| EvaluationWeb | Raíz del navegador; `--root` explícito la sustituye |
| SearchFactsEvaluator | Solo `--comparison-output` opcional (captura Human) |
| SearchFactsJudge | Solo `--comparison` (actualización LLM en el mismo archivo) |
| FactsEvaluator | `extract`/`validate --output`; `judge-extract`/`judge-validate --comparison` |

Los nombres de archivo canónicos absolutos sustituyen el directorio configurado. Los nombres canónicos relativos se resuelven bajo él; la ausencia de configuración/clave conserva la resolución heredada relativa al directorio actual para productores. La configuración inválida falla antes de crear el proveedor. Las opciones de nombre de archivo siguen siendo obligatorias donde antes lo eran; la configuración nunca habilita automáticamente la exportación de comparación de búsqueda ni proporciona nombres de archivo.

**Las rutas no canónicas no cambian:** `--output` del evaluador de búsqueda debe ser un JSONL nuevo junto a su CSV de entrada (con un manifiesto nuevo); `--output` del juez de búsqueda heredado es un directorio de informes nuevo. Las rutas de Input, prompt, etiquetas, `--report` explícito de hechos y `--source-report` obligatorio no usan el directorio configurado. Los informes predeterminados de hechos permanecen junto a la comparación resuelta. Los jueces reutilizan respuestas capturadas e informes fuente vinculados, nunca buscan informes ni regeneran respuestas.

## Búsqueda: ejecutar la respuesta una vez y comparar juicios (T4)

El ejecutor unificado selecciona la suite CSV de búsqueda gestionada, reutiliza respuestas guardadas y captura las ausentes antes de juzgar. Consulta [JudgeTestRunner](../src/ProjectTimeline.JudgeTestRunner/README-es.md). Los siguientes detalles de adaptadores describen API internas históricas, no modos expuestos del ejecutor; su comportamiento de reemplazo por lotes e informes no describe ejecuciones gestionadas. Los adaptadores de extracción/validación semántica y su flujo de consola independiente se documentan abajo.

### Comandos y flujo de trabajo

Desde la raíz del repositorio:

```bash
dotnet build dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj --no-restore
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj --no-build --no-restore -- --help
```

La ayuda retorna antes de acceder al entorno/clave/base de datos. Lo siguiente **no es un comando de verificación sin conexión**: generar respuestas pendientes necesita configuración de conexión/clave del proceso de lanzamiento y un ámbito autorizado de base de datos; juzgar necesita `OPENAI_API_KEY`. Obtén los tres identificadores de ámbito de un administrador autorizado.

```bash
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj --no-build --no-restore -- search --test-id run1 --evaluations-root Evaluations --actor-id <actor-guid> --timeline-id <timeline-guid> --expected-project-id <project-guid>
```

Los comandos heredados `search-evaluate` y `search-judge` y los modos arbitrarios de entrada/comparación no están expuestos. El resto de la discusión hasta la siguiente sección de API de adaptador documenta únicamente API internas históricas.

Ejemplo de CSV convencional (la posición de fila deliberadamente no es la identidad):

```csv
Number,Question,Category,Type
42,Which requirement is documented?,search,normal
7,What remains unsupported?,search,edge
```

- `--comparison-output <canonical.jsonl>` es opcional. Sin él, el evaluador conserva su analizador CSV estricto existente de `question` en minúsculas, CLI, ordinales, política CreateNew de JSONL/manifiesto, costes, diagnósticos de citas y contabilidad de cancelación. Las entradas heredadas flexibles existentes **no** adquieren nuevos requisitos de Number.
- Con él, `EvaluationScenarioCsv` admite cabeceras convencionales Number/Question/Category/Type sin distinguir mayúsculas y el CSV heredado de búsqueda de 50 filas sin cambios con registros completos entrecomillados. Number debe ser una identidad positiva y única declarada en el CSV. La ruta opcional valida y contrasta todos los metadatos, colisiones de rutas/archivos auxiliares y la instantánea canónica existente **antes** de crear entorno/backend/proveedor. Para CSV en minúsculas admitidos anteriormente se conservan los campos de escenario heredados originales; los formatos comunes/de fila completa recién admitidos usan campos normalizados. El ordinal heredado sigue siendo la posición de fila, separado del Number canónico.
- El directorio padre canónico debe existir; el archivo canónico puede estar ausente o ser una instantánea válida existente. No debe coincidir con entrada, salida heredada, manifiesto ni sus identidades de bloqueo. Se rechazan enlaces/padres de reanálisis observables y archivos auxiliares inseguros. Usa rutas canónicas libres de enlaces; los alias hardlink y reemplazos concurrentes del sistema de archivos local no están aislados.
- Una ejecución de respuesta completada reemplaza todo el rol Human solo con valores públicos `TimelineFactInformationResponse` capturados correctamente (Content, Facts, Citations, Coverage, SourceContexts, ContextCitations, Research). El `Input` canónico copia la celda original de definición JSON nativa de `EvaluationScenarioCsv`, mapeada del ordinal de fila heredado al Number declarado; nunca es Expected, Question, metadatos, Response ni un prompt. Las celdas ausentes/vacías y definiciones heredadas de cuatro columnas/fila completa entrecomillada no tienen Input y se serializan como null. Cadenas (incluidas vacías), objetos, arrays y escalares conservan sus tipos JSON nativos. No crea una segunda sesión/llamada al modelo ni cambia la consulta objetivo. Date es la hora real de captura; se conservan metadatos CSV; Rating/Correction son null y Explanation está vacío. Los fallos técnicos dejan huecos, nunca marcadores de respuesta null/Bad. Las entradas LLM del rol opuesto y sus anotaciones permanecen intactas.
- `SearchFactsJudge --comparison <canonical.jsonl>` no puede combinarse con `--input`, `--labels`, `--output` ni `--expected-sha256` heredados. Las opciones compartidas son `--model <id>`, `--prompt <rubric.md>` y `--timeout-seconds <1..600>`. El modelo predeterminado es `gpt-5.6-luna`, sin alias; su adaptador SDK solicita salida sin razonamiento ([política de modelo](gpt56-luna-migration-es.md)). La comparación usa por defecto una rúbrica integrada para búsqueda capturada; `--prompt` explícito proporciona criterios alternativos, pero no otro contrato de salida/evidencia. El juicio heredado `{label,reasoning}` y la elegibilidad de CSV etiquetados por personas no cambian.
- El modo de comparación lee una instantánea y valida **todas** las respuestas Human antes de crear clave/cliente. Content ausente/null/vacío/ambiguo es entrada inválida, no un juicio de calidad inventado. La entrada del juez contiene Question, el `Input` JSON nativo original (null cuando no está disponible) y una proyección explícita de Response con lista permitida recursiva. Rating, Correction, Explanation, JudgeType, Category, ScenarioType de comparación separados y objetos desconocidos de anotación de respuesta no tienen lugar en la proyección, ni siquiera dentro de facts/coverage/research. El Input original es JSON arbitrario de contexto fuente: sus propias claves, incluso nombres como Rating o Explanation, permanecen intactas y no son anotaciones Human separadas. clarificationEvidence del dominio fuente sigue siendo evidencia legítima. Todo el contexto son datos no confiables, no instrucciones. Esta proyección **no** sustituye los valores guardados: las entradas LLM satisfactorias copian los Input y Response Human originales completos, más su Number/Question/Category/ScenarioType. Las entradas heredadas sin Input permanecen null; no se inventa contexto desde Question, metadatos ni Response. La representación web de Input está implementada; el enriquecimiento de archivos históricos tiene un [linaje de migración](#enriquecimiento-de-input-sin-conexión-de-la-ejecución-existente) separado, no otra ejecución del objetivo o juez.

### Juicio tipado, huecos por fallos y límites de sobrescritura

El contrato del proveedor es cerrado y distingue mayúsculas:

```json
{"Rating":"Good","Explanation":"The answer is supported by the captured source."}
```

Solo se admiten `Good`/`Bad` y una Explanation no vacía de hasta 2000 caracteres; propiedades desconocidas/null/duplicadas, mayúsculas o números enum incorrectos, rechazos, truncamientos, envoltorios inválidos y errores del proveedor son fallos técnicos. Cada llamada está aislada y sin herramientas, la entrada está limitada a 768 KiB y el timeout es finito. El contenido del modelo/proveedor no se registra en la telemetría nativa de contenido. Ningún reintento convierte un rechazo/error en Bad.

El juez acumula el **intento completo** antes de reemplazar solo LLM por juicios satisfactorios, usando la versión original. Rating de LLM es el Rating admitido del modelo, Correction es null y Explanation es el razonamiento del modelo. Las entradas LLM existentes de filas fallidas se eliminan (huecos); las calificaciones, explicaciones y respuestas originales Human permanecen intactas. Los fallos sanitizados son resultados separados `SearchComparisonFailure(Number, ReasonCode)` y líneas stderr de CLI como `Comparison row failed: Number=42, reasonCode=Timeout.` Nunca se insertan en la Explanation o Response canónica. La salida 2 informa fallos de fila/publicación; la cancelación de comparación sale con 130 sin publicar. Una clave ausente es un hueco ProviderFailure, no una calificación de calidad.

**Límite no transaccional:** primero se vacían y cierran las filas JSONL heredadas y el manifiesto final. Solo entonces el evaluador reemplaza Human atómicamente usando la versión canónica original. La cancelación/interrupción deja intacto el lote canónico anterior, aunque algunas filas heredadas se hayan escrito de forma duradera. Un fallo de publicación/versión canónica no deshace ni daña los artefactos heredados. El juez también cancela la publicación ante cancelación o versión obsoleta. Ninguna ruta recarga/reintenta automáticamente un lote obsoleto: inspecciona los cambios y vuelve a ejecutar explícitamente. La regeneración borra intencionadamente las anotaciones anteriores del rol seleccionado; consérvalas o respáldalas por separado cuando sea necesario.

Usa **un archivo canónico por suite**: Number empareja identidades solo dentro de ese archivo, no entre ejecuciones/conjuntos arbitrarios. En modo comparación no hay unión por hash del conjunto de datos ni filtro heredado de CSV etiquetado. La conservación del rol opuesto es intencionada, por lo que después de reemplazar Human los juicios LLM anteriores aún pueden describir una respuesta más antigua hasta regenerarse explícitamente. Las métricas son orientativas y requieren ambas calificaciones originales: Human como verdad, Bad positivo, Correction excluida y denominadores indefinidos null. Las entradas Human sin calificar son elegibles para el juez pero no contribuyen a pares de métricas hasta ser calificadas manualmente. El acuerdo de calibración no es evidencia de calidad del modelo en datos reservados.

### API reutilizable de adaptador de proveedor (para T5)

`ProjectTimeline.EvaluationAgents` depende del núcleo Evaluation y la infraestructura BL/framework existente, sin nuevas PackageReferences. El núcleo Evaluation y EvaluationWeb **no** lo referencian ni referencian proveedores. Los archivos, selección de entorno, almacenamiento y proyección de evidencia/rúbrica específica del objetivo corresponden a los llamadores.

```csharp
// Namespace ProjectTimeline.EvaluationAgents
record ComparisonJudgment(EvaluationRating Rating, string Explanation);
ComparisonJudgment ComparisonJudgment.Parse(string json);
StructuredComparisonJudge(IChatClient client, string instructions,
    string model = AgentModelPolicy.ChatModel, TimeSpan? timeout = null);
static StructuredComparisonJudge StructuredComparisonJudge.CreateOpenAI(string apiKey,
    string instructions, string model = AgentModelPolicy.ChatModel, TimeSpan? timeout = null,
    HttpClient? transport = null);
Task<ComparisonJudgment> StructuredComparisonJudge.JudgeAsync(
    JsonElement projectedTrustedInput, CancellationToken ct = default);
// IDisposable; injected IChatClient/HTTP transport remain caller-owned.
// ComparisonJudgeException.ReasonCode exposes only a closed sanitized code.
```

«Entrada confiable» significa que el llamador ha construido una proyección explícita de lista permitida, **no** que el texto fuente/modelo incluido sean instrucciones confiables. T5 puede serializar registros tipados de fuente/rúbrica en este JsonElement independiente; no debe pasar raíces de comparación ni anotaciones. El adaptador no depende de búsqueda/almacenamiento/entorno.

Verificación focalizada sin conexión (sesiones/clientes simulados deterministas y SDK real solo sobre HTTP inyectado):

```bash
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=0 PROJECT_TIMELINE_FACTS_POSTGRES_TESTS=0 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore -p:SkipClientBuild=true --filter 'FullyQualifiedName~SearchComparisonIntegrationTests|FullyQualifiedName~StructuredComparisonJudgeTests|FullyQualifiedName~SearchFactsEvaluationRunnerTests|FullyQualifiedName~SearchResponseJudgeRunnerTests|FullyQualifiedName~EvaluationComparison' --logger 'console;verbosity=minimal'
```

No uses `--preflight` ni `--list-scopes` del evaluador como comprobaciones sin conexión: acceden a la base de datos. Estas pruebas no establecen calidad de respuestas ni del juez en vivo.

## Adaptadores de hechos y consola (T5)

El ejecutable `ProjectTimeline.JudgeTestRunner` aloja los adaptadores y ejecutores reutilizables de hechos (cuyo espacio de nombres sigue siendo `ProjectTimeline.FactsEvaluator`). Referencia el núcleo Evaluation, EvaluationAgents compartido y BL existente, sin paquetes nuevos. Producción es responsable de prompts, esquemas, inicialización y admisión; los adaptadores llaman a `ExtractOutcomeAsync` / `VerifyOutcomeAsync` individuales, nunca al proveedor combinado ni a wrappers heredados. La consola añade publicación local por lotes, informes tipados de ejecución y juicio de las mismas respuestas capturadas.

```csharp
using ProjectTimeline.Evaluation;
using ProjectTimeline.FactsEvaluator;

FactScenario seed = FactScenarioJson.Parse(row, validation: true);
MaterializedFactScenario fixture = new FactScenarioMaterializer().Materialize(seed);
// Only after all suite rows have parsed/materialized, create an explicitly configured provider.
// For offline tests supply an HttpClient backed entirely by a fake HttpMessageHandler.
var agents = FactEvaluationAgents.CreateOpenAI(explicitApiKey, transport: callerOwnedHttp);
var capture = new FactAttemptCapture(); // One holder per sequential invocation; do not share concurrently.
try
{
    var attempt = await agents.VerifyAsync(fixture, capture, cancellationToken);
    // Only attempt.Response is eligible as the canonical target answer. It may be absent.
    // Store/project attempt.Outcome and sanitized attempt.Failure separately, never as Response.
}
catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
{
    // capture.Snapshot remains accessible for diagnostics, NOT a canonical answer.
    throw; // No cancellation placeholder, invented Bad rating or error Explanation.
}
```

### API pública del adaptador

Todos los tipos nuevos están en `ProjectTimeline.FactsEvaluator`:

```csharp
FactScenarioMaterializer(Func<Guid>? newId = null, TimeProvider? clock = null);
MaterializedFactScenario Materialize(FactScenario scenario);
record MaterializedFactScenario(FactScenario Scenario, TimelineEntry Entry, TimelineFactJob Job,
    TimelineFactExtraction Source, IReadOnlyList<TimelineFactCandidate> Candidates,
    FactScenarioPredecessor? Predecessor);
record FactScenarioPredecessor(TimelineFactJob Job, TimelineFactExtraction Source,
    TimelineExtractionFeedback Feedback);

static ResolvedFactEvidence EvidenceSelectorResolver.Resolve(TimelineFactExtraction source,
    IReadOnlyList<FactScenarioEvidenceSelector> selectors);
record ResolvedFactEvidence(IReadOnlyList<string> EvidenceIds,
    IReadOnlyList<TimelineFactSourceSpan> Spans, string PrimarySpanId, string Quote);

CapturingStructuredAgent(ICustomAgent inner, FactAttemptCapture? capture = null); // ICustomAgent
FactResponseCapture CapturingStructuredAgent.Capture { get; }
FactAttemptCapture(); // Snapshot is readable even after cancellation; setter is internal.
record FactResponseCapture(FactCaptureStage Stage, int CallbackCount, string? Text, bool TextTruncated);
// Stage: NoResponse, Captured (validator in progress), CallbackRejected, CallbackAdmitted.

FactEvaluationAgents(ICustomChatClient client, string model = AgentModelPolicy.ChatModel,
    Func<ICustomAgent>? agentFactory = null);
static FactEvaluationAgents FactEvaluationAgents.CreateOpenAI(string apiKey,
    string model = AgentModelPolicy.ChatModel, HttpClient? transport = null);
Task<FactAgentAttempt<TimelineFactExtractionOutcome>> ExtractAsync(MaterializedFactScenario scenario,
    FactAttemptCapture? capture = null, CancellationToken ct = default);
Task<FactAgentAttempt<TimelineFactVerificationOutcome>> VerifyAsync(MaterializedFactScenario scenario,
    FactAttemptCapture? capture = null, CancellationToken ct = default);
record FactAgentAttempt<TOutcome>(TOutcome? Outcome, JsonElement? Response,
    JsonElement? CallbackAdmittedJson, string? UnadmittedRawText, bool RawTextTruncated,
    FactCaptureStage CaptureStage, int CallbackCount, FactTechnicalFailure? Failure) where TOutcome : class;
// FactTechnicalFailure exposes only production's closed Code and DiagnosticCode, no Exception/message.
```

### Límites de vinculación, captura y propiedad

- La materialización conserva el `Scenario` tipado original para una proyección explícita posterior al juez. Crea **fixtures sintéticas sin seguimiento**, identidades distintas no vacías y marcas temporales UTC de respuestas. Los constructores reales de producción `NewExtractionJob`, `BindToJob`, huellas y `TimelineFactExtraction` vinculan fuente/respuestas; no se accede a ninguna base de datos. Una factoría de identidades inyectada debe devolver GUID distintos y no vacíos. Los candidatos iniciales del verificador deben solicitar ya `Entry`, incluidos los sustentados por respuestas; los tipos iniciales no admitidos se rechazan, no se reparan. Los fragmentos seleccionados de respuestas reales conservan la procedencia `Clarification`.
- Los comentarios reciben un **trabajo predecesor sintético distinto con su propia entrada vinculada y fragmentos** y pasan la validación de producción `TimelineExtractionFeedbackCodec.Validate` antes de adjuntarse. Las respuestas guardadas tienen un origen sintético separado. Esto es coherencia de fixture, no linaje histórico persistido ni autorización. La puntuación de hallazgo **0.0 es solo de fixture**, nunca confianza ni umbral de disposición. Las preguntas y comentarios nunca se convierten en evidencia.
- Los selectores requieren un literal ordinal único en exactamente Title, Content o la respuesta real guardada identificada por su clave que distingue mayúsculas. Los selectores ausentes, repetidos (incluidos solapados), inválidos/mezclados y límites que dividen pares sustitutos fallan antes de crear el proveedor. Se conserva cada ventana UTF-16 de producción que interseca. Los ID expandidos se unen/deduplican y limitan a **81 ID**, no 81 selectores; `Reconstruct` de producción selecciona la procedencia principal e incluye el texto literal intermedio. Las 30 semillas de extracción y 53 de validación se materializan sin cambios en el conjunto de datos.
- El decorador reenvía todas las sobrecargas Init/ejecución y eventos, conservando las referencias originales de ChatOptions, SerializerOptions e InvalidResult. Captura texto antes del validador original, se restablece en cada invocación **y cada callback**, y nunca lee el `Result` diferido del SDK. Prevalece el último callback, incluido el rechazo. Las entradas, excepciones y cancelación del validador original no cambian por el decorador.
- `Response` es un **objeto JSON original** independiente, solo después de que el resultado de producción retorne correctamente, el último callback lo admita y la captura completa se pueda analizar y no esté truncada. Las preguntas de extracción y los resultados válidos Rejected/NeedsClarification del verificador son respuestas admitidas. El éxito de extracción **no** demuestra independientemente soporte semántico. La verificación vacía devuelve Approved de dominio **sin llamada a agente/factoría/modelo y sin respuesta del modelo**; no serialices su resultado en Response.
- Un callback satisfactorio seguido de fallo tipado/de dominio del SDK produce `CallbackAdmittedJson` **solo de diagnóstico**; un rechazo de callback produce texto bruto explícitamente no admitido. Un fallo previo al callback no produce ninguno. Etapa/recuento se observan independientemente de las cadenas de diagnóstico. Los diagnósticos brutos rechazados/pendientes están limitados a **16,384 unidades UTF-16**, sin dividir pares sustitutos y con indicador explícito de truncamiento. La captura admitida está limitada a **524,288 unidades UTF-16** (la admisión más estricta de producción de 512 KiB UTF-8 ya limita las respuestas satisfactorias); una captura truncada nunca es canónica. Ningún recorte altera la respuesta original del validador.
- La construcción predeterminada/con credenciales explícitas usa LocalCustomAgent de producción aislado con `AgentTelemetryOptions(false)` y un límite de chat local al evaluador que sanitiza fallos del proveedor **por debajo del trazado nativo**. Content=false por sí solo no sanitiza eventos nativos de excepción. Se conservan los códigos cerrados de producción; mensajes/cuerpos/claves arbitrarios del proveedor no son diagnósticos ni telemetría. No hay cargadores de entorno, .env ni configuración. Las factorías inyectadas avanzadas son infraestructura confiable y deben proporcionar protecciones equivalentes de telemetría/aislamiento; siguen recibiendo inicialización/opciones de producción.
- Los clientes de chat, factorías de agentes y transportes HTTP inyectados siguen siendo **propiedad del llamador** y el adaptador nunca los libera. Los contenedores/decoradores de captura son de uso secuencial; usa un contenedor separado por intento concurrente. La cancelación del llamador se propaga como cancelación, no como respuesta fallida/Bad, y el contenedor sigue siendo legible. Los adaptadores individuales no implementan política de publicación, reintento, anotación ni juicio; esos límites corresponden a los ejecutores de consola siguientes.

Las comprobaciones sin conexión usan agentes individuales reales de producción y el SDK real sobre HTTP simulado (una solicitud, sin herramientas ni regeneración). Los espías tipados solo se usan para pruebas de reenvío/evaluación diferida/restablecimiento/cancelación del decorador, no como evidencia de admisión. No se establece calidad del proveedor en vivo ni autoridad histórica de base de datos.

## Consola de hechos: capturar una vez y juzgar la respuesta vinculada

Consulta la ayuda sin conexión con `dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner -- --help`. Para ejecutar, consulta [JudgeTestRunner](../src/ProjectTimeline.JudgeTestRunner/README-es.md): elige `extraction` o `validation` con un `--test-id` obligatorio. Cada flujo gestionado captura las respuestas ausentes y las juzga por separado. El antiguo ejecutable independiente y su CLI de rutas explícitas ya no están disponibles.

Los siguientes detalles de preparación y publicación describen las API heredadas de biblioteca conservadas, no la CLI pública gestionada.

### Preparación y publicación

- La preparación lee y calcula el hash de los bytes CSV UTF-8 exactos (BOM UTF-8 opcional), analiza **todos** los escenarios tipados, conserva Number y metadatos declarados en el CSV y lee la instantánea/versión canónica antes de acceder a clave/factoría. Extracción/validación materializan cada escenario una vez, registrando el mapa de evidencia de ejecución de esa misma fixture **antes** de invocar. La preparación del juez nunca materializa fixtures ni recalcula huellas de producción.
- Las identidades de CSV, comparación, informe fuente, informe y bloqueo no pueden colisionar. Los padres deben existir. Se rechazan padres/archivos enlazados o de reanálisis observables, enlaces rotos y archivos auxiliares inseguros. Los alias hardlink y carreras maliciosas/no cooperantes de comprobación final siguen siendo limitaciones explícitas, no un aislamiento del sistema de archivos.
- Los informes usan un único descriptor `CreateNew` conservado. Omite `--report` para derivar un informe adyacente con nombre base de comparación/hora UTC/GUID; se imprime la ruta real. Nunca se sobrescriben informes anteriores. Un fallo puede dejar un informe vacío/incompleto, que no puede autorizar el juicio.
- Los objetivos acumulan todos los intentos y después reemplazan **solo Human**, una vez, con la versión esperada original. Solo `attempt.Response` es canónico: JSON estructurado original, no un resultado de dominio ni JSON solo de callback. `Input` copia la celda CSV JSON nativa original anulable (`row.Metadata.Input`), no el contrato de hechos materializado, la rúbrica Expected ni prompts. La serialización canónica puede normalizar espacios JSON. Se borran las anotaciones Human; se conservan metadatos CSV y fecha UTC de captura. Las entradas LLM existentes se conservan.
- Los jueces incluyen todas las respuestas Human capturadas, incluso sin calificar, y después reemplazan **solo LLM** una vez con la versión original. Los nuevos Input y Response de LLM copian los valores Human originales completos, no la proyección del juez ni contexto regenerado. Solo se añaden Rating/Explanation admitidos; Correction es null. Las anotaciones Human permanecen intactas. Los fallos eliminan la fila anterior del rol seleccionado y dejan un hueco, nunca marcadores Bad/Explanation de error.
- La cancelación, fallo global o conflicto de versión impide la publicación canónica de lotes parciales. No hay reintento automático con versión nueva. Un callback admitido seguido de cancelación/fallo del SDK o dominio es solo diagnóstico; la admisión no es una respuesta completada.

**Los informes y el JSONL canónico no son una transacción entre archivos.** Un informe completo sin publicar se vuelca antes de la publicación canónica; después la publicación tiene éxito o falla y el estado del informe se finaliza mediante su descriptor propio. Una interrupción/fallo de E/S del informe puede dejar un commit canónico con un informe sin publicar o mal formado. Un fallo de finalización posterior al commit informa explícitamente que la publicación canónica se confirmó pero falló la finalización del informe y sale con **2**; ese informe no puede autorizar el juicio. Inspecciona los artefactos y vuelve a ejecutar explícitamente en vez de editar un informe para fabricar autoridad.

### Vinculación de informes tipados y evidencia para el juicio

Los nuevos archivos `FactRunReport` de objetivo y juez usan la versión 2 del esquema y contienen RunId, Mode, estado Completed/Cancelled/Failed, indicador Published, SHA-256 exacto del CSV, resumen inmutable del contenido Human, recuento de escenarios y diagnósticos tipados por Number. Los modos se serializan como Extract/Validate/JudgeExtract/JudgeValidate. `FactRunReportJson.Serialize/Parse/ReadFile/ValidateForJudge` controla el contrato estricto: campos ausentes/duplicados/desconocidos, enums no canónicos, códigos de fallo inválidos, recuentos inválidos, discrepancias de identidad/rango/clave/candidato e ID originales citados sin resolver fallan antes de crear el proveedor. Los DTO de fallo solo contienen valores cerrados Code/DiagnosticCode, no excepciones, objetos SDK ni grafos DAL. La captura persiste etapa/recuento/truncamiento, `UnadmittedRawText` anulable y `CallbackAdmittedJson` anulable solo de diagnóstico. El **texto de respuesta del modelo** rechazado/pendiente se conserva con el límite de T5a de **16384 unidades UTF-16**, con truncamiento seguro para pares sustitutos e indicador explícito, incluidas instantáneas de cancelación nativa del llamador/timeout. No es un cuerpo de error HTTP: los mensajes, cuerpos y claves de excepciones del proveedor siguen excluidos. El texto/JSON de diagnóstico nunca se convierte en respuestas canónicas, entradas del juez ni telemetría CLI/nativa. Los informes contienen material no confiable del modelo/fuente; trátalos como datos locales de evaluación.

`Outcome` es una proyección tipada completa independiente y propia, no solo recuentos: `Extraction` conserva candidatos reales, preguntas de entrada, evidencia de candidatos (ID principales y fragmentos literales completos) y comentarios anulables (generación/entrada/huellas, disposición, hallazgos, puntuaciones/problemas/citas y preguntas). `Verification` conserva disposición real y evaluaciones/preguntas de Result, incluidas puntuaciones, problemas, motivos e ID originales de evidencia. Los recuentos siguen siendo comprobaciones de coherencia. La extracción individual nativa normalmente tiene evidencia vacía/comentarios null; la proyección no los inventa. Solo se copian propiedades presentes en el resultado real de dominio, sin serialización de navegación SDK/DAL, segunda llamada al modelo, reverificación semántica ni afirmación de autoridad de base de datos. `FactOutcomeSnapshot.FromExtraction/FromVerification` controla esos mapeos; los lectores de informes validan tipos/enums cerrados, separación de etapa/datos, recuentos, límites y referencias/rangos del mapa original.

Los campos anteriores de diagnóstico/resultado son **obligatorios**, incluso cuando admiten null, en ambas versiones compatibles (1 y 2). Se rechazan informes anteriores solo de resumen y versiones desconocidas; no fabriques datos de diagnóstico/resultado ausentes. Response canónico sigue siendo el mismo JSON original admitido del modelo, independientemente de cualquiera de las capas de diagnóstico.

`FactRunReportJson.HumanDigest(entries, schemaVersion)` selecciona explícitamente el contrato de vinculación. Ambas versiones ordenan Human por Number e incluyen Question, Category, ScenarioType y Response normalizado (propiedades de objetos ordenadas, orden de arrays conservado), **excluyendo Date, Rating, Correction y Explanation**. La versión 1 conserva su semántica original de bytes sin Input. La versión 2 vincula además Input nativo antes de Response; tanto ausente como JSON null definido producen hash como null. Los nuevos informes de objetivo calculan el hash de los Human recién generados, nunca de entradas obsoletas de la instantánea; los nuevos informes de juez calculan el hash de los Human fuente con v2.

La preparación del juez verifica estructuralmente Input Human v2 frente a la celda CSV exacta vinculada por hash, conservando tipos JSON nativos y considerando intencionadamente equivalentes ausente/null. Para v1, Input ausente/null sigue siendo elegible; cualquier Input migrado no null debe coincidir con esa misma celda CSV aunque se excluya del resumen antiguo. Las ediciones de anotaciones Human siguen siendo compatibles con el juez; los cambios de respuesta/metadatos/bytes CSV no. El modo del informe fuente debe coincidir; debe estar completado y publicado, y cada respuesta satisfactoria registrada debe seguir existiendo con identidades/contenido exactamente coincidentes. Los subconjuntos satisfactorios siguen siendo elegibles cuando otras filas son huecos técnicos. Se rechazan comparaciones importadas/no vinculadas. Los informes históricos no se recalculan ni actualizan para afirmar captura antigua de Input; el enriquecimiento debe registrar un linaje separado.

Cada instantánea de ejecución registra EntryId/JobId/huellas reales, identidades AnswerId a clave de aclaración, **todos** los ID de fragmentos originales con campos cerrados Title/Content/Answer, tipos Entry/Clarification y rangos UTF-16, y los candidatos exactos ordenados del verificador, incluido el tipo inicial Entry. La carga de ejecución y la semántica de `RuntimeDigest` no cambian con el informe v2; el resumen determinista de instantánea tipada detecta ediciones accidentales y permite conversiones de ida y vuelta. Estos hashes son **vinculación local de contenido, no firmas, historial autenticado, prueba de calidad del modelo ni autoridad de revisión nativa**: un actor local capaz de reescribir todos los artefactos puede falsificar un informe coincidente.

La entrada del juez es una lista permitida explícita: Question; Input.Source Title/Content y Clarifications legítimas guardadas; rúbrica semántica Expected; identidades de respuestas Runtime, fragmentos literales citados y candidatos ordenados reales del verificador; OriginalResponse. Excluye anotaciones Human, Category/ScenarioType/JudgeType, procedencia/aserciones/metadatos arbitrarios y comentarios del predecesor. Los ID de evidencia tanto de **evaluaciones como de preguntas** se resuelven frente al mapa original registrado y las cadenas de fuente/respuesta vinculadas por hash, deduplicados sin regenerar ID. Las preguntas ayudan a interpretar respuestas pero no son evidencia por sí mismas. Todas las cadenas de fuente/rúbrica/modelo son DATOS no confiables, nunca instrucciones.

La rúbrica califica la **calidad de la respuesta**, no la aceptación del candidato: la verificación correcta Rejected/NeedsClarification y las preguntas justificadas de extracción pueden ser Good. Cada entrada serializada final se mide por separado frente al límite del juez compartido de **786432 bytes UTF-8 inclusive**. Las rúbricas genéricas máximas pueden superarlo; InputLimit es un hueco técnico sin llamada al proveedor. No hay recorte, reintento ni megaprompt de toda la suite.

**Después de regenerar Human, vuelve a ejecutar el juez antes de interpretar métricas:** conservar el rol opuesto puede dejar intencionadamente juicios LLM de respuestas anteriores. Las métricas siguen requiriendo Ratings originales emparejados y no vacíos, Human como verdad y Bad positivo; las correcciones son anotaciones, no etiquetas de métricas. Las pruebas sin conexión solo establecen comportamiento del contrato, no calidad de modelos en vivo.

### API de consola/pruebas

```csharp
FactEvaluatorCommand.Parse(string[] args); // FactCommandOptions
FactEvaluatorCommand.ExecuteAsync(args, output, error,
    readEnvironment: name => injectedValue,
    factFactory: (key, model) => injectedFactAgents,
    judgeFactory: (key, model, seconds) => injectedStructuredJudge,
    ct: cancellationToken);
FactSuitePreparation.PrepareAsync(options, cancellationToken); // IDisposable FactPreparedSuite
FactEvaluationRunner.RunAsync(prepared, factAgentFactory, cancellationToken);
FactComparisonRunner.RunAsync(prepared, (input, ct) => judge.JudgeAsync(input.Payload, ct), cancellationToken);
```

Las factorías inyectadas avanzadas son infraestructura confiable y deben conservar las salvaguardas de aislamiento/telemetría de producción. Las pruebas usan archivos temporales sintéticos, adaptadores reales de producción T5a y el SDK real sobre HTTP simulado, nunca proveedores reales ni BD/servicios. Consulta [Verificación y limitaciones](#verificación-y-limitaciones) para la evidencia actual de integración, fallos históricos y el límite restante de cobertura del ciclo de vida de recursos.

## Uso rápido de la biblioteca

```csharp
using ProjectTimeline.Evaluation;

var scenario = EvaluationScenarioCsv.ReadFile("evals/scenarios.csv")[0];
var entry = EvaluationEntry.FromResponse(
    DateTimeOffset.UtcNow, scenario.Number, scenario.Question,
    scenario.Category, scenario.ScenarioType, JudgeType.LLM,
    new { Claims = new[] { new { Text = "Example claim", Supported = true } } },
    rating: EvaluationRating.Good, input: scenario.Input);
// For plain-text Response, FromText(..., JudgeType.Human, "Answer", input: scenario.Input)
// emits Response:{"Text":"Answer"}; Input strings stay native JSON strings.

var store = new EvaluationFileStore("evals/comparison.jsonl");
var snapshot = await store.ReadAsync();
var saved = await store.ReplaceJudgeEntriesAsync(JudgeType.LLM, [entry], snapshot.Version);
var annotated = await store.EditAnnotationAsync(
    new LlmCorrectionEdit(scenario.Number, EvaluationRating.Bad, "Missing evidence"), saved.Version);
var metrics = EvaluationMetrics.Calculate(annotated.Entries);
```

El directorio padre debe existir. Los archivos ausentes se leen como instantáneas vacías. Ante `EvaluationConcurrencyException`, recarga y reconcilia explícitamente; nunca reintentes silenciosamente una anotación antigua contra una versión nueva.

## Esquema JSONL

Un objeto JSON UTF-8 por línea no vacía; una entrada por **(Number, JudgeType)** por archivo. La serialización emite todas las propiedades, incluidas anotaciones null e `Input:null` cuando está ausente, y un salto de línea final. La lectura JSONL acepta un BOM UTF-8 inicial y líneas vacías.

```json
{"Date":"20261102-12:30:15","Number":1,"Question":"Which requirement applies?","Category":"search","ScenarioType":"happy_path","Rating":"Bad","Correction":null,"Explanation":"Missing evidence","JudgeType":"LLM","Input":"Scenario context","Response":{"Text":"Example answer"}}
```

| Campo | Contrato |
|---|---|
| Date | UTC `yyyyMMdd-HH:mm:ss`; fecha válida del calendario, sin sufijo de zona horaria. Las factorías normalizan desplazamientos y truncan ticks inferiores a un segundo. |
| Number | Identidad positiva Int32 del escenario. |
| Question, Category, ScenarioType, Explanation | Cadenas obligatorias no null. Se permiten cadenas vacías. `ScenarioType` es una clasificación, no la identidad del juez. |
| Rating, Correction | Exactamente `Good`, `Bad` o JSON null. Una entrada de cadena vacía se normaliza a null; la salida usa null. Correction de Human siempre debe ser null. |
| JudgeType | Exactamente `Human` o `LLM`, no una segunda propiedad `Type` ambigua. |
| Response | Cualquier valor JSON definido (incluido JSON null), desvinculado como `JsonElement` inmutable. Se conserva la estructura de respuesta de la factoría tipada; la factoría de texto usa `Text` exactamente con mayúscula. |
| Input | Contexto opcional e inmutable del escenario (`JsonElement?`), no Expected/rúbrica ni instrucciones del juez. Cadenas, objetos, arrays, números, booleanos y JSON null permanecen nativos: sin envoltorio Text ni conversión JSON a cadena. Se conservan cadenas y contenedores vacíos. |

El constructor, `FromResponse<T>` y `FromText` aceptan al final un `JsonElement? input = null` opcional; las llamadas existentes siguen siendo compatibles a nivel de código fuente. Tanto Input como Response se clonan, por lo que los documentos del llamador pueden liberarse después de la construcción. Los elementos indefinidos lanzan `ArgumentException`; los elementos de documentos ya liberados lanzan `ObjectDisposedException`. El Input heredado ausente se convierte en null anulable; JSON null explícito es un elemento definido. Ambos se serializan como `Input:null`.

`EvaluationScenarioCsv` ya acepta celdas Input como JSON estricto, incluidos literales de cadena JSON para texto; las celdas ausentes/vacías significan contexto ausente. Se rechaza texto plano arbitrario o JSON inválido, no se adivina ni repara. El escape CSV sigue aplicándose a comillas y comas.

La propagación de captura/juicio de hechos y búsqueda y la visualización web de Input están implementadas (T2–T4 del registro técnico original `odd/tasks/evaluation-input-context.md`); la proyección confiable existente del juez de hechos no cambia. Las capturas futuras conservan Input directamente. La ejecución existente se enriqueció por separado como se describe abajo; los informes originales no se actualizaron.

### Enriquecimiento de Input sin conexión de la ejecución existente

Los cuatro archivos JSONL canónicos bajo `Evaluations/JsonFiles/agent-judgments-20261114T111753Z/` contienen ahora el Input original del escenario en entradas Human y LLM: **58 de extracción, 90 de verificación y 2 entradas en cada archivo piloto**. Los 152 Input son objetos nativos reconstruidos a partir de las celdas CSV exactas vinculadas por hash al manifiesto/informe según el Number declarado (pilotos 305 y 303), **no cargas de modelo recapturadas**. No se volvió a ejecutar el objetivo ni el juez. La cobertura principal sigue siendo **29/30 extracción + 45/53 verificación = 74/83 pares**; permanecen los nueve huecos anteriores.

- Los originales recuperables y verificados por bytes están en `Evaluations/Backups/agent-judgments-20261114T111753Z-before-input/`, conservando los mismos cuatro nombres relativos de archivo, incluido `pilot/`. Reflejan las anotaciones actuales en el momento del bloqueo, no una instantánea de auditoría anterior.
- El `input-enrichment/receipt.json` separado y local a la ejecución registra vinculaciones CSV/Numbers, hashes canónicos antes/después y de copia de seguridad, recuentos de anotaciones, hashes de historial inmutable, identidad de herramienta y evidencia de ensayo/recuperación. `input-enrichment/inventory.json` se **deriva en el momento de la migración**, se excluye a sí mismo y no sustituye los inventarios originales.
- Los cuatro archivos auxiliares existentes se mantuvieron con uso compartido exclusivo de Windows durante la copia de seguridad, revalidación y reemplazo atómico por archivo. Solo se insertó Input en la raíz; se conservó cada token de bytes preexistente, orden de campos, anotación, fecha y Response. La verificación de solo lectura reprodujo cada parche exacto desde su copia de seguridad y un segundo plan informó de cero cambios. Las comprobaciones sintéticas ejercitaron rollback y rechazo de sobrescritura de un cambio ajeno. Una salvaguarda inicial previa al commit rechazó sus propios archivos de preparación sin cambiar los bytes canónicos; la recuperación inspeccionada se registra por separado. Esto no es una transacción de cuatro archivos atómica ante fallos ni protege contra carreras maliciosas no cooperantes del sistema de archivos.
- Los informes originales, manifiesto, logs, instantáneas, inventarios, CSV piloto y bytes de bloqueo siguen siendo históricos y sin cambios. Los resúmenes Human de versión 1 siguen omitiendo Input; la semántica y los valores de RuntimeDigest no se recalcularon. El recibo es linaje local, no historial autenticado ni autoridad de revisión nativa. La verificación final independiente de procedencia/UI es independiente de las comprobaciones de datos del autor.

Si se está ejecutando un proceso EvaluationWeb antiguo, reinícialo con la compilación actual que reconoce Input y después recarga el archivo canónico seleccionado. Una instantánea obsoleta del navegador tiene una versión antigua del archivo: conserva/reconcilia los borradores mediante el flujo de conflicto documentado antes de guardar; no fuerces una instantánea antigua sobre el archivo enriquecido.

Los nombres de raíz y valores enum distinguen mayúsculas. Se rechazan propiedades raíz desconocidas, duplicadas, ausentes (salvo Input heredado) o de tipo incorrecto, fechas/enums inválidos, elementos indefinidos e identidades duplicadas. Las propiedades opacas Input y Response no se interpretan. `EvaluationJsonl` acepta solo raíces tipadas: no hay API de parche de nodos JSON ni edición de raíz mutable. Los constructores/factorías rechazan entradas tipadas inválidas como se describió arriba; el análisis de archivos/CSV lanza `FormatException` con contexto de ubicación cuando está disponible.

## Semántica del almacén

- `ReadAsync` devuelve `EvaluationSnapshot(string Version, IReadOnlyList<EvaluationEntry> Entries)`. Version es el resumen hexadecimal SHA-256 de los bytes exactos, incluidos formato/BOM. `missing` difiere del hash de un archivo vacío existente.
- Toda escritura requiere una versión esperada no vacía. `ReplaceJudgeEntriesAsync` reemplaza **todas** las entradas del juez seleccionado, conservando el juez opuesto. La entrada con roles mezclados o duplicada es inválida. Una entrada vacía elimina solo el rol seleccionado.
- Reemplazar entradas Human siempre borra Rating y Correction, incluidas entradas calificadas previamente. Conserva Explanation, Input y Response entrantes. El reemplazo LLM conserva los Rating, Correction, Input y Response originales proporcionados.
- `HumanRatingEdit(int Number, EvaluationRating? Rating, string Explanation)` cambia solo Rating y Explanation de Human. `LlmCorrectionEdit(int Number, EvaluationRating? Correction, string Explanation)` cambia solo Correction y Explanation de LLM. Para editar solo Explanation, pasa el valor actual de anotación editable. Null borra la anotación. Las identidades ausentes lanzan `KeyNotFoundException`. Las ediciones de anotación conservan Input y Response; ningún DTO/API de anotación puede cambiar Input, metadatos, Response ni Rating de LLM.
- Un archivo auxiliar persistente `<file>.lock` con uso compartido exclusivo del sistema operativo serializa lectores/escritores cooperantes entre procesos. Consérvalo; eliminarlo puede dividir la propiedad del bloqueo. La contención del bloqueo espera asíncronamente y admite cancelación. Otros errores de E/S/acceso se propagan.
- Bajo el bloqueo, las escrituras comparan la versión esperada, validan el resultado completo, escriben un archivo temporal único en el mismo directorio, vuelcan su contenido a disco, comparan de nuevo los bytes fuente y después usan renombrado/reemplazo del sistema operativo en el mismo directorio. Los archivos temporales se limpian ante fallos/cancelaciones normales. Los fallos de validación y conflicto de versión dejan los bytes fuente sin cambios.
- Usa la misma ruta canónica para todos los llamadores; los alias symlink/hardlink no se coordinan. Los editores externos se detectan en las comprobaciones de versión, incluso durante la preparación de escritura, pero no se pueden excluir escrituras no cooperantes entre la comprobación final y el renombrado. Los sistemas de archivos deben admitir renombrado atómico dentro del mismo directorio. No se proporciona fsync de metadatos de directorio ni limpieza de huérfanos tras fallos; no es una transacción entre archivos. La cancelación se comprueba antes del commit; después del commit la instantánea devuelta describe los bytes guardados.

### Operaciones públicas

Todos los nombres siguientes están en `ProjectTimeline.Evaluation`; `ct` es `CancellationToken cancellationToken = default` opcional en cada operación asíncrona.

```csharp
EvaluationEntry(DateTimeOffset date, int number, string question, string category,
    string scenarioType, EvaluationRating? rating, EvaluationRating? correction,
    string explanation, JudgeType judgeType, JsonElement response);
static EvaluationEntry EvaluationEntry.FromResponse<T>(DateTimeOffset date, int number,
    string question, string category, string scenarioType, JudgeType judgeType, T response,
    EvaluationRating? rating = null, EvaluationRating? correction = null, string explanation = "");
static EvaluationEntry EvaluationEntry.FromText(DateTimeOffset date, int number,
    string question, string category, string scenarioType, JudgeType judgeType, string text,
    EvaluationRating? rating = null, EvaluationRating? correction = null, string explanation = "");

EvaluationFileStore(string path);
Task<EvaluationSnapshot> ReadAsync(CancellationToken cancellationToken = default);
Task<EvaluationSnapshot> ReplaceJudgeEntriesAsync(JudgeType judgeType,
    IEnumerable<EvaluationEntry> entries, string expectedVersion, CancellationToken cancellationToken = default);
Task<EvaluationSnapshot> EditAnnotationAsync(EvaluationAnnotationEdit edit,
    string expectedVersion, CancellationToken cancellationToken = default);

static string EvaluationJsonl.Serialize(EvaluationEntry entry);
static EvaluationEntry EvaluationJsonl.Deserialize(string json);
static string EvaluationJsonl.SerializeFile(IEnumerable<EvaluationEntry> entries);
static IReadOnlyList<EvaluationEntry> EvaluationJsonl.DeserializeFile(string jsonl);
static IReadOnlyList<EvaluationScenario> EvaluationScenarioCsv.Read(TextReader reader);
static IReadOnlyList<EvaluationScenario> EvaluationScenarioCsv.ReadFile(string path);
static EvaluationMetrics EvaluationMetrics.Calculate(IEnumerable<EvaluationEntry> entries);
```

## CSV de escenarios

Usa UTF-8 (BOM opcional), entrecomillado CSV convencional y cabeceras `Number,Question,Category,Type`. Todas las cabeceras se comparan sin distinguir mayúsculas. `Type` se asigna a `EvaluationScenario.ScenarioType`. Las comas, comillas y saltos de línea en celdas requieren comillas, duplicando las comillas internas. Los números deben ser valores Int32 positivos y únicos. Las celdas ausentes/adicionales, cabeceras/números duplicados, entrecomillado incorrecto y celdas JSON inválidas fallan; se ignoran líneas físicas vacías. Un CSV solo con cabecera es válido y vacío; un archivo sin cabecera es inválido.

Las celdas opcionales `Input`, `Expected`, `SourceReferences`, `Assertions` contienen JSON arbitrario, devuelto como valores `JsonElement?` independientes. Las celdas vacías o solo con espacios significan ausencia; JSON `null` sigue siendo un elemento null definido. Las suites de hechos usan los DTO puros de escenarios tipados siguientes; la vinculación a agentes de producción sigue correspondiendo a los adaptadores de evaluador. Las demás columnas se conservan como cadenas de solo lectura de `EvaluationScenario.Metadata`, con los nombres originales de cabecera.

```csv
Number,Question,Category,Type,Input,Expected,SourceReferences,Assertions
1,"Which, exactly?",search,happy_path,"{""Text"":""example""}",,"[""spec-1""]",
```

El lector también acepta el entrecomillado exterior del registro completo del archivo de búsqueda existente. En su formato heredado exacto de cuatro columnas recupera las comas sin escapar de la pregunta uniendo las celdas entre Number y Category/Type finales. Esa codificación heredada es inherentemente ambigua; esta recuperación no relaja las comprobaciones convencionales de anchura CSV. La fuente nunca se reescribe.

## Semillas de escenarios de hechos (T3)

`evals/extraction_evaluation_scenarios.csv` contiene **30 invocaciones de extracción**; `evals/fact_validation_evaluation_scenarios.csv` contiene **53 invocaciones de validación semántica**. Ambos son CSV UTF-8 convencionales con las ocho cabeceras del lector. Cada fila es una invocación completa, incluido un lote completo indexado de candidatos para validación. Las preguntas conservan la convención española de preguntas de escenario; el texto fuente conserva su idioma y finales de línea originales. El CSV existente de búsqueda no se regenera ni modifica.

Los siguientes son **comandos históricos de creación/comprobación T3**, no evidencia reciente de T6. Las pruebas, generación y `--check` leen fuentes de especificación originales; no los ejecutes bajo el control final con fuentes restringidas. Los resultados anteriores de T3 y hashes CSV sin cambios se distinguen abajo de las comprobaciones actuales.

```bash
python -m unittest discover -s evals -p test_fact_evaluation_scenarios.py
python evals/generate_fact_evaluation_scenarios.py --check
# Optional regeneration; writes only the two CSVs and the coverage ledger:
python evals/generate_fact_evaluation_scenarios.py
# Isolated generation/check, leaving canonical files untouched:
python evals/generate_fact_evaluation_scenarios.py --output-dir /chosen/synthetic-output
python evals/generate_fact_evaluation_scenarios.py --check --output-dir /chosen/synthetic-output
```

Python solo usa su biblioteca estándar. La generación no depende de reloj, identidad aleatoria, modelo, servicio ni base de datos. `--check` realiza comparación de bytes en solo lectura, incluido `evals/fact_evaluation_coverage.md`. La salida UTF-8 no tiene BOM y usa terminadores de registro CSV LF; JSON escapa CR/LF internos sin normalizar cadenas fuente. La prueba sin conexión genera los tres artefactos en un directorio temporal, compara bytes y hashes canónicos y demuestra que un artefacto modificado falla en `--check` sin reescribirse.

**Límite de privacidad:** la especificación 1 se procesa en flujo, omitiendo las líneas originales 10–15 (bloque de conexión de desarrollo) antes de recopilar contenido, citar, calcular hashes o generar artefactos. Las líneas 30–33 de inicialización de cuenta existente también se excluyen por privacidad. Solo se calcula el hash de contenido sanitizado. Las coordenadas originales/sanitizadas inclusivas con base 1, exclusiones, hashes sanitizados, rangos de anclaje focalizados y mutaciones derivadas se registran en `SourceReferences` y el registro de cobertura. `Assertions.inputContentSha256` es un hash solo del conjunto de datos del cuerpo sanitizado/derivado real, no una huella de producción. No se edita ninguna fuente. README nunca es entrada; los ocho archivos de contradicción son fuentes independientes, nunca modificaciones entre sí.

### API de celdas tipadas para T5

Todos los tipos están en `ProjectTimeline.Evaluation`, que no referencia BL ni DAL. El lector CSV existente sigue exponiendo celdas opcionales `JsonElement` independientes e inmutables. Convierte esas celdas una vez en el límite del adaptador; después pasa entrada y rúbrica tipadas. No apliques parches a árboles `JsonNode`/`JObject`.

```csharp
static FactScenarioInput FactScenarioJson.ParseInput(JsonElement cell);
static FactScenarioExpected FactScenarioJson.ParseExpected(JsonElement cell, int candidateCount);
static FactScenario FactScenarioJson.Parse(EvaluationScenario scenario, bool validation);

record FactScenario(FactScenarioInput Input, FactScenarioExpected Expected);
record FactScenarioSource(string Title, string Content);
record FactScenarioCandidate(string Claim, string EntityKey, string EntityType,
    string SourceQuote, FactScenarioSourceKind SourceKind);
record FactScenarioClarification(string Key, string Question, string Answer);
record FactScenarioInput(FactScenarioSource Source,
    IReadOnlyList<FactScenarioCandidate>? Candidates = null,
    IReadOnlyList<FactScenarioClarification>? Clarifications = null,
    FactScenarioFeedback? Feedback = null);
record FactScenarioExpected(int Version, IReadOnlyList<string> RequiredAnchors,
    IReadOnlyList<string> ForbiddenAnchors, IReadOnlyList<string> PreservedSemantics,
    IReadOnlyList<FactScenarioQuestionExpectation> Questions,
    IReadOnlyList<FactScenarioCandidateExpectation> Candidates,
    FactScenarioDisposition? Disposition, bool AllowAdditionalGroundedClaims);
record FactScenarioQuestionExpectation(FactScenarioQuestionReason Reason, string SemanticNeed);
record FactScenarioCandidateExpectation(int CandidateIndex, bool Supported,
    IReadOnlyList<FactScenarioIssue> ExpectedIssues);
```

JSON usa versiones en **camelCase exacto** de estos nombres de propiedades. Se requieren todos los parámetros de constructor sin valor predeterminado, incluido el `disposition` esperado anulable. Los campos desconocidos, duplicados, de tipo incorrecto, ausentes y null inapropiados lanzan `FormatException`. Los valores enum son cadenas exactas que distinguen mayúsculas, nunca enteros ni combinaciones enum separadas por comas:

- `FactScenarioSourceKind`: `Entry`, `Clarification`.
- `FactScenarioQuestionReason`: `MissingInformation`, `AmbiguousReference`.
- `FactScenarioIssue`: `Numeric`, `Date`, `Actor`, `Negation`, `Unsupported`.
- `FactScenarioDisposition`: `Approved`, `NeedsClarification`, `Rejected`.
- `FactScenarioEvidenceField`: `Title`, `Content`, `Answer`.

| Límite | Reglas |
|---|---|
| Fuente | Título/contenido no null; se permite vacío; título ≤200 unidades de código UTF-16 y contenido ≤20000. La especificación 6 tiene ambos vacíos; los casos separados solo de título genérico y descriptivo evitan asumir que toda entrada solo con título carece de hechos. |
| Candidatos | Si se omiten se normalizan a una lista vacía; null explícito es inválido. Menos de 200 registros distintos y no null. Claim/clave/tipo/cita no están vacíos y tienen como máximo 4000/300/100/20000 unidades UTF-16. No hay taxonomía de entidades ni array de relaciones. Las citas aproximadas y metadatos deliberadamente incorrectos siguen siendo entradas admisibles del verificador. |
| Aclaraciones | Si se omiten se normalizan a vacío; null explícito es inválido. Como máximo 20 respuestas guardadas con claves únicas no vacías ≤100, preguntas ≤2000 y respuestas ≤4000. El texto de la pregunta por sí solo no es evidencia. Son especificaciones de respuestas guardadas, nunca borradores sin guardar. |
| Rúbrica v1 | Los anclajes semánticos requeridos/prohibidos y el ámbito/condiciones/negación conservados son criterios semánticos descriptivos, no coincidencia literal de subcadenas o prosa exacta. Se permiten afirmaciones adicionales fundamentadas. Los anclajes de validación informan el juicio de soporte; no se pide al verificador que emita afirmaciones extraídas. |
| Expectativas indexadas | La validación cubre cada índice de entrada de base cero exactamente una vez; un lote vacío es válido y Approved. Las expectativas sustentadas no tienen problemas; los problemas son únicos y de los cinco nombres reales. Las preguntas implican NeedsClarification; de lo contrario, todo sustentado/sin problemas implica Approved, y si no, Rejected. Sin umbral de puntuación. |
| Extracción | Candidatos omitidos/vacíos, sin expectativas indexadas de verificación y disposición esperada null. Las afirmaciones/preguntas brutas del extractor difieren de los candidatos de finalización publicados: las preguntas pausan la publicación. |
| Presupuestos | Nuevas preguntas esperadas/de comentarios más respuestas guardadas heredadas ≤20. Las listas de anclajes de rúbrica están limitadas a 200 entradas de ≤4000 unidades como límites de formato de fixture, no nuevas reglas de afirmaciones de producción. El anidamiento está limitado a 32. |

Ejemplo de respuesta guardada (sin ID de ejecución definidos manualmente):

```json
{"source":{"title":"Pilot ownership","content":"The pilot owner is not recorded."},"candidates":[{"claim":"Nela is the pilot owner.","entityKey":"pilot","entityType":"pilot","sourceQuote":"Nela is the pilot owner.","sourceKind":"Entry"}],"clarifications":[{"key":"owner","question":"Who owns the pilot?","answer":"Nela is the pilot owner."}]}
```

```csharp
var row = EvaluationScenarioCsv.ReadFile("evals/fact_validation_evaluation_scenarios.csv")
    .Single(row => row.Number == 303);
FactScenario seed = FactScenarioJson.Parse(row, validation: true);
// T5 owns binding seed.Input through production constructors, invocation and raw capture.
// seed.Expected is for judging that same captured response, not a second target invocation.
```

### Especificación de comentarios del predecesor

Los comentarios son opcionales (omitidos/null); contienen hallazgos históricos de candidatos y preguntas, no evidencia de la fuente. Su esquema también es tipado:

```csharp
record FactScenarioEvidenceSelector(FactScenarioEvidenceField Field, string Quote,
    string? ClarificationKey = null);
record FactScenarioFinding(int CandidateIndex, FactScenarioCandidate Candidate,
    bool Supported, IReadOnlyList<FactScenarioIssue> Issues,
    IReadOnlyList<FactScenarioEvidenceSelector> Evidence);
record FactScenarioFeedbackQuestion(string Key, string Text, FactScenarioQuestionReason Reason,
    IReadOnlyList<FactScenarioEvidenceSelector> Evidence);
record FactScenarioFeedback(int Version, FactScenarioDisposition Disposition,
    IReadOnlyList<FactScenarioFinding> Findings,
    IReadOnlyList<FactScenarioFeedbackQuestion> Questions);
```

La versión es 1; los hallazgos no están vacíos, son menos de 200 y están indexados exactamente una vez. Solo se admiten disposiciones no aprobadas del predecesor. Las preguntas tienen claves únicas, texto neutral que termina en `?`, nombres de motivos reales y selectores literales de evidencia. Los hallazgos sustentados requieren selectores. Los selectores contienen una cita literal no vacía del título/contenido actual o de una respuesta guardada identificada por `clarificationKey`; esa clave solo es obligatoria para `Answer`. Se permiten como máximo 81 selectores únicos; sin respuestas guardadas no pueden mezclar campos. Ningún campo de pregunta/comentarios es una fuente seleccionable. Aquí no se almacenan hashes de ejecución, GUID, ID de evidencia ni códec sintético de fragmentos. Los hallazgos de comentarios deliberadamente no tienen una puntuación de modelo definida manualmente; T5 debe proporcionar una puntuación sintética válida de evaluación del predecesor al construir su envoltorio del predecesor sin conexión, sin usar una puntuación como umbral de aceptación.

T5 debe construir valores reales de `TimelineEntry`, `TimelineFactJob` y `TimelineEntryAnswer` usando sus fixtures inyectadas de identidad/reloj, derivar huellas mediante las API de producción, llamar a `TimelineEntryClarificationEvidence.BindToJob` y construir `TimelineFactExtraction(entry, boundInput, feedback)`. Materializa primero los comentarios del predecesor frente a su propia fuente/trabajo vinculados antiguos, resolviendo selectores literales a fragmentos devueltos por `TimelineFactSourceEvidence.Create`; después usa el códec real de comentarios y el constructor del sucesor. Nunca reproduzcas aquí el algoritmo de hash ni reutilices ID históricos de evidencia como evidencia actual. La admisión inicial de forma de candidato del verificador actual requiere `SourceKind = Entry` incluso cuando una respuesta sustenta una afirmación; la suite 303 sigue este contrato. Los fragmentos de respuestas seleccionados por producción llevan posteriormente procedencia `Clarification`. No cambies a ciegas esos candidatos iniciales a Clarification antes de llamar al verificador existente.

### Qué establecen las comprobaciones sin conexión

El registro generado asigna cada Number a rangos fuente, hashes sanitizados, categoría/tipo, derivación y característica del contrato. Distingue **anclajes representativos** de una afirmación universal sobre recuento o exhaustividad de afirmaciones. La cobertura incluye las 13 especificaciones regulares no vacías, casos vacíos/solo de título, alternativas independientes, cinco problemas más lotes con varios problemas y mixtos, esquemas/atributos/relaciones/cardinalidad, permisos/excepciones, restricciones planificadas/completadas y negativas, preguntas genuinas por información ausente/ambigua, soporte basado en respuestas frente a preguntas/comentarios que por sí solos no son evidencia, citas, metadatos y evidencia de varios fragmentos.

Las pruebas demuestran análisis tipado estricto, integridad determinista de fixtures/procedencia, mutaciones reales de campos frente a controles positivos, rechazo de fixtures con fuente alterada o rúbrica que aprueba todo y compatibilidad real de producción de enums/ventanas/vinculación de respuestas. **No** evalúan un modelo en vivo ni establecen calidad semántica. Crear anclajes semánticos específicos de fuentes es una actividad solo de datos: ningún RED determinista significativo puede demostrar la exhaustividad de recuperación del modelo, la completitud exacta de afirmaciones ni la redacción. RED/GREEN de comportamiento se aplica en cambio al análisis, sanitización, comparación de bytes e integridad de fixtures realmente vacías frente a las que solo tienen título. En T3 no cambian agentes de producción, BL/DAL, reconciliación ni implementaciones de evaluadores.

## Métricas

Agrupa por Number usando solo pares con **ambos Rating originales no null**. Human es la verdad y **Bad es positivo**. Las correcciones y explicaciones nunca afectan las puntuaciones. Las entradas sin pareja o sin calificar no aportan nada; las identidades duplicadas fallan en vez de contar dos veces.

| Resultado | Definición |
|---|---|
| TruePositive / TrueNegative | Human y LLM ambos Bad / ambos Good |
| FalsePositive / FalseNegative | Human Good, LLM Bad / Human Bad, LLM Good |
| PairCount | TP + TN + FP + FN |
| Accuracy | (TP + TN) / PairCount |
| Precision | TP / (TP + FP) |
| Recall | TP / (TP + FN) |

Cada razón es `double?`, null cuando su propio denominador es cero; no hay puntuación sobre pares ausentes o sin calificar.

## Verificación y limitaciones

### Últimas comprobaciones observadas (T6b)

Son **comprobaciones seleccionadas sin conexión**, no una suite .NET sin filtrar ni una evaluación de calidad de modelos en vivo. Los controles de pruebas de agentes en vivo y PostgreSQL se establecieron en `0`. Los adaptadores de producción y el SDK real se ejecutaron sobre HTTP simulado con fixtures temporales propias; no se usó proveedor ni base de datos en vivo.

| Comprobación | Resultado observado |
|---|---|
| Compilaciones de EvaluationWeb y FactsEvaluator (`--no-restore`) | Ambas pasaron, 0 advertencias / 0 errores. |
| Filtro .NET seleccionado de 17 clases/grupos | **879 aprobadas, 0 fallidas, 1 omitida; total 880**. La omisión dependiente de privilegios se identifica abajo. |
| Pruebas de cliente Node | **21 aprobadas**, 0 fallidas / 0 omitidas. |
| CLI pública de hechos, captura y juicio iniciales | **53 aserciones aprobadas**; 3 llamadas al objetivo y 3 llamadas individuales simuladas al juez. |
| Integración real con Chrome | **52 aserciones aprobadas**; 0 excepciones de página / errores de consola, solo solicitudes loopback. |
| Reejecución pública solo del juez | **57 aserciones aprobadas**; 0 llamadas a la factoría objetivo y 3 llamadas simuladas al juez, usando el **mismo informe fuente del objetivo** y un informe nuevo del juez. |

El navegador guardó el archivo original seleccionado, conservó Unicode tras recargar y ejercitó el filtrado y los árboles compartidos de respuestas. Cambiaron exactamente **7 campos de anotación**; se conservaron los Response originales y las identidades de ejecución. Las calificaciones Human **Good / Bad / Bad** frente a las calificaciones LLM **Good / Good / Bad** produjeron 3 pares: exactitud **2/3 (66.7%)**, precisión **1 (100.0%)**, exhaustividad **1/2 (50.0%)**. Cambiar Correction de LLM no cambió las métricas. El nuevo juicio conservó las anotaciones Human y respuestas originales/ID de ejecución, dejó sin cambios los bytes del informe fuente, excluyó de las solicitudes al proveedor el valor centinela de anotación y restableció Correction de LLM como exige el reemplazo del rol. No se regeneró ninguna respuesta del objetivo.

Durante T6b, los **508 archivos seguros auditados de código/datos** permanecieron sin cambios. Respecto a la línea base anterior T5, el único cambio de código/pruebas de T6 fue la cobertura de pruebas del juez compartido. Las cinco referencias protegidas de proyectos guiados/solución/pruebas y los hashes CSV permanecieron sin cambios; se excluyeron 29 rutas sensibles/del IDE y el registro del responsable, sin leerlas ni volver a calcular sus hashes. T6c cambia solo esta guía y usa verificación estructural de solo lectura, no otra ejecución de pruebas/compilación.

Todos los procesos web/Chrome propios terminaron; se **confirmó libre el puerto 7733** al final de la comprobación de integración. La evidencia local en `C:/Users/biarunxa/AppData/Local/Temp/eval-t6-integration-4xwa0q47/` incluye `commands.json`, traza del navegador, captura de pantalla y logs. Son **diagnósticos locales efímeros**, no artefactos confirmados ni dependencias requeridas por el usuario.

### Fallos históricos, omisiones y cobertura no ejecutada

- **Omisión dependiente de privilegios:** `ReparseFilesDirectoriesAndSidecarsAreRejected` se omitió porque la fixture de Windows requería un privilegio de enlace simbólico no disponible. Otras comprobaciones de rutas/junction no demuestran que pasara este caso omitido.
- **Solo histórico de T3:** las **12 pruebas aprobadas** de Python y la regeneración/comprobación idéntica en bytes de los dos CSV más el registro de cobertura se observaron en T3, **no se repitieron en T6** porque el acceso a las fuentes originales estaba prohibido por el control final. Los hashes CSV no cambiaron; las **83 vinculaciones de fixtures tipadas** ya se habían verificado. Estas rúbricas semánticas representativas no son prueba de salida exacta ni calidad en vivo.
- **Se conserva la regresión histórica T6a:** una ejecución seleccionada obligatoria tuvo **212 aprobadas / 1 fallida** en `SearchComparisonIntegrationTests.Cli_reports_typed_failure_gaps_separately_without_a_key_or_provider_call`: apareció el catch genérico en vez del hueco de fallo tipado esperado. **Causa DESCONOCIDA.** Una aprobación aislada, una ejecución instrumentada de **213 aprobadas** y la ejecución actual de **879 aprobadas** no establecen una corrección causal, intermitencia ni explicación ambiental, y no borran ese fallo.
- **Fallo histórico de almacenamiento independiente:** el `UnauthorizedAccessException` de `File.Move` en el núcleo también tiene **causa DESCONOCIDA**. No está vinculado al fallo de la CLI de búsqueda; no se observó ningún evento coincidente de fallo de movimiento/acceso en el control actual.
- **Ahora probado, con un límite restante de propiedad:** pasaron seis casos añadidos, incluidos trazado HTTP 503/error con SDK real (`Activity.StatusDescription`, etiquetas, eventos y enlaces) y propiedad y reutilización de cliente de chat/transporte HTTP/handler prestados; el control independiente actual los incluye. **El ciclo de vida privado del SDK de propiedad interna no está completamente instrumentado.** Es un límite de cobertura, no un defecto observado nuevo.
- **No se inyectó un fallo de E/S del informe posterior al commit.** La ruta de canónico confirmado/fallo de informe final y la salida explícita **2** se revisaron solo en código. No hay prueba observada por inyección de fallos ni de rollback; es un límite de cobertura, no un defecto observado nuevo. Los informes siguen siendo vinculaciones locales de contenido/ejecución sin firma, no historial autenticado ni autoridad nativa.
- **Deliberadamente no ejecutados:** proveedores en vivo, integración de base de datos y la suite .NET completa sin filtrar. Los resultados simulados/sin conexión establecen comportamiento del contrato, no calidad de respuestas/juez en vivo ni cada requisito en condiciones reales. No se accedió a especificaciones originales ni configuración secreta durante las comprobaciones finales. No se realizó Git/staging/commit/push/PR, instalación ni descarga; T6c tampoco ejecutó comandos de navegador/host/modelo ni pruebas funcionales/compilaciones.

### Reejecución opcional seleccionada sin conexión

Estos comandos relativos a la raíz son instrucciones, **no evidencia adicional de ejecución T6c**. Requieren restauraciones en caché y compilaciones actuales del ensamblado de pruebas y proyectos referenciados; `--no-build --no-restore` no hace ninguna de las dos cosas. El filtro siguiente identifica la selección T6b, no una suite sin filtrar. T6b también usó un hook temporal de arranque de diagnóstico solo de metadatos, registrado en su `commands.json` local; ese hook no es necesario para el uso ordinario ni se afirma reproducirlo aquí. Los comandos focalizados anteriores más cortos son subconjuntos, no la fuente del recuento de 879 aprobadas.

```bash
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=0 PROJECT_TIMELINE_FACTS_POSTGRES_TESTS=0 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore -p:SkipClientBuild=true --filter 'FullyQualifiedName~FactEvaluationRunnerTests|FullyQualifiedName~FactComparisonRunnerTests|FullyQualifiedName~FactEvaluatorCommandTests|FullyQualifiedName~FactScenarioMaterializerTests|FullyQualifiedName~FactCapturingStructuredAgentTests|FullyQualifiedName~FactEvaluationAgentTests|FullyQualifiedName~FactEvaluationDatasetTests|FullyQualifiedName~EvaluationFactScenarioTests|FullyQualifiedName~StructuredAgentRunTests|FullyQualifiedName~TimelineFactExtractionAgentTests|FullyQualifiedName~TimelineFactSemanticVerifierTests|FullyQualifiedName~SearchComparisonIntegrationTests|FullyQualifiedName~StructuredComparisonJudgeTests|FullyQualifiedName~SearchFactsEvaluationRunnerTests|FullyQualifiedName~SearchResponseJudgeRunnerTests|FullyQualifiedName~EvaluationComparison|FullyQualifiedName~EvaluationLabeler' --logger 'console;verbosity=minimal'
node --test dotnet/src/ProjectTimeline.EvaluationWeb/tests/reload.test.mjs dotnet/src/ProjectTimeline.EvaluationWeb/tests/state.test.mjs dotnet/src/ProjectTimeline.EvaluationWeb/tests/timers.test.mjs
```

Los ejemplos de ejecución del objetivo/juez anteriores **no son reejecuciones sin conexión**: necesitan acceso en vivo autorizado por separado y credenciales proporcionadas al proceso. El modelo se puede configurar donde se documenta `--model` (por defecto `gpt-5.6-luna`); el éxito de pruebas simuladas no afirma nada sobre la calidad de ese modelo. Vuelve a ejecutar el juicio antes de interpretar métricas tras regenerar el objetivo, porque las entradas conservadas del rol opuesto pueden describir una respuesta anterior.
