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

## Estado y autoevaluación

La documentación está en elaboración. Aún no se han verificado la reproducción de la instalación, restauración del backup, diccionarios completos, resultados actuales ni puntuación final.

La rúbrica menciona expresamente Python; no se debe atribuir automáticamente ese crédito a la aplicación .NET. Disponer de búsqueda híbrida tampoco demuestra por sí solo que sea la mejor estrategia.
