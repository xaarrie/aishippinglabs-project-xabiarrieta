# Valores predeterminados y admisión de GPT-5.6 Luna

[Inicio](../../README-es.md) · [English](gpt56-luna-migration.md)

Los valores predeterminados de chat de la aplicación usan `gpt-5.6-luna`, centralizado en `AgentModelPolicy`; los embeddings siguen usando `text-embedding-3-small` con 1536 dimensiones. Las sustituciones explícitas del modelo por CLI o configuración siguen siendo la fuente de autoridad. Las pruebas sin conexión no demuestran disponibilidad ni calidad en vivo.

## Capacidad de entrada frente a límites de operación

El contexto publicado del modelo es de 1,050,000 tokens, con un máximo de entrada independiente de 922,000 y un máximo de salida de 128,000. La admisión usa `min(maximumInput, context - reservedOutput - safetyMargin)` en cada turno. Los límites de salida existentes de cada operación (por ejemplo, búsqueda 1,500), los límites de llamadas y herramientas, los plazos, los límites de evidencia y el límite estricto de copia de instantáneas permanecen sin cambios. Antes la búsqueda no tenía admisión de tokens de entrada habilitada; ahora usa esta política explícita del modelo. La planificación de reconciliación y los márgenes de continuación usan el mismo límite independiente de entrada.

El contador existente sigue siendo un límite conservador de seis unidades por byte UTF-8 serializado, **no un tokenizador exacto del proveedor**. Aumentar el límite del modelo no hace que su estimación sea igual al uso real. Los límites físicos de memoria, copia y evidencia son independientes y pueden detener antes una solicitud. Las sustituciones por modelos anteriores conservan su perfil de admisión más pequeño; las sustituciones por modelos desconocidos no heredan la capacidad publicada de Luna.

El adaptador del SDK en el extremo de Luna solicita `reasoning_effort: none` para que el razonamiento predeterminado no consuma silenciosamente los pequeños límites de salida existentes. Omite temperatura/top-p, conserva los formatos estructurados estrictos y usa el límite de tokens de finalización del SDK. No se incluye ninguna actualización de dependencias ni migración a Responses.

## Despliegue sin perder trabajos asignados

No reanudes ni reinicies una aplicación en ejecución solo para aplicar un cambio de código. Los trabajos ya asignados a otro modelo de extracción conservan esa identidad. Usa la sustitución existente `TimelineFacts__ExtractionModel` para agotar los trabajos del modelo anterior antes de cambiar el modelo de extracción configurado; cambiar los valores predeterminados no reescribe trabajos, hechos ni vectores almacenados. Una discrepancia de modelo sigue rechazándose en lugar de consumir silenciosamente el trabajo con otro modelo.

Consulta la [contabilidad de costes](agent-model-pricing-es.md) para los precios por solicitud de contexto largo y escrituras en caché. Las tarifas explícitas existentes y los precios históricos de modelos siguen disponibles. Los resultados son estimaciones, no facturas.
