# Continuar con candidatos respaldados

Un lote semántico rechazado puede conservar sus candidatos respaldados sin otra ejecución del modelo. El descarte elimina únicamente las propuestas sin respaldo, no la fuente, el lote entero ni los facts activos. Los candidatos conservados siguen requiriendo la revisión y aceptación manuales habituales.

## Ruta rápida

1. Abre **extraction** para leer el progreso guardado (solo GET).
2. Inspecciona las listas separadas de candidatos respaldados y sin respaldo, los recuentos exactos de conservados y descartados y los motivos. Una **cita alegada** es una afirmación bajo revisión; solo la **evidencia canónica de fuente/respuesta** muestra texto de la fuente o una respuesta realmente guardada.
3. Elige **Discard N unsupported candidate(s) and continue**. Inspecciona la confirmación de generación y recuentos. **Cancel discard** no escribe nada ni oculta candidatos.
4. Confirma una vez. El servidor crea un sucesor Generated normal que contiene únicamente candidatos respaldados y sin incidencias, con evidencia canónica vinculada de nuevo. El feedback rechazado original completo permanece inmutable en el historial del predecesor y sucesor.
5. Inspecciona los candidatos actualizados y elige **Continue to reconciliation**. Este paso no planifica ni acepta nada. Reconcilia y acepta explícitamente por separado en la revisión de facts existente.

Si todos los candidatos carecen de respaldo, la confirmación advierte explícitamente de que **se conservan 0** y el resultado es **Empty**. La fuente permanece intacta.

## Requisitos y seguridad

- Solo el feedback Rejected actual, vinculado a la fuente, sin preguntas de aclaración y con hallazgos y recuentos coherentes por candidato puede ofrecer el descarte. Las preguntas de aclaración genuinas conservan el flujo existente de responder, guardar y reanudar.
- La capacidad anunciada por el servidor es solo una indicación. También deben cumplirse el permiso de escritura, una fuente sin cambios, la coincidencia de generación, la ausencia de revisión o escritura conflictiva y las protecciones existentes de fuente y ciclo de vida. Actualizar, cerrar, cambiar la fuente o permisos, o una revisión paralela invalidan la confirmación.
- El feedback heredado sin hallazgos conserva su resumen, pero no ofrece la acción de descarte. Los hallazgos o recuentos incoherentes exigen actualizar; nunca autorizan un subconjunto elegido por el cliente.
- El único cuerpo POST es `{ "expectedGenerationId": "<displayed generation GUID>" }`. El cliente no envía índices de candidatos, evidencia, aprobación ni recuentos. El servidor valida la transacción completa.
- El descarte no invoca extracción, verificación, embeddings, regeneración, reconciliación ni aceptación. Los candidatos respaldados no son facts activos.

## Fallos técnicos

Una respuesta incierta, un recibo incorrecto o un HTTP 409 desencadenan la recuperación mediante un nuevo GET, no la repetición automática del POST. El asistente mantiene un aviso de conflicto hasta que **Refresh server state** reconoce explícitamente el estado guardado. Si la recuperación falla, hay que actualizar antes de cualquier acción nueva. Una generación distinta obtenida al releer es autoritativa, pero no se presenta como éxito de esta acción. Cerrar y volver a abrir nunca repite la escritura; navegar aborta el transporte y bloquea los resultados tardíos. No hay sondeo en segundo plano.

## Verificación sin conexión

Desde `dotnet/src/ProjectTimeline.UI.WebApi/ClientApp`, usa los comandos de Node 24 autorizados por el responsable:

- `node --test src/*.test.js`: carga del cliente, partición coherente, protecciones de confirmación, exclusión mutua y época, recuperación de escritura incierta y regresiones existentes de aclaración e importación.
- `node tests/entryExtractionWizard.browser.mjs <installed-playwright-index.mjs> <chrome.exe>`: aplicación real con API interceptada determinista; conserva los 37 escenarios existentes del asistente y añade escenarios de revisión parcial, cancelación, descarte, fallo y navegación.
- `node tests/entryDocumentImport.browser.mjs <installed-playwright-index.mjs> <chrome.exe>`: regresiones existentes de importación y una compilación Vite de producción aislada.

Los fixtures del navegador utilizan cachés y salida temporales propias y desactivan la carga de configuración y entorno de Vite. No realizan llamadas al backend, a la base de datos ni al modelo y no actualizan `wwwroot`. La validación del backend y la verificación independiente final siguen siendo responsabilidad del responsable.
