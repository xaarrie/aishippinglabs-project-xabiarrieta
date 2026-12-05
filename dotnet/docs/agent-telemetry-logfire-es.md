# Exportar ejecuciones de agentes y costes de operaciones a Logfire

[Inicio](../../README-es.md) · [English](agent-telemetry-logfire.md)

La Web API puede exportar raíces mínimas de servidor HTTP, spans nativos de agente/chat/herramientas y el resumen final de tokens/coste de una operación mediante OTLP HTTP/protobuf. **La captura de contenido de conversaciones y herramientas está ACTIVADA por defecto, también en producción. Define `Logfire__CaptureAgentContent=false` para desactivarla.** La exportación en sí permanece **desactivada sin endpoint y token**. El host gestiona el arranque, vaciado y liberación del proveedor; la contabilidad funciona sin Logfire ni listener.

**Advertencia de privacidad:** las exportaciones configuradas revelan preguntas, respuestas, instrucciones, definiciones de herramientas, argumentos/resultados e identificadores visibles para el SDK. No se puede garantizar la ausencia de secretos o datos personales incluidos en ese contenido: la divulgación del contenido de conversaciones/herramientas es intencionada. El filtrado de metadatos de credenciales/HTTP/excepciones no detecta secretos en el contenido. Restringe el acceso al proyecto y la retención; desactiva la captura antes de ejecutar conversaciones sensibles.

## Configuración rápida

1. Elige explícitamente la región del proyecto Logfire. Usa su endpoint completo de trazas:
   - UE: `https://logfire-eu.pydantic.dev/v1/traces`
   - EE. UU.: `https://logfire-us.pydantic.dev/v1/traces`
2. Inyecta externamente los siguientes ajustes. Proporciona el token de escritura del proyecto mediante el gestor de secretos del despliegue o inyección privada de entorno, nunca en archivos fuente, argumentos/historial de shell, salida capturada, appsettings ni configuración de lanzamiento.

   | Clave de configuración | Variable de entorno | Valor |
   | --- | --- | --- |
   | `Logfire:Endpoint` | `Logfire__Endpoint` | Uno de los endpoints regionales completos anteriores; necesario para habilitar la exportación. |
   | `Logfire:Token` | `Logfire__Token` | Token de escritura bruto; necesario para habilitar la exportación. **No** antepongas `Bearer`. |
   | `Logfire:ServiceName` | `Logfire__ServiceName` | Etiqueta de servicio opcional no sensible; por defecto `ProjectTimeline.WebApi` si falta o está vacía. |
   | `Logfire:CaptureAgentContent` | `Logfire__CaptureAgentContent` | Booleano, **por defecto `true`**. `false` explícito restablece la exportación nativa privada de cargas útiles. No habilita por sí solo la exportación. |

3. Cargar código o configuración modificados requiere reiniciar el host. Obtén aprobación explícita antes de iniciar o reiniciar una Web API en ejecución; las comprobaciones sin conexión no la reinician. Con aprobación y los ajustes habituales de base de datos, autenticación y aplicación ya configurados, inicia desde la raíz del repositorio:

   ```sh
   dotnet run --project dotnet/src/ProjectTimeline.UI.WebApi/ProjectTimeline.UI.WebApi.csproj --no-launch-profile
   ```

   El arranque normal sigue inicializando la base de datos; la telemetría no evita esos requisitos. Una acción de agente aprobada explícitamente puede invocar un modelo de pago. No la invoques solo para verificar la configuración.
4. Después de una ejecución de agente HTTP aprobada, busca en Logfire el servicio configurado, un span de servidor `HTTP request` y sus descendientes `agent.run` o `agent.harness.run`. Un wrapper ordinario o de harness produce automáticamente un resumen `agent.session` alrededor de la ejecución cuando no hay sesión activa; las sesiones explícitas del llamador son responsables del agregado entre ejecuciones. La entrega real requiere credenciales válidas y acceso de red; las pruebas sin conexión siguientes no demuestran la aceptación por Logfire.

## Agrupar varios agentes en una sesión de costes

1. Inicializa los agentes normalmente, antes o dentro de la operación. `AgentCostSession.Start()` usa el [catálogo integrado fechado en USD](agent-model-pricing-es.md). Para sustituirlo, proporciona un diccionario explícito de tarifas de entrada/salida **decimales por millón de tokens** y una tarifa opcional de entrada en caché, todas en una moneda. Un diccionario explícito, incluso vacío, es la fuente de autoridad; otras monedas necesitan tarifas explícitas, sin conversión implícita.
2. Inicia una `AgentCostSession` explícita que abarque todo el trabajo esperado de la operación. Usa un **`Guid` opaco** generado o confiable, nunca un nombre de cliente ni un identificador derivado de un prompt. La moneda debe tener tres letras mayúsculas (por ejemplo, `USD`); el ámbito no convierte monedas.
3. Lee instantáneas inmutables según sea necesario. Libera en orden LIFO después de esperar cada llamada; la liberación congela la instantánea final y detiene el span de sesión exactamente una vez.

```csharp
using ProjectTimeline.BusinessLogic.Agents.Framework;

static async Task<AgentCostSnapshot> RunOperationAsync(
    ICustomAgent firstAgent,             // Already initialized through the shared factories.
    ICustomAgent secondAgent,
    string input,
    IReadOnlyDictionary<string, AgentTokenPricing> externallyConfiguredPrices,
    Guid opaqueOperationId,
    string currency)
{
    var session = AgentCostSession.Start(
        externallyConfiguredPrices, opaqueOperationId, currency);
    using (session)
    {
        var first = await firstAgent.RunAsync(input);
        await secondAgent.RunAsync(first.Text);
        var progress = session.GetSnapshot(); // Point-in-time totals; IsDisposed is false here.
        // Check progress.Totals.IsEstimatedCostComplete before treating cost as a full estimate.
    }
    return session.GetSnapshot(); // Final frozen totals, also summarized on agent.session.
}
```

Construye cada entrada configurada externamente como
`new AgentTokenPricing(inputRatePerMillion, outputRatePerMillion, cachedInputRatePerMillion)`
bajo el **ID exacto de modelo del proveedor**. Las tarifas deben ser no negativas; no sustituyas por cero una tarifa ausente. La sesión copia el diccionario, por lo que las ediciones posteriores del llamador no pueden cambiar sus precios. `Start` puede generar el ID opaco cuando se omite su `sessionId` opcional; la moneda predeterminada es `USD`. `AgentCostSession.Current` fluye por la ejecución asíncrona, no por el estado global del proceso. Las sesiones anidadas atribuyen llamadas al ámbito más interno, restauran su padre al liberarse y no agregan los costes hijos al padre.

### Reglas y límites de contabilidad

| Tema | Contrato |
| --- | --- |
| Límite del proveedor | `CreateAgent` y `CreateHarnessAgent` instalan el seguimiento de uso inmediatamente alrededor de clientes del SDK o inyectados, antes de la agregación de herramientas del SDK. Cada llamada real al proveedor basada en tareas cuenta una vez, incluido cada turno de herramienta. El uso agregado de `AgentResponse` nunca se suma de nuevo. La validación estructurada queda fuera de este límite de seguimiento. |
| Mapeo exacto de modelo | Prevalece un `ModelId` no vacío de la respuesta, incluso sin precio. Solo un ID de respuesta ausente recurre al modelo solicitado/configurado. La coincidencia distingue mayúsculas; no hay alias ni búsqueda aproximada. |
| Coste conocido frente a completo | `KnownEstimatedCost` suma solo componentes con precio calculable; puede ser cero con coste desconocido. `EstimatedTotalCost` admite null y solo representa una estimación completa cuando `IsEstimatedCostComplete` es true. Ninguno es una factura. Las entradas ausentes del catálogo son desconocidas, incluso para una llamada de cero tokens. |
| Tokens y subconjuntos | Entrada y salida se cobran una vez. La entrada en caché es un subconjunto de la entrada; una tarifa de caché distinta necesita un recuento válido notificado. El razonamiento es un subconjunto de la salida, nunca un cargo adicional. Los subconjuntos opcionales ausentes no se inventan como cero. |
| Uso parcial y fallos | Los totales ausentes, negativos, contradictorios o desbordados siguen siendo null/incompletos, no cero. Los componentes válidos conocidos aún pueden aportar coste parcial. Una excepción/cancelación del proveedor cuenta como llamada de uso/coste desconocido, pues puede haberse facturado. Un rechazo de validación estructurada posterior a una respuesta conserva su uso observado. Cancelar antes de llegar al proveedor no añade llamada. Si falta el total de tokens notificado, el uso puede estar incompleto aunque una entrada/salida válida permita una estimación completa del coste. |
| Ciclo de vida | Los wrappers ordinarios/de harness sin ámbito poseen una sesión durante la ejecución esperada y la detención del wrapper, incluidos errores/cancelación. Los wrappers anidados la reutilizan. Los ámbitos explícitos del llamador permanecen sin liberar y son la fuente de autoridad entre ejecuciones; espera todo el trabajo antes de liberar en LIFO en el flujo lógico creador. La liberación temprana congela la información incompleta en curso e ignora resultados tardíos. No se añade persistencia, recuperación tras reinicio ni límite automático de DI/operación de negocio. |
| Clientes en bruto y streaming | El getter público `GetChatClient` conserva su comportamiento y la identidad del cliente inyectado; las llamadas en bruto a través de él no tienen seguimiento. Los consumidores en bruto pueden instalar explícitamente un `UsageTrackingChatClient` en el límite del proveedor. El streaming delega sin cambios y **no tiene seguimiento**; las ejecuciones ordinarias/de harness/estructuradas basadas en tareas usan la ruta sin streaming con seguimiento. |

### Span final de sesión

Con un listener, `agent.session` comienza en `Start` y termina en `Dispose`, incluidas operaciones sin llamadas al proveedor. Conserva cualquier padre de solicitud del entorno y es padre de los spans de ejecución de wrappers durante toda la operación. El host ya registra su fuente, `ProjectTimeline.Agents`; no hace falta configuración adicional. Sin listener o si el muestreo descarta el span, la contabilidad sigue funcionando. La exportación sigue sujeta al muestreo y al vaciado/ciclo de vida del host.

Cada atributo de resumen usa el prefijo `agent.session.`:

| Atributos (sufijos) | Tipo y significado |
| --- | --- |
| `id`, `currency` | Texto GUID opaco y una única moneda validada. |
| `call_count`, `in_flight_call_count`, `unknown_usage_call_count`, `unknown_cost_call_count` | Totales enteros de llamadas. Las llamadas en curso se separan de las completadas con uso/coste desconocido. |
| `input_tokens`, `output_tokens`, `total_tokens`, `cached_input_tokens`, `reasoning_tokens` | Enteros, emitidos solo cuando se conocen. |
| `known_estimated_cost`, `estimated_total_cost` | Doubles numéricos, emitidos solo si no son null. El coste parcial conocido debe leerse junto con los indicadores de integridad; no es un coste completo desconocido sustituido por cero. |
| `usage_complete`, `estimated_cost_complete` | Indicadores booleanos; los totales incompletos no deben interpretarse como facturación completa. |

Todos los cálculos e instantáneas usan aritmética decimal. Los atributos de trazas OTLP no tienen escalar decimal, por lo que los costes exportados se convierten a doubles IEEE-754: son posibles el redondeo binario y la pérdida de precisión, especialmente con valores grandes. No se emiten cadenas de coste dependientes de configuración regional. El resumen excluye claves de precios de modelos, cadenas arbitrarias de configuración/proveedor, cargas útiles y detalles de excepciones. Una sesión vacía tiene legítimamente totales completos de cero; la ausencia de uso/precios no.

## Comportamiento de configuración

- Endpoint y token ausentes/vacíos: solo se registra la política inmutable de captura, no un proveedor, listener o exportador OpenTelemetry. No se crea un colector localhost predeterminado. El nombre del servicio o ajuste de captura por sí solo no habilita la exportación.
- Una instantánea inmutable `AgentTelemetryOptions` controla tanto la instrumentación nativa como el filtrado de exportación. Extracción/verificador, revisión y Search Facts reciben la misma política del host; una modificación posterior de configuración no divide su comportamiento. Aplicar un ajuste modificado requiere un reinicio aprobado por el usuario.
- Solo hay endpoint o token: el arranque falla con un error fijo de configuración sin imprimir los valores proporcionados.
- Endpoint/token inválido: el arranque falla antes del registro. Solo se aceptan endpoints HTTPS de UE/EE. UU. con `/v1/traces`, el puerto HTTPS predeterminado y sin información de usuario, consulta ni fragmento. Se rechazan URL base y barras finales.
- Los tokens pueden contener letras ASCII, dígitos, guiones bajos, guiones y puntos. El exportador envía `Authorization=<write-token>` directamente; no añade el esquema Bearer. Se rechazan delimitadores de listas de cabeceras, espacios y saltos de línea.
- Los endpoints HTTP/protobuf programáticos se usan **tal cual**: `/v1/traces` no se añade automáticamente. Esto difiere del comportamiento genérico de entorno de URL base OTLP. `Logfire:*` proporciona explícitamente endpoint de trazas, protocolo, autenticación y nombre de servicio; los valores genéricos `OTEL_EXPORTER_OTLP_*` no sustituyen la configuración de activación explícita.
- No se instalan variables de entorno del proceso ni sustituciones del muestreador. El muestreador predeterminado basado en padres registra raíces HTTP nuevas y conserva la intención de muestreo W3C entrante: los padres muestreados conservan sus ID de traza/padre; los no muestreados suprimen las exportaciones HTTP, de agente y de sesión, no la contabilidad. ASP.NET trata padres mal formados como raíces nuevas. Un muestreador `AlwaysOn` incondicional anularía la intención aguas arriba y no es la solución. Mantén los ajustes estándar del muestreador, nombres de servicio y atributos de recursos configurados externamente bajo control confiable del despliegue y sin secretos.

## Qué se captura y qué no

El host registra `ProjectTimeline.Agents` (`AgentTelemetry.SourceName`), la fuente exacta `ProjectTimeline.Agents.Native` (`AgentTelemetry.NativeSourceName`) e instrumentación mínima de raíz de servidor HTTP ASP.NET. Instrumentar la raíz permite al muestreo predeterminado basado en padres registrar descendientes de agentes en lugar de heredar un padre HTTP local no registrado. Los spans de wrappers cubren sobrecargas de ejecución de `LocalCustomAgent` y ejecuciones de `LocalCustomHarnessAgent`, incluidas validación estructurada, errores y cancelación. Conservan la relación de padres del entorno y solo exportan metadatos permitidos: etiquetas de agente/modelo, tipo de wrapper/ejecución, resultado y tipo de error.

Ambas factorías compartidas establecen explícitamente `EnableSensitiveData` del SDK desde la política inmutable: **true por defecto**, false solo cuando se solicita. Con captura activada, los valores nativos de conversaciones/herramientas se conservan completos, sin resumir ni reconstruir. Solo están disponibles los datos proporcionados por el SDK; el razonamiento oculto del modelo no disponible no se garantiza ni se inventa.

Con `Logfire__CaptureAgentContent=false`, se eliminan etiquetas de contenido e ID y se generalizan etiquetas como se describe abajo. Este indicador por sí solo no basta: el texto de excepciones del SDK sigue llegando a actividades brutas, por lo que el host sanitiza spans nativos **antes** del procesamiento por lotes/exportación en ambos modos. Otros consumidores suscritos a la fuente nativa necesitan un límite equivalente; no la exportes directamente.

Los llamadores fuera del host también capturan por defecto. Desactiva explícitamente por cliente, por ejemplo `new CustomOpenAIClient(chatClient, isolateHarnessFacilities: false, telemetryOptions: new AgentTelemetryOptions(false))`. Los constructores existentes sin argumentos y con credenciales conservan sus firmas y usan el mismo valor predeterminado true. La identidad de `GetChatClient` inyectado en bruto no cambia; no se decora silenciosamente.

Los consumidores directos de factorías de agentes, incluido `JudgeAgent`, reciben spans nativos `invoke_agent`/`chat` y **contabilidad bajo una sesión activa**, pero no se inventa para ellos un span de wrapper `agent.run`. Las llamadas en bruto a `GetChatClient` y el streaming siguen sin seguimiento salvo que se decore explícitamente un cliente en bruto basado en tareas como se describió antes. No hay exportación de métricas o logs, instrumentación HTTP saliente/cliente/base de datos/embeddings ni trazado SignalR/Blazor. Otros hosts deben registrar su propio proveedor de trazas si desean exportar.

### Árbol de operaciones nativas y límite de privacidad

Las pruebas sin conexión con Agent Framework **1.24.0** instalado y bucles reales de herramientas con clientes simulados observan este árbol sanitizado tanto para wrappers ordinarios como de harness:

```text
HTTP request                         # When invoked through HTTP
└─ agent.session                     # Automatic for wrappers, or explicit caller scope
   └─ agent.run / agent.harness.run   # Wrapper, including structured validation
      └─ invoke_agent                # Native SDK agent invocation
         ├─ chat                     # First actual provider call
         ├─ execute_tool             # Actual function invocation, when requested
         └─ chat                     # Next actual provider call
```

Sin wrapper ni sesión explícita, los spans nativos dependen directamente de la actividad del entorno (o forman una raíz), sin agregado automático de costes. `JudgeAgent` y los consumidores directos de factorías siguen esa regla. Los spans de herramientas son hermanos de los spans de chat del proveedor, no se infieren de mensajes de respuesta completados. Las ejecuciones estructuradas conservan este árbol nativo; la validación ocurre después de la invocación nativa y un rechazo se registra en el wrapper externo, no retroactivamente en un span nativo satisfactorio.

| Detalle | Comportamiento observado / política de exportación |
| --- | --- |
| Factoría ordinaria | `UseOpenTelemetry` establece explícitamente `EnableSensitiveData` al valor compartido de captura y activa la ranura diferida de chat del SDK por debajo de la agregación de herramientas. |
| Factoría de harness | Deshabilita el wrapper de fuente predeterminada con `DisableOpenTelemetry = true`; instala explícitamente `OpenTelemetryChatClient` bajo el bucle de herramientas del harness con el **mismo valor de captura que el wrapper del agente**. La conexión automática externa por sí sola no emite spans de chat del harness. No se instalan decoradores duplicados. |
| Metadatos de fuente | Las actividades nativas instaladas de agente/chat/herramientas notifican una **versión de ámbito vacía** y ninguna etiqueta de ámbito. El límite ya lo permite; versiones o etiquetas de ámbito arbitrarias fallan de forma segura. |
| Nombres | Los nombres mostrados permanecen fijos: `invoke_agent`, `chat`, `execute_tool` u `other`. Los nombres de herramientas nativas e ID de llamada solo sobreviven como etiquetas de cadena admitidas explícitamente con captura activada. |
| Etiquetas | Con captura activada se conservan etiquetas nativas de cadena de agente/modelo/proveedor. Con captura desactivada: nombres de agente `timelineFactInformation`, `timelineFactOptimization`, `timelineFactExtraction`, `timelineFactSemanticVerifier`; modelos `gpt-4o-mini` y `gpt-5.6-luna`; proveedor `openai`. Otras etiquetas pasan a `other`. |
| Recuentos | Solo sobreviven recuentos enteros de uso de entrada/salida no negativos del SDK. El seguimiento de uso permanece bajo la agregación, una vez por llamada real al proveedor; los recuentos agregados nativos nunca añaden llamadas contables. |
| Privacidad ante fallos | Las etiquetas se reconstruyen desde la lista permitida; se borran descripciones de estado y tracestate. Los spans de error/cancelación del SDK con solo metadatos mutables de excepción sobreviven sanitizados; la identidad de excepción original y el resultado del wrapper permanecen sin cambios. |
| Cargas inmutables | Los eventos o enlaces nativos provocan que se **descarte el span nativo completo**, al igual que los metadatos inmutables de ámbito inseguros. No se usa reflexión de eventos/enlaces. Los spans externos seguros de fallo/sesión permanecen, pero los padres o hijos descartados pueden dejar huecos en la traza. |

### Campos nativos de contenido verificados

Las pruebas con proveedor simulado/bucle de herramientas frente a Agent Framework **1.24.0** y Microsoft.Extensions.AI **10.10.0** observan estas **etiquetas de cadena**, no eventos. Solo estas claves verificadas de contenido/identificador se admiten con captura activada; no se confía en etiquetas arbitrarias `gen_ai.*`.

| Claves exactas | Datos nativos |
| --- | --- |
| `gen_ai.input.messages`, `gen_ai.output.messages` | JSON del SDK con roles, texto, ID/nombres/argumentos de llamadas a herramientas y respuestas de herramientas entre turnos. |
| `gen_ai.system_instructions`, `gen_ai.tool.definitions` | Instrucciones y definiciones, descripciones y esquemas de parámetros de funciones; se incluyen instrucciones del harness cuando el SDK las proporciona. |
| `gen_ai.agent.id`, `gen_ai.response.id` | Identificadores disponibles del agente nativo y de respuesta del proveedor. |
| `gen_ai.tool.name`, `gen_ai.tool.type`, `gen_ai.tool.description` | Metadatos de la herramienta ejecutada. |
| `gen_ai.tool.call.id`, `gen_ai.tool.call.arguments`, `gen_ai.tool.call.result` | Identificador real de invocación de función y argumentos/resultado serializados. |

También se conservan con captura activada las cadenas nativas `gen_ai.agent.name`, `gen_ai.request.model`, `gen_ai.response.model` y `gen_ai.provider.name`. Las claves no admitidas o futuras del SDK siguen excluidas hasta verificarse. Los errores/descripciones de estado del proveedor, cabeceras HTTP (incluido user-agent HTTP), etiquetas arbitrarias, eventos, enlaces y metadatos inseguros de ámbito permanecen filtrados en **ambos** modos. Una herramienta o conversación que devuelva intencionadamente un secreto o excepción como contenido ordinario sigue divulgando ese contenido.

No se añade ninguna suscripción comodín, exportador de métricas/logs, sustitución de muestreador, solicitud adicional al proveedor ni reintento. La ejecución de herramientas y recuentos de chat por proveedor se verifican para rutas ordinarias, de harness, tipadas y estructuradas con proveedores simulados. Son observaciones sin conexión, no un recibo de entrega de un host en ejecución ni de Logfire en vivo.

### Límite de privacidad HTTP

| Exportado | Excluido deliberadamente |
| --- | --- |
| Nombre mostrado fijo `HTTP request`, método normalizado de la lista permitida (`_OTHER` para valores desconocidos), código numérico de estado HTTP cuando es válido. Los ID de traza/span, relación de padres, duración y código de estado permanecen intactos. | Todos los datos brutos de URL/ruta/consulta, incluidos nombres de consulta; cabeceras, host, user-agent, cuerpos de solicitud/respuesta, etiquetas arbitrarias, texto/pilas de excepciones y descripciones de estado. |

Las etiquetas de ruta se omiten por completo, incluso cuando hay enrutamiento disponible: el límite no confía en atributos mutables `http.route` ni nombres mostrados dinámicos. Ningún valor de ruta de usuario puede convertirse en etiqueta de ruta. El `tracestate` entrante se elimina después de extraer el contexto y antes de los descendientes de agente; la identidad y el muestreo de traceparent siguen propagándose. Baggage no se exporta como atributos.

Un procesador restringido solo a HTTP reconstruye los metadatos permitidos **antes** de que el procesador por lotes OTLP pueda encolar un span. El registro de excepciones del SDK se deshabilita explícitamente; los valores predeterminados de entorno para ocultar consultas no son el control de privacidad. Como `Activity` no puede eliminar eventos ni enlaces, un span HTTP que contenga cualquiera de ellos se descarta en vez de exportar sus cargas potencialmente sensibles. Sus descendientes seguros de agente/sesión siguen siendo exportables con sus ID de padre originales, por lo que un padre HTTP descartado deliberadamente puede dejar un hueco en la traza. Las respuestas de error ordinarias siguen exportando el estado HTTP sanitizado sin descripción de excepción. Este límite no altera los atributos seguros de agente/sesión.

## Verificación sin conexión

Ejecuta desde la raíz del repositorio; no se requieren credenciales de Logfire ni llamadas a modelos:

```sh
dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --filter "FullyQualifiedName~NativeAgentTelemetryPrivacyTests|FullyQualifiedName~NativeAgentIntegrationTests|FullyQualifiedName~LogfireTelemetryTests|FullyQualifiedName~LogfireHttpTelemetryTests|FullyQualifiedName~AgentTraceContentTests" -p:SkipClientBuild=true --artifacts-path dotnet/tests/ProjectTimeline.Tests/bin/agent-trace-c1

dotnet build dotnet/src/ProjectTimeline.UI.WebApi/ProjectTimeline.UI.WebApi.csproj -p:SkipClientBuild=true --artifacts-path dotnet/tests/ProjectTimeline.Tests/bin/agent-trace-c1
```

La ruta de artefactos ignorada **dentro del repositorio** evita bloqueos de DLL del IDE/host activo sin detener esos procesos y conserva fixtures de prueba relativas al repositorio. `SkipClientBuild=true` omite explícitamente la limpieza destructiva del directorio de salida de Vite durante la verificación de telemetría .NET; las compilaciones normales siguen recompilando el frontend. Estas comprobaciones no tocan los recursos frontend existentes. `NativeAgentIntegrationTests` ejercita actividades nativas reales de factoría y la canalización de exportación del host de producción con un transporte OTLP simulado y sellado: bucles de herramientas, resultados/rechazo estructurados, errores/cancelación del proveedor, rutas directas/Judge, relaciones de padres concurrentes y comportamiento sin configuración/sin muestreo. Decodifica el protobuf final y compara recuentos de proveedor/chat nativo/sesión y costes numéricos, mientras que los valores centinela de carga con false explícito deben estar ausentes de todos los bytes transmitidos. Las pruebas default/true comparan las etiquetas nativas completas de contenido con los valores OTLP finales, incluidas instrucciones, definiciones, argumentos/resultados e ID; costes y recuentos de spans permanecen iguales. `AgentTraceContentTests` comprueba el registro de política inmutable del host, identidad de cliente de extracción/verificador, síntesis de búsqueda y ejecución de herramientas reales y composición de revisión/búsqueda de producción a nivel de fuente sin leer credenciales ni arrancar la inicialización de base de datos. `NativeAgentTelemetryPrivacyTests` ejercita además contaminación inmutable de eventos/enlaces/ámbito y valores inválidos de uso. La caracterización original de fuga de excepciones del SDK en bruto permanece sin cambios para demostrar que el límite de salida es necesario.

`LogfireTelemetryTests` usa configuración en memoria y credenciales ficticias, sustituyendo el transporte HTTP del SDK por un handler simulado. Comprueba activación/configuración inválida, ciclo de vida del proveedor, aislamiento de fuente, autorización bruta, rutas regionales de señal, nombres de servicio de recursos, relación de padres de sesiones y atributos numéricos reales de coste/tokens en protobuf. También comprueba que un centinela de carga/precio de modelo nunca llegue a la transmisión. Las pruebas de integración ejercitan clientes SDK inyectados y HTTP simulado, turnos de herramientas, validación estructurada, sesiones concurrentes/anidadas y totales desconocidos. `LogfireHttpTelemetryTests` ejecuta solicitudes HTTP reales de TestServer en memoria mediante el registro de producción y un modelo de harness simulado inyectado. Un listener de prueba solo de propagación modela un padre local de alojamiento no registrado sin forzar el registro. Las pruebas esperan a que termine la actividad HTTP antes del vaciado y después decodifican el protobuf OTLP final para verificar la jerarquía de cinco spans HTTP → sesión → wrapper de harness → invocación nativa → chat nativo, padres muestreados/no muestreados/mal formados, desactivación, métodos desconocidos, errores HTTP y tratamiento seguro ante fallos de eventos/enlaces. Los centinelas HTTP en nombres/valores de consulta, ruta, cabeceras, cuerpo, excepción, etiquetas sueltas y nombres mostrados permanecen ausentes en ambos modos de captura, independientemente de los centinelas de contenido de agente divulgados deliberadamente. No se envía nada a Logfire ni a un modelo en vivo; Vite se omite explícitamente.

El host referencia `OpenTelemetry.Extensions.Hosting` y `OpenTelemetry.Exporter.OpenTelemetryProtocol`, ambos **1.15.3**, además de `OpenTelemetry.Instrumentation.AspNetCore` estable **1.15.2**. La versión oficial de instrumentación apunta al núcleo **1.15.3**; la auditoría de restauración NuGet permanece habilitada para todas las dependencias con severidad baja, sin supresión de auditoría. La evidencia de regresión/compilación sin conexión no demuestra que la Web API en ejecución haya cargado estos cambios ni que Logfire haya aceptado una solicitud en vivo.

## Referencias

- [Versión 1.15.2 de instrumentación ASP.NET y compatibilidad](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/blob/96ef3bf6df7c93c59dce07fc0b0d2682d6797e76/src/OpenTelemetry.Instrumentation.AspNetCore/CHANGELOG.md)
- [Opciones y valores predeterminados de instrumentación ASP.NET](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/blob/96ef3bf6df7c93c59dce07fc0b0d2682d6797e76/src/OpenTelemetry.Instrumentation.AspNetCore/README.md)
- [Configuración oficial de Logfire para .NET](https://github.com/pydantic/logfire/blob/main/docs/languages/dotnet.md)
- [Integración oficial de Agent Framework](https://github.com/pydantic/logfire/blob/main/docs/integrations/agent-frameworks/agent-framework-dotnet.md) (la composición local de factorías y la política de privacidad se describen arriba)
