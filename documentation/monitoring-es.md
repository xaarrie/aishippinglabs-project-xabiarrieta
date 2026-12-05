# Monitorización y feedback
[English](monitoring.md) · [Inicio](../README-es.md) · [Pruebas](agent-testing-es.md)

El host web integra trazas OpenTelemetry con Logfire mediante OTLP HTTP/protobuf. La exportación está **desactivada salvo que se configuren endpoint y token**; la instrumentación compartida no demuestra que una ejecución haya llegado al panel. Véanse [configuración y privacidad](../dotnet/docs/agent-telemetry-logfire-es.md), [registro](../dotnet/src/ProjectTimeline.UI.WebApi/LogfireTelemetry.cs) y [framework](agent-framework-es.md).

```mermaid
flowchart LR
  U[Petición web autorizada] --> H[Raíz HTTP] --> S[Sesión de costes] --> A[Envoltura del agente]
  A --> N[Spans nativos de agente chat herramientas] --> P[Filtros de privacidad] --> O[Exportador OTLP por lotes] --> L[Panel del proyecto Logfire]
```

Una traza ayuda a seguir una ejecución mediante los spans registrados, por ejemplo una petición y una ejecución de agente. Es evidencia operativa de esa ejecución, no una valoración de calidad de un juez: ver la traza no demuestra que la respuesta sea correcta. A la inversa, la ausencia de una traza puede deberse a los límites de exportación o muestreo descritos abajo y no demuestra que el agente no se haya ejecutado.

## Configuración y acceso

Elija la región e inyecte `Logfire__Endpoint` como `https://logfire-eu.pydantic.dev/v1/traces` o `https://logfire-us.pydantic.dev/v1/traces`, y `Logfire__Token` mediante gestión privada de secretos. `Logfire__ServiceName` opcional vale por defecto `ProjectTimeline.WebApi`. La captura de contenido está **activada** por defecto; configure `Logfire__CaptureAgentContent=false` antes de trabajo sensible. No publique tokens ni datos de producción. Incluso con captura desactivada, otros suscriptores necesitan filtros equivalentes de excepciones. Configurar solo uno de endpoint y token impide el inicio. Un cambio requiere reinicio autorizado; el inicio habitual también inicializa la base de datos.

Acceda con una cuenta autorizada de su organización al proyecto Logfire asociado al token y seleccione el servicio configurado. Tras una petición aprobada, busque `HTTP request` → `agent.session` → `agent.run`/`agent.harness.run` → `invoke_agent`, `chat` y `execute_tool` cuando existan. **No se verificaron** el acceso al panel ni la entrega real. El muestreo, la exportación desactivada y los spans eliminados pueden producir huecos. No se afirma exportación de métricas o logs, ni trazado de base de datos o HTTP saliente. Con captura activada pueden exportarse prompts, respuestas y herramientas; el filtro no detecta secretos en el contenido.

**Marcador de imagen:** añadir manualmente una captura autorizada y anonimizada del panel o traza; no se proporciona ninguna.

## Cobertura y procesamiento

El host web comparte la política de captura entre extracción, verificación semántica, revisión y Search Facts. Las envolturas estándar y harness generan spans y sesiones automáticas de coste; consumidores directos como JudgeAgent tienen spans nativos pero no una envoltura/sesión inventada. Otros ejecutables necesitan su propio exportador; clientes directos y streaming no se contabilizan automáticamente. `agent.session` informa de llamadas, tokens y coste estimado cuando se conocen; precio o uso desconocido no significa cero y una estimación no es factura. Fuera de Development, el muestreo basado en padre conserva decisiones anteriores. Fuera de Development, procesadores de listas permitidas filtran metadatos HTTP y nativos antes de exportar; eventos o enlaces inseguros pueden provocar el descarte de spans completos. Detalles y pruebas offline con transporte simulado en la [guía de telemetría](../dotnet/docs/agent-telemetry-logfire-es.md).

### Límite de trazado en Development

En `Development`, el host web muestrea hijos de padres no muestreados y conserva nombres, atributos, eventos, enlaces y detalles de excepciones HTTP y nativos sujetos al límite de exportación. Al iniciar, sustituye en todo el proceso los límites OpenTelemetry de atributos, eventos, enlaces y longitud de valores por `Int32.MaxValue`, incluso si hay límites externos menores; esto afecta a otra telemetría del proceso Development. Producción no modifica estas variables.

Antes del envío, un límite HTTP/protobuf basado en el esquema oculta credenciales configuradas y campos y patrones conocidos, incluido JSON anidado. No es un detector general de secretos: use **solo datos sintéticos sin credenciales**. Peticiones de más de 8 MiB, campos protobuf desconocidos, codificaciones no admitidas, bytes de atributos no UTF-8 y cadenas de conexión configuradas malformadas se rechazan; el host registra un aviso genérico. La captura no es ilimitada ni garantiza detectar secretos desconocidos. La verificación independiente de seguridad y la entrega real siguen pendientes.

### Ejecutor independiente de jueces

El [ejecutor de jueces](../dotnet/src/ProjectTimeline.JudgeTestRunner/README-es.md) usa un proveedor opcional independiente y no inicia WebApi. Configure `Logfire__Endpoint` y `Logfire__Token` de escritura; no utiliza la clave de lectura. Sus spans cubren ejecución, suite, caso y fases reales de captura y juicio, con un identificador generado y metadatos limitados en lugar del ID de prueba o rutas privadas. Un rechazo de presupuesto conocido puede incluir el contador, la solicitud y el límite medidos; la ausencia de una medición no establece la causa. Development usa el mismo límite serializado que rechaza datos inseguros y los límites globales de inicio; use solo datos sintéticos. El ejecutor solo habilita la captura de contenido de agentes en Development, según su configuración de captura; en otros entornos permanece desactivada. El vaciado y cierre son de mejor esfuerzo y no se ha verificado la entrega real.

## Feedback y datasets

La generación de hechos tiene mecanismos explícitos de feedback y revisión; véanse [pruebas de feedback](../dotnet/tests/ProjectTimeline.Tests/TimelineFactGenerationFeedbackTests.cs) y [guía de aplicación](applications-es.md). Esto demuestra mecanismos de aplicación, no un panel de feedback Logfire verificado ni una evaluación humana completada. El visor de comparación guarda por separado calificaciones Human y correcciones LLM en JSONL; véase la [guía de pruebas](agent-testing-es.md). No se ha encontrado evidencia de una canalización automática que convierta logs de monitorización en un dataset de verdad de referencia y ejecute evaluaciones. Esa bonificación queda sin demostrar.

**Marcador de imagen:** añadir manualmente un ejemplo autorizado y anonimizado de feedback o detalle de traza.
