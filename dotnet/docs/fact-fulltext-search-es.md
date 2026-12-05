# Búsqueda clasificada de facts con PostgreSQL

El canal léxico de búsqueda de información de facts, herramientas de investigación y búsqueda cronológica de revisión usa la búsqueda de texto completo de PostgreSQL con la configuración fija `simple`. Busca solo en **Claim, EntityKey y EntityType**, no en cuerpos de entradas, citas de fuente, evidencia de aclaración ni embeddings. La búsqueda de información alojada puede usar además un canal semántico separado cuando hay un cliente de embeddings; véase [recuperación híbrida](conversation-search-api-es.md#recuperación-híbrida).

## Comportamiento de búsqueda

| Contrato | Comportamiento |
|---|---|
| Entrada | Como máximo 300 caracteres; los primeros 12 términos distintos en minúsculas de letras o números de al menos dos caracteres, conservando marcas combinantes. La puntuación separa términos. |
| Recuperación | Puede coincidir cualquier término (OR); lexemas completos sustituyen la coincidencia arbitraria de subcadenas. `alice` puede coincidir con `Alice`; `alic` no. |
| Idiomas | `simple` admite búsqueda léxica multilingüe sin reducción de palabras específica del idioma. No hay tolerancia a erratas, sinónimos ni normalización automática de acentos: `café` y `cafe` son distintos. |
| Relevancia | `ts_rank` de PostgreSQL descendente, después número de entrada descendente y finalmente ID de fact ascendente. La frecuencia puede afectar a la clasificación; esta no es la antigua puntuación por términos coincidentes y peso de campo. |
| Entrada vacía | La revisión no devuelve resultados; la validación de información/investigación rechaza la entrada sin términos. Las consultas sin términos nunca pasan a coincidir con todo. |
| Ámbito | Se mantienen la autorización existente, las reglas de facts efectivos, los límites de proyecto y timeline, la cronología de revisión, los límites de resultados y la revalidación de evidencia. |
| Evidencia | La estructura de resultados, la procedencia, los fingerprints y las comprobaciones de citas no cambian. Los presupuestos de modelo/herramienta/búsqueda siguen siendo 20/20/4. |

Los términos se pasan como parámetros a `plainto_tsquery('simple', term)` y se componen mediante la API OR de tsquery del proveedor (`||`). La puntuación con aspecto de consulta no es sintaxis SQL o tsquery ejecutable. El analizador de PostgreSQL determina finalmente los lexemas del documento; el tokenizador de entrada no sustituye a ese analizador.

## Concordancia entre índice y consulta

La migración `20261025163000_TimelineFactFullTextIndex` añade el índice de expresión GIN `IX_TimelineEntryFacts_FullText` en `TimelineEntryFacts`:

```sql
to_tsvector('simple', "Claim" || ' ' || "EntityKey" || ' ' || "EntityType")
```

El predicado en tiempo de ejecución usa esta misma expresión con `@@`; la ordenación usa `ts_rank` sobre ese vector y la misma consulta. Las tres columnas son obligatorias, por lo que ninguna expresión añade `COALESCE`. No hay columna de búsqueda almacenada o generada. Los metadatos del modelo en ejecución, el destino congelado de la migración y la instantánea describen el mismo índice de expresión del proveedor.

El filtrado, la clasificación, el desempate y los límites de producción permanecen en la consulta traducida a la base de datos. Solo el proveedor EF InMemory identificado explícitamente usa un mecanismo aproximado de lexemas por regex y recuento de términos coincidentes para pruebas deterministas. Ese mecanismo **no demuestra el analizador, la clasificación ni el planificador de PostgreSQL**; los proveedores no soportados fallan explícitamente.

## Despliegue y reversión

1. Pide al operador de la base de datos que revise el script Up/Down generado para esta migración, siguiendo el proceso normal de migración del proyecto.
2. Programa adecuadamente la creación del índice: el `CREATE INDEX` transaccional ordinario puede bloquear escrituras en una tabla con datos. Este cambio no habilita compilaciones concurrentes ni automatización de migraciones al iniciar.
3. Aplica la migración mediante el proceso de despliegue aprobado antes de confiar en el rendimiento de la búsqueda indexada. No se requiere backfill de datos de facts ni llamada a un proveedor externo.
4. Revierte esta migración a `20261018000300_FactInvalidationCause` para eliminar solo el índice nuevo; las filas y columnas de facts permanecen intactas. Revertir la semántica de búsqueda requiere revertir por separado el cambio de aplicación.

No se ejecutó ninguna migración como parte de F1.

## Límite de verificación

`TimelineFactFullTextSearchTests` comprueba las tres rutas SQL generadas sin abrir una conexión: consultas simples parametrizadas, OR, `@@`, clasificación, desempates deterministas, límites, elegibilidad/ámbito y concordancia exacta con la expresión de índice generada. También genera scripts Up/Down y comprueba la coherencia de los modelos congelado y de ejecución. Las pruebas InMemory cubren la intención léxica y los contratos conservados de evidencia y acceso, no la semántica real de PostgreSQL.

`TimelineFactPostgresTests.Simple_FTS_lexemes_OR_rank_ties_chronology_and_citations` es una regresión opcional con proveedor real que usa el fixture existente de base de datos desechable protegida. **No se ejecutó para F1.** Ese fixture crea, migra y elimina una base de datos dedicada; la tarea actual prohíbe expresamente esas operaciones aunque ya exista un indicador de activación. No actives indicadores ni uses la configuración de conexión de la aplicación para eludir ese límite.

La ejecución real de lexemas y clasificación de PostgreSQL, la elegibilidad y selección del índice por el planificador y la ejecución de la migración siguen sin verificarse. El filtro focalizado sin conexión no ejecuta la clase PostgreSQL ni cuenta los retornos tempranos protegidos como cobertura del proveedor. Siguiente paso: verificación independiente F2, seguida de una validación del operador de base de datos autorizada por separado.
