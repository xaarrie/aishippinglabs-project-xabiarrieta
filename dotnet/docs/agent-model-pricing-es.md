# Costes estimados de los agentes

[Inicio](../../README-es.md) · [English](agent-model-pricing.md)

Las ejecuciones ordinarias de `LocalCustomAgent` y `LocalCustomHarnessAgent` crean automáticamente una sesión de costes propia cuando no hay ninguna activa; no hace falta configurar manualmente las tarifas ni la sesión. `AgentCostTotals` sigue siendo un resultado inmutable, no un catálogo de precios. `AgentCostSession.Start()` copia el catálogo integrado en USD de `AgentModelPricing`. Las estimaciones cubren las llamadas observadas, no las históricas ni la factura de toda la cuenta.

## Catálogo fechado en USD

Luna se verificó el **2026-11-22**; las tarifas anteriores se conservaron desde el **2026-10-25** y se contrastaron con las páginas oficiales de los modelos. Son estimaciones fechadas, no precios en tiempo real ni garantías de facturación. La contabilidad no realiza consultas de red.

| ID exacto del modelo | Entrada / 1M de tokens | Entrada en caché / 1M | Salida / 1M |
|---|---:|---:|---:|
| `gpt-5.6-luna` (≤272,000 de entrada) | $0.20 | $0.02 | $1.20 |
| `gpt-5.6-luna` (>272,000 de entrada) | $0.40 | $0.04 | $1.80 |
| `gpt-4o-mini` | $0.15 | $0.075 | $0.60 |
| `gpt-4o-mini-2024-07-18` (versión predeterminada documentada) | $0.15 | $0.075 | $0.60 |
| `text-embedding-3-small` | $0.02 | No se declara | $0 (sin texto generado) |

Fuentes: [GPT-4o mini](https://developers.openai.com/api/docs/models/gpt-4o-mini), [text-embedding-3-small](https://developers.openai.com/api/docs/models/text-embedding-3-small). Los valores predeterminados de chat ahora usan [GPT-5.6 Luna](https://developers.openai.com/api/docs/models/gpt-5.6-luna); se siguen admitiendo sustituciones explícitas del modelo. Los [precios estándar](https://developers.openai.com/api/docs/pricing) y la [caché de prompts](https://developers.openai.com/api/docs/guides/prompt-caching) definen los nuevos niveles.

## Cálculo y datos desconocidos

Para Luna, elige el nivel **por solicitud**, no a partir de los totales de la sesión. Las escrituras predeterminadas en caché de 30 minutos cuestan $0.25/1M hasta 272,000 tokens de entrada inclusive y $0.50/1M por encima; sustituyen a los cargos ordinarios de entrada, no son una tarifa adicional. El coste de entrada es `((input - cachedReads - cacheWrites) × inputRate + cachedReads × cachedRate + cacheWrites × writeRate) / 1,000,000`. Toda la solicitud usa el nivel de contexto largo cuando la entrada es estrictamente superior a 272,000. La salida ya incluye los tokens de razonamiento. La integración no solicita escrituras de 12 horas exclusivas de Responses. Los niveles de servicio no estándar no se valoran como estándar.

El SDK instalado puede conservar `cache_write_tokens` solo en su uso bruto tipado. La contabilidad extrae ese campo numérico sin conservar cargas útiles; la omisión de escrituras en un objeto de uso válido de Chat Completions significa cero, mientras que los desgloses ausentes o inválidos siguen siendo desconocidos.

Para la entrada de chat anterior con descuento, el coste decimal es `((input - cached) × inputRate + cached × cachedRate + output × outputRate) / 1,000,000`. Los recuentos de caché y razonamiento son subconjuntos, nunca tokens facturables adicionales. El coste de embeddings es `input × 0.02 / 1,000,000`; los vectores no son tokens de salida de texto.

- El ID de modelo de la respuesta prevalece sobre el solicitado o configurado. La coincidencia es ordinal y exacta; no se infieren versiones o prefijos desconocidos.
- Los recuentos de caché ausentes o inválidos que afectan al descuento dejan `EstimatedTotalCost` en null. `KnownEstimatedCost` conserva los componentes con precio calculable (por ejemplo, la salida), no un total completo.
- El uso ausente o contradictorio, las tarifas desconocidas, el trabajo en curso y el desbordamiento siguen siendo visiblemente desconocidos, no cero. Los recuentos opcionales de caché no son necesarios para embeddings porque no se declara una tarifa de caché.
- Todo catálogo explícito, **incluso vacío**, es la fuente de autoridad: no se fusiona con el predeterminado ni se recurre a él. Las tarifas se copian de forma privada; los llamadores no pueden modificar el catálogo de una sesión en curso.
- Un catálogo null selecciona los valores predeterminados solo para `USD`. Las demás monedas quedan sin precio salvo que se proporcionen explícitamente tarifas en esa moneda. No hay conversión implícita de divisas.

## Cobertura automática y límites explícitos

El chat sin streaming con seguimiento y `CustomOpenAIClient.EmbedAsync` comparten un acumulador en una sesión explícita. Los embeddings registran el uso de entrada/total del SDK exactamente una vez en el límite del proveedor esperado, antes de validar el modelo y los vectores. Los intentos admitidos que fallan o se cancelan conservan uso y coste desconocidos; el rechazo local de entrada o por cliente ausente no inventa una llamada al proveedor. No se conservan cargas útiles.

Cuando no hay una sesión de entorno, los embeddings crean una sesión predeterminada que abarca la llamada esperada y la validación. Al liberarse, emite los campos numéricos existentes `agent.session.estimated_total_cost`, `known_estimated_cost`, de integridad, recuento de desconocidos y moneda cuando el muestreo local lo permite. Esta funcionalidad no instala ningún exportador.

Todas las sobrecargas de texto, tipadas y estructuradas de los wrappers entran en el límite central `AgentTelemetry.RunAsync`. Este inicia una sesión propia antes del span del wrapper y la libera después de esperar la ejecución y detener el wrapper, incluso ante fallos o cancelaciones. Los wrappers anidados y los turnos de herramientas comparten la misma sesión actual: un agregado, no un precio por span. Las sesiones existentes del llamador (incluidas las operaciones de SearchEntries) siguen activas, sin liberar, y son la fuente de autoridad para catálogo y moneda. Las ejecuciones concurrentes independientes permanecen aisladas.

Las pruebas finales de OTLP simulado decodifican costes numéricos, moneda, integridad y contadores mediante los procesadores y el exportador realmente registrados para bucles ordinarios y de harness sin sesiones manuales. La ausencia de recuentos de caché conserva el coste numérico conocido de salida, pero omite el total completo; los modelos desconocidos y las llamadas fallidas al proveedor siguen mostrando que los datos están incompletos.

`GetChatClient` en bruto sigue sin seguimiento salvo que se decore explícitamente. Luna recibe un adaptador específico del proveedor en el extremo para salida sin razonamiento y parámetros compatibles; los clientes inyectados y otros modelos explícitos conservan su ruta existente. Los consumidores directos de `CreateAgent`/`CreateHarnessAgent`, incluido JudgeAgent, necesitan una sesión explícita para la contabilidad; el streaming sigue sin seguimiento. No son totales globales de factura. Espera todo el trabajo antes de liberar sesiones explícitas; las sesiones explícitas anidadas intencionalmente conservan su atribución independiente existente.
