# Migración de PostgreSQL

[Inicio](../../../../README-es.md) · [English](README.md)

La cadena de migraciones comienza con `202610010001_InitialCreate.cs`. Los hechos de la cronología usan `20261018000100_TimelineFacts.cs` y su modelo de diseñador congelado. Esa migración ejecuta `CREATE EXTENSION IF NOT EXISTS vector;` y crea una columna `vector(1536)`; los archivos oficiales de pgvector deben estar ya instalados en el servidor PostgreSQL y el rol de migración necesita permiso para crear extensiones (o que un administrador la haya creado previamente en esa base de datos).

Sigue la [guía de despliegue de hechos de cronología](../../../docs/timeline-facts-es.md) para la configuración diferida por un administrador de Windows, la copia de seguridad, la revisión de SQL sin conexión, la configuración segura de secretos, el arranque y las comprobaciones relacionales opcionales en una base desechable. Instalar los archivos del servidor y habilitar la extensión por base de datos son pasos distintos. Nunca incluyas una contraseña de conexión en los argumentos de comandos ni elimines o restablezcas la base de datos de la aplicación para que pasen las migraciones. La instalación real de la extensión y la ejecución relacional siguen pendientes.

La aplicación usa `Database.MigrateAsync()` al arrancar. No llama a `EnsureCreatedAsync()`; la carga inicial de desarrollo es independiente y solo requiere `PROJECT_TIMELINE_ADMIN_PASSWORD` cuando la base de datos migrada no tiene usuarios.
