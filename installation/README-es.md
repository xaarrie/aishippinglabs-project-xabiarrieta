# Instalar la base para revisión
[README](../README-es.md) · [English](README.md) · [Aplicación](../documentation/applications-es.md)

## Backup incluido y verificación

[projecttimeline-test-data.backup](projecttimeline-test-data.backup) es un dump personalizado de la base de prueba configurada en la web, generado con PostgreSQL 18.6 y `--no-owner --no-acl`. El propietario autorizó expresamente exportar estos datos de prueba. Incluye cuentas, hashes de contraseñas y contenido: usalo solo para esta revisión local, nunca como datos productivos ni credenciales reutilizables. No incluye claves OpenAI ni archivos de configuración de la aplicación.

- Tamaño: **132.077 bytes**.
- SHA-256: `bd81eed4a582b6c161c4b9307bfc2f22e33d7b4880b79901d340725f426168e3`.
- `pg_dump`: código 0; listado `pg_restore --list`: código 0, 168 líneas.
- Restauración real en una base nueva separada: código 0; **11 entradas y 134 hechos** consultables.
- Se conserva localmente `projecttimeline_docs_restore_20261126`; la base original no se sobrescribió.

Esto verifica restauración en el host PostgreSQL 18.6 existente, no instalación completa en una máquina limpia. Los archivos adjuntos están fuera de PostgreSQL: el dump incluye metadatos, no sus bytes. Algunos enlaces históricos pueden necesitar archivos adicionales.

El archivo es una copia de la base de datos, no de toda la aplicación en ejecución. Listarlo permite revisar su contenido; restaurarlo en una base separada hace que sus registros se puedan consultar. Ninguno de esos pasos restaura los adjuntos externos.

## Restauración segura

Instalá PostgreSQL 18, archivos de extensión pgvector compatibles y utilidades cliente. Agregá `pg_dump`, `pg_restore`, `createdb` y `psql` al PATH. Configurá `PGHOST`, `PGPORT`, `PGUSER` y autenticación de forma privada, preferentemente mediante archivo de contraseñas PostgreSQL protegido. No pongas contraseñas en comandos ni en el repositorio.

Desde la raíz, elegí un nombre de base **nuevo y sin usar**:

```sh
pg_restore --list installation/projecttimeline-test-data.backup
createdb projecttimeline_review
pg_restore --exit-on-error --no-owner --no-acl --dbname projecttimeline_review installation/projecttimeline-test-data.backup
psql --dbname projecttimeline_review -c 'SELECT count(*) FROM "TimelineEntries"; SELECT count(*) FROM "TimelineEntryFacts";'
```

Los recuentos esperados son 11 y 134. No agregues `--clean`, no restaures sobre la fuente ni reutilices un destino tras un fallo sin investigarlo. El rol necesita permisos para crear extensión/esquema. Consultá [requisitos de migraciones](../dotnet/src/ProjectTimeline.Database/Migrations/README-es.md).

## Configurar aplicaciones

Definí privadamente `ConnectionStrings__ProjectTimeline` para el destino restaurado con su host, puerto, base, usuario y contraseña. Configurá una **nueva** `Authentication__SigningKey`; no reutilices ajustes del desarrollador. Arrancá con `--no-launch-profile` según la [guía](../documentation/applications-es.md). El arranque puede aplicar migraciones: apuntá únicamente a tu base restaurada.

El backup ya tiene usuarios. `PROJECT_TIMELINE_ADMIN_PASSWORD` solo inicializa una tabla de usuarios vacía; no restablece usuarios restaurados. Obtené una contraseña de prueba del propietario por canal privado o utilizá el flujo de recuperación de la aplicación. Un hash no sirve como contraseña de inicio de sesión. Este acceso sigue siendo requisito para reproducir la experiencia completa.

Configurá `OPENAI_API_KEY` en cada proceso que ejecute agentes o jueces reales; cada revisor aporta su clave. Visor y etiquetador no requieren base ni clave. El search judge también necesita identificadores autorizados de usuario/timeline/proyecto, conservados en el backup; consultá [pruebas y jueces](../documentation/agent-testing-es.md). Los jueces de extracción/verificación no necesitan esta base.

## Otro backup

Con base de prueba seleccionada expresamente y autenticación privada:

```sh
pg_dump --format=custom --no-owner --no-acl --file installation/new-test-data.backup
pg_restore --list installation/new-test-data.backup
```

Usá un nombre nuevo y verificá restauración antes de distribuir. `PGDATABASE` debe señalar la fuente correcta. No exportes otras bases. No se copian adjuntos externos ni secretos de aplicación.
