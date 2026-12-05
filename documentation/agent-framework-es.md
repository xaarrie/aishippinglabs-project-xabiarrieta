# Framework común de agentes
[README](../README-es.md) · [English](agent-framework.md)

## Arquitectura

El proyecto envuelve Microsoft Agent Framework; no implementa un runtime LLM desde cero. Añade política de ejecución, admisión estructurada, seguimiento de herramientas, presupuestos y telemetría.

```mermaid
flowchart TD
    Domain[Agente de dominio y entrada validada] --> Wrapper[LocalCustomAgent o LocalCustomHarnessAgent]
    Wrapper --> Policy[Política y telemetría de aplicación]
    Wrapper --> Client[CustomOpenAIClient]
    Client --> Budget[Admisión y contabilidad]
    Budget --> SDK[Microsoft Agent Framework]
    SDK --> Model[Modelo OpenAI]
    SDK --> Tools[Herramientas explícitamente registradas]
```

Un agente es el componente configurado que trabaja con el modelo: sus instrucciones y herramientas registradas determinan qué tarea puede intentar. El wrapper es la capa de aplicación que lo rodea, no otro modelo. Ofrece un lugar común para aplicar política de ejecución y trazas, mientras cada agente de dominio determina sus entradas, salidas y herramientas.

Un harness es otra envoltura de ejecución que usan algunos agentes; aquí aplica el presupuesto ambiental en todas sus modalidades. La admisión consiste en comprobar que una entrada o respuesta cumple el contrato exigido antes de continuar. Pasar esos controles confirma reglas de formato y límites, no la verdad de la respuesta del modelo.

## Componentes y contratos

| Componente | Responsabilidad |
|---|---|
| [LocalCustomAgent reutilizable](../dotnet/src/ProjectTimeline.AgentFramework/LocalCustomAgent.cs) | Contiene AIAgent del SDK; delega creación y política mediante interfaces |
| [Wrapper BusinessLogic](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/LocalCustomAgent.cs) | Instala telemetría y política de presupuesto ambiental |
| [Wrapper harness](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/LocalCustomHarnessAgent.cs) | Aplica el presupuesto ambiental a sus tres modalidades de ejecución |
| [CustomOpenAIClient](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/CustomOpenAIClient.cs) | Crea agentes y añade admisión, contabilidad y telemetría nativa |
| [Presupuesto](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/AgentExecutionBudget.cs) | Límites opcionales de intentos, salida, contexto y tiempo |
| [Política de modelos](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/AgentModelPolicy.cs) | Identidad del modelo y constantes de admisión |

`Init` recibe nombre, modelo, instrucciones y herramientas antes de ejecutar. Las sobrecargas tipadas inferidas `RunAsync<T>(message)` y `RunAsync<T>(message, ct)` devuelven `AgentResponse<T>`. La explícita `RunAsync<T>(message, StructuredAgentRunOptions, ct)` devuelve `StructuredAgentResult<T>` con `Result` precalculado.

Para la sobrecarga estructurada explícita, tanto el wrapper estándar como el harness llaman al SDK no genérico para conservar el esquema suministrado y después comparten la extracción. La sobrecarga tipada inferida llama directamente a la ejecución tipada del SDK. La validación de admisión precede a la extracción; `ExtractAdmittedResult` opcional reutiliza una proyección admitida tras vincularla al agregado final, sin deserializarla dos veces. Se rechazan resultados inválidos/nulos. El [contrato técnico](../dotnet/src/ProjectTimeline.AgentFramework/README-es.md) detalla validación, cancelación y errores.

En el wrapper estándar, texto/tipado solicitan presupuesto de ejecución completo, pero la sobrecarga estructurada explícita no. El harness lo aplica a las tres. Los límites y validadores de dominio siguen siendo necesarios: las garantías no son intercambiables.

Los eventos de llamadas y resultados se emiten **después de completar exitosamente la respuesta**, en orden de mensajes y relacionados por identificador. No son callbacks en tiempo real. Cada agente decide sus herramientas: extracción/verificación no tienen; búsqueda expone una; optimización de revisiones registra varias de solo lectura.

## Aislamiento y límites

La búsqueda web del harness está deshabilitada. El aislamiento deshabilita memoria de archivos, skills, todo y proveedores de modo agente; acceso a archivos y agentes en segundo plano no están configurados. Esto no sustituye autorización ni validación de aplicación.

El constructor con clave explícita deshabilita reintentos SDK y fija 90 segundos de timeout de red. Clientes inyectados pueden reintentar internamente. Los presupuestos ambientales son opcionales; sin ámbito, la capa delega transparentemente. Los intentos fallidos cuentan. No se admite streaming acotado. Cancelar no garantiza detener la facturación.

La política actual nombra `gpt-5.6-luna` y configura 1.050.000/922.000/128.000 tokens de contexto/entrada/salida, con margen de admisión de 2.048. Son constantes de aplicación, **no una confirmación de disponibilidad del proveedor**. Las operaciones imponen límites inferiores. La inicialización recibe nombres de modelo; modelos desconocidos usan límites de entrada alternativos. Comprobá disponibilidad en tu cuenta antes de evaluar con coste.

## Juez opcional

[JudgeAgent](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/JudgeAgent.cs) crea un agente separado sin herramientas. Recibe salida previa, criterios y nombres/argumentos de llamadas formateados; ese formato no incluye resultados de herramientas. `JudgeFeedback` contiene `Criteria` y `Feedback`; cada criterio tiene `CriterionDescription`, `Passed`, `Judgement`. No se ejecuta automáticamente tras cada agente y no equivale al ejecutor de escenarios.

Por ejemplo, un llamador puede pedir al juez que evalúe si una extracción cumplió un criterio después de que el extractor responda. Ese feedback evalúa una ejecución; no acepta un hecho por sí solo. En cambio, el verificador semántico de extracción comprueba las afirmaciones propuestas contra la fuente congelada antes de finalizar. Ninguno garantiza que la conclusión del modelo sea correcta.

La optimización de revisiones tampoco es una mejora automática universal. [TimelineFactOptimizationAgent](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactOptimizationAgent.cs) utiliza harness aislado, respuestas estrictas, herramientas de lectura, acceso serializado al runner compartido y medición sin envío al proveedor.

## Monitorización común

[AgentTelemetryOptions](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Framework/AgentTelemetryOptions.cs) controla captura nativa de contenido, activada **por defecto**. El [host web](../dotnet/src/ProjectTimeline.UI.WebApi/Program.cs) llama a [AddLogfireTelemetry](../dotnet/src/ProjectTimeline.UI.WebApi/LogfireTelemetry.cs), que comparte política incluso sin exportación.

La exportación OTLP a Logfire es opcional y requiere endpoint y token. El host escucha fuentes de aplicación/nativas y aplica procesadores de privacidad antes de exportar. `Logfire__CaptureAgentContent=false` desactiva captura de contenido; no asumas que por sí solo elimina texto de excepciones SDK fuera de la frontera de exportación del host. Preguntas, respuestas y herramientas pueden contener información del proyecto. Revisá la [guía de monitorización](../dotnet/docs/agent-telemetry-logfire-es.md) antes de exportar.

Instrumentación disponible no significa que todos los ejecutables configuren exportador ni que todas las ejecuciones aparezcan en un dashboard. Aquí no se afirma una nueva verificación de dashboard o modelos reales.
