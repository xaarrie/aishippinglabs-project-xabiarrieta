# Evaluaciones adicionales gestionadas

[English](README.md)

Ejecute una suite adicional gestionada con un ID de prueba para capturar y juzgar casos frente al corpus congelado. Cada caso conserva su respuesta, evidencia y estado de intento de forma independiente antes de consolidarlos en los archivos existentes del visor.

## Visibilidad y recuperación

El visor solo muestra los resultados agregados después de la ejecución local de los casos y de una consolidación verificada. Un fallo de escritura del agregado informa de un hueco técnico y conserva los datos locales para reanudar. La cancelación detiene el proceso sin forzar consolidación ni limpieza. Un intento Started o fallido no se repite; use un ID de prueba nuevo para un reintento autorizado por separado.

Tras la verificación, la limpieza elimina únicamente los archivos pertenecientes al caso consolidado. La limpieza interrumpida se reanuda de forma segura; el inicio nunca elimina archivos mediante comodines. Se conservan las anotaciones y ejecuciones históricas existentes, y la procedencia ausente o inválida provoca un rechazo seguro.
