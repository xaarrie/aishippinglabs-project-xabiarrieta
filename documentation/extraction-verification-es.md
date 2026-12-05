# Extracción y verificación semántica
[README](../README-es.md) · [English](extraction-verification.md)

## Responsabilidad y orquestación

La extracción propone hechos autosuficientes de una entrada. Un verificador independiente comprueba que la misma fuente congelada sustente cada hecho. **Ninguno de los dos agentes tiene herramientas.** La aplicación determina la secuencia; no es un flujo autónomo de herramientas.

Fuentes: [extracción](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactExtractionAgent.cs), [verificador](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactSemanticVerifierAgent.cs), [orquestador](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactOpenAIProvider.cs).

```mermaid
flowchart TD
    S[Entrada congelada y respuestas reales] --> E[Extracción]
    E --> Q{¿Hay preguntas?}
    Q -- Sí --> U[Consultar al usuario; sin candidatos finales]
    Q -- No --> C{¿Hay candidatos?}
    C -- No --> Empty[Resultado vacío; sin llamar al verificador]
    C -- Sí --> V[Verificación independiente con la misma evidencia]
    V --> D{Resultado derivado por servidor}
    D -- Aprobado --> P[Reconstruir citas literales]
    D -- Rechazado o requiere aclaración --> F[Guardar diagnóstico; sin candidatos finales]
    F --> Later[Una generación posterior puede recibir el diagnóstico]
    P --> Worker[Validar y persistir finalización]
```

El diagnóstico orienta correcciones, pero no añade evidencia. El proveedor no reintenta autónomamente hasta aprobar. La finalización guarda una propuesta generada y hechos físicos en borrador cuando hay candidatos; no los convierte en efectivos ni encola vectorizaciones. La revisión y la aceptación explícita son pasos separados. Un resultado vacío marca la entrada como aceptada sin crear hechos.

Por ejemplo, si una entrada dice que un tanque contiene 24 litros, la extracción puede proponer esa cantidad como afirmación. El verificador la evalúa contra la misma fuente; cambiarla a 25 necesitaría un respaldo que la fuente del ejemplo no aporta. Tras la aprobación, la aplicación reconstruye la cita desde los fragmentos de la fuente en lugar de confiar en una cita inventada por el modelo. Esta separación comprueba la propuesta, pero no demuestra que la entrada original sea verdadera.

Una fuente congelada es la entrada y sus respuestas aplicables, capturadas sin cambiar durante esta operación. Ambos agentes ven esa misma instantánea, de modo que el verificador no comprueba la propuesta contra una edición posterior. La huella identifica la versión pertinente de la fuente; no juzga si es verdadera.

## Diccionario de entrada

Fuentes: [procesamiento](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs), [fragmentos](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactSourceEvidence.cs), [entrada congelada](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineEntryClarifications.cs).

| Campo | Propósito y restricción |
|---|---|
| `source.title` | Título original no nulo; máximo 200 caracteres |
| `source.content` | Contenido original no nulo; máximo 20.000 |
| `source.entryId` | Identidad confiable de la entrada |
| `source.input` | Entrada validada por el servidor; no vincular directamente a peticiones no confiables |
| `sourceSpans[].id` | Identificador de un fragmento citable |
| `sourceSpans[].source` | Ubicación de origen |
| `sourceSpans[].start` | Desplazamiento en unidades UTF-16 |
| `sourceSpans[].length` | Longitud en unidades UTF-16 |
| `sourceSpans[].text` | Texto literal |
| `sourceSpans[].sourceKind` | Procedencia: entrada o aclaración |
| `sourceSpans[].answerId` | Identidad nullable de la respuesta de aclaración |
| `extractionFeedback` | Orientación previa para extracción; no es evidencia |
| `candidates[].candidateIndex` | Índice de candidato desde cero, para verificación |
| `candidates[].candidate` | Candidato con los cuatro campos de extracción |

`source.input` contiene `JobId` (trabajo propietario), `SourceFingerprint` (huella de fuente original), `EffectiveFingerprint` (incluye respuestas aplicables) y `Answers` (snapshot ordenado e inmutable, máximo 20).

Cada respuesta contiene `Id` (fila de aclaración), `EntryId` (fuente), `GenerationId` (trabajo que preguntó), `SourceFingerprint` (fuente al preguntar), `QuestionKey` (clave de pregunta), `Question` (texto original), `Answer` (respuesta real), `AnsweredById` (cuenta) y `AnsweredAtUtc` (fecha UTC). Identificadores y claves no se repiten en el snapshot. Identidad y huella deben corresponder a la fuente. Límites: clave 100 caracteres, pregunta 2.000, respuesta 4.000. Se rechaza evidencia ausente, ajena o malformada.

## Salida de extracción

El contrato estricto contiene `claims` y `questions`; respuestas antiguas pueden omitir preguntas, pero el esquema nuevo solicita ambos campos.

| Campo de claim | Propósito y restricción |
|---|---|
| `claim` | Afirmación autosuficiente, no vacía, máximo 4.000 caracteres |
| `entityKey` | Identificador normalizado y sustentado por la fuente; máximo 300 |
| `entityType` | Clasificación sustentada por la fuente; máximo 100 |
| `sourceQuote` | Cita propuesta, no vacía, máximo 20.000; aún no es procedencia literal verificada |

Se rechazan duplicados exactos y **200 o más candidatos**: el máximo efectivo es 199, aunque el esquema inferido indique 200. El candidato interno incluye `SourceKind`; la validación inicial espera Entry, y la evidencia verificada puede establecer después la procedencia real.

Cada pregunta contiene `key` (única, no vacía, máximo 100), `text` (no vacío, máximo 2.000, termina en `?`), `reason` (`MissingInformation` o `AmbiguousReference`) y `evidenceIds` (fragmentos actuales). Respuestas existentes más preguntas nuevas no pueden superar 20. La neutralidad se solicita mediante instrucciones, no se garantiza mecánicamente. Las preguntas pausan la finalización y descartan candidatos provisionales.

Fuentes: [modelo](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactExtractionResult.cs), [validación de preguntas](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactClarificationQuestions.cs).

## Salida de verificación

Contiene `assessments` y `questions`; estas últimas usan el mismo contrato.

| Campo | Propósito y restricción |
|---|---|
| `candidateIndex` | Exactamente una evaluación por candidato, sin índices repetidos ni ausentes |
| `supported` | Juicio sobre el soporte completo de la afirmación |
| `supportScore` | Número finito entre 0 y 1; no es probabilidad calibrada ni umbral de aprobación |
| `issues` | Hasta cinco valores distintos: Numeric, Date, Actor, Negation, Unsupported |
| `evidenceIds` | Fragmentos actuales; afirmaciones admitidas requieren evidencia reconstruible |

El servidor deriva `NeedsClarification` si hay preguntas válidas. En otro caso, `Approved` requiere que todas las evaluaciones estén sustentadas y sin problemas; el resto produce `Rejected`. Un lote vacío se aprueba sin llamar al modelo. `VerifyAsync` lanza una excepción si no se aprueba; `VerifyOutcomeAsync` expone el resultado. El verificador no reescribe candidatos.

Fuente: [modelo de verificación](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactSemanticVerificationResult.cs).

## Diccionario del diagnóstico

Los [tipos de diagnóstico](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFactGenerationFeedback.cs) vinculan `Version` (formato), `GenerationId` (trabajo), `EntryId` (fuente), `SourceFingerprint` (fuente sola), `EffectiveInputFingerprint` (fuente y respuestas), `Disposition` (resultado derivado), `Findings` y `Questions`.

Cada hallazgo incluye `CandidateIndex`, `Claim`, `EntityKey`, `EntityType`, `SourceQuote` diagnóstica, `Supported`, `SupportScore`, `Issues` y `EvidenceIds`. Cada pregunta incluye `Key`, `Text`, `Reason`, `EvidenceIds`. Las citas diagnósticas no sustituyen procedencia literal. El codec rechaza campos desconocidos, propiedades duplicadas, serialización no canónica, profundidad superior a 16 y diagnósticos serializados mayores de 512 × 1024 unidades UTF-16.

## Límites de ejecución

Ambos agentes utilizan infraestructura común tipada/estructurada. El nombre del modelo debe ser no vacío y tener hasta 100 caracteres. Las operaciones del proveedor usan un timeout enlazado de 90 segundos. Se limita la entrada serializada a 768 KiB UTF-8, respuesta a 512 KiB UTF-8, profundidad JSON a 16 y salida estricta a 12.000 tokens. Se rechazan negativas del proveedor, truncamientos y envoltorios malformados. Estos límites no garantizan corrección del modelo ni un coste total.

Consultá la [admisión de respuestas](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactStructuredResponse.cs). Las llamadas reales necesitan `OPENAI_API_KEY` en el proceso. Esta guía describe el código; no acredita una nueva evaluación con modelos.
