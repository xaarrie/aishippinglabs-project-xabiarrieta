# Importar documentos a una entrada nueva

New Entry puede añadir un documento cada vez a su campo Content editable. La importación **no** guarda una entrada, persiste un original ni solicita generación de facts. Los originales se adjuntan solo cuando el usuario guarda explícitamente; la generación espera a que se confirme la carga de todos los originales.

## Ruta rápida

1. Abre **New conversation entry** con permiso de escritura en el proyecto. Escribe un título y texto de origen opcional.
2. Usa **Import document** para seleccionar Word moderno (`.docx`), un PDF con texto extraíble o texto plano (incluido `.md`). Cada archivo debe estar no vacío y ocupar como máximo **4 MiB (4.194.304 bytes)**.
3. Sigue escribiendo durante la conversión. Las importaciones correctas se añaden al valor más reciente de Content, en orden de selección, con una línea vacía entre fuentes no vacías. El título no cambia. El selector se restablece, así que se puede volver a seleccionar el mismo nombre de archivo.
4. Revisa todo el texto importado. Por encima de **20.000 caracteres**, todo el texto permanece visible y editable, pero la creación se deshabilita hasta reducir el contenido al límite o menos. No se trunca nada silenciosamente.
5. Elige **Create entry**. El endpoint JSON existente guarda la fuente; los originales retenidos se cargan secuencialmente; solo entonces el flujo existente de generación de facts y navegación continúa al asistente de extracción. La aceptación de facts sigue siendo explícita.

La lista ordenada **Imported originals** distingue archivos solo en borrador, cargas pendientes, cargas activas y originales confirmados. Los estados de importación y guardado son accesibles mediante indicadores de ocupación, estado y error. La importación es de un solo archivo y se bloquea de forma síncrona; una doble activación no puede iniciar una segunda conversión ni un segundo proceso de guardado.

## Recuperación: mantén abierta la página del borrador

| Situación | Qué se conserva / siguiente acción |
|---|---|
| Conversión rechazada o demasiado grande | El texto y todos los originales importados correctamente con anterioridad permanecen sin cambios. Corrige el archivo y vuelve a seleccionarlo. Las indicaciones de extensión/MIME no son comprobaciones de seguridad; el servidor valida el contenido real. |
| Cancelar importación | Se aborta y bloquea la respuesta. Una finalización tardía no puede añadir texto ni retener un original. El selector permanece bloqueado hasta que termine la solicitud actual. |
| Falla la carga de un original o su recibo es incierto | **La entrada ya está guardada.** Se detienen la edición de la fuente y las nuevas importaciones. Usa **Retry saving documents** en esta página. Se omiten los originales confirmados; el archivo incierto usa el mismo UUID y los bytes originales. No se crea una entrada duplicada y la generación no ha comenzado. |
| Conflicto de UUID de documento (409) | Se mantienen fijados la misma entrada guardada y el mismo UUID. Reintenta explícitamente; contacta con un administrador si persiste el conflicto. No lo eludas recreando la entrada. |
| La creación se rechaza definitivamente (por ejemplo, validación 400) | El texto del borrador y los originales siguen disponibles para un reintento corregido explícito. |
| El resultado de creación es ambiguo (pérdida de transporte, fallo del servidor o recibo ausente) | No se inventa un éxito. La creación se deshabilita porque el POST existente no es idempotente. Comprueba el timeline del proyecto antes de iniciar otra entrada. |
| La generación falla tras confirmar los originales | La recuperación existente de generación de entradas guardadas y el comportamiento del asistente de extracción no cambian. No se repiten ni los originales ni la creación de la entrada. |
| Navegar fuera, desmontar o cambiar el contexto de acceso | Se aborta y bloquea el trabajo pendiente. Un recibo obsoleto no inicia el siguiente original, generación, navegación ni reintento automático. Las escrituras ya persistidas en el servidor no se revierten. |

**Los Files del borrador y sus UUID viven solo en la memoria del navegador en esta página.** Recargar o salir descarta los originales sin confirmar y la sesión de reintento de la página. El enlace **Open saved entry** está disponible en cuanto se confirma la creación, incluso si hay documentos pendientes. En una visita posterior, inspecciona los artefactos existentes antes de adjuntar manualmente los originales que falten con el control existente de carga de entradas guardadas. Ese control no es un mecanismo de recuperación con el mismo UUID entre recargas: un original incierto puede existir ya, así que compruébalo antes de volver a adjuntarlo. Esta funcionalidad no añade persistencia en el navegador ni recuperación o repetición automáticas.

## Fidelidad y límites de la conversión

- La conversión de Word extrae la estructura de documento admitida a Markdown; no reproduce la maquetación de la página. El formato heredado `.doc` no está soportado.
- La extracción de PDF depende de una capa de texto existente. Puede ser necesario corregir manualmente el orden de lectura, las columnas, las tablas y el formato visual. **No se realiza OCR**; los PDF escaneados o solo de imágenes no están soportados.
- Markdown y texto plano permanecen como texto editable literal. El área de texto de New Entry no renderiza Markdown ni ejecuta marcado activo importado.
- El backend controla la correspondencia entre formato y contenido, la codificación, el procesamiento acotado de archivos comprimidos/XML/PDF, la autorización y los límites de carga. Los archivos corruptos, cifrados, no soportados o que no coinciden fallan sin cambiar el borrador. Los errores mostrados aquí son mensajes seguros reconstruidos, no cuerpos de respuesta sin procesar.
- La conversión sigue sin almacenamiento. El almacenamiento de adjuntos originales pertenece a la aplicación y usa las URL existentes de listado y descarga de artefactos. No se rediseñan la importación en entradas existentes ni el selector genérico de artefactos existente.

## Implementación y reutilización

| Superficie | Responsabilidad |
|---|---|
| `ClientApp/src/entryDocumentImport.js` | Exclusión mutua de importación sin React, adición al texto más reciente, bloqueo tras abortar, Files/UUID retenidos y sesión de adjuntos secuencial con creación única. Recuerda la entrada real antes de esperar el primer adjunto. |
| `ClientApp/src/EntryDocumentUpload.jsx` | Selector único, lista ordenada de estado y hook por compositor. Memoriza el callback de creación más adjuntos suministrado a la acción de guardado existente. |
| `ClientApp/src/App.jsx` | Área de texto controlada de New Entry, aviso de límite de caracteres, enlace de recuperación y bloqueo del editor. El `ManagedForm` compartido permite desactivar opcionalmente el envío y mostrar texto de recuperación; los valores predeterminados conservan los demás formularios. No hay formularios anidados. |
| `factReview.js` existente y asistente de extracción | Contrato de guardar → generar → revisar/recuperar sin cambios. La generación recibe una entrada solo después de confirmar todos los recibos PUT de originales. |

API utilizadas:

- `POST /api/timelines/{timelineId}/document-imports`: multipart, exactamente un `file`; devuelve Markdown/tipo/nombre de archivo/tipo de contenido/longitud, sin persistencia.
- `POST /api/timelines/{timelineId}/entries` existente: creación de fuente JSON.
- `PUT /api/entries/{entryId}/documents/{documentId}`: multipart, exactamente un `file`; el navegador selecciona `crypto.randomUUID()` una vez por cada original importado correctamente. Los reintentos coincidentes devuelven el mismo artefacto.

## Verificación

Desde `dotnet/`, con las herramientas ya instaladas (sin instalar dependencias):

```bash
cd src/ProjectTimeline.UI.WebApi/ClientApp && /c/Users/biarunxa/AppData/Local/nvm/v24.19.0/node.exe --test src/*.test.js
```

```bash
cd src/ProjectTimeline.UI.WebApi/ClientApp && /c/Users/biarunxa/AppData/Local/nvm/v24.19.0/node.exe tests/entryDocumentImport.browser.mjs C:/Users/biarunxa/AppData/Local/npm-cache/_npx/9833c18b2d85bc59/node_modules/playwright/index.mjs 'C:/Program Files/Google/Chrome/Application/chrome.exe'
```

El harness del navegador ejecuta la aplicación React y el área de texto reales con stubs de API sin conexión, valida solicitudes multipart e ID estables de reintento y comprueba el orden de generación y la transición al asistente. Las respuestas sintéticas Word/PDF prueban la orquestación del frontend, **no la fidelidad de conversión**; la cobertura de formatos reales y seguridad corresponde a las pruebas existentes del conversor y API del backend. Aquí no se ejercitan el proveedor real, la concurrencia relacional ni el almacenamiento desplegado de extremo a extremo.

Vite usa un puerto localhost aislado y estricto con `configFile:false`, `envDir:false` y `envFile:false`. La caché y la salida de compilación de producción van solo a una raíz temporal del sistema operativo nueva y propia del fixture y se limpian junto con los recursos de navegador del fixture. Este harness de frontend no requiere importar entorno/configuración del proyecto, instalar, actualizar `wwwroot` ni ejecutar la suite de backend.
