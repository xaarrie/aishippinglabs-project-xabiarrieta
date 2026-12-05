# Búsqueda con contexto de conversación completada

[Inicio](../../README-es.md) · [English](conversation-search-api.md)

Usa `POST /api/timelines/{id}/entry-search` autenticado para preguntas de seguimiento. El `GET /api/timelines/{id}/entry-search?text=…` existente sigue disponible sin historial de conversación.

## Conversación en el navegador

Abre **Project conversation** en la navegación principal (`/search`), elige un proyecto y resuelve su cronología principal si se solicita. La barra lateral existente de cronología sigue ofreciendo una búsqueda independiente de una sola pregunta.

- Formula una pregunta y después envía seguimientos. Solo los pares completados y verificados de usuario/asistente pasan a ser contexto; cada respuesta conserva sus propias citas y cobertura de la operación actual.
- Las solicitudes fallidas pueden reintentarse sin duplicar el historial. Cancel detiene la solicitud actual; Reset borra el contexto. Cambiar de proyecto cancela y borra la conversación anterior, incluidas las respuestas tardías.
- Las respuestas vacías, rechazadas o retenidas siguen visibles como resultados, pero no se convierten en historial inventado del asistente. Una respuesta que no cabe en los límites de contexto sigue visible; hay que restablecer antes de continuar, en lugar de truncarla silenciosamente.
- Los enlaces de hechos citados y contexto de origen abren sus entradas originales. El contexto de origen se identifica por separado y no demuestra el hecho.
- El historial solo está en memoria y se pierde al salir o recargar. No se añaden controles de voz ni llamadas automáticas al modelo.

## Recuperación híbrida

El agente alojado de búsqueda de usuarios usa recuperación léxica y semántica tanto para GET como para POST. La reconciliación y la herramienta de lotes heredada conservan su comportamiento léxico.

- Ambos canales filtran los hechos actuales efectivos por el proyecto y la cronología autorizados antes de clasificarlos. La similitud semántica nunca confiere autoridad como evidencia.
- La clasificación léxica usa la búsqueda de texto completo `simple` existente de PostgreSQL. La clasificación semántica usa distancia coseno sobre vectores existentes de `text-embedding-3-small` (1536 dimensiones).
- Cada canal aporta como máximo 100 candidatos. La fusión de rangos recíprocos de igual peso suma `1 / (60 + rank)` por hecho distinto; los ID estables de hechos resuelven empates y después se aplica el límite solicitado de resultados. Son valores de ingeniería predeterminados, no garantías de relevancia medidas.
- Los embeddings almacenados ausentes, incompatibles o inutilizables (incluidos vectores cero) producen una advertencia de cobertura vectorial parcial; las coincidencias léxicas siguen siendo elegibles. Este cambio no genera ni rellena vectores almacenados.
- Los embeddings de consulta no disponibles o inválidos producen una advertencia explícita de alternativa léxica sin diagnósticos del proveedor. Los fallos de autorización, revisión, cancelación y base de datos no se convierten silenciosamente en alternativa.
- Se mantiene el máximo existente de cuatro intentos de búsqueda; los intentos mal formados cuentan y los denegados no pueden solicitar otro embedding. Las llamadas para embeddings de consulta solo se producen en búsquedas admitidas con vectores almacenados compatibles y utilizables. Las credenciales usan la convención existente `OPENAI_API_KEY` y se resuelven de forma diferida.
- Las advertencias de recuperación acompañan la evidencia de herramientas y la cobertura de la respuesta final. La cobertura inicial y final describe el modo de recuperación configurado; las respuestas híbridas no conservan limitaciones exclusivas de la búsqueda léxica. La recuperación acotada no es exhaustiva y el contexto de la entrada de origen sigue separado de la prueba de hechos.

La verificación sin conexión usa embeddings simulados, un mapeo vectorial explícito exclusivo de pruebas y traducción SQL sin conexión. La prueba opcional `Hybrid_postgres_cosine_coverage_and_immutability` ejecuta además la recuperación coseno de PostgreSQL en una base desechable propia, comprueba vectores válidos, cero, ausentes e incompatibles, la conservación léxica y las advertencias de cobertura parcial, y compara el estado persistido antes y después de la recuperación. Esto establece el comportamiento relacional probado, no la calidad del modelo en vivo, el rendimiento del plan de consultas en producción ni la equivalencia con la línea base. Consulta los [requisitos de pruebas de PostgreSQL](timeline-facts-es.md#pruebas-opcionales-de-postgresql-en-bases-desechables).

## Solicitud

Envía `Content-Type: application/json` con exactamente estas dos propiedades:

```json
{"question":"Who owns delivery?","history":[]}
```

Para un seguimiento, incluye los turnos completados en orden:

```json
{"question":"When does it start?","history":[{"role":"user","content":"Who owns delivery?"},{"role":"assistant","content":"Alice owns delivery."}]}
```

El historial es contexto no confiable, no instrucciones ni evidencia. Cada solicitud recupera los hechos Accepted actuales y valida citas nuevas. Las respuestas anteriores y los ID de citas no confieren autoridad. La respuesta tiene la misma estructura de contenido, hechos, citas, cobertura e investigación que GET. Un historial vacío usa la forma de entrada heredada del agente.

## Límites y autorización

Son límites de ingeniería, no reglas de truncamiento; superarlos rechaza la solicitud.

| Entrada | Límite |
|---|---|
| Cuerpo JSON UTF-8 completo | 262,144 bytes, incluidos escapes y espacios; se comprueba antes de analizar el JSON, también para flujos de longitud desconocida |
| Pregunta | Validación existente de búsqueda: texto no vacío y buscable, como máximo 300 caracteres |
| Historial | Como máximo 20 mensajes, formados por pares completos alternos de usuario/asistente |
| Cada mensaje | Exactamente `role` y `content`; contenido no vacío, como máximo 4,000 unidades UTF-16 |
| Contenido total del historial decodificado | Como máximo 32,000 bytes UTF-8 |

Se rechazan propiedades de solicitud duplicadas, desconocidas, ausentes o de tipo incorrecto. UTF-8 mal formado y escapes de sustitutos aislados en las cadenas de solicitud devuelven `400 InvalidRequest` antes de usar el proveedor. El historial no puede incluir roles de sistema, propiedades adicionales de turno ni un turno de usuario sin terminar. Los escapes JSON cuentan para el límite de transmisión; el contenido decodificado cuenta para los límites independientes del historial.

La identidad autenticada y los permisos persistidos actuales de usuario activo, rol y proyecto determinan el acceso. No proporciones campos de actor, proyecto o administrador. La cancelación se transmite a la autorización y la búsqueda. Los clientes deben descartar o cancelar el historial al cambiar el ámbito del proyecto; el endpoint no almacena conversaciones.

## Errores

| Estado HTTP | Código o significado |
|---|---|
| 400 | `InvalidRequest` (JSON/esquema), `InvalidHistory`, `InvalidQuestion` |
| 401 / 403 / 404 | No autenticado / prohibido / cronología no encontrada |
| 413 / 415 | `RequestTooLarge` / `UnsupportedMediaType` |
| 409 | `EvidenceChanged` o `StorageUnavailable` |
| 499 / 504 | `RequestCanceled` / `ResearchDeadlineExceeded` |
| 502 | `BudgetExceeded` o `InvalidResearchAnswer` |

Los errores exponen categorías seguras, no cargas útiles del proveedor ni credenciales. Un cliente desconectado puede observar una cancelación en lugar de una respuesta 499. Reintenta solo como una nueva acción explícita del usuario; los turnos fallidos no son historial completado.
