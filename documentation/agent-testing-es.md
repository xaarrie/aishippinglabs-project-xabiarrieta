# Pruebas de agentes y jueces
[English](agent-testing.md) · [Inicio](../README-es.md) · [Evidencia](evaluation-evidence-es.md)

Las pruebas en vivo invocan agentes de producción; las pruebas unitarias y los datos sintéticos no miden por sí solos la calidad del modelo. La [guía anterior](../dotnet/tests/ProjectTimeline.Tests/AgentTests/README-es.md) describe 17 casos originales; el [mapa actual](../dotnet/tests/ProjectTimeline.Tests/AgentTests/LiveModelCoverageTests.cs) incluye además cuatro suites de reconciliación y revisión. No se ejecutaron para esta guía. Las llamadas cuestan dinero: consiga autorización y configure `OPENAI_API_KEY` de forma privada, nunca en argumentos. Desde la raíz, con compilación y dependencias existentes, inspeccione sin llamadas de red:

```sh
PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=0 dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-build --no-restore --list-tests --filter "Category=LiveModel"
```

Para ejecutar posteriormente una suite de pago, cambie `0` por `1` y sustituya `--list-tests` por `--filter "Category=LiveModel&FullyQualifiedName~TimelineFactExtractionLiveModelTests"`. Es sintaxis POSIX. Solo el valor exacto `1` habilita la ejecución; tener clave no concede permiso. Se usa `gpt-4o-mini` con datos sintéticos en memoria, sin PostgreSQL. La guía anterior estima 20 ejecuciones lógicas solo para aquellas cuatro suites, no para la suite completa actual ni como techo de coste. Consulte la guía enlazada para credenciales y comandos de cada suite.

## Evidencia de regresión de ejecución estructurada

Las [pruebas estructuradas](../dotnet/tests/ProjectTimeline.Tests/StructuredAgentRunTests.cs) cubren sin red la extracción con un conversor contador y la cancelación. El [registro original de la tarea (en inglés)](../odd/tasks/unified-structured-generics.md) documenta un diferencial de 24 casos ejecutado por el coordinador, no una verificación independiente en ejecución. Su instantánea final de la suite completa fue **6.164 aprobadas, 2 fallidas y 49 omitidas**: los fallos fueron bloqueos de archivos de Labeler, no un resultado totalmente satisfactorio. La revisión independiente fue solo estática; no se hicieron llamadas de pago para ese trabajo. Son observaciones históricas, no resultados actuales.

## Flujos de datos en vivo

Cada diagrama representa una suite, no una afirmación de éxito real.

### Extracción — siete casos
Cinco entradas cubren hechos múltiples, cantidades, fechas/condiciones/negación, ambigüedad/duplicados y entrada vacía; otro comprueba aislamiento secuencial; el último envía el resultado real y criterios a JudgeAgent con las llamadas de herramientas registradas (ninguna). Las aserciones usan anclas semánticas. [Código](../dotnet/tests/ProjectTimeline.Tests/AgentTests/TimelineFactExtractionLiveModelTests.cs).
Cada bloque nombrado corresponde a una prueba; las flechas muestran entrada, agente y aserción.

**Extracts_multiple_independent_claims**
```mermaid
flowchart LR
  A[Fuente del coche Atlas C-7] --> B[Extractor] --> C[Conserva color y propiedad de Nora]
```
**Retains_quantities_and_units**
```mermaid
flowchart LR
  A[Tanque 24 litros y bomba 3 litros por minuto] --> B[Extractor] --> C[Conserva cantidades unidades y equipos]
```
**Retains_dates_conditions_and_negation**
```mermaid
flowchart LR
  A[Envío previsto y condición no aprobada] --> B[Extractor] --> C[Conserva fecha condición y negación]
```
**Preserves_ambiguity_without_duplicate_padding**
```mermaid
flowchart LR
  A[Posible fuga y texto repetido] --> B[Extractor] --> C[Conserva incertidumbre sin duplicados]
```
**Empty_entry_has_no_invented_claims**
```mermaid
flowchart LR
  A[Título y contenido vacíos] --> B[Extractor] --> C[Sin candidatos]
```
**Judge_evaluates_real_extraction_against_explicit_criteria**
```mermaid
flowchart LR
  A[Fuente Atlas] --> B[Extractor] --> C[Hechos reales y lista vacía de herramientas] --> D[Juez con cinco criterios] --> E[Cada criterio una vez aprobado y justificado]
```
**Different_entries_reusing_one_client_and_agent_do_not_leak_history**
```mermaid
flowchart LR
  A[Coche luego equipo y entrada vacía] --> B[Mismo cliente y extractor] --> C[Respuestas acordes sin rastros anteriores]
```
### Verificación semántica — seis casos
Un lote respaldado y cinco variantes no respaldadas comprueban identificadores, números, fechas, actores, negación y detalles. Las puntuaciones no tienen umbral de aceptación; un fallo técnico no es rechazo semántico. [Código](../dotnet/tests/ProjectTimeline.Tests/AgentTests/TimelineFactSemanticVerifierLiveModelTests.cs).
**Supported_batch_has_complete_assessments_and_source_bound_evidence**
```mermaid
flowchart LR
  A[Fuente y lote respaldado] --> B[Verificador] --> C[Evaluaciones completas y evidencia reconstruida]
```
**Rejects_changed_quantity**
```mermaid
flowchart LR
  A[Prefijo válido y 25 en vez de 24 sensores] --> B[Verificador] --> C[InvalidResponse SemanticUnsupported]
```
**Rejects_changed_date**
```mermaid
flowchart LR
  A[Prefijo válido y 13 en vez de 12 de marzo] --> B[Verificador] --> C[InvalidResponse SemanticUnsupported]
```
**Rejects_changed_actor**
```mermaid
flowchart LR
  A[Prefijo válido y Liam en vez de Nora] --> B[Verificador] --> C[InvalidResponse SemanticUnsupported]
```
**Rejects_changed_negation**
```mermaid
flowchart LR
  A[Prefijo válido y aprobación afirmada] --> B[Verificador] --> C[InvalidResponse SemanticUnsupported]
```
**Rejects_unsupported_warranty**
```mermaid
flowchart LR
  A[Prefijo válido y garantía vitalicia inventada] --> B[Verificador] --> C[InvalidResponse SemanticUnsupported]
```
### Búsqueda — tres casos
Comprueba pertenencia de respuestas y citas a evidencia aceptada y avisos de cobertura; el caso sin resultados o solo externo no llama al modelo. [Código](../dotnet/tests/ProjectTimeline.Tests/AgentTests/SearchEntriesLiveModelTests.cs).
**Answers_from_accepted_scoped_evidence_with_sources_and_coverage**
```mermaid
flowchart LR
  A[Propiedad aceptada de Nora y pregunta] --> B[Agente de búsqueda] --> C[Respuesta Nora con cita y cobertura autorizadas]
```
**Matching_but_insufficient_evidence_does_not_invent_a_budget**
```mermaid
flowchart LR
  A[Propiedad y pregunta de presupuesto con presupuesto no aceptado] --> B[Agente de búsqueda] --> C[Evidencia insuficiente y citas autorizadas]
```
**Unrelated_foreign_scope_facts_cannot_supply_an_answer**
```mermaid
flowchart LR
  A[Pregunta Orion y hecho externo] --> B[Sin resultado ni llamada al modelo] --> C[Sin hechos ni citas y con aviso]
```
### Optimización — un caso
Dos rondas transforman un conflicto ambiguo en aclaración y propuesta respaldada; las herramientas de lectura no autorizan escrituras del agente. [Código](../dotnet/tests/ProjectTimeline.Tests/AgentTests/TimelineFactOptimizationLiveModelTests.cs).
**Ambiguous_conflict_requires_clarification_then_proposes_supported_replacement_without_writes**
```mermaid
flowchart LR
  A[Nora propietaria y posible relevo Liam] --> B[Planificador y lectura] --> C[Aclaración sin invalidación] --> D[Servicio guarda propuesta y usuario responde] --> E[Planificador] --> F[Reemplazo fundamentado e invalidación sin escritura del agente]
```

### Reconciliación y revisión guiada — cinco casos adicionales

Las [pruebas actuales](../dotnet/tests/ProjectTimeline.Tests/AgentTests/RetainedReconciliationLiveModelTests.cs) añaden un conflicto de reconciliación, dos casos aislados (regeneración y búsqueda compatible), un conflicto de pareja guiada y una decisión guiada de candidato. Usan datos sintéticos; un caso aislado usa base de datos en memoria, no PostgreSQL. Añaden llamadas de pago a la estimación de la guía anterior.

**Explicit_same_scope_negation_identifies_only_the_conflicting_fact**
```mermaid
flowchart LR
  A[Hechos opuestos] --> B[Agente de reconciliación] --> C[Conflicto e ID relacionado]
```
**Regeneration_preserves_identity_and_quotes_the_explicit_correction**
```mermaid
flowchart LR
  A[Candidato y corrección] --> B[Regeneración aislada] --> C[Mismo ID y hecho fundamentado]
```
**Compatible_draft_uses_scoped_search_without_invalidations_or_persistence**
```mermaid
flowchart LR
  A[Borrador y hecho aceptado] --> B[Reconciliación y búsqueda autorizada] --> C[Decisión sin mutación persistida]
```
**Opposing_virtual_claims_return_a_bound_conflict**
```mermaid
flowchart LR
  A[Hechos virtuales opuestos] --> B[Juez de pareja guiada] --> C[Conflicto vinculado]
```
**Already_covered_claim_resolves_with_bound_DATA_ids_and_no_questions**
```mermaid
flowchart LR
  A[Candidato vista y evidencia sintéticos] --> B[Decisión guiada] --> C[Decisión vinculada]
```

## Jueces de escenarios gestionados

La CLI pública selecciona una suite, captura respuestas faltantes y después evalúa esas mismas respuestas; no ofrece CLI separada solo humana o solo LLM. Además de extracción, validación y búsqueda, admite conciliación, conciliación aislada, regeneración y pareja guiada cuando sus CSV de escenarios están presentes en el congelado inicial. El primer uso de un test ID congela los CSV gestionados. Una entrada Human contiene inicialmente la respuesta sin calificación; LLM copia esa respuesta y añade Good/Bad y explicación. El humano anota después en el visor. Los fallos y casos sin modelo son huecos, no Bad automático. Los intentos fallidos previos requieren otro test ID, sin repetir gasto silenciosamente. Véanse [entrada CLI](../dotnet/src/ProjectTimeline.JudgeTestRunner/Program.cs), [ejecutor de hechos](../dotnet/src/ProjectTimeline.JudgeTestRunner/Facts/FactManagedRunner.cs), [ejecutor de búsqueda](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/SearchManagedRunner.cs) y [almacenamiento](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.cs).

Un escenario es una pregunta con material y expectativas, no la respuesta misma. Primero el agente evaluado produce una respuesta; después el juez del escenario evalúa esa respuesta capturada frente al material y la rúbrica. Human identifica la copia destinada a una anotación humana posterior, no un juicio humano ya realizado. El juicio del modelo y la valoración humana son observaciones separadas.

El juez de extracción compara fuente, anclas, respuesta y evidencia vinculada. El de validación evalúa candidatos indexados y admite rechazo o aclaración correctos; un lote vacío puede terminar sin respuesta de modelo. El de búsqueda juzga la respuesta capturada y su evidencia sin regenerarla. El contenido incrustado es dato no confiable. La [especificación detallada](../dotnet/docs/evaluation-comparison-es.md) explica vínculos, huecos y límites.

Ayuda sin red (puede requerir compilación/restauración):
```sh
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- --help
```
Los siguientes son **ejemplos de pago, no ejecutados para esta guía**. Búsqueda puede además acceder a PostgreSQL autorizado de solo lectura para respuestas faltantes: configure `ConnectionStrings__ProjectTimeline` privadamente y obtenga identificadores autorizados. Los GUID son ilustrativos.
```sh
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- extraction --test-id example --evaluations-root Evaluations
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- validation --test-id example --evaluations-root Evaluations
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- search --test-id example --evaluations-root Evaluations --actor-id 11111111-1111-1111-1111-111111111111 --timeline-id 22222222-2222-2222-2222-222222222222 --expected-project-id 33333333-3333-3333-3333-333333333333
```
La [ejecución solicitada](search-run-es.md) produjo archivos parciales y terminó con código 2 (13 capturas Human y 12 juicios LLM). Los comandos históricos `search-evaluate`, `search-judge`, `extract`, `validate`, `judge-extract` y `judge-validate` no son la interfaz pública actual. Consulte la [guía actual](../dotnet/src/ProjectTimeline.JudgeTestRunner/README-es.md).

## CSV y casos nuevos

Los nombres gestionados son [extracción](../Evaluations/extraction_evaluation_scenarios.csv), [validación](../Evaluations/fact_validation_evaluation_scenarios.csv) y [búsqueda](../Evaluations/search_facts_evaluation_scenarios.csv). Los CSV de hechos tienen `Number,Question,Category,Type,Input,Expected,SourceReferences,Assertions`: Input y Expected son JSON dentro de celdas CSV con comillas duplicadas. Input contiene fuente/candidatos/aclaraciones y Expected la rúbrica semántica. Validación requiere expectativas de candidatos; use las filas y el [formato tipado](../dotnet/docs/evaluation-comparison-es.md) como plantilla. `Number` es un identificador positivo único. El CSV actual de búsqueda usa el formato antiguo de **registro entero entrecomillado**, de cuatro columnas; también se acepta CSV convencional `Number,Question,Category,Type` con comillas CSV correctas.

Para casos nuevos, cree una raíz de evaluaciones aislada con los tres nombres de CSV esperados; adapte el correspondiente y conserve los demás necesarios para el congelado inicial. Use datos sintéticos no sensibles, JSON válido y una rúbrica significativa; no sustituya ejecuciones existentes. Elija otro test ID, obtenga autorización de coste/base de datos si corresponde, ejecute el comando con esa raíz e inspeccione salida y registros para detectar huecos. El ejecutor genera captura y juicio del modelo; no acepta una ruta CSV arbitraria. En búsqueda, una pregunta de cuatro columnas no es por sí sola verdad de referencia: establezca corpus autorizado y referencia humana aparte.

## Inspección y anotación

Una ejecución gestionada guarda los CSV congelados en `<evaluations-root>/<test-id>/` y, por suite, `human.jsonl`, `llm.jsonl`, `comparison.jsonl` y `run.log.json` dentro de `extraction/`, `verification/` o `search/`. Las suites adicionales tienen sus propios directorios cuando están incluidas. La comparación es una proyección derivada. En ejecuciones gestionadas nuevas, el registro es un manifiesto estable y el estado lógico posterior reside en registros inmutables de `.run-state/`; el manifiesto por sí solo no representa el estado actual. Conserve los archivos de roles, el manifiesto y el diario, y consulte el [código de almacenamiento](../dotnet/src/ProjectTimeline.Evaluation/EvaluationTestRun.cs) antes de modificar artefactos gestionados.

[EvaluationWeb](../dotnet/docs/evaluation-comparison-es.md) abre JSONL locales del servidor, no subidas. Con compilación actual y raíz existente:
```sh
dotnet run --no-build --no-restore --no-launch-profile --project dotnet/src/ProjectTimeline.EvaluationWeb/ProjectTimeline.EvaluationWeb.csproj -- --root Evaluations/JsonFiles --port 7733
```
Abra `http://127.0.0.1:7733` y navegue a un JSONL como [extracción histórica](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/extraction.jsonl). Las tarjetas se emparejan por Number. Edite Rating y explicación de Human o Correction y explicación de LLM; espere Saved. El visor modifica archivos y crea archivos de bloqueo: use una copia autorizada para explorar. Las métricas usan calificaciones originales emparejadas, no correcciones; sin Human calificado no hay acuerdo. El [ejemplo sintético](../evals/examples/evaluation-comparison.jsonl) muestra la interfaz, no calidad. El Input de archivos históricos puede haberse reconstruido posteriormente, sin nueva captura.
