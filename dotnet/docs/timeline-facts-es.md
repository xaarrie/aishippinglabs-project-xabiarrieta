# Hechos de cronología: de la fuente al historial consultable

[Inicio](../../README-es.md) · [English](timeline-facts.md)

Los hechos de cronología convierten afirmaciones de las entradas en información revisable y consultable sin reescribir sus fuentes. Esta guía sigue una entrega desde la extracción hasta la revisión, la búsqueda y la corrección. Los ejemplos son ilustrativos, no una ejecución observada; los resultados reales dependen de la fuente, la revisión y la cobertura.

## Vocabulario antes del ejemplo

| Término | Significado |
| --- | --- |
| Entrada fuente | La entrada original de la cronología, incluido su texto; sigue siendo la fuente y no se reescribe como hechos. |
| Hecho | Una afirmación autocontenida con evidencia de su fuente. También puede describir un atributo o una definición, no solo un evento. |
| Borrador | Un hecho físico `Draft` guardado para una adición de extracción; no es evidencia efectiva para búsqueda. |
| Propuesta | Un conjunto guardado de adiciones, invalidaciones y posibles preguntas. Una propuesta de extracción `Generated` es distinta de la propuesta de revisión pendiente. |
| Aceptado | Una propuesta de revisión se ha aceptado explícitamente tras sus comprobaciones. Una extracción vacía también puede marcar la entrada como `Accepted` sin crear hechos. |
| Efectivo | Un hecho aún válido y elegible para la búsqueda de información. Puede proceder de una revisión aceptada o de extracción directa heredada; aceptado no significa válido para siempre. |

## Ejemplo: una entrega prevista para el viernes

Imagina que una entrada fuente dice: **«La entrega está prevista para el viernes»**. Su equivalente en inglés es **“The delivery is planned for Friday.”** Supongamos que la entrada contiene contexto suficiente para identificar la entrega. «Prevista» importa: ninguna versión afirma que la entrega ya se haya realizado.

1. **Extraer.** El extractor propone una afirmación autocontenida que conserva el contexto de la entrega y el plan del viernes, junto con una cita de la fuente. No debe convertir el viernes en una fecha de calendario que la fuente no establece.
2. **Comprobar el respaldo.** Un modelo verificador independiente comprueba el candidato y su evidencia frente a la fuente. Puede plantear preguntas o rechazar el lote; su evaluación de respaldo no garantiza la verdad ni equivale a una aceptación humana. La propia fuente podría estar equivocada.
3. **Guardar un borrador.** Si la extracción no vacía supera las comprobaciones, el sistema guarda una propuesta `Generated` y un hecho físico `Draft` para la adición. El trabajo puede terminar, pero el borrador aún no es un hecho efectivo consultable. La extracción por sí sola no encola embeddings.
4. **Revisar por separado.** La reconciliación prepara otra propuesta de revisión. Una persona con acceso de escritura examina afirmaciones, evidencia y posibles preguntas y acepta explícitamente la propuesta almacenada. La aceptación vuelve a comprobar fuente, acceso y revisión; si está obsoleta, actualiza y regenera en vez de forzarla. La revisión se aplica de forma atómica.
5. **Buscar.** Cuando la adición aceptada es válida y efectiva, una búsqueda puede recuperarla, sujeta al acceso y a la coincidencia acotada. No está garantizado que aparezca en todas las respuestas. La entrada original y su redacción permanecen intactas.

Una extracción vacía es distinta: la entrada puede quedar marcada como `Accepted` sin hechos. Esto no demuestra que el historial completo esté cubierto.

## Si el plan cambia al lunes

Supongamos que una fuente posterior dice que la misma entrega está ahora prevista para el lunes y respalda ese cambio. Una revisión puede proponer la afirmación del lunes como adición y la del viernes como invalidación, seleccionando expresamente la adición del lunes como reemplazo. Hasta que se acepte esa propuesta independiente, la adición propuesta para el lunes no es efectiva y el hecho anterior válido del viernes sigue siéndolo.

Al aceptar, se crea el hecho del lunes y se invalida el del viernes con un enlace a ese reemplazo. La fuente anterior, su cita y el historial se conservan; la afirmación anterior no se reescribe silenciosamente. El hecho invalidado del viernes deja de ser evidencia efectiva para la búsqueda. Si no hay un reemplazo respaldado, pide aclaración en vez de inventarlo. Las invalidaciones históricas pueden no tener reemplazo registrado; no lo inventes.

## Si no queda claro de qué entrega se habla

Si «La entrega está prevista para el viernes» no identifica la entrega ni su contexto necesario, una pregunta podría pedir que se indique de cuál se trata. Las preguntas válidas del extractor o del verificador pausan la generación sin publicar candidatos provisionales. Una persona proporciona una respuesta real; guardarla no llama al modelo y la reanudación explícita crea un sucesor. La evidencia puede incluir esa respuesta, identificada por separado como aclaración y no como texto de la entrada original. No inventes la entrega ni conviertas el viernes en una fecha no indicada. Una revisión también puede tener preguntas sin responder que impidan su aceptación.

## Lee una respuesta de búsqueda junto a su evidencia

Ante «¿Cuándo está prevista la entrega?», imagina que la búsqueda recupera el hecho efectivo del viernes antes de la corrección, o el del lunes después de aceptarla. Examina el hecho devuelto y la cita de su fuente, no solo la narrativa generada. Un borrador pendiente para el lunes no se busca como evidencia efectiva. La respuesta también puede mostrar contexto adicional recuperado y cobertura: una extracción incompleta, revisiones pendientes, coincidencia acotada o truncamiento pueden limitar lo que representa. No encontrar coincidencias no demuestra que no exista una entrega o un conflicto; la búsqueda no recurre a las entradas en bruto.

La etiqueta de UI **Search accepted facts** es histórica: los hechos de extracción directa heredada que siguen válidos también pueden ser efectivos. Tienen procedencia de extracción, no ID de revisión de creación, así que no inventes una cita de revisión. Consulta los [detalles de búsqueda y evidencia](#respuestas-de-búsqueda-y-evidencia) y la [búsqueda conversacional](conversation-search-api-es.md).

## Referencia operativa y técnica

Las secciones siguientes conservan instrucciones de despliegue, límites, contratos y evidencia histórica. Son material de referencia, no prueba de que se haya ejecutado el ejemplo ilustrativo. En particular, no restablezcas una base de aplicación ni generes llamadas de pago sin autorización independiente.

<a id="desplegar-y-operar-los-hechos-de-cronología"></a>
**Verificación actual:** pasaron las comprobaciones de persistencia/rollback y recuperación híbrida con PostgreSQL desechable. La instalación nueva de dependencias y el arranque/autenticación aislados en modo de producción pasaron en el host de desarrollo existente; la calidad de modelos en vivo, el aprovisionamiento de una máquina nueva y el despliegue en una base existente siguen sin verificarse. Conserva los hechos regenerados existentes; estas comprobaciones no autorizan restablecer la base de datos de la aplicación. Consulta la [evidencia actual](#límite-de-evidencia).

**Hito histórico solo de instalación (superado para la ejecución relacional desechable):** pgvector oficial v0.8.7 se compiló con herramientas Visual Studio C++ x64 y se instaló para PostgreSQL 18.6 mediante UAC confirmado por el usuario. Una verificación independiente cotejó los 47 archivos instalados por SHA-256 y tamaño; el servicio PostgreSQL sigue ejecutándose. No se realizó ninguna conexión a base de datos, `CREATE EXTENSION`, migración de aplicación, comprobación vectorial en ejecución ni llamada de pago. No inicies la aplicación contra el esquema incompleto de la base de datos. La verificación sin conexión no necesita restablecer bases de datos ni llamadas de pago.

## Qué hace la funcionalidad

- La extracción inicial guarda candidatos validados y su evidencia en una propuesta `Generated`, con un hecho físico `Draft` por cada adición, vinculado al trabajo de extracción y a la fuente. Los borradores no son hechos efectivos. La reconciliación y la aceptación explícita son independientes; completar la extracción no encola embeddings. Un resultado vacío marca la entrada `Accepted` sin hechos.
- La extracción o aceptación no reescribe el texto original de la entrada. La evidencia persistida de extracción/revisión protege frente a ediciones/eliminaciones de la fuente; las correcciones posteriores de revisión añaden hechos e invalidan hechos anteriores, conservando citas, huellas y origen/historial.
- Las propuestas de revisión permanecen separadas y pendientes hasta su aceptación explícita. Las adiciones pendientes no son resultados efectivos de búsqueda. La aceptación vuelve a comprobar acceso, ámbito, evidencia, preguntas sin responder y revisión de cronología; aplica adiciones/invalidaciones atómicamente y es idempotente por ID de propuesta almacenado. Una propuesta obsoleta requiere actualizar/regenerar, no un reintento forzado con contenido del cliente.
- La búsqueda general de información de cronología usa los **hechos efectivos aún válidos de toda la cronología** (de extracción directa o revisión aceptada), no el contenido original de entradas. La recuperación específica de revisión sigue anclada al número de entrada revisada y limita la cronología de fuente/revisión por ese ancla. La búsqueda de usuario alojada combina coincidencia léxica/de entidad autorizada y acotada con vectores compatibles existentes usando fusión de rangos recíprocos de igual peso (100 candidatos por canal). La recuperación heredada por lotes y la de reconciliación siguen siendo léxicas. La coincidencia léxica considera como máximo 12 tokens; las consultas de herramientas permiten 300 caracteres y por defecto 20/máximo 50 resultados. Consulta [recuperación híbrida](conversation-search-api-es.md#recuperación-híbrida). No se implementa GraphRAG, base de datos de grafos, garantía exhaustiva de conflictos ni alternativa al contenido bruto de entradas.
- Tanto los hechos de extracción directa como los de revisión aceptada son elegibles para embeddings `text-embedding-3-small` de 1536 dimensiones (`vector(1536)`) mientras sigan siendo válidos. Los embeddings ausentes/fallidos no deshabilitan la recuperación léxica. Completar la extracción no significa que se haya aceptado una revisión ni que el historial sea exhaustivo. El inicializador no encola ni ejecuta embeddings. Consulta [seguridad y límites de extracción del inicializador](facts-initializer-es.md).

## Hechos autocontenidos e historial de correcciones

Las descripciones, definiciones y atributos también son hechos: un coche explícitamente rojo o la definición/columnas explícitas de una tabla de base de datos no tienen que describir un evento. La extracción solicita nombres de entidad y proyecto/sistema/tabla/ámbito requeridos en cada afirmación, conservando idioma original, condiciones y todos los detalles de esquema indicados sin inferencias. Los componentes significativos pueden compartir entidad y contexto repetido; no se reducen a un hecho por entidad. El verificador comprueba independientemente estas afirmaciones bajo las mismas reglas de soporte del lote completo, evidencia y puntuación que las afirmaciones de eventos. Las salidas simuladas seleccionadas de coche/esquema prueban el contrato de solicitud/transporte, no la exhaustividad del modelo en vivo.

Las nuevas invalidaciones requieren una adición de reemplazo seleccionada explícitamente de la **misma propuesta**. Los índices de borrador se resuelven a ID estables de adición; la aceptación crea hechos de reemplazo con esos ID y registra atómicamente el `InvalidatedByFactId` anulable del hecho anterior junto con la revisión/fecha aceptadas. Un reemplazo puede invalidar varios hechos anteriores. No se permite selección arbitraria de la primera adición, autocausa, causa de fuente futura ni reemplazo inventado. Pide aclaración si no hay reemplazo sustentado disponible. Las causas históricas null permanecen null, sin relleno inventado; un enlace antiguo permanece igual si su causa se invalida después.

La API de hechos de entrada expone `invalidatedByFactId` en hechos almacenados. Las invalidaciones de propuesta exponen `invalidatingAdditionId`, `invalidatingAdditionIndex` de base cero en el orden de adiciones **devuelto** e `invalidatingClaim`. El índice se reasigna desde el ID almacenado, nunca se reutiliza el orden original del borrador. Las asociaciones heredadas ausentes siguen siendo anulables. Estos campos de propuesta expresan el reemplazo previsto, no una invalidación persistida; solo la aceptación establece el enlace del hecho almacenado.

Fact Review muestra el ID real de causa almacenado y su afirmación solo cuando ese hecho está presente en el mismo estado acotado autorizado, aunque la causa sea ahora inválida. Una causa en otra entrada o fuera del límite de respuesta muestra su ID con un mensaje de no cargado; los null heredados no muestran reemplazo registrado. No se usa recuperación adicional ni sustitución por el último hecho válido. Las vistas previas de propuestas identifican la adición prevista (el número de UI empieza en uno), no una causa ya persistida. El acceso de solo lectura, tratamiento de obsolescencia y aceptación explícita solo por ID siguen sin cambios. La verificación en navegador montado de esta proyección sigue siendo una comprobación separada; las pruebas Node solo cubren el mapeo auxiliar y la conexión de componentes.

## Respuestas de búsqueda y evidencia

Envía una pregunta mediante **Search accepted facts** en el espacio de trabajo de la cronología (denominación heredada de UI; los hechos directos efectivos también son elegibles). Las entradas cronológicas, texto original y CRUD no cambian. Las consultas de una sola pregunta se limitan a 300 caracteres. **Project conversation** añade seguimientos POST con historial acotado solo en memoria y citas nuevas; consulta su [solicitud y límites](conversation-search-api-es.md). La UI requiere evidencia estructurada; una respuesta heredada solo de contenido no se trata como respuesta fundamentada.

`GET /api/timelines/{timelineId}/entry-search?text=...` devuelve:

| Campo | Significado |
| --- | --- |
| `content` | Narrativa del modelo, separada de la evidencia recuperada; se muestra como texto plano, no HTML/Markdown ejecutable |
| `facts` | ID de hechos recuperados, afirmaciones, claves/tipos de entidad, citas/tipos/huellas de fuente, evidencia de aclaración, ID/números de entrada fuente, ID anulables de revisión de creación y procedencia de extracción |
| `citations` | Referencias de hecho/fuente/revisión; la UI solo muestra referencias coincidentes con hechos realmente devueltos, separando hechos citados de contexto recuperado adicional |
| `coverage` | `entries`, `entriesWithoutCompletedExtraction`, `pendingReviews`, `acceptedValidFacts`, `truncated` y `warnings` del servidor |

Los hechos directos tienen procedencia de extracción y no tienen ID de revisión de creación; no inventes una cita de revisión para ellos. Los enlaces de fuente abren la ruta de detalle de entrada existente. Las citas de **Clarification** provienen de respuestas de revisión, no del texto original; la evidencia guardada de pregunta/respuesta se muestra por separado. La narrativa generada no prueba que cada frase esté sustentada. Los contadores y advertencias de cobertura siguen visibles, incluidas extracción incompleta, aceptación pendiente, coincidencia acotada no exhaustiva y salida truncada. La ausencia de hechos/coincidencias aceptadas es un estado vacío explícito, nunca una alternativa a la cronología o contenido bruto.

**Cuando no hay hechos elegibles, el agente retorna antes de construir el proveedor de síntesis.** En caso contrario, el bucle de investigación puede realizar llamadas al modelo incluso si una herramienta no encuentra coincidencias. Las búsquedas híbridas admitidas también pueden solicitar embeddings de consulta; no se rellenan vectores almacenados. Estas llamadas pueden generar facturación incluso con el procesamiento en segundo plano deshabilitado. Las pruebas sin conexión de UI/API no implican proveedor de pago, despliegue de base de datos ni ejecución relacional. La regresión en navegador montado y las comprobaciones de despliegue siguen siendo pasos separados.

## Entrega al administrador: pgvector oficial en Windows

Estas son **instrucciones futuras para el operador, no comandos ejecutados durante la preparación**. Obtén primero aprobación explícita para la descarga de C++, shell elevado e instalación. Usa solo las [instrucciones oficiales fijadas a v0.8.7](https://raw.githubusercontent.com/pgvector/pgvector/v0.8.7/README.md) / [repositorio oficial](https://github.com/pgvector/pgvector/tree/v0.8.7). Nunca descargues DLL de terceros.

1. Instala las herramientas de compilación Visual Studio C++ requeridas por las instrucciones oficiales. Abre **x64 Native Tools Command Prompt for VS como administrador**. Confirma la instalación y arquitectura de PostgreSQL.
2. En esa shell **cmd.exe**, usa un directorio de trabajo temporal nuevo y único (no reutilices ni sobrescribas un checkout):

   ```bat
   set "PGROOT=C:\Program Files\PostgreSQL\18"
   mkdir "%TEMP%\pgvector-build-%RANDOM%-%RANDOM%"
   rem cd into the exact newly created directory before continuing
   git clone --branch v0.8.7 https://github.com/pgvector/pgvector.git
   cd pgvector
   nmake /F Makefile.win
   nmake /F Makefile.win install
   ```

3. La instalación copia los archivos de extensión del servidor; **no** habilita la extensión en cada base de datos. Comprueba los archivos instalados y la versión del servidor con el administrador. Más adelante se puede comprobar la disponibilidad en base de datos con `SELECT name, default_version, installed_version FROM pg_available_extensions WHERE name = 'vector';` en una base seleccionada explícitamente.
4. `20261018000100_TimelineFacts` comienza con `CREATE EXTENSION IF NOT EXISTS vector;`. Un administrador de base de datos debe habilitarla en la base objetivo o conceder al rol de migración el privilegio adecuado. Los archivos de extensión deben existir ya en ese servidor. Una extensión habilitada en `postgres` no se habilita automáticamente en la base de aplicación ni en bases de prueba desechables.

## Secuencia segura de migración y arranque

Los hechos efectivos se almacenan en la tabla SQL física `TimelineEntryFacts`; la entidad CLR `TimelineFact` y el DbSet `TimelineFacts` conservan sus nombres. Los nombres de tablas de propuestas y trabajos no cambian. La migración existente `20261018000100_TimelineFacts` define esta tabla. Consérvala sin cambios: la nueva **migración posterior `20261018000200_DirectTimelineFactExtraction` es obligatoria** para procedencia de revisión anulable, procedencia de trabajo de extracción y restricciones/índices de base de datos. También es obligatoria la migración posterior adicional **`20261018000300_FactInvalidationCause`**: añade claves foráneas anulables de causa/asociación con eliminación restringida e índices, conservando filas históricas sin relleno retroactivo. No deben reescribirse migraciones existentes. Se desconoce el estado real de migraciones aplicadas; inspecciónalo solo en un flujo de despliegue autorizado por separado. No se aplicó ninguna migración durante esta implementación solo de código.

1. Haz una copia de seguridad de la base de datos de aplicación prevista mediante el procedimiento PostgreSQL aprobado; verifica por separado la capacidad de restauración. Confirma en privado el servidor/base objetivo. Nunca elimines/restablezcas la base de datos predeterminada de aplicación para corregir una migración fallida. Consulta la [guía de copias de seguridad de PostgreSQL](https://www.postgresql.org/docs/18/backup.html).
2. Revisa el SQL de migraciones posteriores **sin conexión antes de aplicarlo**. El `TimelineFactModelTests` existente genera el delta de hechos con `IMigrator.GenerateScript("20261011085524_TimelineEntrySnapshotsModel", "20261018000100_TimelineFacts")`, sin abrir conexión. Para la revisión completa de despliegue, genera desde la última migración realmente aplicada mediante un contexto Npgsql sin conexión e `IMigrator.GenerateScript`; no arranques la Web API solo para generar SQL. Revisa también el SQL de las migraciones posteriores de extracción directa y causa y sus metadatos congelados: ID de revisión anulables, clave foránea de trabajo de extracción, restricción de origen, unicidad de candidatos, causa entre hechos restringida y asociación de adición de propuesta. El rollback de la migración de causa se niega a descartar enlaces de causa poblados; no es una solución alternativa de restablecimiento. Revisa el modelo objetivo congelado, creación de extensión, claves foráneas, columna de revisión y columna `vector(1536)`. Las comprobaciones de scripts sin conexión no son evidencia de ejecución.
3. Tras la configuración del administrador, ensaya las migraciones y las pruebas opcionales siguientes en bases desechables. Aplica las migraciones revisadas mediante el proceso de despliegue aprobado a la base de aplicación seleccionada explícitamente y respaldada. No se ha ejecutado ninguna migración como parte de esta preparación.
4. Proporciona `ConnectionStrings__ProjectTimeline`, `Authentication__SigningKey` (al menos 32 caracteres) y cualquier `PROJECT_TIMELINE_ADMIN_PASSWORD` necesario para la primera base vacía mediante un gestor de secretos o entorno inyectado privadamente. No incluyas contraseñas en argumentos, historial de shell, logs ni artefactos. No dependas de la alternativa localhost/base predeterminada de la aplicación. Consulta el [tratamiento de secretos de ASP.NET Core](https://learn.microsoft.com/aspnet/core/security/app-secrets).
5. El arranque llama a `MigrateAsync()` y carga datos iniciales por separado. El fallo de inicialización del esquema es **fatal**, incluso con procesamiento en segundo plano deshabilitado. Resuelve el despliegue de extensión/esquema antes de atender solicitudes; no lo eludas con `EnsureCreated`.

Para compilar sin tocar la salida normal bloqueada ni recompilar `wwwroot` modificado, desde la raíz del repositorio (las dependencias deben estar ya restauradas):

```powershell
dotnet build dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore -p:DesignTimeBuild=true -p:BuildProjectReferences=true -p:OutputPath=bin/T1/
```

Solo **después de aprobar el despliegue y preparar el esquema**, inicia la aplicación compilada aislada, evitando los hooks normales de `dotnet run`/compilación frontend y la configuración de lanzamiento:

```powershell
dotnet dotnet/src/ProjectTimeline.UI.WebApi/bin/T1/ProjectTimeline.UI.WebApi.dll --contentRoot dotnet/src/ProjectTimeline.UI.WebApi
```

Esto sirve el `wwwroot` existente, no una UI recién recompilada. No termines procesos de Visual Studio/Web API para desbloquear salidas normales. Una compilación correcta no demuestra el arranque de la aplicación ni la compatibilidad relacional.

### Antes de cualquier regeneración aprobada por separado

Una copia de seguridad y un restablecimiento de datos derivados son **trabajo futuro del operador**, no realizado por este cambio de código. Vuelve a comprobar el alcance real de filas, dependencias, estado de migración y trabajo activo; obtén una copia reciente aprobada con listado/hash del archivo e indica si se ha probado la restauración. Las entradas originales de cronología deben permanecer sin cambios. Conserva propuestas, revisiones aceptadas, respuestas de aclaración, invalidaciones e historial de auditoría. Los enlaces de causa entre hechos y las referencias conservadas de propuestas pueden impedir un restablecimiento solo de hechos/trabajos: **detente en lugar de aplicar cascadas o borrar evidencia conservada**. No es aceptable eludir FK/salvaguardas ni manipular el esquema. Consulta el [control de dependencias del inicializador](facts-initializer-es.md#regeneración-futura-de-datos-derivados-control-de-dependencias) para las salvedades de alcance/orden y revisión concurrente. Las pruebas/compilaciones sin conexión por sí solas no autorizan mutación operativa, regeneración ni facturación.

## Controles de procesamiento y facturación

La extracción remota usa `TimelineFactExtractionAgent` tipado seguido del `TimelineFactSemanticVerifierAgent` independiente sobre el cliente de chat existente del framework. `TimelineFactOpenAIProvider` invoca al verificador para una extracción no vacía sin preguntas. Las preguntas del extractor pausan antes de verificar y una extracción vacía omite la verificación. Ambos esquemas estrictos derivan de clases tipadas y requieren metadatos brutos de finalización/rechazo de OpenAI. Las citas aproximadas de extracción se evalúan frente a la fuente original completa y cada candidato indexado. Cuando no se devuelven preguntas válidas de aclaración, la aprobación requiere que cada evaluación sustente toda la afirmación/cita sin problemas numéricos/de fecha/actor/negación/no sustentados, independientemente de la puntuación. Las preguntas válidas prevalecen y pausan para respuestas humanas. Una puntuación finita de 0..1 es una **evaluación no calibrada del modelo**, sin umbral de aceptación. Los comentarios no aprobados del verificador pueden persistir hallazgos y puntuaciones como orientación, no como evidencia factual.

El verificador selecciona referencias a fragmentos de fuente, no texto de evidencia de reemplazo. El código resuelve referencias de transmisión limitadas a la invocación a fragmentos canónicos y reconstruye la cita desde el intervalo del título principal, contenido o respuesta real, conservando todos los fragmentos de apoyo. Sin respuestas, los fragmentos seleccionados deben compartir campo; con respuestas pueden combinarse fragmentos de fuente y respuesta. Los ID mal formados, duplicados, desconocidos o de otra entrada rechazan el lote, incluidos los proporcionados en evaluaciones rechazadas. La evaluación del modelo no prueba implicación real y las pruebas simuladas de contradicción solo establecen el control de admisión.

Cada llamada de chat usa el SDK OpenAI con límites de tamaño de respuesta, cancelación, límite de 90 segundos y cero reintentos del SDK en la ruta de composición de hechos. La verificación adicional puede aumentar facturación y latencia; los arrendamientos de tres minutos y reintentos de trabajos duraderos no cambian. El `ICustomEmbeddingClient` numérico independiente no cambia. La construcción del proveedor/clave sigue aplazada hasta el trabajo, no al encolar ni en ejecución simulada de consola; ninguna migración, llamada de pago, recuperación ni ejecución de embeddings forma parte de este cambio de código. Consulta [límites de extracción y evidencia sin conexión](facts-initializer-es.md#límites-detallados-de-extracción-y-validación).

| Clave de entorno | Comportamiento real/valor predeterminado |
| --- | --- |
| `TimelineFacts__ProcessingEnabled` | `false`; sin procesamiento de cola en segundo plano ni escaneo automático heredado |
| `OPENAI_API_KEY` | Convención existente de credenciales del proveedor; inyectar privadamente |
| `TimelineFacts__ExtractionModel` | `gpt-5.6-luna` para extracción en segundo plano; [migración de modelo y agotamiento de trabajos antiguos](gpt56-luna-migration-es.md) |
| `TimelineFacts__MaxJobsPerCycle` | 10, limitado a 1–100 |
| `TimelineFacts__PollSeconds` | 15, limitado a 1–300 segundos |

**Las solicitudes de revisión pueden generar llamadas de agente de pago incluso con procesamiento en segundo plano desactivado.** La clave de modelo de extracción anterior configura la extracción en segundo plano, no el agente de revisión. No solicites revisiones ni habilites procesamiento sin consentimiento de facturación. La aceptación de revisión encola embeddings; completar extracción produce en cambio candidatos pendientes. El backfill solo encola trabajo pero puede generar costes posteriores cuando se habilite el procesamiento. Un fallo/recuperación de arrendamiento puede repetir llamadas remotas y volver a facturar aunque la finalización/repetición de base de datos se deduplique. La revisión usa un token de cancelación cooperativo y una operación acotada; un agente personalizado inyectado puede no interrumpir una llamada ya en ejecución.

Las entradas guardadas conservan trabajos de extracción duraderos. La extracción inicial exige que no existan hechos (incluidos inválidos), propuestas ni trabajos competidores y nunca enriquece ni cambia hechos aceptados existentes. Los registros de revisión y hechos aceptados existentes se conservan. El inicializador y la recuperación opcional de Retry vencidos notifican `Saved` para evidencia de candidatos pendientes no vacía, no `Accepted`; consulta el [contrato del operador](facts-initializer-es.md). Los trabajos pueden estar en `Pending`, `Running`, `Retry`, `AwaitingClarification`, `Completed`, `Failed`, `Skipped` o `Superseded`; normalmente la cancelación libera para reintento. Las preguntas válidas del extractor o verificador pausan la generación sin publicar candidatos provisionales. Guardar respuestas reales no llama al modelo; la reanudación explícita crea un sucesor. Un rechazo del verificador sin preguntas almacena comentarios y falla la generación en vez de programar un reintento semántico a ciegas. Los arrendamientos duran tres minutos; los trabajos en ejecución expirados pueden recuperarse. El retraso de reintento crece exponencialmente hasta una hora; tras ocho intentos no cancelados el trabajo pasa al estado terminal `Failed`. El sondeador no selecciona trabajos fallidos terminales. No existe endpoint público para restablecer/reintentar trabajos fallidos: investiga en privado antes de cualquier acción de recuperación revisada por separado. Volver a encolar backfill no restablece un trabajo existente ni sustituye evidencia preparada manualmente.

## API autorizada y backfill reanudable

Todas las rutas requieren autenticación, usuario activo y acceso al proyecto; las operaciones de propuesta/aceptación/backfill requieren acceso de escritura. Los cuerpos están limitados a 64 KiB en rutas de hechos. El middleware comprueba independientemente en memoria los cuerpos de longitud desconocida (se leen como máximo 64 KiB + 1 bytes antes de rechazar), en lugar de depender solo de una función de límite de cuerpo específica del servidor.

| Método y ruta | Contrato |
| --- | --- |
| `GET /api/entries/{entryId}/facts` | Hechos/propuestas/estados de trabajos de la entrada más cobertura; máximo 500 hechos, 50 propuestas más recientes, 100 trabajos. `truncated=true` significa salida incompleta; no hay cursor de lectura en este endpoint. |
| `POST /api/entries/{entryId}/fact-proposals` | Cuerpo inicial `{}`; la aclaración usa `previousProposalId` y `answers` que contiene `questionIndex`/`answer`. El servidor almacena la propuesta de reemplazo; no hay carga de hechos proporcionada por el cliente. Puede facturar. |
| `POST /api/entries/{entryId}/fact-proposals/{proposalId}/accept` | **Sin cuerpo, ni siquiera `{}`.** Acepta solo el ID de propuesta del servidor. `409` significa obsoleta/incompleta: actualiza y regenera. |
| `POST /api/timelines/{timelineId}/fact-backfill` | Solo encola; cuerpo a continuación. No resuelve credenciales del proveedor. |

```json
{"afterEntryNumber":0,"throughEntryNumber":125,"pageSize":50}
```

Elige y persiste un `throughEntryNumber` fijo antes de la primera página; cada página selecciona `afterEntryNumber < EntryNumber <= throughEntryNumber`. El tamaño de página es 1–100 (por defecto 50); los límites deben ser no negativos y estar ordenados. Persiste el `lastEntryNumber` devuelto y úsalo como siguiente `afterEntryNumber`, conservando el mismo límite superior. Detente cuando el cursor alcance el límite superior; los huecos pueden producir una última página vacía cuyo cursor avanza hasta el límite superior. `examined` cuenta entradas examinadas, `enqueued` cuenta trabajos nuevos: cero encolados **no** significa que haya terminado el escaneo. Repite páginas de forma segura; se omiten trabajo de extracción o propuestas existentes. Las entradas más recientes por encima del límite fijo pertenecen a una pasada posterior. No se realiza backfill histórico automático de pago.

Mantén visibles las advertencias de historial incompleto y búsqueda acotada/truncamiento. `AbsentRequiresExplicitBackfill`, extracción pendiente/en reintento/fallida y propuestas no aceptadas nunca deben presentarse como prueba de que no existen hechos/conflictos.

## Pruebas opcionales de PostgreSQL en bases desechables

`TimelineFactPostgresTests.cs` usa un atributo Fact personalizado que **omite antes de cualquier conexión** salvo que `PROJECT_TIMELINE_FACTS_POSTGRES_TESTS=1`. Después requiere `PROJECT_TIMELINE_FACTS_TEST_CONNECTION` con `Database=postgres`, host y nombre de usuario explícitos. Nunca lee credenciales de aplicación, configuración de lanzamiento ni runsettings. Inyecta privadamente la conexión dedicada de pruebas; nunca pongas su contraseña en un comando de prueba ni la imprimas.

Requisitos: servidor PostgreSQL de desarrollo/pruebas aprobado, archivos pgvector oficiales y rol de prueba dedicado capaz de conectar a `postgres`, crear bases de datos e instalar la extensión en sus propias bases (o privilegios equivalentes acordados por el administrador). Prefiere un servidor aislado. Se permite un servidor local de desarrollo que también aloje la aplicación con autorización explícita del operador para ese destino y el ciclo de creación/migración/prueba/eliminación de bases desechables. Nunca uses un servidor de producción. Las pruebas en host compartido pueden consumir recursos usados por la aplicación de desarrollo; nombres de bases separados no aíslan recursos ni privilegios del servidor. La conexión dedicada de mantenimiento debe dirigirse a `postgres`, nunca a la base de aplicación. Cada caso crea una base aleatoria `timeline_facts_test_<32 hex>` desde `template0`, aplica migraciones y elimina **solo la base exacta que creó correctamente**. El pooling está deshabilitado; no se fuerza la eliminación ni se terminan sesiones. Una interrupción del proceso o fallo de limpieza puede dejar una base propia para inspección privada del operador; nunca se seleccionan bases de aplicación para migración/eliminación. Las excepciones del proveedor se sanitizan.

Los casos opcionales cubren aplicación real de migraciones/compatibilidad del modelo congelado actual, escritura/lectura vectorial EF con proveedor de embeddings simulado, rollback serializable tras escrituras SQL, aceptación concurrente más repetición idempotente/sin efectos duplicados, repetición de finalización de extracción con proveedor simulado y recuperación híbrida coseno con vectores válidos/cero/ausentes/incompatibles, cobertura veraz y estado persistido sin cambios. No cubren semántica real de OpenAI, carreras de expiración de arrendamientos ni middleware/binding HTTP reales. Las pruebas T5 independientes de TestServer ejercitan middleware/binding HTTP con autenticación simulada y almacenamiento InMemory, no PostgreSQL.

La regresión predeterminada de hechos sin conexión excluye explícitamente PostgreSQL y pruebas LiveModel de pago, independientemente de indicadores externos de activación. Usa recursos en caché y salida aislada como se describe en [verificación del inicializador](facts-initializer-es.md):

```powershell
dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --artifacts-path dotnet/src/ProjectTimeline.FactsInitializer/artifacts -p:DesignTimeBuild=true -p:BuildProjectReferences=true -p:CustomAfterMicrosoftCommonProps=C:/Data/formacion/aishippinglabs-project-xabiarrieta/dotnet/src/ProjectTimeline.FactsInitializer/IsolatedBuild.props --filter 'FullyQualifiedName~TimelineFact&FullyQualifiedName!~TimelineFactPostgresTests&Category!=LiveModel'
```

Una futura ejecución relacional aprobada usa las mismas pruebas compiladas filtradas a `FullyQualifiedName~TimelineFactPostgresTests`, con ambos valores dedicados de entorno inyectados. **No habilites ni ejecutes esa ruta durante la configuración diferida.**

## Límite de evidencia

### Verificación actual acotada

| Comprobación | Resultado observado y limitación |
| --- | --- |
| Regresión sin conexión tras correcciones de advertencias híbridas | 5,632 aprobadas, 47 omitidas; sin evidencia de proveedor en vivo |
| Comprobaciones independientes de candidatos híbridos | 67 aprobadas: 66 casos aplicables sin conexión y una fixture de dimensión no productiva; ambos defectos reproducidos de advertencia resueltos |
| Persistencia/rollback PostgreSQL desechable | 24 casos relacionales más 16 casos de clasificador sin conexión aprobados en la suite existente |
| Ejecución híbrida PostgreSQL | Un caso relacional adicional aprobado: recuperación coseno, cobertura de vectores cero/ausentes/incompatibles, conservación léxica e igualdad de estado persistido; embeddings de consulta simulados |
| Base de datos de aplicación | No migrada, restablecida ni regenerada por estas pruebas; no se afirma un inventario global de bases sobrantes |
| Instalación/arranque aislados | Cachés npm/NuGet vacías; 65 paquetes npm, cinco proyectos restaurados, Vite 45 módulos, compilación Release limpia; 196 hashes de entradas públicas sin cambios. Un servidor loopback propio sirvió HTML/JS/CSS exactos, rechazó acceso anónimo al perfil, aceptó inicio de sesión inicial y devolvió el perfil correspondiente; limpieza exacta de base temporal verificada. Evidencia interpretada independientemente, no una segunda ejecución. |
| Pruebas pendientes | Diferencial de línea base, aprovisionamiento de SDK/PostgreSQL en máquina nueva, despliegue en base existente, calidad del modelo en vivo y comportamiento completo de DI dependiente del proveedor siguen sin verificarse |

Límites de evidencia y commits: [registro técnico original](../../odd/tasks/global-agentic-search.md). Que pasen pruebas desechables no establece el esquema actual de aplicación ni autoriza repetir operaciones históricas de migración/restablecimiento.

### Hitos históricos

Los siguientes registros describen hitos anteriores, no el estado relacional actual. Sus observaciones originales pendientes/omitidas se conservan para trazabilidad.

| Comprobación | Estado |
| --- | --- |
| Regresión .NET sin conexión T1–T3 | El responsable registró 124 pruebas aprobadas antes de T4; no es prueba relacional |
| Auxiliares de UI y flujo en navegador simulado montado | El responsable registró 25 aprobadas en Node y flujos simulados de aceptación/obsolescencia; no es prueba HTTP del backend |
| Metadatos de modelo/SQL de migración sin conexión | Comprobados sin conexiones; no demuestran ejecución de migración |
| Compilación aislada T4 y ejecución predeterminada sin conexión | Compilación: 0 advertencias/errores; 130 aprobadas, 4 casos relacionales omitidos, 0 fallos. Ningún caso relacional ejecutado |
| Archivos de extensión Windows | **Instalados y verificados independientemente:** v0.8.7 oficial, PostgreSQL 18.6 x64, 47/47 hashes y tamaños de archivo coincidentes |
| Extensión por base / ejecución de migración | **Pendiente:** no se ejecutó activación de base ni migración de aplicación |
| Ida y vuelta vectorial real / casos PostgreSQL de rollback/concurrencia/repetición | **Pendientes; casos opcionales no ejecutados** |
| Canalización de endpoint de revisión de hechos T5 y regresión | 28 casos HTTP TestServer aprobados; verificados independientemente en T5: 490 aprobados, 0 fallidos, 4 PostgreSQL omitidos; clase de modelo en vivo de pago excluida; compilación aislada: 0 advertencias/errores |
| Búsqueda de información de hechos S3 | Verificado independientemente: 550 .NET aprobados, 0 fallidos, 4 PostgreSQL omitidos; 35 Node aprobados; compilación limpia y Vite aislado; flujo Chrome montado con 37 solicitudes API simuladas y cero errores de ejecución. Sin prueba de BD/proveedor en vivo. |
| Contratos T5 verificados | 401/403 con autenticación simulada antes de construir el agente; binding JSON/cuerpos inválidos; límites de 64 KiB de longitud conocida/desconocida; aceptación solo por ID, idempotencia, conservación de fuente, respuestas obsoletas/ausentes/de otra entrada, DTO/trazas 502 seguros; backfill acotado solo de encolado |
| Program de producción / JWT real / servidor de red | **Sin verificar**; las pruebas usan una WebApplication vacía solo de prueba, autenticación de cabecera simulada, agentes deterministas y almacenes InMemory desechables; sin arranque de producción ni migraciones |
| Transacciones PostgreSQL / semántica real del proveedor | **Sin verificar**; la aceptación InMemory no prueba atomicidad/concurrencia relacional; las comprobaciones PostgreSQL en vivo y de pago siguen sin ejecutarse |

Verificación HTTP: [host TestServer](../tests/ProjectTimeline.Tests/TimelineFactHttpHost.cs) y [pruebas de contrato HTTP](../tests/ProjectTimeline.Tests/TimelineFactHttpTests.cs). Las pruebas de longitud desconocida usan contenido sin longitud calculable y una cabecera de solicitud chunked; TestServer ejercita la canalización de aplicación HTTP, no el enmarcado chunk de red. Las comprobaciones de arranque/JWT de producción y despliegue permanecen separadas.

Autoridad de implementación: [configuración de alojamiento](../src/ProjectTimeline.UI.WebApi/TimelineFactHosting.cs), [rutas](../src/ProjectTimeline.UI.WebApi/TimelineFactEndpoints.cs), [procesamiento](../src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs), [migración](../src/ProjectTimeline.Database/Migrations/20261018000100_TimelineFacts.cs), [pruebas opcionales](../tests/ProjectTimeline.Tests/TimelineFactPostgresTests.cs).
