# Dependencias reproducibles

[English](dependencies.md) · [Construcción del contenedor](containers-es.md)

El repositorio selecciona exactamente el SDK de .NET **10.0.404** en `global.json`; instalá ese SDK antes de ejecutar `dotnet` desde el repositorio. La selección de versiones posteriores está deshabilitada. `dotnet/Directory.Build.props` habilita la generación de archivos de bloqueo NuGet para la solución. El frontend tiene su propio `package-lock.json`; usá `npm ci`, no `npm install`, para una instalación limpia basada en ese archivo.

Un archivo de bloqueo registra el grafo de dependencias resuelto para que una restauración posterior pueda compararlo con ese registro. No contiene necesariamente todos los paquetes ni demuestra que la aplicación funcione: disponibilidad de paquetes y ejecución son comprobaciones separadas.

## Generar y verificar los bloqueos NuGet

Desde la raíz del repositorio, con acceso a las fuentes de paquetes configuradas:

```sh
dotnet restore dotnet/ProjectTimeline.sln --use-lock-file
dotnet restore dotnet/ProjectTimeline.sln --locked-mode
```

El primer comando genera o actualiza los archivos `packages.lock.json` de los proyectos; revisalos e incluilos en el commit junto a cualquier cambio intencional de dependencias. Puede resolver paquetes y no es una verificación bloqueada. El segundo rechaza un grafo de dependencias distinto de los bloqueos. Hasta que ambos comandos terminen correctamente y los bloqueos estén incorporados al repositorio, la reproducibilidad NuGet no está verificada. Para compilaciones/pruebas posteriores, restaurá primero en modo bloqueado y usá `--no-restore` para evitar una restauración implícita sin bloqueo. Estos comandos no demuestran una restauración sin conexión: para ello el SDK y los paquetes deben estar disponibles previamente.

## Aislamiento y límites de contenedores

Usá una copia limpia del repositorio y cachés de paquetes aisladas para verificar reproducibilidad; no copies configuración local, credenciales, `bin`, `obj` ni `node_modules` al contexto de construcción. La construcción Docker usa una etapa Node separada con `npm ci`; la etapa SDK necesita el `global.json` raíz, los bloqueos y un SDK compatible, y debe restaurar explícitamente en modo bloqueado antes de publicar sin otra restauración. El Dockerfile ya copia esos archivos y restaura explícitamente en modo bloqueado antes de compilar/publicar sin restaurar. Se generaron los catorce locks y pasó la restauración bloqueada local de la solución. La guía de contenedores describe la ejecución de la imagen observada por separado y sus límites.

Las etiquetas de imágenes como `node:22-bookworm-slim` y `mcr.microsoft.com/dotnet/sdk:10.0.404` son mutables, al igual que las etiquetas de ejecución y base de datos. Una etiqueta puede cambiar paquetes del sistema o versiones del SDK, incluso volverse incompatible con la versión fijada. Fijá y mantené los digests de imágenes para un aislamiento más sólido; ni los bloqueos ni las etiquetas actuales garantizan imágenes idénticas byte a byte. La construcción y ejecución de contenedores requieren validación separada en un host que los soporte.
