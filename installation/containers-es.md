# Stack Compose para Linux

[English](containers.md)

Requiere Docker en modo contenedores Linux, Compose v2 con `up --wait` y GNU Make (o los comandos equivalentes `docker compose --env-file "$ENV_FILE"`). Todos los servicios declaran `linux/amd64`; en ARM se necesita emulación compatible.

Preparado para validar, no demostrado: Docker no estaba disponible en el equipo de preparación. Usá una base y un host aislados. No se restaura ningún backup automáticamente.

## Inicio rápido

1. Copiá `installation/container.env.example` **fuera del repositorio**, restringí sus permisos y reemplazá los valores de ejemplo. Las dos contraseñas de base deben coincidir. Escapá caracteres especiales según la sintaxis de Npgsql; no pongas secretos en comandos ni en Git.
2. Definí `ENV_FILE` con la ruta absoluta al archivo privado. Activá `PROJECT_TIMELINE_DEMO=true` en ese archivo solo si querés datos sintéticos.
3. Ejecutá `make up`; revisá `make logs` y el estado de salud. Abrí `http://localhost:8080` o el puerto configurado. La primera base vacía crea el administrador inicial existente, descrito en [instalación](README-es.md), con tu contraseña.
4. Iniciá sesión y consultá el proyecto sintético y su timeline MAIN desde la interfaz o con `/api/projects` autenticado. La timeline queda vacía: no se crean entradas, hechos ni trabajos de extracción. Esa lectura no llama modelos. Sin la opción demo no se crea el proyecto.

`make down` detiene el stack sin borrar volúmenes; `make up` lo reconstruye e inicia. `make test` construye una imagen SDK de pruebas con restauración bloqueada y ejecuta toda la suite no live sin red ni credenciales de modelos/base. La construcción necesita acceso a registros/paquetes; la ejecución de tests no. La etapa de pruebas usa configuración sintética verificada mediante `PROJECT_TIMELINE_TEST_SETTINGS_DIRECTORY`, nunca configuración privada del desarrollador. `make logs` sigue los logs de aplicación y base. Todos requieren `ENV_FILE=/ruta/absoluta/privada` como variable de entorno o argumento de Make.

## Seguridad y persistencia

La base no publica puertos; la aplicación solo escucha en loopback del host. El proceso no es root. Volúmenes separados conservan base, adjuntos y buzón de recuperación; los montajes existentes deben permitir escritura al usuario de la imagen. Respaldá los tres de forma coherente: el backup de base no incluye adjuntos. Los archivos de recuperación contienen enlaces sensibles: restringí acceso y retención. Ningún target borra volúmenes. Este Compose de desarrollo requiere revisión de exposición, secretos y backups antes de producción.

Al iniciar se ejecutan las migraciones y el bootstrap existentes. La demo requiere que el correo del administrador inicial pertenezca a un usuario Admin activo. No modifica usuarios y, si ya existe el código `SYNTHETIC-DEMO`, no modifica ese proyecto. Usa el servicio normal de proyecto, que crea proyecto, membresía de creador y timeline primaria en una transacción relacional. No crea entradas ni trabajos de extracción. Compose desactiva el procesamiento en segundo plano; la demo no invoca modelos. Iniciá una sola instancia a la vez: este entorno de desarrollo no coordina migraciones ni réplicas concurrentes.

Consultá los [detalles de bootstrap y readiness](demo-readiness-es.md) para las condiciones y límites probados.

`/health/ready` devuelve 200 si la aplicación inicializada alcanza la base y 503 en caso contrario. La sonda usa el ejecutable de la aplicación, sin curl. No demuestra el login ni el flujo completo.

## Juez pago (consentimiento explícito)

`make judge` rechaza la ejecución sin `PAID_JUDGE=yes`. Solo tras aprobar el costo, definí `OPENAI_API_KEY` privadamente en el shell y proporcioná `JUDGE_SUITE` (`extraction` o `validation`), `JUDGE_TEST_ID` nuevo y `JUDGE_ROOT` absoluto y externo con los CSV requeridos. Ejemplo: `make judge PAID_JUDGE=yes JUDGE_SUITE=extraction JUDGE_TEST_ID=my-new-run JUDGE_ROOT=/ruta/absoluta/privada/evaluations`. El runner escribe resultados allí y puede generar costos; up y test nunca lo invocan. Search necesita alcance de base autorizado y no está soportado por este atajo; consultá [la guía](../documentation/agent-testing.md).

Consultá el [aislamiento de dependencias](dependencies-es.md): imagen SDK alineada con `global.json`, locks NuGet y `npm ci`. Las imágenes no están fijadas por digest; no se promete identidad binaria.

## Mantener el contexto

`.dockerignore` contiene excepciones de archivos literales generadas, no directorios completos: Docker elimina las barras finales y las excepciones amplias podrían incluir archivos privados. Al agregar archivos de construcción, ejecutá `python scripts/containers/update_context.py` y revisá el diff. `--check` detecta desactualización; `python scripts/containers/test_context.py` comprueba ejemplos de privacidad. Python es una ayuda de desarrollo: un checkout preparado se construye solo con herramientas de contenedores. `make up` no regenera la lista automáticamente.

La imagen de pruebas define `SYNTHETIC_PILOT_ROOT=/src`; `.gitattributes` conserva LF en el corpus sintético y su SHA-256 original no cambia. Para ejecutar toda la suite offline local, definí también esa variable con la ruta del checkout.

## Comprobaciones observadas

Pasó la restauración bloqueada local de los 14 proyectos y las pruebas focalizadas de bootstrap/configuración. La suite no live registró 5.799 aprobadas, 27 omitidas y un conflicto de acceso compartido Windows (`IOException`, código nativo 32, informado como `labels-writer-active`) en una prueba de migración del etiquetador sin modificar. La suite **no está aprobada**: no se ocultó el fallo mediante reintentos, exclusiones ni debilitando el bloqueo. Los casos PostgreSQL/live sujetos a habilitación explícita siguen omitidos. Las comprobaciones y revisión estáticas no prueban el funcionamiento Linux/contenedores.

## Evidencia pendiente

En un host con contenedores, verificá build, readiness, login, lecturas, persistencia tras reinicio, adjuntos y conversión Linux, además de exclusión de secretos de la imagen. Registrá comandos y resultados antes de cerrar IMP-02/03. No se afirma ninguna ejecución real de contenedores ni llamada paga.
