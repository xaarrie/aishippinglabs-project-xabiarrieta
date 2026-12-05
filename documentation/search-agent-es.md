# Agente de búsqueda: herramientas acotadas y respuestas fundamentadas
[README](../README-es.md) · [English](search-agent.md)

## Funcionamiento

[SearchEntriesAgent](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/SearchEntriesAgent.cs) permite al modelo invocar **una herramienta de solo lectura**, `search_accepted_facts`. El servidor impone autorización, recuperación, presupuestos, registro y validación de evidencia. Las descripciones antiguas de planificación sin herramientas no representan este flujo alojado.

```mermaid
flowchart TD
    Q[Pregunta e historial opcional] --> A[Resolver usuario y timeline autorizado]
    A --> C{¿Hay hechos elegibles?}
    C -- No --> Empty[Respuesta fija; sin modelo]
    C -- Sí --> M[Modelo elige búsqueda o rechazo seguro]
    M --> T[search_accepted_facts]
    T --> R[Recuperación léxica o híbrida]
    R --> L[Hechos con límites]
    L --> M
    M --> S[Respuesta estructurada y citas]
    S --> V[Revalidar revisión, registro y huellas]
    V --> O[Publicar respuesta, evidencia y cobertura]
```

Las citas deben pertenecer a la evidencia emitida en esta operación. Comprobar pertenencia no demuestra semánticamente que cada frase se deduzca de las fuentes. No encontrar coincidencias no prueba que algo nunca ocurrió.

Por ejemplo, una pregunta sobre el presupuesto de un proyecto puede recuperar un hecho sobre propiedad, pero ninguno sobre presupuesto. El agente debe señalar la falta de respaldo, no convertir el resultado sobre propiedad en una respuesta de presupuesto. Una cita identifica un hecho emitido que se puede revisar; por sí sola no demuestra que la respuesta lo haya interpretado correctamente.

## Entradas

[GET](../dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactInformationEndpoints.cs): `/api/timelines/{id}/entry-search?text=...`. [POST conversacional](../dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactConversationEndpoints.cs) utiliza la misma ruta. El servidor resuelve ámbito y permisos desde el usuario autenticado y la base; no confía en afirmaciones del solicitante.

El agente recibe `question`, `coverage` calculada por el servidor e `history` opcional. El contrato de pregunta indica 300 caracteres; no atribuir ese control exclusivamente a `ValidateQuestion`, que delega tokenización.

Cada [mensaje](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactConversation.cs) contiene `role` y `content`; pares completos alternan user/assistant. Límites: 20 mensajes, 4.000 unidades UTF-16 por mensaje y 32.000 bytes UTF-8 de contenido total.

El historial ayuda a resolver referencias pero no es evidencia ni instrucciones confiables. Las citas previas no autorizan respuestas nuevas: se recupera evidencia nuevamente.

## Herramienta

[Implementación](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Tools/TimelineFactInformationTools.cs):

`search_accepted_facts(query: string, limit: integer = 10)`

`query` es obligatorio; se rechazan propiedades desconocidas. El modelo elige expresiones y orden dentro de los límites. El servidor devuelve solo hechos; no proporciona título ni contenido de las entradas al modelo. Conserva los controles de autorización y huellas. Las búsquedas repetidas devuelven los hechos coincidentes y consumen presupuesto por cada respuesta serializada, sin deduplicación entre llamadas. Otras declaraciones históricas batch/fetch no son herramientas adicionales de este flujo.

| Salida | Propósito |
|---|---|
| `Status` | Estado de operación |
| `Results[].Query` | Consulta ejecutada |
| `Results[].Facts` | Hechos efectivos recuperados |
| `Results[].Truncated` | Recorte del resultado |
| `RemainingSearchQueries` | Consultas restantes |
| `Truncated` | Recorte global |
| `Contexts` | Array vacío por compatibilidad |
| `OmittedEntryIds` | Array vacío por compatibilidad |
| `RetrievalWarnings` | Advertencias opcionales de recuperación/cobertura |

Los hechos para el modelo contienen únicamente `Id`, `EntryId`, `EntryNumber`, `Claim`, `EntityKey` y `EntityType`. No se envían `SourceQuote`, `SourceKind` ni `ClarificationEvidence` como evidencia. Los metadatos públicos de `Facts` se conservan por compatibilidad. Los consumidores batch/fetch mantienen sus propias proyecciones.

## Recuperación PostgreSQL

La [búsqueda léxica](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactInformationSearch.cs) usa hechos válidos efectivos con procedencia admisible, incluidos hechos históricos de extracción directa, revisiones aceptadas y hechos generados conciliados; excluye los borradores recién generados y los cambios pendientes. Utiliza lexemas completos simples de PostgreSQL, los primeros 12 términos distintos y coincidencia OR; ordena por relevancia y después por número de entrada reciente e identidad de hecho. No es exhaustiva ni incorpora stemming, corrección tipográfica, sinónimos o normalización de acentos.

La [búsqueda híbrida](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactInformationHybridSearch.cs), con cliente de embeddings inyectado, combina hasta 100 candidatos léxicos y 100 compatibles por coseno mediante reciprocal rank fusion con pesos iguales. Vectores ausentes/incompatibles o fallos del embedding de consulta producen advertencias y alternativa léxica. Similitud no significa verdad. La implementación híbrida no demuestra superioridad: hace falta evaluación comparativa.

## Salidas

El modelo devuelve `decision`, `content`, `citedFactIds`, `citedContextEvidenceIds`, `refusalReason`. `citedContextEvidenceIds` debe estar vacío; las referencias de entradas son procedencia, no evidencia adicional. Un rechazo seguro debe ocurrir antes de usar herramientas. Una respuesta normal exige una llamada y citas de hechos válidas sin duplicados. Las partes no respaldadas de una pregunta deben señalarse como evidencia insuficiente.

[Contrato público](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactInformationResult.cs):

| Campo | Significado |
|---|---|
| `Content` | Respuesta o mensaje fijo por investigación incompleta, vacía o rechazada |
| `Facts` | Todos los hechos disponibles revalidados, no solo los citados |
| `Citations` | Referencias a hechos utilizados |
| `Coverage` | Cobertura y advertencias |
| `SourceContexts` | Vacío en esta búsqueda basada solo en hechos |
| `ContextCitations` | Vacío; se rechazan citas de contexto |
| `Research` | Estado, consumo y límites opcionales |

Cada cita contiene `FactId`, `EntryId`, `EntryNumber`, `CreationReviewId` nullable y `ExtractionJobId` nullable. Los tipos históricos de contexto siguen disponibles para otros consumidores; esta búsqueda no los rellena. No inventar revisiones de creación para hechos extraídos directamente.

`Coverage`: `Entries` (cantidad de entradas), `EntriesWithoutCompletedExtraction`, `PendingReviews`, `AcceptedValidFacts` (nombre histórico para hechos efectivos válidos), `Truncated`, `Warnings`.

`Research`: `Status`, `StopReason` nullable, `ModelCalls` (admisiones al proveedor), `ToolCalls`, `SearchQueries`, `EvidenceTruncated`, `BudgetExhausted`, `Warnings`, `Limits`.

`Limits`: `MaxModelCalls`, `MaxToolCalls`, `MaxSearchQueries` nullable, `MaxDistinctFacts`, `MaxHitsPerSearch`, `MaxSourceContexts`, `MaxCharsPerContext`, `MaxTotalSourceContextChars`, `MaxTotalSerializedToolEvidenceChars`, `MaxOutputTokens`, `DeadlineSeconds`. Los campos de contexto publicados derivan de límites históricos; no son controles independientes del flujo actual.

## Presupuestos y framework

Las [opciones](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactResearchOptions.cs) limitan a 20 admisiones al proveedor, 20 llamadas a herramientas, **cuatro búsquedas**, 40 hechos distintos, 10 resultados por búsqueda, 32.000 caracteres de evidencia serializada, 1.500 tokens de salida por llamada y 60 segundos. La configuración puede reducirlos; los intentos inválidos cuentan.

Utiliza `LocalCustomHarnessAgent`, `CustomOpenAIClient`, respuestas estructuradas tipadas, seguimiento de llamadas, presupuestos y telemetría del host. Una instancia reutilizada se protege durante el flujo. Antes de publicar se revalidan evidencia autorizada, revisión y huellas. Agotar un presupuesto no permite publicar una narración inconclusa. Se requiere `OPENAI_API_KEY`; la búsqueda híbrida también puede generar costes de embeddings.
