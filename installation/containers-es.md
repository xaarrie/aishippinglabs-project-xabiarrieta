# Construcción del contenedor (IMP-02)

[English](containers.md)

**Pendiente de validación real.** Docker y Podman no estaban disponibles en el equipo de preparación. No se afirma que la imagen compile, arranque en Linux o funcione con la base. IMP-02 sigue sin marcar. Compose y los datos de demostración corresponden a IMP-03.

Desde la raíz del repositorio:

```sh
docker build --tag project-timeline:local .
```

Se compila React con `npm ci`, se publica .NET 10 incluyendo `wwwroot` y se copia el resultado a una imagen ASP.NET sin Node ni SDK. Las etiquetas de imágenes pueden cambiar; el bloqueo por digest y NuGet queda para IMP-06. No se promete identidad binaria entre compilaciones.

## Configuración externa

Necesitás PostgreSQL con pgvector disponible; por ejemplo, una instancia independiente basada en `pgvector/pgvector:pg17`. El Dockerfile no crea la base. Al arrancar se aplican migraciones: usá una base aislada y permisos apropiados, nunca producción para comprobar el contenedor.

Guardá un archivo privado fuera del repositorio con `ConnectionStrings__ProjectTimeline`, `Authentication__SigningKey`, `PROJECT_TIMELINE_ADMIN_PASSWORD` para una base vacía y `Recovery__BaseUrl` si se usa recuperación. Usá valores propios válidos y un host accesible desde el contenedor, no su `localhost`. Consultá [instalación](README-es.md) para el acceso inicial. La configuración del proveedor se suministra aparte; verificar la imagen no requiere llamadas pagas.

```sh
docker run --rm --name project-timeline -p 8080:8080 \
  --env-file /ruta/absoluta/privada/project-timeline.env \
  --mount type=volume,src=project-timeline-artifacts,dst=/data/artifacts \
  --mount type=volume,src=project-timeline-recovery,dst=/data/recovery \
  project-timeline:local
```

El proceso usa el usuario no root `APP_UID` de la imagen .NET. Los montajes existentes deben permitirle escritura. Los adjuntos y el buzón de recuperación se conservan en volúmenes separados; el backup de base no incluye adjuntos. El buzón contiene enlaces sensibles: restringí acceso y retención. No elimines los volúmenes al quitar el contenedor.

El contexto usa una lista permitida: excluye configuraciones locales, perfiles, caches, backups, evaluaciones y salida generada. El perfil de lanzamiento requerido por el proyecto se reemplaza por un JSON vacío durante la construcción. No pases secretos como argumentos de build.

## Evidencia pendiente

Construir la imagen; comprobar UI en `/`, migraciones, login y lectura sin modelos; comprobar adjuntos tras reinicio y conversión PDF/DOCX en Linux; verificar proceso no root y ausencia de configuración privada en imagen/contexto. Registrá versiones, comandos y resultados antes de cerrar IMP-02. Instalar herramientas, ejecutar evaluaciones pagas o borrar datos requiere autorización aparte.
