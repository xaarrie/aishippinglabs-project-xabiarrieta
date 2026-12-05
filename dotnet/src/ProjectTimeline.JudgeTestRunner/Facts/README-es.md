# Ejecuciones de evaluación de hechos

[English](README.md)

Use un ID de prueba para capturar respuestas de hechos y juzgarlas de forma independiente frente a un corpus congelado. No se usa ninguna base de datos de la aplicación.

## Inicio rápido

1. Coloque los tres CSV de evaluación en `Evaluations/` (o seleccione otro directorio existente con `--evaluations-root`).
2. Ejecute `dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner -- extraction --test-id pilot --evaluations-root Evaluations` o seleccione `validation` en su lugar. El ID de prueba es obligatorio.
3. Cada selección juzga la suite elegida y captura las respuestas faltantes del agente antes de juzgarlas.

La primera invocación congela los tres CSV en `<root>/<id>/`. Cada suite tiene `human.jsonl`, `llm.jsonl`, `comparison.jsonl` derivado y `run.log.json`; `worker.lock` serializa los trabajadores de hechos. Las respuestas Human no están calificadas hasta que se etiquetan en la web. Los resultados publicados y anotaciones web sobreviven a invocaciones posteriores. Los corpus actuales de `Evaluations` se interpretan como 30 escenarios de extracción y 53 de verificación.

Cada escenario escribe primero respuestas, procedencia y estado de intento en un espacio de trabajo aislado. Los archivos agregados del visor solo muestran esos resultados cuando termina la ejecución local y tiene éxito la consolidación verificada. Un fallo de escritura del agregado informa de un hueco técnico y conserva los datos locales para reanudar después; la cancelación deja el estado local sin forzar consolidación.

La limpieza elimina solo los archivos verificados de un escenario consolidado, nunca archivos seleccionados por un comodín al inicio. La limpieza interrumpida se reanuda de forma segura. Los intentos Started o fallidos no se repiten automáticamente: inspeccione el registro y use un ID nuevo para un reintento autorizado por separado. La evidencia de origen ausente o inválida provoca un rechazo seguro. Los fallos técnicos son huecos, no calificaciones Bad. Un escenario de verificación que no necesita modelo registra un diagnóstico sin modelo, no una respuesta inventada.

## Opciones del ejecutor

Seleccione `extraction` o `validation`, proporcione `--test-id` y opcionalmente configure `--evaluations-root`. Defina `OPENAI_API_KEY` en el proceso lanzador para llamadas autorizadas al modelo; `--help` funciona sin red.

Las sustituciones de modelo y tiempo de espera y las rutas explícitas de entrada/salida pertenecen a la API de biblioteca heredada. No son opciones del ejecutor gestionado.
