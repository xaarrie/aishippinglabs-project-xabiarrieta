# Índice de documentación

[English](index.md) · [README del proyecto](../README-es.md)

Empezá por [la aplicación](applications-es.md) → [ciclo de vida de hechos](../dotnet/docs/timeline-facts-es.md) → [base de datos](database-es.md) → [pruebas](agent-testing-es.md) → [resultados guardados](evaluation-evidence-es.md). Para instalar, consultá [instalación](../installation/README-es.md) y [claves](../installation/keys-es.md). Las llamadas a modelos pueden generar costes; los resultados guardados y ejemplos no son mediciones nuevas.

## Objetivo y experiencia del proyecto

- [Retrospectiva sobre desarrollo agéntico](agentic-development-es.md): experimento, recuperación y aprendizajes del autor.

## Aplicación y operación

| Guía | Propósito |
| --- | --- |
| [Aplicaciones](applications-es.md) | Pantallas, navegación y configuración. |
| [Instalación](../installation/README-es.md) | Preparación y restauración del backup. |
| [Contenedores](../installation/containers-es.md) | Arranque y operación con Docker. |
| [Dependencias](../installation/dependencies-es.md) | Requisitos de ejecución. |
| [Preparación de demo](../installation/demo-readiness-es.md) | Preparación y límites de la demo. |
| [Claves](../installation/keys-es.md) | Configurar credenciales y ajustes documentados. |
| [Sistema de diseño](../design/system-es.md) | Convenciones de interfaz. |
| [Base de datos](database-es.md) | Tablas y campos en el contexto de la aplicación. |
| [Simplificación de la UI](../dotnet/uisimplification.md) | Alcance acordado y estado registrado; no afirma un despliegue. |
| [Requisitos de búsqueda de grafo](../dotnet/grafsearchrequiremenest-es.md) | Propuesta, no una migración implementada. |

## Agentes y ciclo de vida de hechos

| Guía | Propósito |
| --- | --- |
| [Framework de agentes](agent-framework-es.md) | Ejecución compartida de agentes. |
| [Extracción y verificación](extraction-verification-es.md) | Extracción, comprobaciones semánticas y límites. |
| [Agentes de revisión](review-agents-es.md) | Orquestación de revisión y reconciliación. |
| [Agente de búsqueda](search-agent-es.md) | Recuperación y respuestas fundamentadas. |
| [Hechos de la línea temporal](../dotnet/docs/timeline-facts-es.md) | Ciclo de vida y procedencia. |
| [Flujo de entrada a hechos](../dotnet/docs/flujo-entrada-facts-es.md) · [original sin sufijo](../dotnet/docs/flujo-entrada-facts.md) | Recorrido histórico de procesamiento; ambos documentos están en español. |
| [Importación de documentos](../dotnet/docs/entry-document-import-es.md) | Importar documentos fuente. |
| [Aclaraciones de extracción](../dotnet/docs/entry-extraction-clarifications-es.md) | Resolver preguntas durante la extracción. |
| [API de aclaraciones](../dotnet/docs/fact-clarification-api-es.md) | Endpoints de aclaración de hechos. |
| [Inicializador de hechos](../dotnet/docs/facts-initializer-es.md) | Inicialización de hechos. |
| [Política de presupuesto](../dotnet/docs/fact-budget-policy-es.md) | Limitar el procesamiento de hechos. |
| [Evidencia de reconciliación](../dotnet/docs/fact-reconciliation-evidence-es.md) | Evidencia para reconciliar hechos. |
| [Reconciliación acotada por tokens](../dotnet/docs/token-bounded-reconciliation-es.md) | Reconciliar dentro del límite de tokens. |
| [Continuación de candidatos verificados](../dotnet/docs/verified-candidate-continuation-es.md) | Continuar el procesamiento de candidatos. |
| [Búsqueda agéntica de hechos](../dotnet/docs/agentic-fact-search-es.md) | Recuperación agéntica centrada en hechos. |
| [Búsqueda textual de hechos](../dotnet/docs/fact-fulltext-search-es.md) | Búsqueda de texto completo. |
| [Lotes de búsqueda de información](../dotnet/docs/information-search-batching-es.md) | Agrupar búsquedas de información. |
| [Recuperación de hechos desconocidos](../dotnet/docs/search-unknown-fact-recovery-es.md) | Tratar evidencia desconocida en búsqueda. |
| [API de búsqueda conversacional](../dotnet/docs/conversation-search-api-es.md) | Endpoints de búsqueda conversacional. |
| [Agente de extracción](../dotnet/docs/agents/extractionagent-es.md) | Detalles del agente extractor. |
| [Agente de optimización](../dotnet/docs/agents/optimizationagent-es.md) | Detalles del agente de optimización. |
| [Referencia del agente de búsqueda](../dotnet/docs/agents/searchagent-es.md) | Implementación del agente de búsqueda. |
| [Verificador semántico](../dotnet/docs/agents/semanticverifieragent-es.md) | Implementación del verificador. |
| [Contrato tipado del SDK](../dotnet/docs/sdk-typed-contract-es.md) | Límite tipado del SDK de agentes. |
| [Migración de modelo](../dotnet/docs/gpt56-luna-migration-es.md) | Contexto y restricciones de migración. |
| [Precios de modelos](../dotnet/docs/agent-model-pricing-es.md) | Configuración de costes de modelos. |
| [Monitorización](monitoring-es.md) | Telemetría operativa y feedback. |
| [Telemetría de agentes](../dotnet/docs/agent-telemetry-logfire-es.md) | Integración con Logfire. |

## Pruebas, evaluación y componentes

| Guía | Propósito |
| --- | --- |
| [Pruebas de agentes](agent-testing-es.md) | Pruebas, escenarios y jueces. |
| [README de pruebas de agentes](../dotnet/tests/ProjectTimeline.Tests/AgentTests/README-es.md) | Ejecución y límites de las pruebas. |
| [Ejecuciones de jueces](judge-runs-es.md) | Las siete suites y artefactos guardados. |
| [Ejecución de búsqueda](search-run-es.md) | Resultados guardados y huecos. |
| [Evidencia de evaluación](evaluation-evidence-es.md) | Interpretar valoraciones humanas y del modelo. |
| [Resultados históricos](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/findings-es.md) | Capturas anteriores y huecos de cobertura, no el último paquete. |
| [Comparación de evaluaciones](../dotnet/docs/evaluation-comparison-es.md) | Visor y formatos de evaluación. |
| [Ejecuciones de evaluación](../dotnet/docs/evaluation-test-runs-es.md) | Almacenamiento y ejecución gestionados. |
| [Componente de framework de agentes](../dotnet/src/ProjectTimeline.AgentFramework/README-es.md) | Uso del componente. |
| [Agentes de lógica de negocio](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/README-es.md) | Descripción de los agentes. |
| [Conversión de documentos](../dotnet/src/DocumentConversion/README-es.md) | Componente de conversión. |
| [Migraciones de base de datos](../dotnet/src/ProjectTimeline.Database/Migrations/README-es.md) | Guía de migraciones. |
| [Biblioteca de evaluación](../dotnet/src/ProjectTimeline.Evaluation/README-es.md) | Biblioteca de evaluación. |
| [Etiquetador de evaluación](../dotnet/src/ProjectTimeline.EvaluationLabeler/README-es.md) | Herramienta independiente de etiquetado. |
| [Ejecutor de jueces](../dotnet/src/ProjectTimeline.JudgeTestRunner/README-es.md) | Ejecución gestionada de jueces. |
| [Suites adicionales](../dotnet/src/ProjectTimeline.JudgeTestRunner/Additional/README-es.md) | Detalles de suites adicionales. |
| [Suites de hechos](../dotnet/src/ProjectTimeline.JudgeTestRunner/Facts/README-es.md) | Suites de evaluación de hechos. |
| [Calibración de búsqueda](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/README-es.md) | Calibración del juez de búsqueda. |
| [Captura de búsqueda](../dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Capture/README-es.md) | Captura de resultados de búsqueda. |
| [Componente de telemetría](../dotnet/src/ProjectTimeline.Telemetry/README-es.md) | Implementación de telemetría. |
| [Descargador de trazas](../dotnet/src/ProjectTimeline.LogfireTraceDownloader/README-es.md) | Descargar trazas de Logfire. |
