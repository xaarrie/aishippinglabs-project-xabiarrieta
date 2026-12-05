# Pruebas de evaluación con escenarios congelados

Un identificador de prueba agrupa evaluaciones realizadas en momentos distintos. Su instantánea CSV se copia una sola vez desde `Evaluations`; al volver a abrir el identificador se usa la instantánea existente, no los CSV fuente de hoy. Los informes históricos y los archivos JSONL independientes no se modifican.

## Archivos

```text
Evaluations/<test-id>/
  search_facts_evaluation_scenarios.csv
  extraction_evaluation_scenarios.csv
  fact_validation_evaluation_scenarios.csv
  search/                       # extraction/ and verification/ use the same layout
    human.jsonl
    llm.jsonl
    comparison.jsonl
    run.log.json
    comparison.jsonl.lock
    worker.lock
```

Cada archivo de rol contiene todos los escenarios completados de esa suite. La separación por suite evita que el escenario número 1 de búsqueda colisione con el número 1 de extracción. Una entrada Human es una respuesta objetivo capturada que espera revisión humana; no implica que una persona ya la haya calificado. Las calificaciones LLM son orientativas.

`comparison.jsonl` se deriva de los dos archivos de rol mediante el esquema existente de comparación web. Al abrir una proyección existente desde la web, se regenera si está desactualizada o dañada. Si falta el archivo de proyección, vuelve a abrir la prueba con el comando del juez o abre su archivo de rol existente en la web; esto reconstruye la comparación antes de que pueda seleccionarse de nuevo. Las calificaciones y correcciones web actualizan su fuente de rol antes de refrescar la comparación. No edites manualmente el archivo derivado: edita desde la web. Las fuentes de rol tienen comprobaciones de integridad: los cambios externos fallan de forma segura en lugar de perder silenciosamente respuestas anteriores.

## Progreso y conservación

- Los casos completados se publican de uno en uno. Se conservan los demás casos y el otro rol.
- Publicar de nuevo la misma respuesta no tiene efecto y conserva las anotaciones. Se rechaza una respuesta distinta para una identidad completada; usa un nuevo identificador de prueba para un experimento nuevo.
- Las ejecuciones Human y LLM pueden hacerse por separado. Los archivos de rol vacíos son válidos; un archivo de rol ausente al reabrir es un error, no permiso para borrar sus resultados anteriores.
- Los archivos fuente son autoritativos. La intención de publicación recuperable y los hashes de las fuentes forman parte del estado lógico de ejecución. Las nuevas ejecuciones gestionadas mantienen `run.log.json` como manifiesto estable y el estado posterior en registros inmutables de `.run-state/`; las ejecuciones v1 heredadas conservan su log mutable. Una lectura gestionada puede completar una publicación pendiente válida y regenerar la comparación. Un UTF-8 inválido en la comparación descartable no impide la recuperación.
- La prueba inicial completa, las tres sumas de comprobación de los CSV congelados y los archivos vacíos de todas las suites se publican juntos. También se rechaza un CSV copiado que cambie antes de la primera ejecución de una suite.
- Una ejecución fallida no es un juicio Good/Bad. El estado lógico de ejecución admite secciones nombradas separadas para la evidencia del objetivo y del juez. Usa `ReadLogSnapshotAsync` o `ReadLogSectionAsync` en lugar de leer solo el manifiesto para conocer el estado actual registrado.
- El archivo `.lock` persistente coordina a todos los lectores y escritores cooperantes de una suite. Consérvalo; borrar un bloqueo retenido puede permitir escritores en conflicto. Las versiones web desactualizadas se rechazan en vez de sobrescribir silenciosamente a otro editor.
- Los identificadores usan entre 1 y 64 letras ASCII, dígitos, guiones o guiones bajos y comienzan con una letra o un dígito. Se rechazan nombres de dispositivos y recorridos de rutas. Las rutas de prueba no deben atravesar enlaces simbólicos.

La API de almacenamiento compartido comprende `EvaluationTestRun.OpenAsync`, `PublishCaseAsync`, `PublishCaseWithEvidenceAsync`, `ReadAsync`, `ReadLogSectionAsync` y `WriteLogSectionAsync`. `PublishCaseWithEvidenceAsync` confirma la procedencia de un caso junto con su respuesta mediante la misma intención de publicación recuperable. La evidencia se lee con `CaseEvidenceKey(role, number)` y no puede reasignarse mediante escrituras genéricas del log ni una publicación repetida. Usa `JudgeTestRunner extraction|validation|search --test-id <id>`; search requiere además un ámbito autorizado. El identificador es obligatorio; `--evaluations-root` sustituye `./Evaluations`. Inicia EvaluationWeb con `--root Evaluations` (o la raíz elegida) para consultar los archivos de comparación resultantes. Los ejecutables independientes heredados ya no están disponibles.
