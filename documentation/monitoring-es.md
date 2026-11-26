# Monitorización y feedback
[English](monitoring.md) · [Inicio](../README-es.md) · [Pruebas](agent-testing-es.md)

El host web integra trazas OpenTelemetry con Logfire mediante OTLP HTTP/protobuf. La exportación está **desactivada salvo que se configuren endpoint y token**; la instrumentación compartida no demuestra que una ejecución haya llegado al panel. Véanse [configuración y privacidad](../dotnet/docs/agent-telemetry-logfire.md), [registro](../dotnet/src/ProjectTimeline.UI.WebApi/LogfireTelemetry.cs) y [framework](agent-framework-es.md).

```mermaid
flowchart LR
  U[Petición web autorizada] --> H[Raíz HTTP] --> S[Sesión de costes] --> A[Envoltura del agente]
  A --> N[Spans nativos de agente chat herramientas] --> P[Filtros de privacidad] --> O[Exportador OTLP por lotes] --> L[Panel del proyecto Logfire]
```

## Configuración y acceso

Elija la región e inyecte `Logfire__Endpoint` como `https://logfire-eu.pydantic.dev/v1/traces` o `https://logfire-us.pydantic.dev/v1/traces`, y `Logfire__Token` mediante gestión privada de secretos. `Logfire__ServiceName` opcional vale por defecto `ProjectTimeline.WebApi`. La captura de contenido está **activada** por defecto; configure `Logfire__CaptureAgentContent=false` antes de trabajo sensible. No publique tokens ni datos de producción. Incluso con captura desactivada, otros suscriptores necesitan filtros equivalentes de excepciones. Configurar solo uno de endpoint y token impide el inicio. Un cambio requiere reinicio autorizado; el inicio habitual también inicializa la base de datos.

Acceda con una cuenta autorizada de su organización al proyecto Logfire asociado al token y seleccione el servicio configurado. Tras una petición aprobada, busque `HTTP request` → `agent.session` → `agent.run`/`agent.harness.run` → `invoke_agent`, `chat` y `execute_tool` cuando existan. **No se verificaron** el acceso al panel ni la entrega real. El muestreo, la exportación desactivada y los spans eliminados pueden producir huecos. No se afirma exportación de métricas o logs, ni trazado de base de datos o HTTP saliente. Con captura activada pueden exportarse prompts, respuestas y herramientas; el filtro no detecta secretos en el contenido.

**Marcador de imagen:** añadir manualmente una captura autorizada y anonimizada del panel o traza; no se proporciona ninguna.

## Cobertura y procesamiento

El host web comparte la política de captura entre extracción, verificación semántica, revisión y Search Facts. Las envolturas estándar y harness generan spans y sesiones automáticas de coste; consumidores directos como JudgeAgent tienen spans nativos pero no una envoltura/sesión inventada. Otros ejecutables necesitan su propio exportador; clientes directos y streaming no se contabilizan automáticamente. `agent.session` informa de llamadas, tokens y coste estimado cuando se conocen; precio o uso desconocido no significa cero y una estimación no es factura. El muestreo basado en padre conserva decisiones anteriores. Antes de exportar, procesadores de listas permitidas filtran metadatos HTTP y nativos; eventos/enlaces inseguros pueden provocar el descarte de spans completos. Detalles y pruebas offline con transporte simulado en la [guía de telemetría](../dotnet/docs/agent-telemetry-logfire.md).

## Feedback y datasets

La generación de hechos tiene mecanismos explícitos de feedback y revisión; véanse [pruebas de feedback](../dotnet/tests/ProjectTimeline.Tests/TimelineFactGenerationFeedbackTests.cs) y [guía de aplicación](applications-es.md). Esto demuestra mecanismos de aplicación, no un panel de feedback Logfire verificado ni una evaluación humana completada. El visor de comparación guarda por separado calificaciones Human y correcciones LLM en JSONL; véase la [guía de pruebas](agent-testing-es.md). No se ha encontrado evidencia de una canalización automática que convierta logs de monitorización en un dataset de verdad de referencia y ejecute evaluaciones. Esa bonificación queda sin demostrar.

**Marcador de imagen:** añadir manualmente un ejemplo autorizado y anonimizado de feedback o detalle de traza.
