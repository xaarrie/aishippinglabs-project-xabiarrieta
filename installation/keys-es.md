# Claves y configuración: elija primero el proceso

[English](keys.md) · [Instalación](README-es.md) · [Aplicaciones](../documentation/applications-es.md) · [Contenedores](containers-es.md)

Estos ejemplos son **ilustraciones, no credenciales funcionales**. No los ejecute como instalación ni prueba. En despliegues reales, inyecte secretos fuertes e independientes mediante un gestor aprobado o un entorno privado del proceso. Nunca los incluya en Git, comandos, historial del shell, capturas, logs ni artefactos compartidos. Una variable del shell solo la heredan los procesos lanzados desde esa sesión; la Web API, el juez y el descargador son procesos separados.

## Empiece por el componente

1. Para la Web API, prepare una base PostgreSQL autorizada con pgvector y una copia de seguridad. El arranque puede aplicar migraciones e inicializar datos. Proporcione privadamente su conexión y clave de firma; agregue la contraseña inicial solo para una tabla de usuarios vacía. Consulte [inicio de la aplicación](../documentation/applications-es.md) y [configuración de base de datos](../dotnet/src/ProjectTimeline.Database/DatabaseSetup.cs).
2. Proporcione `OPENAI_API_KEY` por separado a cada proceso que realice trabajo real autorizado con modelos. Las llamadas, incluidos embeddings y revisiones con el procesamiento de fondo desactivado, pueden generar costes. El visor y el etiquetador no necesitan la clave. No haga llamadas de pago solo para comprobar la configuración.
3. Para telemetría opcional, elija el token de escritura o lectura correspondiente. Para las pruebas, use los controles y la conexión de pruebas dedicada; nunca apunte a una base de aplicación.

Solo como **ilustración descartable**, estos ejemplos establecen marcadores inválidos en el shell actual; no lanzan nada. Los valores reales deben llegar por inyección privada, no mediante comandos escritos. Reinicie el proceso destinatario después de cambiar su entorno.

```powershell
$env:OPENAI_API_KEY = 'INVALID-EXAMPLE-NOT-A-KEY'
$env:ConnectionStrings__ProjectTimeline = 'Host=invalid.example;Database=illustration;Username=invalid;Password=INVALID'
$env:Authentication__SigningKey = 'INVALID-EXAMPLE-NOT-A-REAL-SIGNING-KEY-0000'
```

```sh
export OPENAI_API_KEY='INVALID-EXAMPLE-NOT-A-KEY'
export ConnectionStrings__ProjectTimeline='Host=invalid.example;Database=illustration;Username=invalid;Password=INVALID'
export Authentication__SigningKey='INVALID-EXAMPLE-NOT-A-REAL-SIGNING-KEY-0000'
```

`Authentication__SigningKey` debe tener al menos 32 caracteres; la longitud por sí sola no garantiza seguridad. `PROJECT_TIMELINE_ADMIN_PASSWORD` crea el administrador inicial solo si la tabla de usuarios está vacía. **No** restablece cuentas restauradas: obtenga acceso privadamente del propietario o use el flujo de recuperación, no un hash almacenado.

## La carga de configuración no es universal

Un `.env` en el repositorio no implica que todos los ejecutables lo carguen. Inyecte los valores en el proceso que los consume. Para la Web API use la configuración normal del host y evite que un perfil de inicio cambie el destino por accidente; consulte [aplicaciones](../documentation/applications-es.md). El [ejecutor de jueces](../dotnet/src/ProjectTimeline.JudgeTestRunner/README-es.md) puede cargar explícitamente un archivo JSON o de ajustes de inicio: el entorno prevalece sobre la clave/conexión y los ajustes Logfire documentados del JSON; un perfil con `OPENAI_API_KEY` debe ser inequívoco. Para Logfire en ese ejecutor, el entorno prevalece sobre la raíz y esta sobre el perfil seleccionado. No suponga esa precedencia para otros ejecutables. La [herramienta de calibración de búsqueda](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/README-es.md) usa solo el entorno lanzador, sin carga automática de `.env`, appsettings ni secretos de usuario. El inicializador exige una conexión explícita incluso en ejecución simulada. Consulte la guía de cada herramienta antes de asumir otra precedencia.

## Docker: archivo privado y alias

La interpolación de Compose usa un archivo privado explícito. Copie `installation/container.env.example` a una ubicación restringida **fuera** del repositorio y edítelo privadamente siguiendo [contenedores](containers-es.md); no pegue secretos en comandos ni comparta la configuración Compose generada. El ejemplo siguiente muestra una estructura no funcional, **sin valores reales**:

```text
POSTGRES_PASSWORD=INVALID-EXAMPLE-NOT-A-PASSWORD
CONNECTION_STRING=Host=db;Database=projecttimeline;Username=projecttimeline;Password=INVALID-EXAMPLE-NOT-A-PASSWORD
SIGNING_KEY=INVALID-EXAMPLE-NOT-A-REAL-SIGNING-KEY-0000
ADMIN_PASSWORD=INVALID-EXAMPLE-NOT-A-PASSWORD
```

Compose asigna `CONNECTION_STRING` a `ConnectionStrings__ProjectTimeline`, `SIGNING_KEY` a `Authentication__SigningKey` y `ADMIN_PASSWORD` a `PROJECT_TIMELINE_ADMIN_PASSWORD`; `POSTGRES_PASSWORD` configura el contenedor de base de datos. Las contraseñas reales de la base deben coincidir en ambos lugares; aplique las reglas de comillas de Compose y Npgsql. Defina `ENV_FILE` con la ruta absoluta del archivo privado en el shell lanzador, por ejemplo:

```powershell
$env:ENV_FILE = 'C:\invalid-example\outside-repo\container.env'
```
```sh
export ENV_FILE='/invalid-example/outside-repo/container.env'
```

La ruta es un marcador, no un archivo creado. Los targets de Make usan `ENV_FILE`; los comandos directos de Compose deben pasar `--env-file` explícitamente como muestra la guía de [contenedores](containers-es.md). La configuración Compose suministrada fija el procesamiento de fondo en desactivado; incluir la clave OpenAI en el archivo privado no la transmite automáticamente a la aplicación. El arranque Docker también cambia el estado de la base; no lo inicie contra datos no autorizados.

## Ejemplos para procesos de pruebas y telemetría

**Solo son hipotéticos; no los ejecute.** Estos marcadores inválidos no pueden conectar ni autenticar. Para pruebas reales de integración PostgreSQL, obtenga aprobación explícita para un servidor/base de pruebas dedicado y descartable e inyecte privadamente su conexión separada; nunca use la base de aplicación. El control de pruebas permanece desactivado salvo activación independiente; estos ejemplos no activan pruebas ni invocan proveedores. El endpoint de telemetría inválido solo ilustra la estructura: la exportación real requiere un endpoint regional aprobado. Los tokens de escritura y lectura pertenecen a consumidores distintos; no configure ambos en un proceso salvo que realmente los necesite.

```powershell
$env:PROJECT_TIMELINE_FACTS_TEST_CONNECTION = 'Host=invalid.example;Database=postgres;Username=invalid;Password=INVALID'
$env:Logfire__Endpoint = 'https://invalid.example/v1/traces'
$env:Logfire__Token = 'INVALID-EXAMPLE-WRITE-TOKEN'
$env:LOGFIRE_READ_TOKEN = 'INVALID-EXAMPLE-READ-TOKEN'
```

```sh
export PROJECT_TIMELINE_FACTS_TEST_CONNECTION='Host=invalid.example;Database=postgres;Username=invalid;Password=INVALID'
export Logfire__Endpoint='https://invalid.example/v1/traces'
export Logfire__Token='INVALID-EXAMPLE-WRITE-TOKEN'
export LOGFIRE_READ_TOKEN='INVALID-EXAMPLE-READ-TOKEN'
```

## Valor de ejemplo para cada ajuste

Son valores para reconocer cada ajuste, no una receta de despliegue: use solo los necesarios para el consumidor elegido. Los marcadores de secretos y rutas no son utilizables; los valores numéricos, booleanos y de modelo son ilustrativos, no autorizan ninguna ejecución. Consulte la tabla de propósito siguiente para valores predeterminados, restricciones y alias. En particular, `LOGFIRE_TOKEN` es el alias documentado del perfil seleccionado, no un sustituto universal.

<!-- setting-examples -->
| Ajuste | Valor ilustrativo |
|---|---|
| `ADMIN_PASSWORD` | `INVALID-EXAMPLE-NOT-A-PASSWORD` |
| `APP_PORT` | `18080` |
| `Authentication__SigningKey` | `INVALID-EXAMPLE-NOT-A-REAL-SIGNING-KEY-0000` |
| `CONNECTION_STRING` | `Host=db;Database=projecttimeline;Username=projecttimeline;Password=INVALID` |
| `ConnectionStrings__ProjectTimeline` | `Host=invalid.example;Database=illustration;Username=invalid;Password=INVALID` |
| `DOTNET_ENVIRONMENT` | `Production` |
| `ENV_FILE` | `/invalid-example/outside-repo/container.env` |
| `JUDGE_ROOT` | `/invalid-example/evaluations` |
| `JUDGE_SUITE` | `extraction` |
| `JUDGE_TEST_ID` | `illustration-only` |
| `LOGFIRE_READ_TOKEN` | `INVALID-EXAMPLE-READ-TOKEN` |
| `LOGFIRE_TOKEN` | `INVALID-EXAMPLE-WRITE-TOKEN` |
| `Logfire__CaptureAgentContent` | `false` |
| `Logfire__Endpoint` | `https://invalid.example/v1/traces` |
| `Logfire__ReadToken` | `INVALID-EXAMPLE-READ-TOKEN` |
| `Logfire__ServiceName` | `Illustration.Service` |
| `Logfire__Token` | `INVALID-EXAMPLE-WRITE-TOKEN` |
| `OPENAI_API_KEY` | `INVALID-EXAMPLE-NOT-A-KEY` |
| `PAID_JUDGE` | `no` |
| `PGDATABASE` | `illustration` |
| `PGHOST` | `invalid.example` |
| `PGPORT` | `5432` |
| `PGUSER` | `invalid` |
| `POSTGRES_PASSWORD` | `INVALID-EXAMPLE-NOT-A-PASSWORD` |
| `PROJECT_TIMELINE_ADMIN_PASSWORD` | `INVALID-EXAMPLE-NOT-A-PASSWORD` |
| `PROJECT_TIMELINE_DEMO` | `false` |
| `PROJECT_TIMELINE_FACTS_POSTGRES_TESTS` | `0` |
| `PROJECT_TIMELINE_FACTS_TEST_CONNECTION` | `Host=invalid.example;Database=postgres;Username=invalid;Password=INVALID` |
| `PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS` | `0` |
| `RECOVERY_BASE_URL` | `http://invalid.example:18080` |
| `SIGNING_KEY` | `INVALID-EXAMPLE-NOT-A-REAL-SIGNING-KEY-0000` |
| `SYNTHETIC_PILOT_ROOT` | `/invalid-example/checkout` |
| `TimelineFacts__ExtractionModel` | `gpt-5.6-luna` |
| `TimelineFacts__MaxJobsPerCycle` | `10` |
| `TimelineFacts__PollSeconds` | `15` |
| `TimelineFacts__ProcessingEnabled` | `false` |

## Referencia: nombres, propósito y consumidor

El doble guion bajo representa claves anidadas de configuración .NET en el entorno, por ejemplo `ConnectionStrings:ProjectTimeline`. Inyecte privadamente los secretos, incluidas las conexiones con contraseña.

| Nombre | Consumidor y propósito |
|---|---|
| `ConnectionStrings__ProjectTimeline` | Web API, inicializador y juez de búsqueda: conexión PostgreSQL autorizada. El inicializador exige host, base y usuario explícitos incluso en simulación. |
| `Authentication__SigningKey` | Web API: secreto para firmar tokens, de al menos 32 caracteres. |
| `PROJECT_TIMELINE_ADMIN_PASSWORD` | Inicializador de base: contraseña inicial solo si la tabla de usuarios está vacía. |
| `OPENAI_API_KEY` | Agentes reales, embeddings, aplicación del inicializador y jueces: credencial del proveedor; no la necesitan la simulación del inicializador ni los visores offline. |
| `PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS` | Control de pruebas reales de agentes; `1` habilita las pruebas protegidas, que pueden generar costes. |
| `PROJECT_TIMELINE_FACTS_POSTGRES_TESTS` | Control de pruebas de integración PostgreSQL; `1` las habilita. |
| `PROJECT_TIMELINE_FACTS_TEST_CONNECTION` | Conexión PostgreSQL dedicada a pruebas descartables; host, usuario y `Database=postgres` explícitos. Las pruebas se omiten antes de conectar si el control no vale `1`; nunca use credenciales de aplicación. |
| `Logfire__Endpoint`, `Logfire__Token` | Web API y ejecutor de jueces: endpoint HTTPS regional completo `/v1/traces` y token bruto de **escritura**, sin `Bearer`. Ambos son necesarios para exportar. |
| `Logfire__ServiceName` | Etiqueta opcional de exportación; por defecto `ProjectTimeline.WebApi` en la Web API. |
| `OTEL_EXPORTER_OTLP_*` | Las opciones genéricas de entorno OTLP no sustituyen el endpoint y token explícitos de Logfire; el endpoint de trazas configurado se usa tal cual. |
| `Logfire__CaptureAgentContent` | En Web API vale `true` por defecto, también en producción; `false` desactiva la captura de contenido. En el ejecutor de jueces está activada por defecto en Development y desactivada en otros entornos. La exportación puede revelar contenido sensible; consulte [monitorización](../documentation/monitoring-es.md). |
| `DOTNET_ENVIRONMENT` | El ejecutor de jueces lo lee del entorno lanzador; `Development` permite capturar contenido con la opción anterior. No lo lee de su archivo de configuración explícito. |
| `LOGFIRE_TOKEN` | Alias documentado para el token de escritura del ejecutor de jueces en un perfil de inicio seleccionado. |
| `LOGFIRE_READ_TOKEN`, `Logfire__ReadToken` | Token de **lectura** del descargador de trazas; un JSON explícito puede suministrar `Logfire:ReadToken`. Los tokens de lectura y escritura no son intercambiables. Consulte el [descargador](../dotnet/src/ProjectTimeline.LogfireTraceDownloader/README-es.md). |
| `TimelineFacts__ProcessingEnabled` | Procesamiento de fondo de la Web API; por defecto `false`. Activarlo puede iniciar trabajo de pago; las revisiones pueden generar costes incluso desactivado. |
| `TimelineFacts__ExtractionModel` | Modelo de extracción de fondo/inicializador, por defecto `gpt-5.6-luna`; no es el modelo de revisión. Los trabajos antiguos asignados conservan su modelo; consulte la [migración](../dotnet/docs/gpt56-luna-migration-es.md). |
| `TimelineFacts__MaxJobsPerCycle`, `TimelineFacts__PollSeconds` | Procesador de fondo: valores predeterminados 10 y 15 segundos, limitados a 1–100 y 1–300 respectivamente. |
| `ENV_FILE`, `CONNECTION_STRING`, `SIGNING_KEY`, `ADMIN_PASSWORD`, `POSTGRES_PASSWORD` | Ruta del archivo privado para Docker/Make y alias de Compose descritos arriba. |
| `APP_PORT`, `RECOVERY_BASE_URL` | Puerto del host Compose (por defecto 8080) y URL base de recuperación (por defecto `http://localhost:8080`); ajústela a la URL local real. |
| `PROJECT_TIMELINE_DEMO` | Datos sintéticos opcionales de Compose/Web API, por defecto `false`; no sobrescribe proyectos existentes. |
| `PAID_JUDGE`, `JUDGE_SUITE`, `JUDGE_TEST_ID`, `JUDGE_ROOT` | Controles Make del juez: `PAID_JUDGE=yes` explícito, suite `extraction` o `validation`, ID nuevo y raíz externa escribible con los CSV requeridos. La aprobación y la clave son requisitos independientes. |
| `PGHOST`, `PGPORT`, `PGUSER`, `PGDATABASE` | Herramientas cliente PostgreSQL: seleccionan host, puerto, usuario y base; use autenticación protegida. Consulte [instalación](README-es.md). |
| `SYNTHETIC_PILOT_ROOT` | Suite local completa de pruebas offline: ruta del repositorio; la imagen de pruebas establece `/src`. |

Los límites de presupuesto no son credenciales API ni una invitación a inventar variables de entorno. La [política de presupuesto](../dotnet/docs/fact-budget-policy-es.md) describe un máximo de cuatro búsquedas intentadas (o un límite configurado menor), mientras que las [opciones de investigación](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactResearchOptions.cs) son límites controlados por el servidor. Aquí no se establece una sustitución general mediante entorno. Agotar el presupuesto no demuestra que el resultado esté vacío.

Para los requisitos detallados de pruebas y costes consulte [pruebas y jueces](../documentation/agent-testing-es.md), [hechos de timeline](../dotnet/docs/timeline-facts-es.md) y [telemetría Logfire](../dotnet/docs/agent-telemetry-logfire-es.md). Los ejemplos de esta guía no se han ejecutado.
