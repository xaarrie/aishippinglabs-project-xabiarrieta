# Inicialización y disponibilidad de la aplicación

[English](demo-readiness.md) · [Stack Linux](containers-es.md)

`PROJECT_TIMELINE_DEMO=true` habilita la creación del proyecto sintético `SYNTHETIC-DEMO` y su timeline primaria mediante el servicio existente. Requiere el administrador inicial activo, no cambia ni promueve cuentas y deja intacto cualquier proyecto con ese código. No crea entradas, hechos ni trabajos de proveedores. En PostgreSQL se utiliza la transacción del servicio; los tests en memoria no prueban rollback relacional ni inicialización concurrente.

`GET /health/ready` es anónimo y responde únicamente `ready` (200) o `not ready` (503), según la conexión a la base tras inicializar. No demuestra login ni funcionamiento completo. `dotnet ProjectTimeline.UI.WebApi.dll --health-probe` consulta ese endpoint en loopback, puerto 8080, y devuelve 0/1 sin iniciar otra instancia de API.

Verificación focalizada: 9 pruebas de bootstrap/readiness aprobadas, incluyendo demo deshabilitada, administrador inactivo/no administrador y sanitización de excepciones. La suite completa conserva un fallo Windows de acceso compartido documentado aparte; falta la aceptación Linux/contenedores.
