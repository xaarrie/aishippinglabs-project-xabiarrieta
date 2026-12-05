# Descargador de trazas de Logfire

[English](README.md)

Descargue los registros conservados de una traza sin iniciar la aplicación web ni invocar un modelo.

```sh
dotnet run --project dotnet/src/ProjectTimeline.LogfireTraceDownloader -- --help
dotnet run --project dotnet/src/ProjectTimeline.LogfireTraceDownloader -- --trace-id <32-hex-characters> --output trace.json --config-file <configuration-path>
```

La autenticación usa `LOGFIRE_READ_TOKEN` (o `Logfire__ReadToken`) del entorno, o `Logfire:ReadToken` en una configuración JSON suministrada explícitamente. Un archivo de ajustes de inicio puede proporcionar los mismos nombres de variables de entorno en un perfil sin ambigüedad. Nunca se sustituye un token de lectura por uno de escritura. Nunca pase valores de tokens como argumentos. La aplicación carga la configuración; no imprime su contenido.

La región predeterminada es `eu`; use `--region us` para un proyecto de EE. UU. Solo se usa el endpoint HTTPS regional oficial de consultas, con redirecciones desactivadas. La opción `--since <ISO-8601>` restringe la ventana de búsqueda; de lo contrario, se puede consultar todo el historial conservado. Consultar una traza antigua puede consumir más presupuesto de consulta que una ventana estrecha.

La salida JSON contiene el identificador de traza y sus registros. Los campos de credenciales reconocidos, los valores de autorización incrustados y el token de lectura configurado se ocultan antes de escribir. Un valor de texto libre que contiene credenciales reconocidas se sustituye por completo, incluso si contiene varios fragmentos JSON; los registros circundantes no relacionados se conservan. Se conserva el texto ordinario sin credenciales reconocidas. Esto no garantiza detectar todos los secretos desconocidos en texto arbitrario. No se imprimen en consola registros sin procesar ni cuerpos de errores remotos.

El descargador realiza una consulta acotada, sin reintentos automáticos. Rechaza escribir un resultado potencialmente incompleto cuando se alcanza el límite de consulta de 10.000 registros o la respuesta supera 16 MiB. Nunca se sobrescriben archivos de salida existentes. Las consultas fallidas y respuestas inválidas no dejan archivo de salida.

Códigos de salida: `0` éxito o ayuda, `2` argumentos/configuración inválidos o fallo de consulta o salida, `3` traza no encontrada en la ventana seleccionada, `130` cancelación. Este comando solo consulta trazas existentes; no puede reconstruir trazas que nunca se exportaron.
