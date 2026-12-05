# Contratos del SDK y presupuestos de solicitudes

Las clases y esquemas de respuesta de negocio y las declaraciones de herramientas definen los contratos de la aplicación. Los metadatos de transporte del SDK no son un segundo esquema de aplicación.

El pipeline compartido de solicitudes acepta las representaciones `ChatCompletion` y `ChatToolCall` propias del SDK mediante el serializador del SDK. Copia y contabiliza su JSON completo, incluidos los metadatos de extensión, en lugar de mantener una lista duplicada de campos permitidos del SDK. Añadir metadatos como un array `annotations` vacío no invalida una continuación de herramienta.

Esto no desactiva la validación de respuestas tipadas, las comprobaciones de argumentos de herramientas, la autorización acotada, la validación de evidencia, los límites de llamadas al proveedor, los límites de salida ni los plazos. La admisión configurada de tokens de entrada sigue contando cada continuación. La instantánea estricta conserva su límite de copia de 1 MiB, las comprobaciones de profundidad y la cancelación; no se admiten silenciosamente objetos CLR arbitrarios sin procesar ni contenido no soportado como audio.

`AgentInputBudgetException` no indica un límite de gasto. Su `Reason` distingue `InputLimit`, `UnsupportedRequest` e `InvalidRequest`. Aumentar la asignación de tokens no puede reparar una estructura de solicitud rechazada.

Cobertura de regresión sin conexión: `SdkMetadataContractTests` ejercita la búsqueda y la reconciliación aislada mediante el SDK real con HTTP interceptado, demuestra que los metadatos contribuyen al cómputo y comprueba que los facts almacenados no cambian. Esto no es evidencia de calidad de un modelo en producción.
