# Project Memory Timeline

Project Memory Timeline ayuda a responder **qué se sabe de un proyecto, de dónde procede ese conocimiento y cómo cambió con el tiempo**.

La información suele estar repartida entre conversaciones y documentos. Una afirmación nueva puede corregir otra anterior. La aplicación conserva las fuentes, extrae hechos fundamentados, permite revisar y corregir información y responde preguntas con citas y advertencias sobre la cobertura.

La base de conocimiento es PostgreSQL. La implementación principal utiliza **.NET y React**, con un framework común sobre Microsoft Agent Framework y herramientas de evaluación independientes. El entorno Python de la raíz corresponde a exploración, no a la aplicación principal.

[English](README.md)

## Recorrido para revisores

No se necesita una clave para inspeccionar código, escenarios o resultados existentes. Ejecutar agentes y jueces con modelos puede generar costes de OpenAI. Los ejemplos sintéticos no demuestran la calidad real del sistema.

- [Persistencia, correcciones y búsqueda](dotnet/docs/timeline-facts.md).
- [Pruebas de agentes](dotnet/tests/ProjectTimeline.Tests/AgentTests/README.md).
- [Ejecutor de jueces](dotnet/src/ProjectTimeline.JudgeTestRunner/README.md).
- [Aplicación de comparación](dotnet/docs/evaluation-comparison.md).
- [Monitorización](dotnet/docs/agent-telemetry-logfire.md).
- [Escenarios](Evaluations/).

## Guía de aplicaciones

[Aplicaciones, pantallas, navegación y configuración](documentation/applications-es.md).

## Guías de agentes

- [Framework común](documentation/agent-framework-es.md): SDK, ejecución tipada, jueces opcionales y telemetría.

- [Extracción y verificación semántica](documentation/extraction-verification-es.md): contratos, aclaraciones y límites.
- [Agente de búsqueda](documentation/search-agent-es.md): herramienta, recuperación, citas y presupuestos.

## Flujo conceptual

```mermaid
flowchart LR
    U[Documentos y conversaciones] --> E[Entradas]
    E --> X[Extracción y verificación]
    X --> K[(Hechos y procedencia en PostgreSQL)]
    R[Revisión y correcciones explícitas] --> K
    Q[Pregunta] --> S[Recuperación autorizada]
    K --> S
    S --> A[Respuesta con citas y advertencias]
```

El agente de búsqueda puede invocar una herramienta de solo lectura; la aplicación controla permisos, límites y validación de evidencia. El diagrama no implica que todos los agentes tengan herramientas. Las revisiones pendientes todavía no cambian los hechos efectivos.

## Organización

- [dotnet/ProjectTimeline.sln](dotnet/ProjectTimeline.sln): solución principal.
- [dotnet/src/](dotnet/src/): aplicaciones, agentes, persistencia y evaluadores.
- [dotnet/tests/](dotnet/tests/): pruebas automatizadas y pruebas de agentes habilitadas explícitamente.
- [dotnet/docs/](dotnet/docs/): documentación técnica existente.
- [Evaluations/](Evaluations/): escenarios y resultados de jueces.
- [evals/](evals/): ejemplos y ejecuciones; distinguir datos sintéticos y resultados medidos.
- [notebooks/](notebooks/): exploración Python.
- [pyproject.toml](pyproject.toml) y [uv.lock](uv.lock): dependencias Python.
- [documentation/](documentation/): guías detalladas para revisores.

## Documentación detallada

- [Instalación y backup verificado](installation/README-es.md).
- [Diccionario de tablas y campos](documentation/database-es.md).
- [Agentes de revisión y reconciliación](documentation/review-agents-es.md).
- [Pruebas, jueces y nuevos CSV](documentation/agent-testing-es.md).
- [Monitorización y feedback](documentation/monitoring-es.md).
- [Ejecución de búsqueda: resultados parciales](documentation/search-run-es.md).
- [Evidencia y rúbrica](documentation/evaluation-evidence-es.md).

## Resultados sin clave API

La ejecución solicitada generó **13 respuestas Human y 12 juicios LLM**, pero terminó con **código 2** y está incompleta. Los 12 juicios registrados son Good; **no constituyen una medida de precisión**. No hay etiquetas humanas todavía. La [guía de ejecución](documentation/search-run-es.md) explica cómo abrir la comparación.

Resultados históricos: extracción 23 Good/6 Bad entre 29 capturas; verificación 27 Good/18 Bad entre 45 capturas. Son juicios de modelo, no acuerdo humano ni precisión del corpus completo. Consultá [procedencia y exclusiones](documentation/evaluation-evidence-es.md).

El backup se restauró en una base nueva del host existente: **11 entradas y 134 hechos**. No se verificó instalación completa en máquina limpia ni acceso de un nuevo revisor a las cuentas restauradas. Los adjuntos están fuera del archivo de base.

## Estado y autoevaluación

Estimación condicionada: **13–17/32**, según interpretación de la rúbrica y evidencia efectiva de dashboard/reproducibilidad. Consultá el [desglose](documentation/evaluation-evidence-es.md). No se atribuyen bonos no demostrados por evaluación manual, ground truth humano, ajuste de recuperación, conversión de logs, Compose completo o CI.

Las guías incluyen contratos enlazados y diccionario de 21 tablas; no son una prueba formal de todas las reglas de aplicación. La evaluación de búsqueda sigue parcial por un fallo con diagnóstico oculto. No se reintentó para ocultarlo. Faltan video/capturas de demostración e imágenes del dashboard. Los diagramas Mermaid están incluidos en Markdown; no requieren draw.io.

La rúbrica menciona expresamente Python; no se debe atribuir automáticamente ese crédito a la aplicación .NET. Disponer de búsqueda híbrida tampoco demuestra por sí solo que sea la mejor estrategia.
