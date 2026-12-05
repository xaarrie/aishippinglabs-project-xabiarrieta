# Almacenamiento aislado por escenario

[English](README.md)

`EvaluationTestRun` puede mantener separados los resultados y fases de ejecución de cada escenario hasta consolidarlos en los archivos existentes de la suite. Así, una escritura fallida del agregado no tiene por qué descartar el trabajo local completado. Los llamadores deben implementar el manejo de excepciones por escenario; la API de almacenamiento no ejecuta ni reintenta modelos.

## Ciclo de vida

1. Abra el agregado y valide el corpus congelado, el ámbito y el arrendamiento del trabajador.
2. Use `InspectScenarioAsync(number)` en la comprobación previa. Devuelve resultados efectivos y secciones de registro desvinculados, incluida evidencia válida de publicación pendiente, sin recuperar, limpiar ni crear un espacio de escenario. Si existe un hijo, `PhaseKeys` expone su conjunto completo de claves propias para la comparación previa; si no, es null. Valide ese conjunto para cada hijo existente antes de acceder a credenciales o llamar al proveedor. La inspección también rechaza fases agregadas que entren en conflicto con la línea base original del hijo. `EvaluationTestRun.IsPathGuardFailure(exception)` distingue guardas fatales de rutas con puntos de reanálisis de errores recuperables de E/S, conservando el tipo y mensaje originales de la excepción; los ejecutores nunca deben continuar tras una de esas guardas.
3. Abra cada caso con `OpenScenarioAsync(number, phaseKeys)`. Proporcione el mismo conjunto completo de claves de fase en todos los modos de ejecución. Las claves deben contener el token del número de caso delimitado por `-` o `:`; los espacios de nombres de metadatos y evidencia están reservados.
4. Persista Started antes de llamar al proveedor y su resultado después mediante el almacén devuelto. Un intento Started o fallido no autoriza repetir la llamada.
5. Tras la ejecución local, llame a `ConsolidateScenarioAsync(number)`. Fusiona con el agregado actual bloqueado, conserva las anotaciones Human existentes, confirma resultados, evidencia y fases y solo entonces limpia archivos propios verificados.

El llamador debería terminar la ejecución local antes de consolidar el agregado para que un fallo de escritura del agregado no impida ejecutar otros casos. La cancelación deja el estado local disponible para reanudar, sin forzar limpieza.

## Archivos y recuperación

Los archivos existentes `human.jsonl`, `llm.jsonl` y `comparison.jsonl` conservan sus formatos y bloqueos. Las ejecuciones nuevas usan un manifiesto estable `run.log.json` y registros inmutables en `.run-state/<owner>/`; `LogPath` identifica el manifiesto físico, **no** el registro lógico actual. Use `ReadLogSnapshotAsync` para una instantánea lógica desvinculada y validada sin recuperar escrituras de roles pendientes, o `ReadLogSectionAsync` para una sección. Las ejecuciones v1 heredadas conservan su comportamiento de registro mutable; no hay migración histórica. El trabajo local reside bajo `.scenarios/<number>/<suite>/` de la suite; `.scenarios/<number>.owner.json` vincula su generación, corpus y propiedad de fases.

Cada agregado e hijo tiene su propio bloqueo y secuencia. Los registros vinculan su ordinal, propietario explícito y predecesor al manifiesto. Se rechazan inventarios o cadenas de hashes corruptos antes de una mutación normal. La cadena no es una firma y no detecta la eliminación de un sufijo válido completo.

- Una consolidación fallida conserva los resultados locales y el estado que impide repetir llamadas.
- Un punto de control duradero del agregado vincula resultados fusionados, evidencia, fases y hashes de archivos propios antes de la limpieza.
- La limpieza elimina archivos exactos conocidos, no mediante comodines al inicio. Archivos desconocidos o modificados impiden eliminarlos.
- El marcador de propiedad se elimina después del directorio de datos. Tras el cierre, la limpieza interrumpida se reanuda comprobando cada archivo propio restante contra el punto de control confirmado; solo se permiten archivos ausentes con el marcador correspondiente de generación cerrada. Las entradas desconocidas, modificadas o con puntos de reanálisis impiden la eliminación.
- Los manejadores existentes del escenario dejan de ser válidos después del cierre o sustitución de la generación.
- No se migra ni limpia ninguna ejecución histórica solo por añadir esta API. Reanude ejecuciones aisladas inacabadas con una versión que entienda los espacios de escenario; los binarios antiguos no pueden inspeccionar trabajo sin consolidar.

## Verificación

`EvaluationScenarioIsolationTests` cubre aislamiento, consolidación, inspección sin mutaciones, manejadores obsoletos, rechazo de propiedad y limpieza interrumpida. Los casos específicos de Windows usan lectores sintéticos mantenidos abiertos para reproducir la denegación de sustitución/eliminación; no demuestran qué proceso causó ningún incidente histórico de acceso denegado.
