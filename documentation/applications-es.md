# Aplicaciones y navegación
[README](../README-es.md) · [English](applications.md)

## Elegir aplicación

| Aplicación | Finalidad | PostgreSQL | Clave OpenAI |
|---|---|---|---|
| Web principal | Gestionar proyectos, entradas, hechos y consultas | Sí, con pgvector | Para operaciones con modelos |
| EvaluationWeb | Comparar respuestas y valoraciones humanas/LLM | No | No |
| EvaluationLabeler | Etiquetar resultados compatibles como Good/Bad | No | No |

El visor no ejecuta agentes. El ejecutor de jueces genera los archivos por separado.

La aplicación principal modifica datos del proyecto; las dos herramientas de evaluación, en cambio, consultan o etiquetan archivos de evaluación. Abrir una respuesta capturada en un visor no equivale a ejecutar un agente para generar otra.

## Instalación y configuración de la web

Se requieren .NET 10, Node/npm compatible con Vite 7 y PostgreSQL con pgvector. Consultá el [framework objetivo](../dotnet/Directory.Build.props), las [dependencias frontend](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/package.json) y la [guía de migraciones](../dotnet/src/ProjectTimeline.Database/Migrations/README-es.md).

Configurá estas variables de forma privada en el proceso:

| Variable | Propósito |
|---|---|
| `ConnectionStrings__ProjectTimeline` | Conexión a la base de datos elegida |
| `Authentication__SigningKey` | Clave privada obligatoria para firmar tokens |
| `PROJECT_TIMELINE_ADMIN_PASSWORD` | Contraseña inicial, necesaria si no existen usuarios |
| `OPENAI_API_KEY` | Credencial para operaciones con modelos |

No publiques valores reales ni capturas con secretos. Tener un `.env` en la raíz no demuestra que cada ejecutable .NET lo cargue. Configurá el entorno del proceso que vas a ejecutar; web y jueces son procesos distintos.

**El arranque modifica la base:** aplica migraciones e inicializa roles y usuarios. Hacé primero un backup de la base correcta. No uses una base ajena para probar.

El perfil de desarrollo contiene configuración local. Usá `--no-launch-profile` para evitar que sustituya tu configuración privada. Fuentes: [Program.cs](../dotnet/src/ProjectTimeline.UI.WebApi/Program.cs) y [DatabaseSetup.cs](../dotnet/src/ProjectTimeline.Database/DatabaseSetup.cs).

Desde la raíz:

```sh
npm --prefix dotnet/src/ProjectTimeline.UI.WebApi/ClientApp install
npm --prefix dotnet/src/ProjectTimeline.UI.WebApi/ClientApp run build
dotnet run --project dotnet/src/ProjectTimeline.UI.WebApi -p:SkipClientBuild=true --no-launch-profile -- --urls http://127.0.0.1:5000
```

Abrí **http://127.0.0.1:5000**. El frontend ya se compiló explícitamente, por eso se omite su segunda compilación. Estas instrucciones no equivalen a una prueba de instalación en una máquina nueva.

En una base sin usuarios, la inicialización crea el administrador de desarrollo con el correo definido en `DatabaseSetup.cs` y la contraseña inicial configurada. Si existe cualquier usuario, no recrea ni restablece esa cuenta. Un backup restaurado conserva sus cuentas.

## Pantallas

Las rutas están definidas en [App.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/App.jsx).

| Pantalla | Ruta o ubicación | Finalidad |
|---|---|---|
| Inicio de sesión | Aplicación sin autenticar | Iniciar sesión |
| Recuperación | `/recovery-request`, `/reset-password` | Recuperar acceso |
| Proyectos | `/projects`, también raíz autenticada | Consultar proyectos accesibles |
| Crear/editar proyecto | `/projects/new`, `/projects/:id/edit` | Gestionar metadatos |
| Espacio de proyecto | `/projects/:id` | Cronología, búsqueda, snapshots y colaboradores |
| Conversación | `/search` | Elegir contexto autorizado y preguntar |
| Crear entrada | `/projects/:projectId/timelines/:timelineId/entries/new` | Guardar fuente |
| Detalle/edición | Mismo prefijo con `:entryId` o `:entryId/edit` | Fuentes, archivos, extracción y revisión |
| Perfil | `/profile` | Configuración de cuenta |
| Usuarios | `/users`, `/users/new`, `/users/:id/edit` | Administración |

Las rutas antiguas de gestión de timelines abren el espacio del proyecto, no pantallas independientes. Las rutas desconocidas muestran un error de página inexistente. Los permisos determinan las acciones disponibles.

```mermaid
flowchart TD
    Login[Inicio de sesión] --> Projects[Proyectos]
    Login --> Recovery[Recuperación de contraseña]
    Projects --> Workspace[Espacio del proyecto]
    Projects --> ProjectEdit[Crear o editar proyecto]
    Workspace --> Entry[Detalle de entrada]
    Workspace --> New[Nueva entrada]
    New --> Entry
    Entry --> Edit[Editar entrada]
    Entry --> Extract[Extracción y aclaración]
    Entry --> Review[Revisión de hechos]
    Workspace --> Search[Búsqueda]
    Search --> Entry
    Projects --> Conversation[Conversación]
    Projects --> Profile[Perfil]
    Projects --> Admin[Usuarios - administrador]
```

### Participación de agentes

- La carga de documentos y extracción forman parte de la entrada: [EntryDocumentUpload.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/EntryDocumentUpload.jsx) y [EntryExtractionWizard.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/EntryExtractionWizard.jsx).
- Extracción y verificación semántica independiente trabajan con evidencia. [FactReview.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/FactReview.jsx) muestra revisión y aclaraciones. Generar una propuesta no equivale a aceptarla.
- [GlobalSearch.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/GlobalSearch.jsx) y [ConversationAnswer.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/ConversationAnswer.jsx) presentan consultas fundamentadas. El modelo puede invocar la herramienta de búsqueda de solo lectura; el servidor impone permisos, límites y validación de evidencia. No es ejecución autónoma ilimitada.
- Gestionar usuarios/proyectos no implica una llamada a un agente. Generación, búsqueda y embeddings pueden generar costes. Las guías de agentes describen por separado los contratos del backend.

## EvaluationWeb

Desde la raíz:

```sh
dotnet run --project dotnet/src/ProjectTimeline.EvaluationWeb --no-launch-profile -- --root Evaluations/JsonFiles
```

Abrí **http://127.0.0.1:7733**. Elegí un directorio y un JSONL. Hay archivos existentes en `agent-judgments-20261114T111753Z/extraction.jsonl` y `verification.jsonl`; no representan una nueva ejecución.

La tarjeta Human contiene la respuesta capturada y su valoración humana opcional. La tarjeta LLM contiene la misma respuesta y el juicio del modelo. Valorá Human, corregí el juicio LLM si corresponde y esperá **Saved**. Las respuestas originales no se editan.

El directorio es local al servidor: **no es una carga de archivos desde el navegador**. Para incorporar resultados, generá o copiá JSONL compatibles bajo esa raíz y abrilos. Leer crea archivos de bloqueo; editar anotaciones guarda cambios automáticamente. Usá copias para experimentar.

Para una demostración sintética sin clave, usá `--root evals/examples` y abrí `evaluation-comparison.jsonl`. Sus métricas son datos de ejemplo, no calidad medida. Copiá el archivo antes de modificar valoraciones.

Consultá [comportamiento y recuperación de conflictos](../dotnet/docs/evaluation-comparison-es.md) y [código del visor](../dotnet/src/ProjectTimeline.EvaluationWeb/Program.cs). Es una herramienta local, no un servicio público.

## EvaluationLabeler

Es una aplicación distinta que recibe resultados de búsqueda compatibles y escribe etiquetas CSV:

```sh
dotnet run --project dotnet/src/ProjectTimeline.EvaluationLabeler --no-launch-profile -- --input <compatible-search-results.jsonl> --labels <new-labels.csv>
```

Abrí **http://127.0.0.1:5198**. No necesita base ni clave OpenAI. Confirmar una etiqueta modifica el CSV; evitá escritores simultáneos. No asumas que un JSONL del comparador sirve como entrada. Consultá [formato y uso](../dotnet/src/ProjectTimeline.EvaluationLabeler/README-es.md).
