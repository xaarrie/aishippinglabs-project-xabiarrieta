# Project Memory Timeline

Project Memory Timeline ayuda a responder **qué se sabe de un proyecto, de dónde procede ese conocimiento y cómo cambió con el tiempo**.

La información suele estar repartida entre conversaciones y documentos. Una afirmación nueva puede corregir otra anterior. La aplicación conserva las fuentes, extrae hechos fundamentados, permite revisar y corregir información y responde preguntas con citas y advertencias sobre la cobertura.

La base de conocimiento es PostgreSQL. La implementación principal utiliza **.NET y React**, con un framework común sobre Microsoft Agent Framework y herramientas de evaluación independientes. El entorno Python de la raíz corresponde a exploración, no a la aplicación principal.

Uno de los objetivos del proyecto es explorar la codificación autónoma y sus límites; consultá la [retrospectiva sobre desarrollo agéntico](documentation/agentic-development-es.md), incluida la excepción manual del framework.

[English](README.md)

Una entrada de la línea temporal contiene el material de origen; un hecho es una afirmación más pequeña extraída de él. Su procedencia permite volver a la fuente y revisar en qué se basa una respuesta, en lugar de confiar solo en que suene convincente.

## Recorrido para revisores

No se necesita una clave para inspeccionar código, escenarios o resultados existentes. Ejecutar agentes y jueces con modelos puede generar costes de OpenAI. Los ejemplos sintéticos no demuestran la calidad real del sistema.

- [Persistencia, correcciones y búsqueda](dotnet/docs/timeline-facts-es.md).
- [Pruebas de agentes](dotnet/tests/ProjectTimeline.Tests/AgentTests/README-es.md).
- [Ejecutor de jueces](dotnet/src/ProjectTimeline.JudgeTestRunner/README-es.md).
- [Aplicación de comparación](dotnet/docs/evaluation-comparison-es.md).
- [Monitorización](dotnet/docs/agent-telemetry-logfire-es.md).
- [Escenarios](Evaluations/).

## Ejecutar con Docker

Para iniciar localmente la aplicación y PostgreSQL en contenedores Linux, seguí la [guía de instalación y operación con Docker](installation/containers-es.md): configuración privada, arranque, salud, demo, pruebas y diagnóstico. Incluye comandos Compose directos para Windows sin Make y los límites de la verificación realizada.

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

El agente de búsqueda puede invocar una herramienta de solo lectura; la aplicación controla permisos, límites y validación de evidencia. El diagrama no implica que todos los agentes tengan herramientas. La extracción completada guarda hechos generados en borrador, no hechos efectivos ni trabajos de vectorización. La revisión y aceptación son pasos separados; los hechos históricos de extracción directa pueden ser efectivos si cumplen las reglas actuales.

## Organización

- [dotnet/ProjectTimeline.sln](dotnet/ProjectTimeline.sln): solución principal.
- [dotnet/src/](dotnet/src/): aplicaciones, agentes, persistencia y evaluadores.
- [dotnet/tests/](dotnet/tests/): pruebas automatizadas y pruebas de agentes habilitadas explícitamente.
- [dotnet/docs/](dotnet/docs/): documentación técnica existente.
- [Evaluations/](Evaluations/): escenarios y resultados de jueces.
- [notebooks/](notebooks/): exploración Python.
- [pyproject.toml](pyproject.toml) y [uv.lock](uv.lock): dependencias Python.
- [documentation/](documentation/): guías detalladas para revisores.

## Documentación detallada

Consultá el [índice completo de documentación](documentation/index-es.md) o la [guía de claves](installation/keys-es.md) para configurar credenciales.

- [Instalación y backup verificado](installation/README-es.md).
- [Diccionario de tablas y campos](documentation/database-es.md).
- [Agentes de revisión y reconciliación](documentation/review-agents-es.md).
- [Pruebas, jueces y nuevos CSV](documentation/agent-testing-es.md).
- [Monitorización y feedback](documentation/monitoring-es.md).
- [Las siete suites de jueces y sus artefactos](documentation/judge-runs-es.md).
- [Ejecución de búsqueda: resultados guardados y huecos](documentation/search-run-es.md).
- [Evidencia de evaluación humana y LLM](documentation/evaluation-evidence-es.md).
