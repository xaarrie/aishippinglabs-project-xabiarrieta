# Etiquetar resultados de evaluación localmente

[Inicio](../../../README-es.md) · [English](README.md)

Lee la pregunta exacta y la respuesta completa del agente, y pulsa **Good** o **Bad** para guardar inmediatamente una decisión humana. Esta aplicación independiente de Razor Pages para .NET 10 no necesita clave API, base de datos, Python ni arrancar la WebApi de producción. Nunca llama al agente ni asigna etiquetas automáticamente.

## Inicio rápido

Desde la raíz del repositorio, con el SDK de .NET 10 instalado:

```sh
dotnet restore dotnet/ProjectTimeline.sln --artifacts-path dotnet/tests/ProjectTimeline.Tests/bin/labeler-build --ignore-failed-sources -p:NuGetAudit=false
dotnet build dotnet/ProjectTimeline.sln --no-restore -c Release -p:SkipClientBuild=true --artifacts-path dotnet/tests/ProjectTimeline.Tests/bin/labeler-build
dotnet dotnet/tests/ProjectTimeline.Tests/bin/labeler-build/bin/ProjectTimeline.EvaluationLabeler/release/ProjectTimeline.EvaluationLabeler.dll --input "C:/Data/formacion/TimelineSpecifications/search-facts-evaluation-citation-allowlists-20261102T062417Z-f35d9311.jsonl"
```

Abre **http://localhost:5198**. La evaluación proporcionada tiene 50 registros. Arrancar la aplicación y consultar registros no crea anotaciones. La primera etiqueta confirmada crea este CSV predeterminado:

```text
C:/Data/formacion/TimelineSpecifications/search-facts-evaluation-citation-allowlists-20261102T062417Z-f35d9311.labels.csv
```

Detén la aplicación con Ctrl+C. Reiníciala con el mismo comando para reanudar las etiquetas existentes. Las páginas Razor se compilan y JavaScript/CSS se incrustan, de modo que la DLL compilada funciona desde la raíz del repositorio sin usar el directorio del proyecto como directorio de trabajo.

| Opción CLI | Significado |
|---|---|
| `--input <results.jsonl>` | JSONL de evaluación UTF-8 existente y obligatorio; solo lectura. |
| `--labels <labels.csv>` | CSV opcional en un directorio existente; por defecto `Path.ChangeExtension(input, ".labels.csv")`. No debe coincidir con la entrada ni usar alias mediante enlaces. |
| `--port <1024-65535>` | Puerto local opcional; por defecto `5198`. |
| `--help` | Muestra el uso sin abrir entrada, etiquetas ni un listener. |

Para probar en el navegador, usa una ruta de etiquetas independiente bajo el directorio ignorado `dotnet/tests/ProjectTimeline.Tests/bin/labeler-browser/`, no el CSV de etiquetas real. Crea antes ese directorio. No anotes resultados reales como prueba.

## Flujo de etiquetado

1. Lee **Question** y **Full agent response**. El texto está completo, se puede seleccionar y desplazar, y no se representa como HTML o Markdown ejecutable. Despliega el JSON completo de la respuesta, los mensajes guardados, errores, diagnósticos o el registro bruto para ver otros campos guardados. Una respuesta null indica explícitamente que no se guardó respuesta final; una respuesta vacía se identifica por separado.
2. Pulsa **Good** o **Bad**. No hay botón Save ni avance automático. **Saved** aparece solo después de que el servidor confirme la persistencia duradera.
3. **Bad** guarda inicialmente `uncategorized` y enfoca el desplegable de categoría. Elegir una categoría vuelve a guardar. **Good** borra cualquier categoría de fallo anterior.
4. Usa **Previous**, **Next** o **Jump to record**. Todas las decisiones guardadas se pueden editar. Una nueva visita a `/` reanuda en el primer registro sin etiquetar, después en el primer Bad que aún necesita categoría y, si todos están completos, en el primer registro.

El progreso muestra etiquetados/total y cuántas etiquetas Bad aún necesitan categoría. Los resultados registrados y estados de investigación como Refused/Partial/Complete son metadatos, **no etiquetas humanas**.

Códigos canónicos de categorías (distinguen mayúsculas y minúsculas):

```text
uncategorized, hallucination, wrong-scope, incomplete, incorrect-answer,
wrong-citation, unnecessary-refusal, technical-error, other
```

**Download saved CSV** recupera únicamente el archivo de etiquetas configurado y sin cambios de esta sesión como `evaluation-labels.csv`; no selecciona archivos arbitrarios ni escribe etiquetas. Está disponible después de guardar la primera etiqueta. No existe control para restablecer o borrar etiquetas.

## Identidad y codificación del CSV

Solo aparecen en el CSV los registros anotados, en el orden del conjunto de datos. Las respuestas completas no se duplican; une las etiquetas con el JSONL original para obtener las respuestas y los detalles brutos.

| Columna | Contrato de la versión 1 |
|---|---|
| `version` | `1` |
| `datasetSha256` | SHA256 en minúsculas de los bytes exactos del JSONL, incluidos BOM y finales de línea; **no** el `inputSha256` del CSV original de preguntas. |
| `runId`, `scenarioId` | Cadenas opacas del JSONL que distinguen mayúsculas y minúsculas; no se limitan a GUID. La clave de unión es `(datasetSha256, runId, scenarioId)`. |
| `ordinal` | Ordinal positivo original del escenario, para visualización/validación, no identidad. |
| `question` | Metadato de la pregunta original, con el escape para hojas de cálculo descrito abajo. Las preguntas duplicadas siguen siendo registros separados. |
| `label` | Exactamente `Good` o `Bad`. |
| `failureCategory` | Vacío para Good; uno de los códigos canónicos para Bad. `uncategorized` indica visiblemente que falta seguimiento. |
| `revision` | Revisión positiva por registro, incrementada en cada guardado confirmado. |
| `updatedUtc` | Marca temporal UTC ISO 8601 que permite conversión de ida y vuelta, con desplazamiento `+00:00`. |

El CSV es UTF-8 estricto sin BOM, con finales de fila CRLF. Todos los campos llevan comillas dobles; las comillas internas se duplican y se conservan comas/CR/LF internos (RFC 4180). El lector también acepta un BOM UTF-8 opcional. Valida todo el archivo, incluidos esquema, identidades, pregunta/ordinal, etiquetas, revisiones y marcas temporales, antes de aceptar anotaciones.

### Escape reversible para hojas de cálculo

Solo las tres columnas de metadatos `runId`, `scenarioId` y `question` pueden recibir un apóstrofo adicional al principio:

- Los metadatos ordinarios no cambian, por lo que los ID normales se unen directamente al JSONL.
- Añade el prefijo a valores que comienzan por apóstrofo o contienen un carácter de control inicial (incluso después de espacios iniciales).
- Añade el prefijo a valores cuyo primer carácter que no sea espacio es `=`, `+`, `-` o `@`.

Por ejemplo, `opaque-run:0001` permanece igual, `=SUM(1,2)` pasa a ser `'=SUM(1,2)` y un `'literal` original pasa a ser `''literal` (antes del entrecomillado normal del CSV). Al leer, elimina **exactamente un** apóstrofo inicial si existe; de lo contrario, conserva el texto seguro sin cambios. Se rechazan metadatos inseguros sin prefijo. El mismo decodificador acepta los metadatos siempre prefijados del escritor anterior de la versión 1, incluidos los ID ordinarios, sin descartar etiquetas. Un guardado posterior correcto usa la regla de escape mínimo; al arrancar no se sobrescribe mediante migración. Decodifica estas celdas de metadatos antes de unir ID peligrosos o con forma de apóstrofo. El JSONL sigue siendo el texto fuente exacto.

## Persistencia y recuperación

Cada guardado serializa el siguiente CSV completo en un archivo temporal único del mismo directorio, lo vuelca al disco, reemplaza atómicamente el destino y solo entonces publica la nueva revisión en memoria. Las confirmaciones fallidas conservan el CSV y el estado anteriores. No consideres guardado un clic sin confirmar.

| Situación | Acción |
|---|---|
| Otro etiquetador posee el CSV | Detén ese escritor y reinicia. Un `<labels.csv>.lock` exclusivo impide procesos simultáneos. El archivo auxiliar puede permanecer tras la salida; su mera presencia no implica un bloqueo activo. No lo borres para eludir un escritor. |
| Pestaña obsoleta / conflicto de revisión | Ese clic no se guardó. Recarga el estado guardado, revisa la decisión actual y vuelve a etiquetar. |
| CSV modificado externamente | No se intenta sobrescribirlo. Detén la aplicación, conserva el archivo externo y reinicia para validarlo/recargarlo. Recargar solo la página no importa los cambios en disco. Las descargas también rechazan archivos modificados. |
| Error de almacenamiento | Permanece la decisión confirmada anterior. Comprueba directorio/permisos/almacenamiento y recarga o reintenta según se indique. |
| Confirmación no disponible | El clic puede haber llegado al disco. Los controles detienen nuevas ediciones; recarga el estado guardado antes de reintentar. |
| Entrada/CSV mal formado, conjunto incorrecto, identidad duplicada/desconocida o metadatos inseguros | El arranque falla con un código de error seguro y número de línea cuando está disponible. Corrige el origen o selecciona el CSV correspondiente; no borres etiquetas existentes para silenciar la validación. |

## Seguridad local y verificación

La aplicación solo escucha en loopback e ignora la configuración de URL del entorno. Valida Host/puerto y clientes loopback, exige POST del mismo origen protegidos contra falsificación de solicitudes y solo acepta campos de formulario fijos. Las solicitudes HTTP no pueden seleccionar rutas del sistema de archivos. Todo el texto de resultados se codifica; los recursos son locales, con una política restrictiva de seguridad de contenido y sin fuentes, scripts ni llamadas a modelos remotos. Las claves de protección de datos son efímeras en memoria y no se escriben en un perfil de usuario. Recarga las pestañas tras reiniciar para obtener un nuevo token contra falsificación. Loopback no autentica frente a otros usuarios/procesos locales; ejecuta solo en una máquina de confianza y protege el CSV y el conjunto de datos con permisos del sistema de archivos.

Ejecuta la cobertura determinista focalizada después de la restauración anterior:

```sh
dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore -c Release -p:SkipClientBuild=true --artifacts-path dotnet/tests/ProjectTimeline.Tests/bin/labeler-build --filter "FullyQualifiedName~EvaluationLabeler"
```

Las pruebas usan únicamente fixtures sintéticos únicos y conservados bajo la salida de pruebas ignorada. La cobertura incluye guardado/reinicio, uniones por ID bruto, escape/CSV heredado, conjuntos de datos inválidos, confirmaciones fallidas, bloqueos de procesos, pestañas obsoletas/ediciones externas, texto largo codificado, rechazo por antifalsificación/Host/origen/ruta, descarga y servicio de la DLL compilada fuera del directorio de trabajo del proyecto. La verificación en navegador con datos reales es un paso independiente.

Inspiración del flujo: [la aplicación de evaluación manual de buildcamp](https://github.com/alexeygrigorev/ai-engineering-buildcamp-code/blob/main/documentation-agent/evals/manual/app.py). Esta es una adaptación independiente en .NET, no su implementación Python, juez automatizado, representación HTML insegura ni restablecimiento destructivo.
