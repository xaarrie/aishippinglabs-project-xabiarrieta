# Diccionario de datos

[English](database.md) · [Contexto EF](../dotnet/src/ProjectTimeline.DataAccessLogic/ProjectTimelineDbContext.cs) · [entidades](../dotnet/src/ProjectTimeline.DataAccessLogic/Entities.cs) · [entidades de hechos](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFacts.cs) · [mapeos de hechos](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFactModel.cs) · [migraciones](../dotnet/src/ProjectTimeline.Database/Migrations/)

Este es el modelo PostgreSQL del código, no una inspección de una base de datos en ejecución. Una instalación puede diferir si no ha aplicado las migraciones. Los hechos son afirmaciones fundamentadas en entradas, no copias de los documentos originales. Los adjuntos se representan con metadatos y una ruta relativa, no con su contenido.

Notación: `uuid`, `bool`, `int`, `bigint`, `timestamptz`, `text`, `varchar(n)` y `vector(1536)` son tipos PostgreSQL. `?` indica que admite nulos; los demás campos son NOT NULL. Las claves foráneas (FK) apuntan a la clave primaria salvo indicación contraria. Todas las tablas salvo `TimelineFactRelations`, `TimelineFactClarificationRevisions` y `TimelineFactClarificationAttempts` incluyen `Id uuid` (clave primaria, generada en la entidad), `CreatedAtUtc timestamptz` (creación) y `UpdatedAtUtc timestamptz` (última modificación); EF asigna las fechas al guardar. Por convención EF modela un índice para cada FK salvo que la cubra el comienzo de un índice compuesto. Las migraciones inicial y del catálogo de roles escritas a mano no crean todos esos índices de convención: los esquemas migrados no tienen índices creados por separado para `Users.IDUserRole`, `Projects.OwnerId`, `ProjectParticipants.UserId`, `TimelineEntries.AuthorId`, `TimelineArtifacts.EntryId`, `MergeRequests.TimelineId`, `MergeRequests.AuthorId` ni `PasswordRecoveryStates.UserId`. Siguen siendo FK; PostgreSQL no indexa automáticamente las columnas que referencian. Véanse la [migración inicial](../dotnet/src/ProjectTimeline.Database/Migrations/202610010001_InitialCreate.cs) y la [de roles](../dotnet/src/ProjectTimeline.Database/Migrations/202610020001_NormalizeUserRoleCatalog.cs). Los índices únicos y checks descritos son restricciones de base de datos; las reglas de aplicación se identifican por separado. Un límite de longitud no exige texto no vacío. Salvo los checks de hechos y aclaraciones de entrada descritos abajo, estos mapeos no definen otros checks explícitos de tabla. Las propiedades de navegación no son columnas.

Para seguir una información por el esquema, empezá por un proyecto y su línea temporal; después buscá la entrada y los hechos derivados. Una clave foránea enlaza registros; la cita y la huella ayudan a conservar la evidencia y la versión asociadas a un hecho. La lista describe el almacenamiento, no garantiza que cada hecho sea verdadero.

## Campos comunes de auditoría

Todas las tablas salvo `TimelineFactRelations`, `TimelineFactClarificationRevisions` y `TimelineFactClarificationAttempts` tienen estos campos persistidos:

- `Id uuid` — clave primaria generada por la entidad; otros registros la usan para identificar y enlazar esta fila.
- `CreatedAtUtc timestamptz` — EF asigna la fecha de creación al guardar; por ejemplo, los listados de revisiones de integración la usan para ordenar.
- `UpdatedAtUtc timestamptz` — EF asigna la fecha del último cambio al guardar, para saber cuándo se actualizó el registro.

## Cuentas y proyectos

### UserRoles

El catálogo global proporciona roles de cuenta, distintos de los roles de proyecto. La gestión de cuentas asigna un rol y la autorización lo consulta; por ejemplo, una cuenta con `Admin` tiene acceso de administrador. El catálogo no representa una participación en un proyecto.

- `RoleName varchar(40)` — identifica el rol global utilizado por la autorización; la base de datos exige que sea único.

### Users

Una cuenta identifica a un actor en proyectos, entradas y revisiones. Los servicios de cuentas y recuperación la escriben; la autenticación y la autorización de proyectos la consultan. Por ejemplo, se consideran por separado el rol global y la participación en un proyecto de un usuario activo.

- `Email varchar(320)` — dirección de acceso, única en la base de datos.
- `DisplayName varchar(160)` — nombre visible de la cuenta.
- `PasswordHash varchar(512)` — hash de contraseña utilizado para autenticar, no la contraseña.
- `IsActive bool` — indica si la cuenta está activa para acceder a la aplicación.
- `IDUserRole uuid` — FK a UserRoles; selecciona el rol global. La base de datos restringe el borrado de un rol referenciado.
### Projects

Los proyectos agrupan participantes y líneas temporales. La creación escribe el proyecto, la participación del propietario, los roles predeterminados y la línea `MAIN`; la autorización y la resolución de línea los consultan. Por ejemplo, un proyecto puede dirigir a sus usuarios a su línea principal.

- `Code varchar(32)` — identificador único del proyecto, convertido a mayúsculas por el servicio de creación.
- `Name varchar(160)` — nombre del proyecto presentado a los usuarios.
- `Description varchar(2000)?` — descripción opcional del proyecto.
- `OwnerId uuid` — FK a Users, identifica al propietario para gestionar el acceso; su borrado está restringido.
- `PrimaryTimelineId uuid?` — FK a Timelines, selecciona la línea predeterminada; se pone a null al borrarla. La FK no exige por sí sola que pertenezca al proyecto; lo comprueba la aplicación.

### ProjectParticipants

Cada fila conecta a un usuario con un proyecto y proporciona un rol de proyecto a la autorización. La creación del proyecto añade la participación del propietario; la gestión de participantes modifica las participaciones y los controles de acceso las consultan. Por ejemplo, un `Contributor` puede escribir en el proyecto.

- `ProjectId uuid` — FK a Projects, ámbito de la participación; borrado en cascada.
- `UserId uuid` — FK a Users, identifica al participante; borrado en cascada.
- `ProjectRoleName varchar(40)` — nombre de rol utilizado por la autorización del proyecto; es texto, no FK a ProjectRoles.
- `IsInvited bool` — registra el indicador de invitación de la participación.

La base de datos exige que `(ProjectId, UserId)` sea único.

### ProjectRoles

Este catálogo por proyecto registra nombres de roles. La creación del proyecto añade `Creator`, `Reviewer` y `Contributor`; es independiente del catálogo global de cuentas y del texto guardado en cada participación. Por ejemplo, `Creator` se crea para un proyecto nuevo.

- `ProjectId uuid` — FK a Projects, ámbito del catálogo; borrado en cascada.
- `Name varchar(40)` — nombre del rol en ese proyecto; la base de datos exige que `(ProjectId, Name)` sea único.

### PasswordRecoveryStates

Los servicios de recuperación registran y comprueban tokens sin guardar el token en sí. Por ejemplo, un restablecimiento comprueba que el token correspondiente no haya caducado ni se haya utilizado y después lo marca como usado.

- `UserId uuid` — FK a Users, cuenta que se recupera; borrado en cascada.
- `TokenHash varchar(128)` — hash único guardado para buscar el token, no el token en sí.
- `ExpiresAtUtc timestamptz` — plazo comprobado por el servicio de restablecimiento.
- `IsUsed bool` — evita la reutilización mediante el servicio de restablecimiento.

## Líneas temporales y fuentes

Estas seis tablas también tienen los [campos comunes de auditoría](#campos-comunes-de-auditoría). Los ejemplos son ilustrativos, no registros de una base de datos real. Véanse los flujos en [servicios de líneas temporales](../dotnet/src/ProjectTimeline.BusinessLogic/Services.cs), [almacenamiento de documentos](../dotnet/src/ProjectTimeline.BusinessLogic/EntryDocumentService.cs) y [revisión de integración](../dotnet/src/ProjectTimeline.BusinessLogic/MergeReviewService.cs).

### Timelines

Una línea temporal agrupa las entradas ordenadas, capturas y revisiones de integración de un proyecto. La creación del proyecto y la resolución de línea principal pueden crearla; los flujos de entradas, capturas, almacenamiento y hechos la consultan para delimitar su trabajo. Por ejemplo, la línea `MAIN` de un proyecto nuevo contiene sus entradas.

- `ProjectId uuid` — FK a Projects: identifica el proyecto cuyas reglas de acceso y ámbito de datos se aplican. El borrado del proyecto se propaga en cascada.
- `Code varchar(32)` — identifica la línea dentro del proyecto y ayuda a construir rutas de almacenamiento de adjuntos. La base de datos exige que `(ProjectId, Code)` sea único.
- `Name varchar(160)` — nombre visible devuelto entre las candidatas a línea principal.
- `FactRevision bigint` — token de concurrencia EF que detecta operaciones simultáneas sobre hechos o fuentes de la línea; no es un check SQL.

### TimelineEntries

Una entrada es el texto fuente escrito por un autor en una línea temporal y aporta evidencia para los hechos derivados. TimelineService la escribe y encola la extracción; los flujos de capturas y hechos la consultan. Por ejemplo, un autor registra una decisión del proyecto en la entrada 1, que después puede respaldar un hecho citado.

- `TimelineId uuid` — FK a Timelines: sitúa la fuente en una línea; su borrado se propaga en cascada.
- `EntryNumber int` — ordena e identifica la entrada dentro de la línea; el servicio asigna el siguiente número. La base de datos exige que `(TimelineId, EntryNumber)` sea único.
- `Title varchar(200)` — título de la fuente, incluido en resúmenes de capturas y disponible como evidencia.
- `Content varchar(20000)` — cuerpo de la fuente, utilizado para extracción, evidencia y resúmenes de capturas.
- `Status varchar(30)` — estado del flujo; la entidad comienza en `Draft`.
- `AuthorId uuid` — FK a Users: registra al autor; se restringe el borrado de un usuario referenciado.

El servicio exige un autor activo y título y contenido recortados no vacíos; son validaciones de aplicación. Título, contenido y estado son tokens de concurrencia EF. Una migración crea el índice GIN `IX_TimelineEntries_Content_Fts` sobre `to_tsvector('simple', Content)` ([migración](../dotnet/src/ProjectTimeline.Database/Migrations/20261011085524_TimelineEntrySnapshotsModel.cs)).

### TimelineArtifacts

Una fila de adjunto asocia metadatos de un archivo a una entrada; los bytes están en el almacenamiento configurado, no en esta tabla. La carga de documentos escribe la fila y el archivo original, y el tratamiento de reintentos consulta los metadatos y comprueba los bytes guardados. Por ejemplo, un PDF adjunto a una entrada tiene un nombre visible y otro generado para almacenamiento.

- `EntryId uuid` — FK a TimelineEntries: asocia el archivo con su entrada; al borrar la entrada se borran los metadatos en cascada.
- `FileName varchar(255)` — nombre original utilizado en los metadatos y para comparar reintentos.
- `RelativePath varchar(1024)` — nombre o ruta de almacenamiento utilizado con los identificadores de proyecto, línea y entrada para localizar el archivo.
- `ContentType text` — tipo multimedia registrado y comparado en los reintentos de documentos.
- `Length bigint` — tamaño del archivo en bytes, también comparado en los reintentos.

El [servicio de almacenamiento](../dotnet/src/ProjectTimeline.BusinessLogic/ArtifactStorage.cs) valida las rutas y la política de carga en la aplicación; un límite de longitud de la base de datos no comprueba el contenido del archivo.

### TimelineSnapshots

Una captura registra un resumen y un número para entradas seleccionadas de una línea. TimelineService escribe la captura y sus enlaces conjuntamente. Por ejemplo, una captura de las entradas 1 y 2 puede guardar un resumen proporcionado o uno construido a partir de ellas. Los enlaces apuntan a entradas; no son copias independientes de su texto.

- `TimelineId uuid` — FK a Timelines: identifica la línea capturada; su borrado se propaga en cascada.
- `SnapshotNumber int` — número dentro de la línea asignado por el servicio; la base de datos exige que `(TimelineId, SnapshotNumber)` sea único.
- `CapturedAtUtc timestamptz` — fecha UTC de captura asignada por el servicio.
- `SummaryContent varchar(20000)` — resumen guardado de la captura, proporcionado por quien la solicita o construido a partir de las entradas.

El servicio exige al menos una entrada distinta de la misma línea y comprueba la longitud del resumen; son validaciones de aplicación.

### TimelineSnapshotEntries

Cada fila enlaza una captura con una entrada incluida. TimelineService crea los enlaces al capturar y los consulta antes de borrar una entrada. Por ejemplo, una captura de las entradas 1 y 2 tiene un enlace por cada una; la entrada permanece almacenada por separado.

- `SnapshotId uuid` — FK a TimelineSnapshots: identifica la captura; al borrarla se borran sus enlaces en cascada.
- `EntryId uuid` — FK a TimelineEntries: identifica la entrada incluida; se restringe el borrado de una entrada enlazada.

La base de datos exige que `(SnapshotId, EntryId)` sea único. El servicio comprueba que las entradas seleccionadas pertenezcan a la línea de la captura; las dos FK no imponen por sí solas esa regla entre tablas.

### MergeRequests

Una solicitud de integración guarda una petición de revisión de una línea temporal con su autor. MergeReviewService crea y lista solicitudes y actualiza su estado tras comprobar el acceso al proyecto; esta tabla registra el flujo de revisión, no demuestra que se haya realizado una integración. Por ejemplo, un escritor envía un resumen y después cambia su estado a `Approved`.

- `TimelineId uuid` — FK a Timelines: delimita la solicitud y su autorización de proyecto; el borrado de la línea se propaga en cascada.
- `AuthorId uuid` — FK a Users: identifica al autor de la solicitud; se restringe el borrado de un usuario referenciado.
- `Summary varchar(4000)` — descripción enviada a revisión; el servicio exige texto recortado no vacío.
- `Status varchar(30)` — estado de revisión, inicialmente `Open` en la entidad. El servicio acepta `Open`, `Approved`, `Rejected` o `Closed` sin distinguir mayúsculas; la base de datos no impone esa lista.

## Hechos, propuestas y trabajos

### TimelineFactProposals

Una propuesta registra una revisión pendiente de una entrada o un registro de extracción `Generated`. El servicio de revisión escribe propuestas con sus adiciones e invalidaciones; la extracción escribe evidencia generada. La aceptación y la conciliación consultan la fuente y la revisión guardadas antes de aplicar cambios. Por ejemplo, un registro generado puede contener un hecho en borrador: `Generated` es el estado de la propuesta, no una prueba de que el hecho esté aceptado o sea efectivo. También se aplican los [campos comunes de auditoría](#campos-comunes-de-auditoría).

- `EntryId uuid` — FK a TimelineEntries, la fuente revisada.
- `ExpectedRevision bigint` — revisión de la línea para la que se preparó la propuesta, utilizada para detectar revisiones desactualizadas.
- `SourceFingerprint varchar(64)` — hash de la identidad y el texto de la fuente que vincula la propuesta con la versión de la entrada.
- `QuestionsJson varchar(20000)` — preguntas de revisión y respuestas registradas, serializadas y conservadas con la propuesta.
- `ClarificationEvidence varchar(20000)` — evidencia de aclaración serializada que se incorpora a la procedencia de los hechos.
- `Status varchar(30)` — estado de la propuesta, inicialmente `Pending`; `Generated` registra una extracción. Es un token de concurrencia EF.
- `AcceptedById uuid?` — FK a Users, identifica al actor que acepta cuando se registra.
- `AcceptedAtUtc timestamptz?` — fecha de aceptación cuando se registra.

Las FK restringen el borrado. Las reglas para nuevas propuestas y su aceptación son validaciones de aplicación, no checks SQL.

### TimelineFactAdditions

Una adición guarda una afirmación propuesta o generada y su soporte literal dentro de una propuesta. La revisión y la extracción crean adiciones; la aceptación o conciliación las consulta como procedencia de los hechos. Por ejemplo, un pasaje sobre una entrega puede respaldar una adición que describe su fecha. Una adición por sí sola no es un hecho efectivo. Se aplican los campos comunes de auditoría.

- `ProposalId uuid` — FK a TimelineFactProposals, vincula la afirmación con su revisión o generación; el borrado está restringido.
- `Claim varchar(4000)` — afirmación propuesta para un hecho.
- `EntityKey varchar(300)` — identidad del sujeto utilizada para asociar y buscar afirmaciones.
- `EntityType varchar(100)` — clasificación del sujeto utilizada con la afirmación.
- `SourceQuote varchar(20000)` — pasaje literal que respalda la afirmación.
- `SourceKind varchar(30)` — indica si el pasaje procede de la entrada o de evidencia de aclaración.

Las validaciones de aplicación exigen afirmación, clave/tipo de entidad y cita no vacíos y comprueban la evidencia literal; un límite de longitud de la base de datos no demuestra verdad ni texto no vacío.

### TimelineFactInvalidations

Una fila de invalidación propone invalidar un hecho anterior como parte de una revisión. La revisión la escribe; la aceptación consulta el objetivo, el motivo y el reemplazo propuesto junto con las adiciones. Por ejemplo, se puede proponer una fecha de entrega posterior como reemplazo de otra anterior. El hecho antiguo y su entrada original permanecen como procedencia, en vez de sobrescribirse con el reemplazo. Se aplican los campos comunes de auditoría.

- `ProposalId uuid` — FK a TimelineFactProposals, la revisión que solicita la invalidación.
- `FactId uuid` — FK a TimelineEntryFacts, el hecho existente al que apunta la propuesta.
- `InvalidatingAdditionId uuid?` — FK a TimelineFactAdditions, la adición de reemplazo que causa directamente la invalidación cuando se registra.
- `Reason varchar(4000)` — explicación de por qué debe invalidarse el hecho.

Las FK restringen el borrado y la base de datos exige que `(ProposalId, FactId)` sea único. La aplicación valida el motivo y el ámbito del objetivo; las FK por sí solas no lo garantizan.

### TimelineEntryFacts

Una fila `TimelineFact` guarda una afirmación, evidencia, estado y procedencia. La extracción puede guardar un hecho físico `Draft` vinculado a una propuesta `Generated`; la conciliación puede cambiarlo a `Accepted` o `Conflict`. Un hecho válido y aceptado solo es efectivo si además cumple las condiciones de procedencia de extracción, revisión aceptada o generación conciliada. Los flujos de cronología, búsqueda, revisión y vectorización utilizan la consulta de hechos efectivos; un borrador no es efectivo. Por ejemplo, tras invalidar un hecho anterior con una corrección aceptada posterior, se conservan la fila anterior y su entrada fuente como procedencia. Se aplican los campos comunes de auditoría.

- `EntryId uuid` — FK a TimelineEntries, conserva la entrada que aportó el hecho.
- `CreationReviewId uuid?` — FK a TimelineFactProposals, revisión o registro generado de origen.
- `AdditionId uuid?` — FK a TimelineFactAdditions, adición de origen cuando se usa procedencia de propuesta.
- `ExtractionJobId uuid?` — FK a TimelineFactJobs, trabajo de origen en la vía de extracción directa.
- `CandidateKey varchar(64)?` — hash de la afirmación, entidad y procedencia literal que identifica un candidato de extracción directa.
- `Claim varchar(4000)` — afirmación disponible para revisión y búsqueda de hechos.
- `EntityKey varchar(300)` — identidad del sujeto de la afirmación.
- `EntityType varchar(100)` — clasificación de ese sujeto.
- `SourceQuote varchar(20000)` — pasaje literal que respalda la afirmación.
- `SourceKind varchar(30)` — indica si el pasaje procede de la entrada o de una aclaración.
- `SourceFingerprint varchar(64)` — huella de la entrada fuente usada para comprobar que la evidencia no ha cambiado.
- `ClarificationEvidence varchar(20000)` — evidencia de aclaración procedente de la propuesta original.
- `Status varchar(30)` — estado del hecho: `Draft`, `Accepted`, `Conflict` o `Invalidated`; EF lo usa como token de concurrencia.
- `Version uuid` — token de concurrencia EF de la versión actual del hecho.
- `ConflictReason varchar(4000)?` — explicación de un conflicto sin resolver, cuando existe.
- `Valid bool` — registra si el hecho no ha sido invalidado; las consultas efectivas exigen además aceptación y procedencia.
- `InvalidatedAtUtc timestamptz?` — fecha de invalidación del hecho anterior, cuando se registra.
- `InvalidationReviewId uuid?` — FK a TimelineFactProposals, revisión responsable de la invalidación cuando corresponde.
- `InvalidationClarificationRevisionId uuid?` — FK a TimelineFactClarificationRevisions, revisión de aclaración responsable cuando corresponde.
- `InvalidatedByFactId uuid?` — FK a la misma tabla que apunta al hecho causante directo cuando se registra; no sigue correcciones posteriores. Las invalidaciones históricas pueden carecer de esta causa.
- `Embedding vector(1536)?` — representación vectorial opcional en PostgreSQL utilizada en la búsqueda semántica.
- `EmbeddingModel varchar(100)` — modelo asociado al vector.
- `EmbeddedAtUtc timestamptz?` — fecha de generación del vector, cuando existe.

Todas las FK restringen el borrado. La base de datos tiene índices únicos en `AdditionId` y `(ExtractionJobId, CandidateKey)`; `(EntryId, Valid)` facilita la consulta y un índice GIN PostgreSQL de texto simple cubre afirmación, clave y tipo de entidad. Estado y versión son tokens de concurrencia EF.

Los checks de base de datos exigen los estados indicados y `Invalidated` exactamente cuando `Valid` es falso. El origen debe ser revisión más adición sin trabajo/candidato, o trabajo más candidato sin revisión/adición, con `SourceKind = 'Entry'` y evidencia de aclaración vacía. Si existe `InvalidatedByFactId`, debe ser distinto de Id, el hecho debe ser inválido y tener fecha de invalidación, y exactamente una revisión o revisión de aclaración identifica la invalidación. Las condiciones de procedencia de hechos efectivos y la protección de evidencia aceptada son reglas adicionales de aplicación, no esos checks SQL.

### TimelineFactRelations

Una relación es un enlace dirigido entre hechos que conserva el contexto de hechos relacionados durante conciliación y aclaración. Por ejemplo, un conflicto puede referirse a un hecho anterior relacionado; el enlace no es por sí mismo una invalidación. A diferencia de las cuatro tablas anteriores, esta tabla no tiene campos comunes de auditoría.

- `FactId uuid` — FK a TimelineEntryFacts, hecho propietario de la relación dirigida.
- `RelatedFactId uuid` — FK a TimelineEntryFacts, hecho relacionado.

Los dos campos forman la clave primaria compuesta; ambas FK restringen el borrado y `RelatedFactId` tiene un índice.

### TimelineFactJobs

Los trabajos registran de forma duradera la extracción o vectorización de una entrada. Los servicios de creación de entradas y procesamiento los encolan; el trabajador obtiene una concesión y los actualiza, mientras los flujos de hechos y aclaraciones consultan su evidencia. Por ejemplo, una extracción puede detenerse para pedir respuestas y una generación posterior puede vincularlas como entrada. Una extracción completada no convierte por sí sola sus hechos en borrador en efectivos. Se aplican los [campos comunes de auditoría](#campos-comunes-de-auditoría).

- `EntryId uuid` — FK a TimelineEntries, entrada fuente del trabajo.
- `FactId uuid?` — FK a TimelineEntryFacts, hecho destinatario de una vectorización cuando existe.
- `WorkKey varchar(300)` — identidad única del trabajo, utilizada para evitar duplicados.
- `Kind varchar(30)` — distingue el procesamiento de extracción del de vectorización.
- `SourceFingerprint varchar(64)` — identifica la fuente esperada para rechazar trabajo desactualizado.
- `State varchar(30)` — sigue el progreso, incluida la pausa a la espera de aclaraciones.
- `Model varchar(100)` — identificador del modelo asociado; la extracción puede comenzar sin asignar.
- `Attempts int` — número de intentos, incrementado al adquirir una concesión.
- `NextAttemptAtUtc timestamptz?` — primer momento programado para reintentar, cuando corresponde.
- `LeaseOwner varchar(200)?` — identidad del trabajador con la concesión actual.
- `LeaseExpiresAtUtc timestamptz?` — vencimiento de la concesión, que permite recuperar trabajo caducado.
- `LastErrorCode varchar(100)?` — último código de error de procesamiento registrado.
- `Version uuid` — token de concurrencia EF que detecta cambios simultáneos del trabajo.
- `ExtractionRevision bigint?` — revisión de la línea para la que se ejecutó o completó la extracción.
- `ExtractionResultHash varchar(64)?` — hash del conjunto de candidatos completado, conservado como evidencia.
- `ExtractionInputJson text?` — fuente y entrada serializadas y congeladas para extracción y verificación coherentes.
- `EffectiveInputFingerprint varchar(64)?` — huella que vincula la fuente con las respuestas reales aplicables.
- `ExtractionSupportJson text?` — soporte serializado de fragmentos fuente conservado como evidencia.
- `ExtractionFeedbackJson text?` — comentarios serializados para una extracción no aprobada.

La base de datos exige `WorkKey` único, restringe el borrado de las FK e indexa `(State, NextAttemptAtUtc, LeaseExpiresAtUtc)` para la planificación. Las comprobaciones de concesión, evidencia y autorización son reglas de aplicación. Véase [procesamiento](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs).

## Aclaraciones y auditoría

Fuentes: [entidad y evidencia de aclaración](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineEntryClarifications.cs), [mapeo y validación](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineEntryClarificationModel.cs), [auditoría de aclaraciones](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFactClarificationAudit.cs).

### TimelineEntryClarifications

Estas filas conservan preguntas de extracción y respuestas reales de usuarios, distintas de la evidencia de aclaración de una revisión. Una extracción con concesión prepara preguntas; un escritor autorizado del proyecto responde y una extracción posterior puede leer las respuestas. Por ejemplo, una pregunta sobre una fecha ambigua permanece sin respuesta hasta que se registran una respuesta real, su actor y la fecha. Se aplican los campos comunes de auditoría.

- `EntryId uuid` — FK a TimelineEntries, entrada a la que se refiere la pregunta.
- `GenerationId uuid` — FK a TimelineFactJobs, generación de extracción que la formuló.
- `SourceFingerprint varchar(64)` — identidad de la fuente capturada con la pregunta, contrastada con la entrada.
- `QuestionKey varchar(100)` — identifica la pregunta dentro de su generación.
- `Question varchar(2000)` — pregunta mostrada a un escritor del proyecto.
- `Origin varchar(30)` — flujo que produjo la pregunta; las preguntas preparadas actualmente usan `Extraction`.
- `Answer varchar(4000)?` — respuesta real, null mientras no se conteste.
- `AnsweredById uuid?` — FK a Users, actor que responde cuando hay respuesta.
- `AnsweredAtUtc timestamptz?` — fecha UTC de la respuesta real.
- `Version uuid` — token de concurrencia EF para actualizaciones simultáneas.

Las FK restringen el borrado y `(GenerationId, QuestionKey)` es único. Un check de base de datos exige respuesta, actor y fecha todos nulos o todos presentes. La aplicación exige una extracción vigente con concesión para preguntas, un escritor activo autorizado para respuestas, respuestas añadidas una sola vez y evidencia acotada y no vacía; el check SQL no implica esas reglas.

### TimelineFactClarificationRevisions

Una revisión es un registro de solo añadido de una aclaración sustancial de un hecho, vinculado a su generación y adición originales. El flujo de aclaración la escribe cuando cambia el resultado; las comprobaciones de procedencia la consultan para verificar el hecho actual. Por ejemplo, un conflicto puede revisarse a una afirmación aceptada con una cita respaldada. No sustituye la evidencia de extracción original. Esta tabla no tiene las fechas comunes de auditoría.

- `Id uuid` — clave primaria que identifica la revisión de auditoría.
- `FactId uuid` — FK a TimelineEntryFacts, hecho que se aclara.
- `GenerationId uuid` — FK a TimelineFactProposals, propuesta generada original.
- `AdditionId uuid` — FK a TimelineFactAdditions, adición original.
- `PriorVersion uuid` — versión del hecho anterior a esta aclaración.
- `Version uuid` — versión del hecho producida por esta aclaración.
- `PriorRevisionId uuid?` — FK a la revisión de aclaración anterior, null para la primera.
- `Claim varchar(4000)` — afirmación revisada.
- `EntityKey varchar(300)` — identidad revisada del sujeto.
- `EntityType varchar(100)` — clasificación revisada del sujeto.
- `SourceQuote varchar(20000)` — pasaje literal que respalda la afirmación revisada.
- `SourceKind varchar(30)` — indica si el soporte procede de la entrada o de una aclaración.
- `Status varchar(30)` — estado resultante del hecho.
- `Reason varchar(4000)?` — motivo de un conflicto restante, cuando existe.
- `RelatedJson text` — identificadores serializados de hechos relacionados tras la aclaración.
- `InvalidationsJson text` — objetivos y motivos de invalidación serializados producidos por la revisión.

Las FK restringen el borrado y `(FactId, Version)` es único. El comportamiento de solo añadido, la evidencia literal y el ámbito de los objetivos son validaciones de la aplicación al guardar.

### TimelineFactClarificationAttempts

Un intento registra la explicación de un actor y el resultado aunque no se produzca una revisión del hecho. El flujo de aclaración lo escribe; las comprobaciones de auditoría y procedencia pueden consultarlo. Por ejemplo, una explicación que no cambia nada produce igualmente un intento con las mismas versiones de entrada y salida. Esta tabla no tiene las fechas comunes de auditoría.

- `Id uuid` — clave primaria que identifica el intento.
- `FactId uuid` — FK a TimelineEntryFacts, hecho que el actor intentó aclarar.
- `ActorId uuid` — FK a Users, cuenta que presentó la explicación.
- `AtUtc timestamptz` — fecha UTC de registro del intento.
- `Explanation varchar(4000)` — explicación del actor conservada como evidencia.
- `InputVersion uuid` — versión del hecho aportada para el intento.
- `OutputVersion uuid` — versión resultante, sin cambios si no hubo modificación.
- `RevisionId uuid?` — FK a TimelineFactClarificationRevisions, revisión resultante o actual cuando existe; un intento sin cambios sobre el original puede no tenerla.
- `Outcome varchar(30)` — estado resultante del flujo.
- `Changed bool` — indica si se produjo una revisión nueva.

Las FK restringen el borrado. El requisito de solo añadido y la autorización del actor se aplican al guardar mediante la aplicación.

## Reglas de aplicación y restricciones de base de datos

Los [servicios](../dotnet/src/ProjectTimeline.BusinessLogic/Services.cs) convierten el código del proyecto a mayúsculas y recortan nombre y descripción al crearlo; crean los roles `Creator`, `Reviewer` y `Contributor`, asignan `Creator` al propietario y crean una línea principal `MAIN`. No se puede quitar al propietario como participante. La [resolución de línea principal](../dotnet/src/ProjectTimeline.BusinessLogic/ProjectTimelineProvisioning.cs) solo selecciona líneas del proyecto y exige permiso de escritura para asignarlas. Los propietarios, participantes y administradores pueden leer; propietarios, administradores y participantes `Creator` o `Contributor` pueden escribir; propietarios y administradores pueden gestionar. El [catálogo global seleccionable](../dotnet/src/ProjectTimeline.BusinessLogic/RoleCatalog.cs) contiene `Admin` y `Consultant`.

La [revisión de integración](../dotnet/src/ProjectTimeline.BusinessLogic/MergeReviewService.cs) exige un resumen recortado no vacío de hasta 4.000 caracteres y acepta actualizaciones de estado `Open`, `Approved`, `Rejected` o `Closed` sin distinguir mayúsculas; la base de datos no impone esa lista. La [carga de adjuntos heredada](../dotnet/src/ProjectTimeline.BusinessLogic/ArtifactStorage.cs) rechaza archivos vacíos o demasiado grandes (límite predeterminado 10 MiB), rutas inseguras, extensiones no admitidas y tipos MIME o firmas aplicables incorrectos. La vía separada de almacenamiento de documentos no utiliza ese límite heredado.

Crear una entrada exige autor activo y título/contenido recortados no vacíos; asigna el siguiente número y encola la extracción. Una captura exige al menos una entrada distinta de la misma línea y un resumen de hasta 20.000 caracteres; si falta, el servicio lo construye con las entradas. Se rechaza borrar entradas protegidas por capturas o evidencia de procesamiento de hechos. La recuperación se solicita para cuentas activas; el restablecimiento exige un token no usado ni caducado y una contraseña no vacía de al menos 12 caracteres. Son reglas del servicio, no checks adicionales de base de datos.


Las [validaciones al guardar](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFactGuards.cs) y la [evidencia de hechos](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFacts.cs) imponen reglas adicionales en la aplicación, no solamente mediante checks SQL. Las propuestas nuevas deben ser `Pending` o `Generated` sin actor ni fecha de aceptación; la aceptación de una revisión pendiente debe aplicar conjuntamente las adiciones e invalidaciones almacenadas, con un trabajo de vectorización por cada hecho nuevo. La afirmación, clave/tipo de entidad y cita de una adición no pueden estar vacíos; las citas de la entrada deben aparecer literalmente en su título o contenido. Las invalidaciones exigen un motivo no vacío y un objetivo de la misma línea no posterior a la entrada fuente. No se puede borrar la evidencia de procesamiento y los trabajos de vectorización no pueden contener entrada de extracción. La extracción completada guarda una propuesta generada y hechos físicos en borrador sin encolar vectorizaciones; esos borradores no son efectivos. Los hechos efectivos deben ser válidos y aceptados, con procedencia admisible de extracción, revisión o generación conciliada. Las huellas vinculan las entradas con su evidencia; se protege el contenido y la procedencia aceptados frente a cambios arbitrarios. Las preguntas requieren una extracción vigente con concesión; las respuestas se añaden una sola vez y requieren un escritor activo autorizado. La aplicación limita la instantánea de preguntas/respuestas a 20 y exige texto no vacío y evidencia de la fuente correspondiente. La aclaración de hechos registra incluso intentos sin cambio, valida la evidencia literal y limita los objetivos a hechos efectivos de la misma línea hasta la entrada actual. Estas protecciones dependen de guardar mediante la aplicación/EF; SQL directo puede eludirlas. Los tokens de concurrencia EF detectan escrituras en conflicto, no son checks SQL. PostgreSQL utiliza pgvector; el modelo ignora los vectores con otros proveedores.
