# Inicialización y disponibilidad de la aplicación

[English](demo-readiness.md) · [Stack Linux](containers-es.md)

`PROJECT_TIMELINE_DEMO=true` habilita la creación del proyecto sintético `SYNTHETIC-DEMO` y su timeline primaria mediante el servicio existente. Requiere el administrador inicial activo, no cambia ni promueve cuentas y deja intacto cualquier proyecto con ese código. No crea entradas, hechos ni trabajos de proveedores. En PostgreSQL se utiliza la transacción del servicio; los tests en memoria no prueban rollback relacional ni inicialización concurrente.

`GET /health/ready` es anónimo y responde únicamente `ready` (200) o `not ready` (503), según la conexión a la base tras inicializar. No demuestra login ni funcionamiento completo. `dotnet ProjectTimeline.UI.WebApi.dll --health-probe` consulta ese endpoint en loopback, puerto 8080, y devuelve 0/1 sin iniciar otra instancia de API.

La disponibilidad responde una pregunta operativa concreta: después de inicializar, ¿puede la aplicación acceder a su base? Por ejemplo, una respuesta disponible no indica por sí sola si una cuenta puede iniciar sesión ni si la demo contiene hechos.

Verificación focalizada: 9 pruebas de bootstrap/readiness aprobadas, incluyendo demo deshabilitada, administrador inactivo/no administrador y sanitización de excepciones. Una ejecución Linux aislada observó disponibilidad, login y lecturas de la demo tras reinicios; otra base vacía sin demo devolvió una lista de proyectos vacía. Un token de administrador degradado recibió 403 y uno inactivo 401; consultá la [registro original de evidencia (en inglés)](../odd/evidence/linux-docker-runtime-20261129.md). El padre confirmó build reciente y suite offline job-6: código 0, 5.806 aprobadas, 27 omitidas y cero fallos. Una base nueva también pasó readiness, login y consultas de demo; tras `down` y `up --no-build --wait`, el padre observó los mismos IDs de demo. Falta la aceptación completa de contenedores.
