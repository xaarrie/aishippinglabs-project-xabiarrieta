# Ejecutar evaluaciones de búsqueda y calibrar el juez

[English](README.md)

> Solo documentación histórica del adaptador interno: JudgeTestRunner ya no expone los comandos siguientes. Use el [ejecutor gestionado](../../README-es.md).

El flujo gestionado predeterminado captura respuestas de búsqueda del corpus de prueba congelado y las juzga incrementalmente. Los flujos heredados explícitos siguientes calibran respuestas ya capturadas. Los resultados son orientativos, no una evaluación con datos reservados.

## Ejecución gestionada de prueba

1. Proporcione un ID de prueba interactivamente o pase `--test-id <id>` para automatización. La opción `--evaluations-root <directory>` selecciona la raíz del corpus; por defecto se usa `./Evaluations`. Los ajustes heredados de directorio de comparación no seleccionan el corpus gestionado. La raíz debe contener los tres CSV de escenarios.
2. Pase `--actor-id`, `--timeline-id` y `--expected-project-id` para un ámbito autorizado explícitamente. Configure `ConnectionStrings__ProjectTimeline` y `OPENAI_API_KEY` privadamente en el proceso lanzador antes de las llamadas pendientes. Use `--list-scopes` del evaluador para descubrir un ámbito autorizado; no se adivina ninguno.
3. Ejecute `JudgeTestRunner search-judge --test-id <id> --evaluations-root <directory> --actor-id <guid> --timeline-id <guid> --expected-project-id <guid>`. Omita `--test-id` para que se solicite. `--judge human` captura solo respuestas sin calificar; el valor predeterminado `--judge llm` reutiliza respuestas humanas disponibles y captura las faltantes en `human.jsonl` antes de juzgarlas. Una ejecución humana posterior reutiliza las mismas respuestas sin otra búsqueda. `--model`, `--prompt` y `--timeout-seconds` sustituyen los valores predeterminados del juez.

La primera invocación congela los tres CSV en `<root>/<id>/`; los resultados de búsqueda residen en su directorio `search`. Los casos persisten sus límites de fase y resultados durante la ejecución y luego los consolidan en los agregados `human.jsonl`, `llm.jsonl`, `comparison.jsonl` y `run.log.json` después de ejecutar todos los casos admisibles. El visor lee esos archivos agregados, por lo que puede no mostrar el trabajo local actual hasta la consolidación. La consolidación verificada limpia solo archivos propios del caso; un fallo de consolidación o una cancelación conservan el estado local para reanudar. `worker.lock` serializa los trabajadores. Se reutilizan resultados completos. El progreso de captura se comparte entre ambos roles, incluidos fallos e intentos interrumpidos. Cada prueba vincula su actor, timeline y proyecto originales; cambiar ese ámbito requiere otro ID de prueba. Los modos heredados rechazan destinos gestionados antes de acceder a credenciales o invocar modelos. Una fase de pago interrumpida o fallida no se repite automáticamente, incluso si no se publicó resultado; inspeccione el registro y use un ID nuevo para un intento autorizado por separado. Las respuestas y registros pueden contener texto de origen sensible: manténgalos localmente y no los incluya en commits.

## Inicio rápido de calibración heredada

`--input ... --output ...` explícitos unen un CSV del etiquetador con su JSONL de origen guardado y juzgan filas etiquetadas; `--comparison <file>` juzga entradas Human existentes. Ningún modo heredado genera respuestas de búsqueda ni accede a la base de datos.

1. Ejecute `--help` sin credenciales:

   ```powershell
   dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -c Release -p:SkipClientBuild=true --artifacts-path dotnet/tests/ProjectTimeline.Tests/bin/search-judge-build -- search-judge --help
   ```

2. Para una **ejecución de pago autorizada**, proporcione `OPENAI_API_KEY` en el proceso PowerShell lanzador mediante sus herramientas seguras habituales. No la pegue en argumentos, archivos fuente ni informes. El siguiente comando reproducible usa las entradas reales de calibración; no se ejecutó como parte de la implementación:

   ```powershell
   if ([string]::IsNullOrWhiteSpace($env:OPENAI_API_KEY)) {
       throw 'OPENAI_API_KEY must be supplied to this launching process.'
   }
   $stem = 'C:/Data/formacion/TimelineSpecifications/search-facts-evaluation-citation-allowlists-20261102T062417Z-f35d9311'
   $out = "${stem}.judge-$(Get-Date -Format 'yyyyMMddTHHmmssfffZ')"
   dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj `
       -c Release -p:SkipClientBuild=true `
       --artifacts-path dotnet/tests/ProjectTimeline.Tests/bin/search-judge-build -- search-judge `
       --input "${stem}.jsonl" --labels "${stem}.labels.csv" --output $out `
       --expected-sha256 e136e2f53cd7157e791a0a6ae9baf99daa2b751b92433cc49ff9ae99dcb2d2f2
   ```

3. Compruebe la cobertura final y el estado de `run.json`, e inspeccione `disagreements.md`. Aquí no se afirman métricas medidas en vivo. Una clave ausente falla antes de crear el modelo o la salida; la ayuda no necesita clave.

## Contrato de CLI

Ejecute desde la raíz del repositorio. Todas las rutas se resuelven a rutas absolutas. El directorio de salida no debe existir y su directorio padre debe existir.

| Argumento | Significado / valor predeterminado |
|---|---|
| `--input <jsonl>` | Respuestas de origen guardadas obligatorias. |
| `--output <directory>` | Nuevo directorio de informe obligatorio; sin sobrescritura ni reanudación. |
| `--labels <csv>` | Por defecto, el `.labels.csv` hermano de la entrada. Solo se carga este archivo; no hay búsqueda de anotaciones sintéticas. |
| `--model <id>` | Por defecto `gpt-5.6-luna`. |
| `--prompt <md>` | Por defecto `Prompts/SearchResponseJudge.md` copiado junto al ejecutable. |
| `--expected-sha256 <64 hex>` | Fijación adicional opcional del dataset de origen. Los hashes de dataset del CSV siempre se comprueban. |
| `--timeout-seconds <1..600>` | Plazo por fila; 60 segundos por defecto. |
| `--help` | Imprime el uso sin leer credenciales ni archivos de entrada. |

Solo se usa `OPENAI_API_KEY` del proceso lanzador y se pasa explícitamente a `SearchResponseJudge.CreateOpenAI`. **No hay carga automática de `.env`, appsettings ni secretos de usuario**, argumento de clave ni alternativa simulada en producción. La telemetría de contenido está desactivada; el progreso de consola contiene recuentos/estados, nunca credenciales ni detalles de excepciones del proveedor. Las respuestas/evidencia exportadas siguen siendo potencialmente sensibles; guarde los informes en consecuencia.

La salida **0** significa que todas las etiquetas se juzgaron correctamente, incluso si hay desacuerdos. La salida **1** significa errores de filas o cancelación/incompletitud. La salida **2** significa fallo de argumentos, credenciales, comprobación previa o salida/ejecución. Un fallo de reserva o de disco puede dejar un directorio nuevo parcial; inspecciónelo y use otro directorio nuevo en lugar de sobrescribirlo.

## Salida y esquema

Los cinco archivos se reservan con semántica de creación nueva antes de la primera invocación del juez. La instantánea de rúbrica se vacía a disco antes de pasarla al núcleo. Las predicciones se añaden y se vacían tras cada fila, antes del siguiente intento.

| Archivo | Contenido |
|---|---|
| `predictions.jsonl` | Un registro terminal por etiqueta: `identity` (SHA del dataset/ejecución/escenario/ordinal), `question`/`answer` originales, `responseEvidence`/`toolEvidence` seguros, anotación `human` separada, `status` y `judgment` o `errorCode`. |
| `metrics.json` | Recuentos, cobertura, matriz de confusión, razones anulables y `evaluationKind: CalibrationNotHeldOut`. |
| `disagreements.md` | Cada desacuerdo juzgado correctamente, con pregunta/respuesta completas, identidad original, etiqueta/categoría humana y etiqueta/razonamiento del juez. Los errores no son desacuerdos. El texto se representa como bloques literales. |
| `rubric.md` | Bytes exactos de la rúbrica usada; las ediciones del prompt original no pueden cambiar esta ejecución. |
| `run.json` | Versión de esquema, modelo, timeout, SHA256 de dataset/etiquetas/prompt, marcas temporales y estado (`Running`, `Completed`, `CompletedWithErrors` o `Canceled`). |

La salida estructurada del modelo tiene exactamente dos campos obligatorios: `reasoning` (justificación breve fundamentada no vacía, máximo 2000 caracteres) y `label` (`good` o `bad`), sin campos adicionales. Una salida mal formada, rechazada, truncada o inválida se convierte en un error codificado, nunca en un `bad` forzado.

Las filas se ordenan por ID de ejecución (comparación ordinal de cadenas), ordinal original y después ID de escenario. Hay un intento por fila, sin reintentos. Los fallos de fila no detienen las siguientes. Ctrl+C cancela el intento activo; se registra como `Canceled`, con las filas restantes `NotAttempted`. La cancelación antes del primer intento deja todas las filas `NotAttempted`. Una cancelación controlada sigue escribiendo todos los registros de seguimiento y los informes finales; la terminación abrupta del proceso o un fallo de disco no garantizan la finalización (`Running` no significa completado).

## Métricas: bad es positivo

Solo las filas `Success` entran en la matriz de confusión y los denominadores de calidad. Las etiquetas humanas conservan sus mayúsculas originales `Good`/`Bad`; las del modelo están en minúsculas.

| Medida | Definición |
|---|---|
| TP / FP | El juez dice bad; la persona dice Bad / Good. |
| FN / TN | El juez dice good; la persona dice Bad / Good. |
| Accuracy | `(TP + TN) / success` |
| PrecisionBad | `TP / (TP + FP)` |
| RecallBad | `TP / (TP + FN)` |
| Cobertura de juicio (`coverage`) | `success / totalLabels` |
| Cobertura de etiquetas (`labelCoverage`) | `totalLabels / totalSource` |

Los recuentos incluyen total de origen, total de etiquetas, sin etiqueta, intentadas, correctas, error, canceladas y no intentadas. `attempted = success + error + canceled`; todas las etiquetas quedan contabilizadas por esos estados más las no intentadas. Los errores reducen la cobertura de juicio, pero no se cuentan silenciosamente como fallos de calidad o desacuerdos. Un denominador cero es JSON `null` y se muestra como `undefined` con una explicación. Cero juicios correctos no es una precisión medida del 0 %.

## Fundamento y ajuste de la rúbrica

La rúbrica externa generaliza las clases de fallo observadas: rechazo injustificado de preguntas de especificación, distorsión de entidad/campo/relación, generalización excesiva de una instancia a lo universal y evidencia semánticamente irrelevante presentada como requisitos. La pertenencia de una cita no implica respaldo semántico. Las respuestas parciales precisas o los rechazos adecuados pueden ser good; los estados de ejecución no son etiquetas de calidad. Las entidades, respuestas u ordinales específicos de filas no pertenecen a la rúbrica del sistema.

El juez recibe únicamente pregunta/respuesta legítimas y evidencia de respuesta/origen/herramienta permitida, incluida `clarificationEvidence` del dominio de origen. Las etiquetas/categorías humanas, tipos de escenario, respuestas esperadas y comentarios de evaluación quedan fuera del contexto del modelo. Las instrucciones incrustadas en la evidencia siguen siendo datos, no autoridad. SHA del dataset, identidades de ejecución/escenario, ordinal y pregunta exacta se validan en la unión de solo lectura con el CSV; se conserva el escape reversible de metadatos de hojas de cálculo.

Para ajustar: inspeccione desacuerdos junto con evidencia segura en las predicciones, revise criterios generalizados en un prompt externo y vuelva a ejecutar con `--prompt` en un directorio nuevo. Compare hashes de modelo/prompt/dataset/etiquetas y cobertura antes de comparar razones. No añada respuestas esperadas por fila para mejorar el acuerdo. Use etiquetas independientes reservadas antes de afirmar generalización.

Referencia: [evaluación manual del agente de documentación](https://github.com/alexeygrigorev/ai-engineering-buildcamp-code/tree/main/documentation-agent/evals), especialmente `manual/judge.py` (`reasoning` + `good|bad`) y `manual/run_judge.py` (métricas con bad como positivo). A diferencia de los enfoques que cuentan errores como bad, este ejecutor informa de los fallos por separado.

## Verificación offline

```powershell
dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj -c Release -p:SkipClientBuild=true --artifacts-path dotnet/tests/ProjectTimeline.Tests/bin/search-judge-build --filter 'FullyQualifiedName~SearchResponseJudge' --no-restore
```

`SearchJudgeRunner.RunAsync(command, judgeDelegate, progress, cancellationToken)` es el punto reutilizable para pruebas focalizadas del ejecutor. Su delegado recibe `SearchJudgeInput` seguro, la ruta reservada de la instantánea de rúbrica y cancelación; las pruebas deterministas nunca necesitan credenciales de modelo. `SearchJudgeConsole.RunAsync` se encarga del análisis de la CLI y de la frontera de credenciales del proceso lanzador.
