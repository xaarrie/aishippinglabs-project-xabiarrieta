# Búsqueda mediante grafos — Requisitos

[English — propuesta original](grafsearchrequiremenest.md)

**Estado: propuesta, no una implementación ni una migración de base de datos aprobada.**

Añadir **recuperación híbrida obligatoria (texto completo + embeddings)** allí donde la aplicación realiza actualmente búsquedas de texto completo y, además, permitir recuperación de hechos de la línea temporal mejorada con grafos: identificar entidades en hechos aceptados, registrar relaciones dirigidas respaldadas por esos hechos y utilizar hasta dos saltos de relación para descubrir más hechos relevantes. Mantener PostgreSQL, la autorización existente, el historial de hechos y la generación de respuestas fundamentadas.

**Requisitos confirmados por el usuario:** la recuperación basada en embeddings no es opcional ni se limita a seleccionar semillas del grafo. Con el recorrido del grafo desactivado, la búsqueda debe seguir combinando candidatos de texto completo y embeddings. Los saltos del grafo son un canal adicional, no un sustituto de ninguno de los canales base.

El agente de búsqueda de información debe convertirse en un **bucle de herramientas dirigido por el modelo que busque solo hechos**, con un **máximo estricto de 6 búsquedas lógicas por pregunta del usuario** y una respuesta explícita de ausencia de información cuando no se encuentre evidencia factual relevante. No debe recuperar entradas originales. El modelo solicitado para decisiones de herramientas y síntesis final es **GPT 6 Luna**; su proveedor e identificador exacto de modelo/despliegue deben confirmarse antes de implementar.

Se conserva intencionadamente el nombre solicitado `dotnet/grafsearchrequiremenest.md`. Las rutas y enlaces siguientes son relativos a `dotnet/`. Esta evaluación describe el **árbol de trabajo actual**, incluidos cambios preexistentes, no solamente el código confirmado.

## 1. Recomendación ejecutiva

1. Añadir una **proyección de grafo de hechos por proyecto**, no una segunda fuente de verdad. Los hechos y su evidencia siguen siendo autoritativos.
2. Extender extracción, verificación semántica, **reconciliación y aceptación**. Cambiar solo los agentes de extracción y búsqueda omitiría la frontera de publicación y el ciclo de invalidación.
3. Mantener la identidad de entidades y tipos de relación por proyecto, pero la recuperación **por línea temporal** salvo aprobación separada de búsqueda entre líneas.
4. Implementar una canalización acotada de **texto completo + vectores obligatoria en cada ruta existente de búsqueda de texto completo**, y después añadir candidatos de grafo cuando esté activado. Fusionar y deduplicar antes del límite final.
5. Enriquecer hechos existentes mediante un backfill específico y reanudable. No regenerar hechos, aceptar propuestas automáticamente ni reescribir evidencia histórica.
6. Establecer la recuperación híbrida como línea base objetivo tras un despliegue controlado, con recorrido de grafo como opción adicional explícita. Desactivar o carecer de cobertura de grafo debe mantener funcionando la búsqueda híbrida; operar solo con texto completo es un estado degradado/de reversión claramente comunicado, no la implementación objetivo.
7. Sustituir la secuencia fija actual de planificación/búsqueda/recuperación de fuente/síntesis por el bucle solicitado GPT 6 Luna de herramientas solo de hechos. Imponer seis búsquedas en código de servidor, omitir herramientas de recuperación de entradas y sintetizar solo evidencia factual respaldada.

**Dos correcciones a las suposiciones iniciales:**

- En la implementación .NET inspeccionada se almacenan embeddings, pero la recuperación activa es **búsqueda de texto completo, no vectorial ni híbrida**. Por tanto, la recuperación vectorial y la generación de embeddings para hechos elegibles deben implementarse como trabajo híbrido obligatorio, independientemente de las semillas del grafo.
- La autocombinación propuesta de `hecho_entidad` encuentra hechos que comparten una entidad. No recorre **ninguna arista de relación** y, por ello, no es una búsqueda de relaciones de uno ni dos saltos.

RAG significa recuperar evidencia antes de generar. El agente de búsqueda existente ya sigue ese patrón; esta funcionalidad añade recuperación mejorada con grafo, no RAG desde cero. La propuesta no incluye detección de comunidades, resúmenes de grafo ni una base de datos de grafos separada.

## 2. Evidencia y frontera de verificación

### 2.1 Qué se inspeccionó

La exploración de solo lectura cubrió entidades/mapeos/migraciones actuales, contratos de extracción y verificación, propuestas generadas, reconciliación/aceptación, invalidación, trabajadores, recuperación de texto completo, orquestación de búsqueda, consumidores API/UI y puntos de prueba. Las referencias de código están en la sección 15.

### 2.2 Inspección de la base de datos en vivo

**La inspección en vivo tuvo éxito** contra la base de datos configurada de la aplicación usando el cliente PostgreSQL existente fuera de `PATH`. Ejecutó consultas de metadatos/agregados dentro de `BEGIN READ ONLY` / `ROLLBACK`, con límites de tiempo de conexión, sentencia y proceso. Los detalles de conexión se proporcionaron privadamente y se omiten intencionadamente.

| Observación en vivo | Resultado |
|---|---|
| PostgreSQL / extensión vector habilitada | PostgreSQL **18.6**; pgvector **0.8.7** habilitado en la base inspeccionada. |
| Propiedad e ID | `public.Projects`, `Timelines`, `TimelineEntries`, `TimelineEntryFacts`; ID UUID, propiedad entrada→línea→proyecto, `FactRevision bigint` de la línea. |
| Embedding de hecho | `Embedding vector(1536)` anulable, más metadatos de modelo/fecha. |
| Índices de hechos | FTS GIN sobre `Claim`, `EntityKey`, `EntityType`; índices B-tree de origen, entrada/validez e invalidación. Sin índice de similitud vectorial en las tablas inspeccionadas. |
| Almacenamiento del grafo | Ningún nombre de tabla pública coincidió con entity/entities/relation; los metadatos inspeccionados del hecho siguen siendo `EntityKey`/`EntityType`. `InvalidatedByFactId` es un vínculo de corrección, no una arista del grafo de dominio. |
| Restricciones | Checks de origen/causa de invalidación de hechos; seis claves foráneas de hechos, todas con eliminación restringida, incluidas referencias a entrada, origen y corrección. |
| Inventario de datos | **1 proyecto, 1 línea, 10 entradas, 65 hechos**: 57 con `Valid = true`, 8 con `Valid = false`. Son recuentos de indicadores, no un recuento de hechos efectivos verificado por separado. |
| Cobertura de embeddings | **65 embeddings NULL, 0 embeddings poblados**. Las semillas vectoriales no pueden contribuir con los datos actuales sin generar embeddings de hechos elegibles. |
| Rutinas de base de datos | Ningún nombre de rutina no perteneciente al sistema coincidió con search/fact. Esto no excluye rutinas con otros nombres o SQL emitido por la aplicación. |

Se observaron las siguientes migraciones en `public."__EFMigrationsHistory"`:

```text
202610010001_InitialCreate
202610020001_NormalizeUserRoleCatalog
202610020002_ProjectPrimaryTimeline
20261011085524_TimelineEntrySnapshotsModel
20261018000100_TimelineFacts
20261018000200_DirectTimelineFactExtraction
20261018000300_FactInvalidationCause
20261025163000_TimelineFactFullTextIndex
20261025223000_EntryExtractionClarifications
20261025233000_ClarificationExtractionInputs
20261026000100_ExtractionGenerationFeedback
```

Son **observaciones en vivo**, a diferencia de las descripciones de comportamiento basadas solo en código de la sección 3. Documentación operativa antigua todavía describe la activación de la base de datos como pendiente y está desactualizada para esta base inspeccionada. Comprobar de nuevo metadatos y cobertura antes del despliegue, pues es un inventario puntual.

Iniciar la aplicación no es una inspección de solo lectura: su inicialización aplica migraciones. Para este documento no se ejecutaron migraciones, mutaciones de base de datos, backfill, extracción de hechos, evaluación de modelos de pago, compilación ni pruebas funcionales. El comportamiento de ejecución/planificación de búsqueda, la compatibilidad de aplicación y la calidad del modelo siguen sin verificarse; no se necesitaban llamadas al modelo para establecer estos requisitos estructurales.

## 3. Implementación actual y carencias

| Área | Comportamiento del código actual | Impacto del requisito |
|---|---|---|
| Propiedad | Proyecto → Timeline → TimelineEntry → TimelineFact. Los proyectos pueden tener varias líneas. Los hechos referencian entradas, no proyectos directamente. | Resolver la propiedad del proyecto desde la cadena real; no confiar en identificadores del solicitante/modelo. |
| Identificadores | Los identificadores de entidades son .NET `Guid` / PostgreSQL `uuid`. | Adaptar el esquema ilustrativo `bigserial`/`bigint`; no copiarlo literalmente. |
| Tabla de hechos | CLR `TimelineFact` se mapea a `TimelineEntryFacts`. | Conservar nombres de tabla, ID, afirmaciones, citas, origen e historial de invalidación. |
| Metadatos de entidad | Cada hecho lleva cadenas `EntityKey` y `EntityType`. No se encontró un registro normalizado de entidades/vínculos/relaciones/tipos en el modelo inspeccionado. | Añadir tablas de grafo; conservar campos y comportamiento API durante el despliegue de compatibilidad. |
| Generación | La extracción sin herramientas devuelve afirmaciones y preguntas tipadas. La generación actual persiste propuestas/adiciones `Generated`; la reconciliación produce propuestas `Pending`. | Las anotaciones de grafo de la generación son provisionales, no evidencia efectiva consultable. |
| Publicación | La aceptación publica hechos e invalidaciones atómicamente y encola embeddings. Se siguen admitiendo hechos históricos de extracción completada. | Publicar soporte de grafo aceptado con ID finales de hechos estables; admitir ambos orígenes históricos elegibles. |
| Hechos efectivos | Requieren `Valid`, línea/proyecto autorizados y procedencia de extracción completada o revisión aceptada. | `Valid = true` por sí solo no basta, tampoco para aristas intermedias. |
| Embeddings | El código configura `text-embedding-3-small`, `vector(1536)` y validación vectorial. | El almacenamiento no demuestra recuperación vectorial activa, cobertura completa, extensión en vivo ni índice ANN. |
| Recuperación | FTS PostgreSQL `simple` en `Claim`, `EntityKey`, `EntityType`; términos OR; orden por `ts_rank`, número de entrada e ID de hecho. | No hay función/CTE SQL híbrida existente que simplemente extender en la ruta .NET inspeccionada. |
| Agente de búsqueda | Planificación sin herramientas → recuperación/recopilación de fuentes del servidor → síntesis sin herramientas → revalidación de evidencia. | Sustituir la orquestación fija por el bucle solicitado de herramientas del modelo solo de hechos; C# sigue imponiendo permisos, presupuesto de seis búsquedas y recuperación/recorrido acotados. |
| Contratos | La búsqueda devuelve contenido, hechos, citas, cobertura y metadatos aditivos de fuente/investigación. El contexto de entrada fuente es distinto de la prueba de hecho aceptado. | Conservar fundamentación/citas de hechos; la búsqueda objetivo no debe recuperar contextos de entrada. Los campos heredados de contexto, si se conservan por compatibilidad, permanecen vacíos o explícitamente no solicitados. |
| Recuperación de revisión | La recuperación cronológica anclada a entrada y la de instantánea congelada están separadas de la búsqueda general de información. | Añadir el canal vectorial a la recuperación de revisión de texto completo y mantener coherente su contraparte congelada; conservar cronología, autorización y evidencia inmutable. La expansión de grafo queda inicialmente fuera del alcance de revisión. |
| Operaciones | Existen trabajos duraderos de extracción/embeddings; la inicialización de extracción no es enriquecimiento de grafo. | Añadir un tipo de trabajo o procesador de enriquecimiento de grafo separado, con su propia idempotencia/versionado. |

Parte de la documentación antigua describe extracción directamente efectiva. Las guardas actuales del servicio y la persistencia prevalecen sobre esa descripción. Véase la [documentación operativa existente](docs/timeline-facts-es.md) y las referencias actuales de servicios en la sección 15.

## 4. Alcance, casos de uso y exclusiones

### Incluido

- Múltiples entidades fundamentadas por hecho, identidad canónica por proyecto, alias y tratamiento de ambigüedad.
- Tipos de relación específicos del proyecto, descubribles y reutilizables mediante una capacidad acotada para el agente.
- Relaciones dirigidas respaldadas por hechos y su ciclo de publicación/invalidación.
- Recuperación híbrida obligatoria de texto completo + embeddings en los puntos actuales de uso de texto completo, incluidos búsqueda general de información, investigación y revisión de hechos anclada a entrada.
- Recuperación híbrida coherente sobre evidencia de revisión congelada sin sustituir la instantánea por datos en vivo.
- Recuperación de relaciones de uno y dos saltos como canal adicional sobre la línea base híbrida obligatoria.
- Enriquecimiento histórico, informes de cobertura, observabilidad, pruebas deterministas y verificación PostgreSQL.
- Bucle de herramientas de búsqueda solo de hechos dirigido por modelo con el GPT 6 Luna solicitado, como máximo seis búsquedas lógicas por pregunta y resultados explícitos de ausencia de información.
- Cambios API/UI para seleccionar modo de recuperación, explicar cobertura parcial y eliminar la dependencia de contextos de entradas originales en respuestas.

### Escenario de aceptación representativo

Dentro de una línea, hechos efectivos respaldan `BillingService --USES--> PaymentsDatabase` y `PaymentsDatabase --HOSTED_ON--> ClusterA`. Una consulta cuyo hecho semilla identifica BillingService puede descubrir un hecho vinculado a ClusterA mediante **dos aristas respaldadas**. Los resultados conservan citas de hechos y la ruta de soporte internamente. Si el único soporte de `HOSTED_ON` se invalida, esa ruta deja de ser elegible.

Un hecho que solo mencione tanto BillingService como ClusterA no debe provocar una relación inventada. Una entidad de nombre similar en otro proyecto o línea no debe proporcionar un atajo.

### Fuera de alcance de la primera versión

- Recuperación automática entre proyectos o líneas, catálogos globales de entidades/tipos e ingesta de conocimiento externo.
- Sustituir PostgreSQL por Neo4j u otra base de datos de grafos.
- Recorrido ilimitado, SQL arbitrario generado por modelos, resúmenes de comunidades y afirmaciones de exhaustividad.
- Fusiones automáticas de entidades, reescritura de hechos aceptados, inferencia de hechos nuevos desde rutas transitivas o aceptación retroactiva de trabajo pendiente.
- Visualizador/editor de grafos, salvo solicitud separada. La cobertura de búsqueda y la evidencia siguen siendo necesarias.

## 5. Requisitos del modelo de datos

### 5.1 Tablas lógicas sugeridas

Los nombres son ilustrativos en inglés y coherentes con la aplicación; el DDL definitivo corresponde al diseño de implementación.

| Tabla propuesta | Responsabilidad requerida |
|---|---|
| `ProjectEntities` | Identidad UUID, `ProjectId`, nombre visible, clave de identidad normalizada, tipo de entidad, calificador/espacio de nombres opcional y metadatos de creación/auditoría. |
| `ProjectEntityAliases` | Nombres alternativos por proyecto que apuntan a entidad canónica, con procedencia y reglas explícitas de ambigüedad. |
| `ProjectRelationTypes` | Identidad UUID, `ProjectId`, clave canónica estable, etiqueta visible, descripción, semántica de dirección, restricciones opcionales de tipos de extremos y alias. |
| `TimelineFactGraphProjections` | Versión de enriquecimiento/huella de entrada por hecho, identidad de modelo/prompt/esquema, estado de procesamiento, evidencia de finalización y marcador de publicación vigente. |
| `TimelineFactEntities` | Vínculos hecho ↔ entidad asociados a una proyección publicada; opcionalmente evidencia de papel/mención fundamentada de la entidad. |
| `TimelineFactRelations` | ID de entidades origen/destino dirigidas, ID del tipo de relación, **ID de hecho** de soporte, identidad de proyección, referencias de evidencia y calificadores respaldados. |
| Registros de trabajo de enriquecimiento | Ámbito duradero, cursor/identidad de trabajo, estado de intento/arrendamiento/reintento, huellas, progreso, errores y cancelación. Reutilizar infraestructura de trabajos solo con un contrato nuevo explícito. |

Una tabla separada de aristas lógicas más una tabla de unión de soporte es una alternativa, no un requisito. **Una fila de soporte de relación por hecho de soporte basta inicialmente**: filas equivalentes pueden formar una arista lógica durante la recuperación. Esto evita perder procedencia cuando varios hechos respaldan la misma arista.

### 5.2 Invariantes de integridad obligatorios

- **DM-01 — Ámbito:** extremos de entidad, tipo de relación, proyección y hecho de soporte deben pertenecer al mismo proyecto. La entrada/línea del hecho de soporte determina su propiedad real.
- **DM-02 — Imposición en base de datos:** claves foráneas independientes no demuestran DM-01. Usar restricciones compuestas de propiedad cuando sea posible y un mecanismo explícito impuesto por la base para la cadena indirecta hecho→entrada→línea→proyecto. Las guardas de aplicación por sí solas no bastan. No añadir una copia de `ProjectId` sin restricciones a los hechos.
- **DM-03 — Identidad:** la unicidad de entidades debe incluir proyecto, tipo, clave normalizada y cualquier ámbito cualificado necesario. `UNIQUE(type, normalized_name)` sin proyecto es incorrecto. Deben poder representarse homónimos sin fusión forzada.
- **DM-04 — Idempotencia:** imponer pertenencia única hecho/entidad y soporte de relación único por proyección, incluidos calificadores relevantes cuando distingan afirmaciones. Los reintentos no pueden duplicar soporte.
- **DM-05 — Historia:** la invalidación deshabilita el soporte para recuperación, pero conserva la fila de relación y evidencia del hecho. Una relación sigue siendo utilizable si otro hecho elegible de la línea solicitada respalda la misma afirmación compatible.
- **DM-06 — Proyección actual:** conservar versiones antiguas de enriquecimiento para auditoría, pero consultar como máximo una proyección actual exitosa por hecho. Publicar una proyección de reemplazo atómicamente; nunca exponer una versión parcialmente escrita.
- **DM-07 — Dirección y calificadores:** distinguir `A USES B` de `B USES A`. Conservar tiempo, condiciones, negación e incertidumbre explícitos. No reducir silenciosamente afirmaciones incompatibles a la misma arista positiva atemporal.
- **DM-08 — Ciclo de vida:** las claves foráneas del grafo deben respetar la eliminación restringida existente de evidencia. No añadir eliminaciones en cascada que borren el historial conservado de revisión/hechos.
- **DM-09 — Grafo vacío:** un hecho inspeccionado correctamente sin entidades/relaciones respaldadas debe distinguirse de un hecho no procesado o fallido.

### 5.3 Normalización y resolución

Especificar una política de normalización versionada para Unicode, espacios, mayúsculas, puntuación y acentos. Usar claves normalizadas para búsqueda, no como prueba de identidad real. Conservar nombres visibles y evidencia literal intactos.

La resolución debe considerar tipo de entidad y contexto cualificado, reutilizar una entidad existente inequívoca y, de lo contrario, conservar identidades separadas o mostrar la ambigüedad. Las colisiones de alias, nombres multilingües y tipos incompatibles no deben provocar fusiones silenciosas. La similitud difusa o de embeddings automática puede proponer candidatos, pero no establecer identidad por sí sola.

**Los embeddings de entidad son opcionales; los embeddings de hechos y la recuperación híbrida de hechos son obligatorios.** Generar los embeddings faltantes de hechos elegibles para el canal vectorial base y la selección de semillas de grafo. No añadir `vector(1536)` a cada entidad salvo que una necesidad medida de resolución/recuperación justifique coste de generación, ciclo de vida, compatibilidad de modelo y mantenimiento de índices.

### 5.4 Requisitos de índices

Planificar índices únicos de identidad/tipo por proyecto; búsqueda de pertenencia en ambas direcciones hecho→entidad y entidad→hecho; adyacencia de relación por origen y, si se habilita recorrido inverso, destino; búsqueda de tipo/soporte de relación; e índices de trabajo/punto de control/proyección actual. Conservar la concordancia de expresión/índice FTS GIN existente.

La recuperación vectorial es obligatoria; seleccionar búsqueda exacta de vecinos más próximos o índice ANN según volumen de datos en vivo, requisitos de recobrado y planes de consulta. Revisar tiempo de bloqueo y estrategia de creación de índices en bases pobladas. Una declaración de índice o `LIMIT` no demuestra coste de ejecución acotado.

## 6. Extracción, descubrimiento de tipos y publicación

### 6.1 Extracción estructurada y verificación semántica

- **EX-01:** extender la salida tipada con candidatos de entidad y de relación dirigida, cada uno referenciando identificadores de candidato estables en vez de posiciones de array o ID de base de datos inventados por el modelo.
- **EX-02:** asociar cada relación a los hechos candidatos específicos que la respaldan y a evidencia/fragmentos de origen literales. La mera coincidencia no es una relación. No asociar todas las relaciones de una entrada a cada hecho de esa entrada.
- **EX-03:** extender el verificador semántico independiente para evaluar identidad/tipo de entidad, extremos, dirección, significado de relación, calificadores y evidencia. Una puntuación de modelo sola no prueba aceptación.
- **EX-04:** conservar el comportamiento existente de aclaración/rechazo/salida sin respaldo. Las relaciones sin respaldo deben rechazarse o retenerse sin convertir un hecho respaldado en una afirmación inventada.
- **EX-05:** definir versiones estrictas de esquema, máximo de entidades/relaciones por hecho y generación, límites de tokens/entrada y comportamiento para salidas truncadas/rechazadas/mal formadas.

### 6.2 Capacidad de tipos de relación por proyecto

La capacidad solicitada de registro de tipos es válida, pero la extracción actual no usa herramientas. Añadir un bucle de herramientas cambia su contrato de ejecución y requiere pruebas explícitas de orquestación y presupuesto.

Capacidades propuestas:

| Capacidad | Contrato |
|---|---|
| `list_relation_types` / consulta | Proyecto vinculado por servidor, tipos canónicos acotados/filtrables/paginados, descripciones, dirección, alias y tipos de extremos permitidos. Sin catálogo completo e ilimitado del proyecto en cada prompt. |
| `get_or_create_relation_type` | Resolver clave/alias canónico, devolver identidad existente o preparar una propuesta de tipo nuevo. Validar esquema, normalización y cuotas; gestionar idempotentemente solicitudes idénticas concurrentes. |

- El modelo no puede elegir otro proyecto, eludir autorización, escribir SQL, redefinir semántica de tipos existentes ni mutar entidades ajenas.
- Preferir **preparar tipos nuevos junto a la propuesta** y publicar tipos canónicos solo cuando los use soporte de grafo aceptado. Si se seleccionan escrituras inmediatas en el registro, las entradas no usadas/rechazadas, permisos y comportamiento de auditoría requieren una política explícita.
- Definir el tratamiento de sinónimos y etiquetas inversas. Nunca equiparar silenciosamente significados invertidos ni permitir que `USES`, `uses` y un alias equivalente generen catálogos separados sin control.
- Exigir límites por proyecto, validación de argumentos/salida, límites de llamadas/tokens/plazo e instantánea/versión del registro. Las restricciones únicas deben resolver la creación concurrente entre distintas líneas; `FactRevision` de línea por sí sola no serializa un registro compartido por proyecto.
- Una ronda acotada de descubrimiento orquestada por servidor, similar a la planificación de búsqueda, es una alternativa aceptable a un bucle general de herramientas. El modelo debe seguir recibiendo los tipos existentes pertinentes y una forma controlada de proponer los ausentes.

### 6.3 Reconciliación y aceptación

Las anotaciones de grafo generadas antes de la aceptación son provisionales. La reconciliación puede descartar, dividir, combinar o reescribir adiciones candidatas; debe transportar o regenerar anotaciones para las **afirmaciones finales respaldadas**. Nunca transferir anotaciones por índice de array ni copiarlas ciegamente a afirmaciones modificadas.

Regla recomendada de publicación:

1. Completar trabajo del modelo y verificación fuera de la transacción de base de datos.
2. Revalidar huellas de origen, identidad de propuesta, permisos, supuestos del registro y revisión de línea.
3. En aceptación, crear atómicamente hechos finales, resolver/preparar entidades/tipos canónicos, publicar soporte de grafo verificado, aplicar invalidaciones y actualizar revisiones pertinentes.
4. Encolar enriquecimiento de grafo faltante y **generación obligatoria de embeddings de hechos elegibles** como trabajos acotados separados. La falta de cobertura de grafo debe ser explícita; no debe convertir candidatos pendientes en hechos consultables ni deshabilitar canales base híbridos. Seguir embeddings pendientes/fallidos y comunicar degradación vectorial en vez de etiquetar silenciosamente resultados solo de texto completo como híbridos.

No introducir llamadas remotas a modelos en transacciones Serializable de aceptación. La aceptación sigue siendo idempotente. Los fallos del grafo deben revertir esa unidad de publicación de grafo o dejar un estado explícito sin procesar, nunca publicar soporte colgante/parcialmente verificado.

### 6.4 Mutación del grafo y revisiones

La validación final de búsqueda debe incluir el soporte recorrido, no solo los hechos devueltos. Definir una revisión del grafo de la línea o ampliar el protocolo de revisión existente para que publicar/sustituir/eliminar una proyección utilizable invalide las instantáneas de búsqueda pertinentes. Los cambios de metadatos canónicos de todo el proyecto necesitan su propia semántica coordinada de versiones.

Conservar internamente identidades de soporte de relación/proyección/hecho de la ruta. Antes de publicar la respuesta, volver a comprobar autorización, soporte efectivo, proyecciones actuales y revisiones. Una arista invalidada durante la síntesis debe provocar actualización/conflicto o eliminación seguida de nueva síntesis válida, no publicar una respuesta obsoleta.

## 7. Requisitos de recuperación

### 7.1 Primero el ámbito efectivo

**SR-01:** derivar en el servidor el proyecto/línea autenticados y aplicar el predicado existente de hecho efectivo antes de seleccionar semillas, recorrer relaciones y seleccionar destinos. Imponerlo de nuevo en la validación final de evidencia.

Toda ruta requiere semillas elegibles, vínculos hecho/entidad utilizables, soporte elegible para **cada arista** y hechos de destino elegibles. Los hechos invalidados o pendientes no pueden actuar como puentes invisibles entre extremos válidos. La identidad de entidad por proyecto no debe hacer visible el soporte de relaciones de otra línea.

### 7.2 Cobertura híbrida obligatoria y canales de candidatos

- **SR-02 — Línea base híbrida obligatoria:** cada ruta existente de recuperación de texto completo debe recuperar y fusionar candidatos de **texto completo y embeddings**, independientemente de que esté habilitado el grafo. Inventariar todos los puntos de uso durante la implementación; ninguno puede quedar solo léxico como comportamiento objetivo completado.
- **SR-03 — Rutas cubiertas:** aplicar el contrato híbrido a búsqueda de información, lotes/herramientas de investigación y búsqueda de revisión anclada a entrada. Conservar corpus autorizado, corte cronológico, límites y reglas de evidencia de cada ruta. Esto no autoriza buscar entradas crudas como alternativa a hechos aceptados.
- **SR-04 — Revisiones congeladas:** mantener coherente la contraparte de revisión con instantánea congelada usando solo hechos/embeddings fijados y un embedding/modelo de consulta compatible. Generar embeddings de consulta fuera de transacciones de persistencia; nunca sustituir por hechos en vivo ni recuperar evidencia mutable silenciosamente. Los embeddings ausentes de la instantánea deben producir cobertura degradada explícita, no un resultado híbrido falsamente completo.
- **SR-05 — Recobrado independiente:** una consulta válida con cero coincidencias de texto completo debe ejecutar recuperación vectorial; un resultado solo vectorial debe poder llegar a los resultados fusionados finales. Un hecho sin embedding también puede aparecer por texto completo. El tratamiento de recuperación vacía/sin síntesis se aplica solo después de evaluar los canales base obligatorios disponibles, no solo el texto completo.

Canales requeridos:

- **Texto completo:** conservar parametrización, configuración `simple`, límites de términos y campos consultables actuales. Conservar orden del canal léxico; el ranking híbrido final puede diferir intencionadamente del antiguo orden solo léxico.
- **Vector — obligatorio:** implementar explícitamente generación de embeddings de consulta y recuperación de vecinos por coseno, usando el mismo corpus elegible que texto completo. Validar dimensión, valores finitos/no nulos y compatibilidad de modelo/versión. Los embeddings ausentes/fallidos no eliminan la elegibilidad de hechos para FTS/grafo, pero deben poder medirse y comunicarse. Usar caché dentro de la operación y contabilizar coste de proveedor, cancelación y plazo.
- **Grafo — adicional:** expandir un conjunto acotado de hechos semilla iniciales clasificados por híbrido a través de entidades vinculadas y una o dos aristas de relación respaldadas. Una semilla vinculada a entidad está en profundidad cero; la pertenencia hecho/entidad no cuenta como salto de relación. No es obligatorio ejecutar este canal con el grafo desactivado; ambos canales base siguen siendo obligatorios.

La primera política recomendada de recorrido es de aristas dirigidas **salientes**. El recorrido entrante puede añadirse como política explícita del servidor para preguntas inversas; si se habilita, conservar la dirección original de la arista y registrar la dirección del recorrido. No tratar todas las aristas como no dirigidas por defecto. Esta elección requiere confirmación antes de implementar.

### 7.3 Ubicación de CTE/consulta

El punto de integración de búsqueda general es `TimelineFactInformationSearch.SearchQuery` / `ResearchQuery`, **antes de la clasificación final y el límite de resultados**. Añadir la integración híbrida correspondiente a las rutas `TimelineFactSearch` ancladas a entrada y su contraparte de revisión congelada; conservar sus contratos distintos de cronología/instantánea. No hay una función SQL de búsqueda actual en la ruta general inspeccionada.

Sin modo grafo, devolver candidatos fusionados de texto completo/vector. Con modo grafo, usar esa clasificación híbrida para seleccionar semillas y añadir candidatos de grafo antes de la fusión final.

Una canalización CTE de profundidad fija es adecuada para dos saltos; SQL recursivo no es obligatorio:

```text
eligible_facts
  -> bounded lexical/vector candidates
  -> deduplicated/ranked fact seeds
  -> seed entities (depth 0)
  -> supported hop-1 edges
  -> supported hop-2 edges (cycle/fanout checks)
  -> eligible destination facts
  -> per-channel deduplication and ranks
  -> score fusion, stable order, final limit + truncation evidence
```

Es un plan lógico, no SQL de migración ejecutable. Confirmar si la traducción EF/Npgsql puede expresarlo fiablemente; de lo contrario usar SQL parametrizado o una función de base versionada con contrato explícito de resultados. No se permiten identificadores generados por el modelo ni fragmentos SQL sin validar.

### 7.4 Fusión y deduplicación

No sumar directamente `ts_rank` de PostgreSQL, similitud coseno y número de saltos: sus escalas difieren. Una línea base recomendada es la fusión ponderada de rangos recíprocos:

```text
score(f) = w_text / (k + rank_text(f))
         + w_vector / (k + rank_vector(f))
         + w_graph / (k + rank_graph(f))
```

Un hecho ausente de un canal contribuye **cero** a ese canal. En modo híbrido sin grafo, fijar la contribución del grafo en cero, pero seguir ejecutando recuperación de texto completo y vectorial. Cero coincidencias o un fallo vectorial temporal comunicado explícitamente no deben confundirse con hacer opcional la recuperación vectorial. Deduplicar por ID de hecho antes de asignar rangos por canal. Definir independientemente el ranking del grafo, por ejemplo usando la mejor relevancia de semilla con decaimiento por profundidad y desempates deterministas. Múltiples rutas, soportes duplicados, ciclos y hubs de alto grado no deben multiplicar la contribución de un hecho.

Los puntos de partida propuestos son `k = 60`, pesos iguales de texto/vector, peso menor de grafo y un decaimiento por salto como `0.7`; son hipótesis, no valores predeterminados calibrados del producto. Definir si se conservan las semillas iniciales y cómo, y evaluar el efecto en el recobrado de respuestas directas. Tras fusionar, usar desempates deterministas por número de entrada/ID de hecho y un límite final. Respetar los límites existentes de hechos/evidencia por expresión y por operación completa.

### 7.5 Presupuestos de trabajo y fallos

Establecer límites estrictos de recorrido separados de los límites de salida. El **límite de seis búsquedas es un requisito estricto confirmado por el usuario** para búsqueda de información en ambos modos. Los demás techos iniciales propuestos requieren validación con fixtures/carga y revisión de configuración; **ninguno se presenta como comportamiento actual**.

| Límite | Techo inicial propuesto |
|---|---:|
| Profundidad de relación | 2 |
| Semillas iniciales distintas por expresión | 10 |
| Entidades semilla vinculadas por hecho | 8 |
| Candidatos de adyacencia por entidad visitada | 25 |
| Entidades distintas visitadas por operación de búsqueda | 200 |
| Filas de soporte de relación inspeccionadas por operación | 400 |
| Hechos candidatos distintos del grafo por operación | 100 |
| Consultas lógicas de búsqueda de hechos por pregunta, en todos los turnos y ambos modos | **6 — límite estricto en ejecución** |
| Porción de tiempo de base de datos del grafo | 5 segundos, limitada además por el plazo restante |

Los límites se aplican a todas las llamadas de expresión de la misma operación donde se indique; reintentos/aciertos de caché no pueden reiniciar el presupuesto total. Una consulta lógica cuenta como **una búsqueda**, aunque el backend ejecute canales de texto completo, vector y grafo opcional. Si la herramienta conserva lotes, cada consulta consume una de las seis plazas; seis llamadas con muchas consultas no pueden eludir el límite. Las consultas repetidas/en caché también consumen plaza. Validar tamaño del lote y reservar presupuesto restante antes de recuperar o generar embeddings; rechazar lotes excesivos sin ejecutar consultas adicionales silenciosamente. Nunca debe ejecutarse una séptima búsqueda. Limitar independientemente intentos inválidos de herramientas, turnos del modelo, tokens y plazo para que llamadas mal formadas no creen un bucle ilimitado.

El modelo puede detenerse antes de seis búsquedas cuando pueda responder o no haya reformulación útil; seis es un máximo, no un número obligatorio. Al agotarlo, deshabilitar búsquedas adicionales y exigir síntesis final con hechos admitidos, o el resultado explícito de ausencia de información si ninguno es relevante. Excluir revisitas cíclicas mediante identidades estables de entidad/ruta. Recortar hubs con orden determinista especificado; comunicar el recorte como exploración incompleta, no prueba de ausencia de otras relaciones.

Los límites actuales de investigación incluyen 40 hechos distintos emitidos, 10 resultados por expresión, 32,000 caracteres de evidencia serializada y un plazo de operación de 60 segundos. No ampliar silenciosamente esos límites al seleccionar modo grafo. Propagar cancelación a embedding de consulta, SQL, carga de fuentes y síntesis. Aplicar timeout de sentencia de base dentro del plazo restante.

El agotamiento de presupuesto con resultados válidos de canales base puede devolver un resultado parcial claramente marcado. El fallo del proveedor de embedding de consulta o la ausencia de embeddings compatibles puede degradar temporalmente a texto completo con advertencias explícitas de canal/cobertura y trabajo reintentable; esto no completa el requisito híbrido obligatorio. Autorización/evidencia inválida es fallo estricto, no oportunidad de fallback. Si la base de datos no está disponible, no fabricar un fallback FTS.

Cuando búsquedas acotadas exitosas no producen hechos relevantes para la pregunta, indicar explícitamente que no se encontró información relevante en los hechos disponibles. No responder con conocimiento general del modelo, recurrir a cuerpos de entradas ni afirmar que la información no existe en ninguna parte. Un corpus autorizado vacío puede usar una respuesta determinista de ausencia de información validada por revisión sin invocar el modelo. Si la evidencia recuperada solo respalda parte de la pregunta, responder solo esa parte e identificar la carencia. Timeout, cancelación, fallo de proveedor/base y búsqueda no ejecutada no prueban ausencia de coincidencias y deben comunicarse de forma distinta.

## 8. Contratos de API, agente y UI

- **API-01:** añadir un modo de recuperación validado, por ejemplo `hybrid` y `graphHybrid`, a través de endpoint → aplicación → contexto de operación → recuperación del servidor. Ambos incluyen texto completo + embeddings; solo el segundo añade saltos de grafo. Los nombres son provisionales. Conservar formas existentes de solicitud/respuesta, con `hybrid` como valor predeterminado objetivo tras despliegue controlado. Las clasificaciones antiguas exactas solo léxicas no son garantía de compatibilidad; un modo explícito de diagnóstico/reversión solo de texto completo no satisface el requisito objetivo.
- **API-02:** los modelos pueden formular expresiones de búsqueda acotadas, pero no aumentar profundidad de recorrido, fanout, tiempos, ámbito de tenant ni límites de servidor. La identidad de caché debe incluir identidad de consulta semántica original, ámbito, modo/límites, versiones de modelo/índice de embeddings y revisiones pertinentes de hechos/grafo. La clave actual de los primeros 12 términos léxicos es insuficiente para búsqueda híbrida.
- **API-03:** conservar `Content`, `Facts`, `Citations` y `Coverage`, con metadatos aditivos de canales de recuperación, cobertura de grafo, recuento/presupuesto restante de búsquedas, profundidad, recorte y motivos de fallback. No rellenar contextos de fuentes de entradas originales en el flujo objetivo. Si se conservan campos heredados `SourceContexts`/`ContextCitations`, devolver valores vacíos/no solicitados y adaptar expectativas de UI/evaluador; nunca fabricar contextos para satisfacer el contrato anterior.
- **API-04:** conservar internamente el soporte de ruta para validación. Si se devuelven explicaciones de ruta, exponer solo ID autorizados y etiquetas respaldadas; contabilizar esta evidencia contra presupuestos de respuesta/tokens. Una ruta usada para descubrimiento no es automáticamente una cadena de relaciones sintetizada y probada.
- **API-05:** la síntesis solo puede afirmar una relación si sus hechos suministrados la respaldan. Citar hechos de soporte de cada vínculo afirmado; el contexto de entrada fuente no debe hacerse pasar por evidencia de hecho aceptado.
- **UI-01:** ofrecer selección mínima de modo y advertencias veraces de enriquecimiento incompleto/grafo truncado. Conservar búsqueda solo al enviar, propagación de cancelación, protección frente a solicitudes obsoletas y limpieza de resultados al cambiar línea/proyecto.
- **API-06:** extender la recuperación de revisión de texto completo anclada a entrada con embeddings conservando cronología, autorización y reglas de evidencia congelada; no añadir inicialmente saltos de grafo a revisión. Los placeholders 501 existentes de RAG de proyecto no son la implementación de esta funcionalidad y no deben activarse incidentalmente.
- **API-07:** exponer al modelo de búsqueda de información una capacidad permitida de búsqueda de hechos y admitir llamadas iterativas. C# valida cada llamada e impone el **máximo compartido de 6 búsquedas**, plazo, presupuestos de evidencia y ámbito autorizado; una instrucción del prompt no basta.
- **API-08:** no exponer ni invocar `fetch_source_entry`, `FetchEmittedSourcesAsync` ni una ruta equivalente de recuperación de cuerpo/contexto de entrada en el bucle objetivo de búsqueda de información. Las afirmaciones, citas, ID y procedencia almacenados en hechos siguen siendo evidencia utilizable. Los metadatos de entrada/línea aún pueden establecer ámbito/cronología; no es permiso para buscar o enviar cuerpos originales al modelo.
- **API-09:** configurar el modelo **GPT 6 Luna** solicitado para el bucle de herramientas y la síntesis final de hechos solo después de resolver identidad exacta de proveedor/despliegue y verificar compatibilidad con herramientas/salida estructurada. No mantener silenciosamente el modelo actual, sustituirlo por otro ni tratar el nombre visible como identificador API confirmado.

### 8.1 Agente de búsqueda actual y propiedad de herramientas

`SearchEntriesAgent` usa actualmente **planificación sin herramientas → recuperación ejecutada por servidor → síntesis sin herramientas → validación de evidencia**, no un bucle iterativo de herramientas dirigido por modelo.

`TimelineFactInformationTools.Functions` declara enlaces `search_facts_batch` y `fetch_source_entry`, pero ninguna inicialización del modelo recibe esa colección: ambas se inicializan con una lista vacía. C# llama a las capacidades correspondientes en puntos fijos de orquestación. Esta distinción se aplica a búsqueda de información; no afirma que todos los agentes del proyecto carezcan de herramientas.

El flujo normal exitoso y no vacío es:

1. La aplicación resuelve acceso de identidad/proyecto/línea y `SearchEntriesAgent.RunAsync` captura cobertura y revisión.
2. El modelo de planificación devuelve una decisión estructurada y `Queries[]`; no ejecuta búsqueda.
3. C# llama a `search_facts_batch(plan.Queries, limit, cancellationToken)` una vez para el lote planificado. Cada consulta llega a `TimelineFactInformationSearch.ResearchSearchAsync`, actualmente respaldada por ranking de texto completo.
4. Si se emitieron hechos, C# llama a `FetchEmittedSourcesAsync`, que deriva el conjunto completo de entradas fuente distintas e invoca la recopilación de fuentes. El modelo no elige ID de fuente arbitrarios.
5. Un modelo de síntesis inicializado por separado recibe pregunta, cobertura, coincidencias recuperadas y contextos de fuente, y devuelve contenido e ID de evidencia citados.
6. `ValidateLedgerAsync` vuelve a comprobar hechos efectivos, fuentes, huellas, autorización y revisión; la construcción de respuesta rechaza citas desconocidas/duplicadas. Esto comprueba identidad/vigencia de evidencia, no la implicación semántica de cada frase generada.

Los caminos de cobertura vacía, rechazo, ausencia de resultados y fallo pueden detenerse antes. El modelo puede proponer varias consultas en su plan, pero no inspeccionar un primer resultado y solicitar autónomamente otra ronda de herramientas.

### 8.2 Integración objetivo: bucle de herramientas GPT 6 Luna solo de hechos

**El objetivo seleccionado por el usuario sustituye la orquestación fija descrita en la sección 8.1.** El modelo debe recibir la herramienta permitida de búsqueda de hechos, inspeccionar sus resultados y decidir si reformula/busca de nuevo o produce una respuesta final fundamentada. C# sigue ejecutando cada herramienta solicitada y controlando permisos, contadores y límites de recuperación/recorrido; las llamadas dirigidas por modelo no conceden acceso ilimitado a la base.

```text
question + authorized scope + remaining search budget
  -> GPT 6 Luna: choose a fact-search query or finish
       -> tool request: search_facts_batch (or a narrow fact-search equivalent)
       -> C#: validate arguments and reserve search slots (maximum 6)
       -> full text + embeddings -> hybrid fusion
       -> optional bounded graph expansion -> final fusion/deduplication
       -> admitted facts + citations/provenance + truthful coverage/budget
  -> tool result returned to GPT 6 Luna
  -> repeat only while useful and within the same six-search budget
  -> final synthesis from admitted facts, or explicit no-information answer
  -> C#: final fact/access/revision/graph-support validation -> response
```

**No hay etapa de recuperación de entradas originales ni recopilación de contexto de fuente.** No se necesita una herramienta separada de exploración libre de grafo: la expansión permanece dentro del backend autorizado de búsqueda de hechos. Cada petición del modelo puede elegir una consulta semántica nueva, pero no seleccionar proyectos arbitrarios, elevar límites, recuperar cuerpos de entradas ni reiniciar el presupuesto.

| Componente | Adaptación requerida |
|---|---|
| `SearchEntriesAgent` | Sustituir las dos etapas aisladas sin herramientas de planificación/síntesis por conversación acotada de herramientas dirigida por modelo con la identidad GPT 6 Luna solicitada. El modelo puede usar resultados anteriores para reformular y luego sintetizar; no necesita hacer las seis búsquedas. |
| Exposición de herramientas | Registrar solo la capacidad permitida de búsqueda de hechos, no la colección actual que contiene `fetch_source_entry`. Si se conserva `search_facts_batch`, cada expresión cuenta contra el límite compartido de seis consultas; serializar ejecución/admisión de presupuesto para evitar carreras. |
| `TimelineFactInformationSearch` | Implementar fusión obligatoria texto/vector para búsqueda directa e investigación del agente, más expansión de grafo antes de admisión cuando esté habilitada. Generar embedding de la expresión semántica original, no de sus términos léxicos truncados. Devolver hechos, no contextos de entradas originales. |
| Configuración de operación | Transportar modo autorizado, límite estricto de seis búsquedas, contador restante, límites de recorrido, política de fusión y versiones/revisiones capturadas entre turnos. Las llamadas de embedding de consulta, turnos y tentativas de herramientas tienen límites separados de coste/plazo; ninguno reinicia el presupuesto de búsqueda. |
| Caché de consultas | Usar consulta semántica más identidad de ámbito/política/modelo/índice/revisión. Volver a leer hechos en caché para comprobar vigencia y contar consultas repetidas/en caché contra las seis búsquedas. |
| Recuperación de entradas | Retirar `FetchEmittedSourcesAsync`/`fetch_source_entry` de esta ruta objetivo. Mantener citas guardadas en hechos e ID/números de entrada como procedencia, no permiso para cargar cuerpos. No cambiar flujos ajenos de extracción/revisión solo para eliminar sus entradas de origen legítimas. |
| `ValidateLedgerAsync` | Adaptar la dependencia anterior de contextos fuente a un ledger solo de hechos conservando acceso, identidad, origen, huella/revisión y guardas de vigencia. Añadir comprobaciones de soporte/proyección de grafo. No conservar recuperación de entradas completas solo para satisfacer la antigua fase de fuente ni debilitar integridad de evidencia al retirarla. |
| Respuesta final | Usar solo hechos efectivos admitidos para afirmaciones y citas. Afirmar una relación de varios vínculos solo cuando se suministren y puedan citarse sus hechos de soporte dentro del presupuesto. Devolver resultados explícitos de ausencia de información/evidencia parcial en vez de improvisar. |

El mismo modelo toma decisiones de búsqueda y realiza la síntesis final de hechos. Esto no convierte al modelo de búsqueda en modelo de embeddings: los embeddings de consulta/hechos conservan su propio modelo compatible y dimensión vectorial configurados por separado. Con grafo desactivado, el bucle sigue buscando con texto completo y embeddings. Recorrer una ruta de grafo nunca crea un hecho aceptado nuevo.

### 8.3 Ruta separada de herramientas de revisión/optimización

A diferencia de la línea base **actual** de búsqueda de información de 8.1, `TimelineFactOptimizationAgent` ya expone herramientas de revisión como `search_facts_batch`, `fetch_facts`, `fetch_fact_contexts` y `expand_current_source`. Su recuperación usa `TimelineFactSearch`, incluida una rama léxica local a instantánea congelada que evita el helper PostgreSQL de texto completo en vivo. El bucle solicitado GPT 6 Luna solo de hechos es un cambio de búsqueda de información, no autorización para sustituir todos los agentes ni eliminar fuentes de extracción/revisión.

Por tanto, cambiar solo `TimelineFactInformationSearch` o `TimelineFactFullTextSearch` es insuficiente. La recuperación híbrida obligatoria también debe alcanzar las herramientas de revisión y su contraparte congelada, conservando corpus cronológico/congelado y reglas de contabilidad. La expansión de grafo permanece inicialmente desactivada allí; no debe suponerse que la orquestación de búsqueda de información describe a los demás agentes.

### 8.4 Identidad del modelo y resultados explícitos de finalización

**GPT 6 Luna es el nombre proporcionado por el usuario, no un identificador de proveedor verificado.** Antes de implementarlo/configurarlo, confirmar proveedor, ID exacto de modelo/despliegue, superficie de credenciales/configuración, integración SDK y compatibilidad con llamadas a herramientas, continuación de resultados y contrato final estructurado/de citas. No inventar identificador ni recurrir silenciosamente al actual `gpt-4o-mini`. Este documento no autoriza ejecutar modelos ni cambiar configuración de proveedor.

El prompt debe explicar fundamentación solo en hechos, reformulación, máximo de seis búsquedas, presupuesto restante y comportamiento de finalización. La validación del servidor, no el prompt, es autoritativa. Tras la última búsqueda permitida, rechazar recuperación adicional y permitir solo síntesis final con hechos ya admitidos o resultado sin información, dentro de los presupuestos restantes de plazo/modelo.

Si la recuperación exitosa no devuelve hechos relevantes respaldados, devolver un equivalente localizado de **“No relevant information was found in the available facts.”** Nunca responder con conocimiento general ni buscar entradas originales como fallback. Conservar citas a nivel de hecho para respuestas parciales; una búsqueda fallida/no disponible debe comunicar la limitación real, no aparentar un resultado vacío.

## 9. Enriquecimiento histórico del grafo

Un proceso nuevo debe enriquecer hechos existentes **entrada por entrada**, usando hechos aceptados/efectivos existentes y su evidencia real. El inicializador de extracción no es adecuado: omite entradas con hechos existentes y sigue otro ciclo de publicación.

### Proceso requerido

1. Seleccionar proyecto/línea autorizados y un rango acotado de entradas. Producir un inventario de simulación de hechos, orígenes elegibles, hechos invalidados, proyecciones existentes y evidencia de origen ausente.
2. Congelar ID de hechos de una entrada, afirmaciones exactas, metadatos de validez/origen, huellas de fuente, evidencia de aclaración y versión de entrada. Leer el texto original solo para fundamentación; no extraer de nuevo/sustituir sus hechos.
3. Generar anotaciones de entidades y relaciones para esos hechos existentes; usar el mismo registro de tipos, resolución y reglas de verificación semántica independiente que para trabajo nuevo.
4. Revalidar estado de fuente/hechos y permisos, después insertar o actualizar atómicamente una proyección versionada y avanzar el progreso duradero de la unidad completada.
5. Reanudar desde identidad/número estable de entrada más identidad de trabajo versionada por hecho. Registrar fallos por entrada; reintentar sin duplicar tipos canónicos, entidades ni soporte.

### Requisitos de conservación y operación

- **BF-01:** conservar exactamente ID, afirmaciones, citas, origen de creación, validez, fechas/causas de invalidación y propuestas aceptadas. Sin reaceptación, eliminación, reescritura de entradas crudas ni corrección automática de hechos existentes.
- **BF-02:** incluir hechos históricos invalidados solo como opción seleccionada explícitamente de enriquecimiento para auditoría; sus filas de grafo siguen sin poder recorrerse. Priorizar por defecto hechos efectivos para obtener primero cobertura útil.
- **BF-03:** huellas históricas/evidencia de aclaración que no puedan validarse producen unidad omitida/fallida con explicación. Nunca fabricar evidencia ausente.
- **BF-04:** son obligatorios puntos de control duraderos, arrendamientos, concurrencia acotada, reintento/backoff, cancelación, pausa/reanudación, distinción simulación/aplicación y techos de modelo/tokens/coste. El trabajo del modelo permanece fuera de transacciones.
- **BF-05:** usar huellas de entrada/modelo/prompt/esquema, no solo número de entrada, para idempotencia. Reprocesar una versión cambiada de enriquecimiento debe publicar un reemplazo atómicamente.
- **BF-06:** omitir trabajo coincidente completado, registrar éxitos sin relaciones y evitar avanzar un cursor único más allá de entradas fallidas sin registro duradero de fallo/reintento.
- **BF-07:** actualizar/invalidar revisiones de recuperación cuando una proyección se vuelva utilizable. El backfill debe coexistir de forma segura con aceptación, invalidación y entradas nuevas.
- **BF-08:** publicar recuentos de hechos procesados/restantes/omitidos/fallidos y cobertura activa de grafo. “Backfill completado” no debe implicar extracción completa ni que cada hecho tenga relaciones.
- **BF-09:** implementar **backfill obligatorio de embeddings de hechos elegibles y generación/reintento continuos** como flujo separado del enriquecimiento de entidades/relaciones. La base inspeccionada no tiene embeddings de hechos poblados. Usar identidad estable de trabajo de hecho/contenido/versión de modelo, conservar hechos originales y volver a comprobar elegibilidad antes de publicar. El enriquecimiento de entidades/relaciones no rellena vectores automáticamente y no deben generarse embeddings de hechos inactivos solo para aumentar cobertura. Informar por separado de disponibilidad de embeddings y de grafo; una base con grafo completo pero vectores vacíos no satisface aceptación híbrida.

La migración de esquema y el enriquecimiento dirigido por modelo son operaciones separadas. Las migraciones no deben ejecutar modelos remotos. El backfill debe poder pausarse independientemente del interruptor normal de aplicación/procesamiento de fondo.

## 10. Migración, despliegue y reversión

1. **Comprobación previa:** inspeccionar la base seleccionada en vivo y en solo lectura: migraciones EF aplicadas, tipos/FK/índices/funciones exactos, disponibilidad de `vector`, recuentos de filas, cobertura de embeddings elegibles y trabajo existente. Resolver divergencias entre código y base antes de escribir SQL de despliegue.
2. **Esquema:** añadir migraciones EF hacia delante, mapeos, metadatos de diseñador congelados/instantánea de modelo y restricciones. Nunca reescribir migraciones históricas aplicadas. Revisar SQL generado offline; ensayar en una base desechable seleccionada explícitamente.
3. **Generación:** desplegar contratos versionados nuevos de extracción/verificador/registro con recuperación de grafo desactivada. Conservar compatibilidad de respuesta y aceptación existentes.
4. **Backfill de embeddings y grafo:** poblar embeddings compatibles para hechos existentes elegibles como trabajo obligatorio y pilotar independientemente enriquecimiento de entidades/relaciones. Medir ambas coberturas, calidad de canonicalización/aristas y coste antes de procesar progresivamente líneas autorizadas.
5. **Recuperación:** implementar/probar recuperación híbrida texto completo + vector en cada ruta actual, más CTE de grafo donde se habiliten. Ejecutar comparaciones de sombra/evaluador frente a línea base léxica, incluidas coincidencias semánticas sin términos de consulta compartidos.
6. **Publicación:** tras validar calidad/latencia/cobertura, establecer recuperación híbrida como línea base y habilitar grafo solo en proyectos/líneas seleccionados con cobertura veraz. Una etapa temporal solo léxica o cero embeddings elegibles no pueden aceptarse como funcionalidad completada. Hacer predeterminado el recorrido de grafo sigue siendo decisión separada.

La reversión debe desactivar primero recuperación/enriquecimiento de grafo y dejar intactos hechos existentes y evidencia histórica de grafo. Una reversión de esquema no debe descartar silenciosamente datos poblados de auditoría. Respaldar la base seleccionada y verificar la restauración antes de cualquier operación destructiva aprobada por separado.

## 11. Verificación y criterios de aceptación

Un cambio exclusivamente documental no tiene prueba de comportamiento RED/GREEN significativa. La implementación futura sí: usar primero pruebas deterministas para mapeo, validación de extracción, ciclo de vida, recorrido y ranking; después PostgreSQL real y evaluación de modelos en vivo activada explícitamente.

| ID | Evidencia requerida |
|---|---|
| AC-01 | Los mapeos UUID, migraciones e instantáneas nuevas coinciden; tanto las discrepancias de proyecto de extremo/tipo como la propiedad ajena de hechos fallan en la frontera de base de datos. |
| AC-02 | Reutilización de entidades/tipos, homónimos cualificados, colisiones de alias y creación concurrente de tipos son deterministas y seguros entre tenants. |
| AC-03 | Extracción/verificador rechazan relaciones sin respaldo, invertidas, negadas como positivas y mal formadas; el mapeo estable de candidato a hecho final sobrevive a reordenación/división/descarte. |
| AC-04 | Los datos de grafo generados/pendientes no se pueden buscar; la publicación aceptada es atómica/idempotente y se revierte de forma segura ante fallo. |
| AC-05 | Fixtures genuinas dirigidas de uno y dos saltos tienen éxito; una fixture solo de pertenencia común no cuenta como recorrido de relación; se excluye un tercer salto. |
| AC-06 | Semillas inválidas, soporte intermedio, hechos de destino y soporte de otra línea/proyecto no pueden contribuir. Un soporte elegible restante mantiene utilizable la arista. |
| AC-07 | Ciclos, bucles propios, diamantes, soportes duplicados y hubs no pueden inflar puntuaciones ni superar presupuestos deterministas de recorrido. |
| AC-08 | Cada antigua ruta de texto completo realiza recuperación híbrida incluso con grafo desactivado. Las coincidencias vectoriales solo semánticas sobreviven a la fusión; los resultados léxicos siguen siendo elegibles cuando faltan embeddings. Una incompatibilidad de dimensión/modelo o fallo de proveedor produce degradación explícita, no vector opcional silencioso. |
| AC-09 | Duplicados de canales, canales ausentes, empates, decaimiento por salto, límites finales y truncamiento siguen exactamente el contrato de fusión seleccionado. |
| AC-10 | La invalidación, revocación de acceso o sustitución de proyección durante síntesis no puede publicar rutas/hechos obsoletos. |
| AC-11 | Reintento/reanudación/cancelación del backfill y entradas modificadas conservan todos los campos originales de hechos/propuestas/historia; éxito sin resultados difiere de trabajo ausente. |
| AC-12 | API/UI gestionan activación opcional, metadatos estrictos, citas, cobertura parcial, cancelación y peticiones obsoletas sin romper consumidores existentes. |
| AC-13 | Pruebas PostgreSQL reales ejecutan CTE/restricciones/ranking reales e inspeccionan planes representativos. InMemory/SQL generado offline por sí solo no basta. |
| AC-14 | Benchmark fijo compara línea histórica FTS, modo híbrido obligatorio e híbrido más grafo en recobrado/precisión de hechos relevantes, corrección de dirección de relaciones, fundamentación, latencia p50/p95 y coste. Acordar umbrales antes de publicar la línea híbrida o cambiar valores predeterminados del grafo. |
| AC-15 | Pruebas de información, investigación y revisión anclada/congelada verifican cobertura híbrida sin ampliar corpus autorizado/cronológico ni sustituir evidencia congelada por datos vivos. |
| AC-16 | Backfill de embeddings de hechos elegibles y trabajos para hechos nuevos son reanudables/idempotentes, conservan hechos y comunican disponibilidad por separado del enriquecimiento de grafo. Demostrar vectores compatibles poblados y un resultado real de recuperación solo vectorial; cobertura cero de embeddings no aprueba la publicación híbrida. |
| AC-17 | Un modelo programado puede llamar a la herramienta expuesta de búsqueda de hechos, inspeccionar resultados, reformular y volver a llamar antes de la síntesis; no se considera objetivo una canalización fija sin herramientas de plan/recuperación de fuente. C# impone ámbito, límites de evidencia, recorrido y validación final de hechos/soporte. |
| AC-18 | Las pruebas de caché híbrida distinguen consultas semánticas con términos léxicos compartidos e impiden reutilización entre cambios de ámbito, modo/límites, modelo/índice o revisión relevante. Los embeddings de consulta conservan la expresión original, no la lista truncada de tokens de texto completo. |
| AC-19 | Pruebas de ejecución demuestran máximo seis búsquedas lógicas por pregunta entre turnos, lotes, repeticiones/aciertos de caché y ambos modos. Los lotes excesivos y una séptima consulta no pueden ejecutar recuperación SQL/embedding; intentos inválidos y turnos se limitan por separado y sigue siendo posible terminar antes. |
| AC-20 | La búsqueda de información no expone herramienta de recuperación de entradas y nunca invoca la etapa de recuperación de entrada original/contexto de fuente. Las cargas de herramientas y síntesis contienen solo evidencia/procedencia de hechos admitidos; campos heredados de contexto, si se conservan, están vacíos/no solicitados. |
| AC-21 | Una búsqueda exitosa sin coincidencias o con evidencia solo irrelevante produce respuesta explícita de ausencia de información sin afirmaciones/citas fabricadas. La evidencia parcial se identifica; timeout/cancelación/errores de proveedor/base no se presentan como ausencia de información verificada. |
| AC-22 | Antes de validar la implementación en vivo, resolver proveedor/modelo/despliegue exacto de GPT 6 Luna y verificar continuación de resultados de herramientas y salida final estructurada/de citas. La configuración no compatible o sin resolver falla claramente; no se sustituye el modelo silenciosamente. |

La evaluación con modelo en vivo debe usar entradas/preguntas representativas acotadas con un grafo esperado y respuestas etiquetados. Registrar versiones de modelo/prompt/esquema, tokens, coste, errores de vinculación de entidades, tasa de aristas sin respaldo y tasa de aristas omitidas. Una llamada exitosa no demuestra calidad del grafo.

## 12. Observabilidad y seguridad

Seguir fallos de generación/verificación, crecimiento/reutilización del registro, resolución ambigua, cobertura/retraso de versión de proyecciones, intentos/coste de backfill, recuentos de candidatos por canal, entidades/aristas visitadas, recorte, distribución de profundidades, latencia de consulta/embedding y rechazo de evidencia obsoleta. Seguir por separado cobertura y actualidad del modelo de embeddings de hechos elegibles, fallos de embeddings de consulta, recobrado exclusivamente vectorial y respuestas degradadas solo de texto completo para cada ruta híbrida.

Registrar correlación de proyecto/línea/trabajo autorizados y versiones de modelo/esquema sin registrar credenciales, cadenas de conexión crudas ni exponer innecesariamente texto de entradas, citas o nombres sensibles de entidades. Tratar texto fuente y descripciones del registro como entrada no confiable al modelo. Aplicar las comprobaciones existentes de usuario/acceso persistidos al registro, enriquecimiento y recuperación, no solo al endpoint HTTP.

## 13. Plan de entrega — tres incrementos

La división acordada es de **tres entregas verificables independientemente**, implementadas en orden. Es un plan de entrega, **no trabajo completado ni autorización para implementar**. Cada entrega incluye sus pruebas aplicables, integración API/UI, documentación operativa y comprobaciones de despliegue; no deben posponerse todas hasta la última entrega.

### Entrega 1 — Búsqueda híbrida completa, sin recorrido de grafo

**Resultado:** cada ruta actual de texto completo combina texto completo + embeddings independientemente de persistencia/recorrido del grafo. La búsqueda de información usa además el bucle solicitado GPT 6 Luna solo de hechos, limitado a seis búsquedas.

- Confirmar línea base en vivo, inventariar puntos de texto completo y establecer fixtures de benchmark léxico/híbrido.
- Implementar embeddings de consulta, recuperación vectorial, fusión texto/vector y caché compatible en rutas de información, investigación y revisión anclada/congelada, conservando ámbito, cronología y reglas de evidencia.
- Realizar backfill de **embeddings de hechos elegibles** y mantener generación/reintento continuos, cancelación, controles de coste y comunicación explícita de cobertura degradada.
- Convertir búsqueda de información a bucle de herramientas permitidas de hechos, imponer presupuesto de seis consultas, eliminar recuperación de entradas originales y admitir respuestas explícitas sin información/parciales.
- Resolver identidad de proveedor/despliegue GPT 6 Luna solicitada y validar compatibilidad de herramientas/salida final antes de configurarla; mantener separada la configuración de modelo de embeddings.
- Integrar y validar línea base híbrida y bucle solo de hechos sin requerir tablas de entidades/relaciones ni enriquecimiento de grafo.

**Criterios de salida:** demostrar coincidencias reales solo vectoriales, coincidencias léxicas y fusión correcta con grafo desactivado; verificar AC-08, AC-15–AC-22 y las comprobaciones aplicables de ranking, autorización y PostgreSQL. Cero embeddings elegibles poblados, fallback silencioso solo léxico, límite de búsqueda no impuesto o modelo de búsqueda sin resolver/sustituido no pueden cerrar esta entrega.

### Entrega 2 — Entidades y relaciones integradas con publicación de hechos

**Resultado:** los hechos recién aceptados pueden publicar vínculos de entidades por proyecto y soporte de relaciones dirigidas verificados sin cambiar su contenido/historia autoritativos.

- Añadir migraciones de base hacia delante, restricciones de propiedad, entidades/alias, tipos de relación, proyecciones, tablas de soporte e índices.
- Extender extracción, descubrimiento/resolución acotados de tipos y verificación semántica independiente.
- Transportar anotaciones por reconciliación y publicarlas atómicamente con ID finales de hechos aceptados; conservar idempotencia, invalidación, revisiones y autorización.
- Mantener anotaciones generadas/pendientes sin posibilidad de búsqueda y operativa la línea híbrida entregada. El enriquecimiento histórico masivo y el recorrido de grafo para usuarios quedan para la entrega 3.

**Criterios de salida:** verificar AC-01–AC-04 y comprobaciones aplicables de invalidación/concurrencia, incluidos varios hechos de soporte, rechazo de relaciones sin respaldo y ausencia de datos de grafo publicados prematuramente. Confirmar comportamiento de migración en PostgreSQL.

**Dependencia:** la entrega 1 permanece utilizable durante este trabajo; el ciclo nuevo del grafo no debe degradar la búsqueda híbrida.

### Entrega 3 — Backfill histórico y recuperación acotada de grafo

**Resultado:** los hechos existentes reciben enriquecimiento no destructivo de entidades/relaciones y la búsqueda con grafo añade hasta dos saltos respaldados sobre la línea híbrida.

- Añadir simulación, identidad versionada de trabajo, puntos de control duraderos, reintento/pausa/reanudación/cancelación y controles de coste de modelo para el **enriquecimiento histórico de entidades/relaciones**.
- Implementar recorrido acotado desde semillas híbridas, soporte activo en cada arista, deduplicación, fusión de tres canales y revalidación final de ruta/evidencia.
- Integrar modo grafo, advertencias de cobertura/recorte y presentación de evidencia sin debilitar el comportamiento híbrido sin grafo.
- Ejecutar pilotos representativos de backfill y comparar calidad, fundamentación, latencia y coste de híbrido frente a híbrido más grafo antes del despliegue opcional.

**Criterios de salida:** verificar AC-05–AC-07 y AC-09–AC-14, con recorrido PostgreSQL real y evaluación etiquetada de calidad/rendimiento. Conservar ID, afirmaciones, validez e historia existentes; la cobertura de grafo incompleta debe seguir siendo explícita.

**Dependencias:** la entrega 1 proporciona línea base híbrida; la entrega 2 proporciona persistencia verificada y semántica de publicación. El backfill de grafo aquí **no** pospone el backfill de embeddings requerido en la entrega 1.

### Correspondencia de unidades de trabajo revisables

Las tres entregas son hitos, no tres commits o revisiones sobredimensionados. Dividir la implementación en unidades acotadas:

| Unidad de trabajo | Entrega | Resultado |
|---|---|---|
| Línea base/comprobación previa | 1, actualizada antes de despliegue | Confirmar esquema, puntos de texto completo, contratos y fixtures de benchmark. |
| Línea híbrida obligatoria | 1 | Embeddings de consulta/hechos, backfill/trabajos, recuperación vectorial, fusión y coherencia por ruta. |
| Bucle de herramientas solo de hechos | 1 | Validación de identidad/capacidad GPT 6 Luna, búsquedas iterativas, límite estricto de seis consultas, sin recuperar entradas, síntesis fundamentada y resultados explícitos sin información. |
| Persistencia de grafo | 2 | Esquema, restricciones de propiedad, proyecciones/soporte, índices y pruebas de migración. |
| Extracción y registro | 2 | Descubrimiento acotado de tipos, resolución, salida estructurada y verificación semántica. |
| Aceptación/ciclo de vida | 2 | Reconciliación, publicación atómica, invalidación y semántica de revisiones. |
| Backfill histórico de grafo | 3 | Enriquecimiento versionado no destructivo y controles operativos reanudables. |
| Recuperación de grafo | 3 | SQL de dos saltos, comprobaciones de soporte activo, fusión de tres canales y presupuestos de grafo. |
| Integración y despliegue | Cada entrega | Cambios API/UI aplicables, comparaciones del evaluador, comprobaciones PostgreSQL y documentación operativa junto al comportamiento entregado. |

Las superficies probables incluyen entidades/mapeos/guardas DAL, `ProjectTimeline.Database/Migrations`, contratos de extracción/resultado/verificador, proveedor/procesamiento/aceptación/reconciliación, operaciones/herramientas/opciones de búsqueda de información, recuperación/instantáneas de revisión anclada y congelada, trabajadores de embeddings/proveedor de consultas, endpoints/contratos de información, UI mínima de búsqueda, pruebas y comando/trabajador dedicado de enriquecimiento. No agrupar todas las áreas en una revisión sobredimensionada.

## 14. Decisiones que confirmar antes de implementar

| Decisión | Punto de partida recomendado |
|---|---|
| Ámbito de identidad frente a verdad | Entidades/tipos de proyecto; soporte y resultados de relaciones efectivas solo por línea. La búsqueda entre líneas es funcionalidad separada. |
| Modos de recuperación — alcance confirmado | **Texto completo + embeddings obligatorios en cada ruta actual de texto completo**, incluidas búsquedas con grafo desactivado. Los saltos son adicionales; solo quedan por seleccionar nombres API y detalles de despliegue. |
| Bucle de búsqueda — alcance confirmado | Llamadas de herramientas de hechos dirigidas por modelo, máximo **6 búsquedas lógicas por pregunta**, sin recuperar entradas originales, síntesis fundamentada y resultados explícitos sin información. Límites impuestos en C#, no solo en prompt. |
| Modelo de búsqueda — identidad pendiente | El usuario solicita **GPT 6 Luna** para decisiones y síntesis. Confirmar proveedor, ID exacto de modelo/despliegue y capacidades; no sustituir modelo ni cambiar implícitamente el de embeddings. |
| Dirección de recorrido | Aristas dirigidas salientes inicialmente; evaluar recorrido entrante explícito para preguntas inversas. Nunca eliminar silenciosamente la dirección. |
| Creación de tipos | Obtener o crear preparado en propuesta, publicado solo cuando lo use soporte aceptado; consulta acotada del registro. |
| Salida de grafo ausente | Mantener aceptación/búsqueda de hechos válidos, exponer enriquecimiento faltante y encolar trabajo; no publicar aristas no verificadas. |
| Ambigüedad de entidad | Conservar identidades cualificadas separadas y evidencia; sin fusión automática solo por similitud. |
| Enriquecimiento histórico | Priorizar hechos efectivos; anotación opcional de historia inactiva sin activación. |
| Calificadores | Solo aristas positivas explícitamente respaldadas para recorrido predeterminado; conservar evidencia negativa/condicional/temporal sin inventar reglas de aplicabilidad. |
| Ranking y presupuestos | Usar la línea acotada/de fusión propuesta solo tras validación determinista y de calidad/latencia. |
| Umbral de publicación | Acordar umbrales de benchmark y techos de coste/latencia antes de habilitar grafo por defecto. |

La recuperación híbrida, el bucle de herramientas de hechos dirigido por modelo, el límite estricto de seis búsquedas y el tratamiento explícito de ausencia de información son requisitos confirmados por el usuario, no opciones arquitectónicas abiertas. GPT 6 Luna es el modelo solicitado, con identidad exacta de proveedor aún sin resolver. Las demás decisiones recomendadas no son comportamiento de producto establecido. El documento puede revisarse sin resolver inmediatamente cada parámetro de ajuste; la implementación debe fijar primero los contratos que afectan a corrección y pruebas de aceptación.

## 15. Evidencia de código y puntos de prueba existentes

Las referencias apuntan al árbol inspeccionado; las posiciones de línea pueden cambiar con trabajo posterior.

| Tema | Fuente |
|---|---|
| Propiedad | [Entities.cs:3](src/ProjectTimeline.DataAccessLogic/Entities.cs#L3) |
| Campos de hechos y predicado efectivo | [TimelineFacts.cs:29](src/ProjectTimeline.DataAccessLogic/TimelineFacts.cs#L29) |
| Mapeo de tabla/vector/índice | [TimelineFactModel.cs:14](src/ProjectTimeline.DataAccessLogic/TimelineFactModel.cs#L14) |
| Guardas de inmutabilidad/publicación | [TimelineFactGuards.cs:343](src/ProjectTimeline.DataAccessLogic/TimelineFactGuards.cs#L343) |
| Esquema de extracción | [TimelineFactExtractionResult.cs:5](src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactExtractionResult.cs#L5) |
| Prompt/herramientas de extracción | [TimelineFactExtractionAgent.cs:67](src/ProjectTimeline.BusinessLogic/Agents/TimelineFactExtractionAgent.cs#L67) |
| Orquestación de verificación semántica | [TimelineFactOpenAIProvider.cs:23](src/ProjectTimeline.BusinessLogic/TimelineFactOpenAIProvider.cs#L23) |
| Generación/aceptación | [TimelineFactService.cs:61](src/ProjectTimeline.BusinessLogic/TimelineFactService.cs#L61) |
| Instantánea de reconciliación | [TimelineFactReviewSnapshot.cs:12](src/ProjectTimeline.BusinessLogic/TimelineFactReviewSnapshot.cs#L12) |
| Distinción de ciclo del trabajador/backfill | [TimelineFactProcessing.cs:115](src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs#L115) |
| Implementación de texto completo | [TimelineFactFullTextSearch.cs:12](src/ProjectTimeline.BusinessLogic/TimelineFactFullTextSearch.cs#L12) |
| Recuperación de revisión anclada/congelada | [TimelineFactSearch.cs:20](src/ProjectTimeline.BusinessLogic/TimelineFactSearch.cs#L20) |
| Candidatos elegibles/integración de consulta | [TimelineFactInformationSearch.cs:91](src/ProjectTimeline.BusinessLogic/TimelineFactInformationSearch.cs#L91) |
| Etapas de búsqueda del servidor | [SearchEntriesAgent.cs:131](src/ProjectTimeline.BusinessLogic/Agents/SearchEntriesAgent.cs#L131) |
| Revalidación de evidencia/fuente | [TimelineFactInformationTools.cs:160](src/ProjectTimeline.BusinessLogic/Agents/Tools/TimelineFactInformationTools.cs#L160) |
| Límites de investigación existentes | [TimelineFactResearchOptions.cs:19](src/ProjectTimeline.BusinessLogic/TimelineFactResearchOptions.cs#L19) |
| Endpoint de búsqueda | [TimelineFactInformationEndpoints.cs:34](src/ProjectTimeline.UI.WebApi/TimelineFactInformationEndpoints.cs#L34) |
| Comportamiento de migración/inicio | [DatabaseSetup.cs:8](src/ProjectTimeline.Database/DatabaseSetup.cs#L8) |
| Contrato de despliegue FTS | [fact-fulltext-search-es.md](docs/fact-fulltext-search-es.md) |
| Pruebas de mapeo/migración | [TimelineFactModelTests.cs](tests/ProjectTimeline.Tests/TimelineFactModelTests.cs) |
| Pruebas SQL/texto completo | [TimelineFactFullTextSearchTests.cs](tests/ProjectTimeline.Tests/TimelineFactFullTextSearchTests.cs) |
| Fixture de integración PostgreSQL | [TimelineFactPostgresTests.cs:22](tests/ProjectTimeline.Tests/TimelineFactPostgresTests.cs#L22) |
| Pruebas de autorización/procedencia | [TimelineFactInformationTests.cs](tests/ProjectTimeline.Tests/TimelineFactInformationTests.cs) |
| Pruebas de lote/ledger de búsqueda | [TimelineFactResearchBatchTests.cs](tests/ProjectTimeline.Tests/TimelineFactResearchBatchTests.cs) |
| Contratos de prompt de búsqueda | [SearchEntriesPromptContractTests.cs](tests/ProjectTimeline.Tests/SearchEntriesPromptContractTests.cs) |
| Pruebas frontend de evidencia/cancelación | [timelineSearch.test.js](src/ProjectTimeline.UI.WebApi/ClientApp/src/timelineSearch.test.js) |

**Próximo paso:** revisar las decisiones propuestas de corrección/alcance y autorizar unidades acotadas de implementación; volver a comprobar la línea base en vivo registrada antes del despliegue. Este documento no cambia comportamiento de aplicación ni esquema de base de datos.
