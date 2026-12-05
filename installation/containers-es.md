# Ejecutar el stack Compose Linux

[English](containers.md) · [Inicialización y disponibilidad](demo-readiness-es.md)

Usá un host y base de desarrollo aislados. Docker Engine/Desktop debe ejecutar contenedores Linux con Compose v2 compatible con `up --wait`. Los servicios usan `linux/amd64`; ARM necesita emulación compatible. GNU Make es opcional. No se restaura ningún backup automáticamente.

Compose inicia la aplicación y la base como servicios separados. Sus volúmenes persistentes conservan datos más allá de la vida de un contenedor; detener el stack no es lo mismo que borrar esos datos. Mantené las credenciales privadas también en una instalación local.

## Inicio rápido

1. Copiá `installation/container.env.example` a una ubicación privada **fuera del repositorio**, restringí el acceso con permisos del sistema y editá los valores en privado. No pongas secretos en comandos, logs ni Git. Generá secretos robustos. `CONNECTION_STRING` debe usar `Host=db;Database=projecttimeline;Username=projecttimeline` y la misma contraseña que `POSTGRES_PASSWORD`. Aplican las reglas de comillas tanto del archivo Compose como de Npgsql. Ajustá `RECOVERY_BASE_URL` a la URL local con el `APP_PORT` elegido.
2. Definí `ENV_FILE` con la ruta absoluta del archivo privado. En PowerShell, por ejemplo: `$env:ENV_FILE = 'C:\path\outside\repo\container.env'`. En un shell POSIX exportá `ENV_FILE` con tu ruta privada. Activá `PROJECT_TIMELINE_DEMO=true` en el archivo solo si querés datos sintéticos.
3. Desde la raíz ejecutá `make up` y luego `make logs`. Revisá `docker compose --env-file "$ENV_FILE" ps` y abrí `http://localhost:8080/health/ready` (ajustá el puerto): 200 `ready` significa que la aplicación inicializada alcanza la base; 503 indica que no. Salud no demuestra login.
4. Abrí `http://localhost:8080` (o tu puerto) e iniciá sesión con la identidad inicial definida en [DatabaseSetup.cs](../dotnet/src/ProjectTimeline.Database/DatabaseSetup.cs) y el `ADMIN_PASSWORD` privado. Solo se crea esa cuenta si la tabla de usuarios está vacía; no se restablecen cuentas existentes. Con demo activada, consultá `SYNTHETIC-DEMO` y su timeline primaria `MAIN` en la interfaz o en `/api/projects` autenticado: la inicialización no crea entradas, hechos ni trabajos de proveedores. La lectura no llama modelos.

## Ciclo de vida y pruebas offline

`make down` detiene el stack sin borrar volúmenes. `make logs` sigue los logs de aplicación y base. `make test` construye una imagen SDK con restore bloqueado y ejecuta tests no live sin red ni credenciales de modelos/base. La construcción necesita acceso a registros y paquetes. La etapa de pruebas usa configuración sintética, no ajustes privados del desarrollador; compila en **Debug** y `dotnet test --no-build --no-restore` usa esa compilación con `Category!=LiveModel`. Los tests omitidos no prueban funcionalidad live. Todos los targets requieren `ENV_FILE` como variable de entorno o argumento de Make.

### Sin Make, también en Windows

Desde la raíz, con `ENV_FILE` definido, estos comandos PowerShell equivalen a los targets. En un shell POSIX usá `"$ENV_FILE"` en lugar de `$env:ENV_FILE`.

```powershell
docker compose --env-file $env:ENV_FILE up --build --wait --wait-timeout 180 app
docker compose --env-file $env:ENV_FILE ps
docker compose --env-file $env:ENV_FILE logs --tail=100 -f app db
docker compose --env-file $env:ENV_FILE run --rm --build --no-deps test
docker compose --env-file $env:ENV_FILE down
```

Salí de los logs con Ctrl+C. No se verificaron independientemente todos estos comandos exactamente en esta forma.

## Verificar Make en una exportación aislada

El [verificador](../scripts/containers/verify_make.py) requiere Python, Git, GNU Make y Docker en modo contenedores Linux con Compose. Desde la raíz consultá las opciones con `python scripts/containers/verify_make.py --help`. Indicá un **directorio existente y vacío dentro del directorio temporal del sistema**; se conserva para inspección. `--revision` es opcional, por defecto `HEAD`, y se resuelve una sola vez a un commit; se exportan únicamente los archivos del manifiesto Docker y auxiliares necesarios, no un checkout completo ni un host físico limpio. No incluye cambios sin commit. `--prepare-only` exporta sin ejecutar Make ni Docker.

Por ejemplo, tras crear un directorio vacío en la ruta temporal indicada, PowerShell de Windows puede usar el ejecutable GNU Make instalado por separado (ajustá las rutas a tu sistema):

```powershell
python scripts/containers/verify_make.py --work-dir "$env:TEMP\timeline-make-check" --make-path 'C:\Program Files (x86)\GnuWin32\bin\make.exe'
```

El verificador crea un proyecto Compose único y genera credenciales sintéticas en memoria sin leer configuración privada del proyecto; conserva volúmenes y escribe logs separados de stdout/stderr redactados y un archivo de resultado en el directorio de trabajo. Revisá los logs antes de compartirlos. Solo prueba el **rechazo** del juez pago, nunca una llamada paga. Sus [tests unitarios offline](../scripts/containers/test_verify_make.py) aceptan `--help` y no llaman Docker. El padre informa que [registro original: job-13 pasó (en inglés)](../odd/evidence/linux-make-verification.md) sobre una exportación de 491 archivos del manifiesto y volúmenes nuevos: up, readiness/login/demo público, logs acotados, tests offline y persistencia tras down/up. Pasó el rechazo del juez; no se probó ejecución paga.

## Persistencia y seguridad

La base no publica puertos; la aplicación escucha solo en loopback del host y no es root. Los volúmenes `database`, `artifacts` y `recovery` conservan por separado base, adjuntos y buzón de recuperación. Respaldalos de forma coherente: un backup de base no incluye bytes de adjuntos. Los archivos de recuperación contienen enlaces sensibles; restringí acceso y retención. Los montajes existentes deben permitir escritura al usuario de la imagen. No borres volúmenes si necesitás los datos. Revisá exposición, secretos y backups antes de usar en producción.

El inicio aplica migraciones e inicialización de roles y administrador existentes. La demo requiere que la identidad inicial pertenezca a un administrador activo y deja intacto cualquier proyecto existente con ese código. El servicio normal crea proyecto, membresía y timeline primaria en una transacción. Compose desactiva el procesamiento de hechos en segundo plano. Iniciá solo un inicializador a la vez: no se coordinan migraciones ni réplicas concurrentes. Consultá [detalles de disponibilidad](demo-readiness-es.md).

## Juez pago: consentimiento explícito

`make judge` rechaza la ejecución sin `PAID_JUDGE=yes`. Solo tras aprobar el costo, definí `OPENAI_API_KEY` privadamente en el shell y proporcioná `JUDGE_SUITE` (`extraction` o `validation`), un `JUDGE_TEST_ID` nuevo y `JUDGE_ROOT` absoluto, externo y escribible con los CSV requeridos. Ejemplo con valores no secretos: `make judge PAID_JUDGE=yes JUDGE_SUITE=extraction JUDGE_TEST_ID=my-new-run JUDGE_ROOT=/ruta/absoluta/privada/evaluations`. Se escriben resultados allí y las llamadas pueden generar costes. Up y test nunca lo invocan. Search requiere alcance de base autorizado por separado y no está soportado por este atajo; consultá la [guía de jueces](../documentation/agent-testing-es.md).

Sin Make, tras aprobar el costo y definir los mismos parámetros en privado, estos comandos PowerShell **no aplican las validaciones de consentimiento ni de entrada de Make**. Comprobá suite, ID nuevo, raíz absoluta externa y clave antes de ejecutarlos; no incluyas el valor de la clave en el comando:

```powershell
docker compose --env-file $env:ENV_FILE build judge
docker compose --env-file $env:ENV_FILE run --rm --no-deps -e OPENAI_API_KEY -v "${env:JUDGE_ROOT}:/evaluations" judge run --no-build --no-restore --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- $env:JUDGE_SUITE --test-id $env:JUDGE_TEST_ID --evaluations-root /evaluations
```

## Diagnóstico

- Compose rechaza la configuración: comprobá ruta privada, valores requeridos, contraseñas de base y comillas. No compartas el archivo ni la configuración renderizada.
- El inicio agota el tiempo o readiness responde 503: revisá `ps`, logs, salud de la base, `Host=db`, permisos de escritura y conflictos de puerto. Revisá los logs antes de compartirlos: pueden contener información sensible.
- Falla el login: la contraseña inicial solo se aplica a una tabla de usuarios vacía. Revisá la identidad en el código y usá la cuenta existente o recuperación.
- Falta la demo: activala antes de iniciar y verificá que el administrador inicial esté activo. Un proyecto existente con ese código no se modifica; evitá inicializadores simultáneos.
- Falla build/restore: comprobá red, modo Linux de Docker y emulación amd64 en ARM. La ejecución de tests es offline.

## Contexto y dependencias

Consultá el [aislamiento de dependencias](dependencies-es.md): SDK alineado con `global.json`, restore NuGet bloqueado y `npm ci`. Las imágenes no están fijadas por digest. `.dockerignore` contiene una lista generada de archivos literales, no excepciones de directorios completos. Al agregar entradas de build, ejecutá `python scripts/containers/update_context.py` y revisá el diff; `--check` detecta desactualización y `python scripts/containers/test_context.py` comprueba ejemplos de privacidad. Python es una ayuda de desarrollo, no es necesario para construir un checkout preparado. La imagen de pruebas define `SYNTHETIC_PILOT_ROOT=/src`; para una suite offline local definilo con la ruta del checkout. `.gitattributes` conserva los bytes LF canónicos y el hash fijado del corpus sintético.

## Comprobaciones observadas

La [registro original de evidencia aislada (en inglés)](../odd/evidence/linux-docker-runtime-20261129.md) registra build Linux amd64, readiness, login y persistencia de demo/MAIN tras reinicios; una base vacía separada sin demo no tenía proyectos. Se convirtieron archivos sintéticos TXT, DOCX y PDF. Las rutas públicas de documento original y adjunto legacy subieron y descargaron bytes idénticos tras recrear la app; la prueba posterior a la corrección sustituye un HTTP 500 anterior. Una solicitud de recuperación creó un archivo de salida que persistió tras recrear la app, sin comprobar su contenido ni restablecer contraseña. Un token de administrador degradado recibió 403 y uno inactivo 401; los rechazos no aumentaron el número de adjuntos. La prueba creó una entrada sintética y un trabajo de extracción pendiente con procesamiento desactivado; no hubo llamadas pagas ni a modelos. Son observaciones acotadas, no aceptación completa.

El padre confirmó build reciente y suite offline job-6: código 0, 5.806 aprobadas, 27 omitidas y cero fallos. Una ejecución anterior tuvo un fallo Windows de acceso compartido. Un proyecto Compose nuevo inicializó una base vacía y pasó readiness, login y consultas de demo; su harness inicial quedó bloqueado después del arranque, sin registrar el código del comando. Después el padre observó `down` y `up --no-build --wait` exitosos, con los mismos IDs de demo y volúmenes conservados. Un `up --build --wait` combinado también pasó en el proyecto anterior con volúmenes conservados.

## Evidencia pendiente

Siguen sin verificar el contenido del archivo de recuperación y el restablecimiento de contraseña, la auditoría integral de secretos/contenido/capas de la imagen, la inicialización concurrente y la reproducción en un host físico limpio. No se registró el código de salida del `up --build --wait` inicial del proyecto nuevo; el arranque combinado pasó con volúmenes conservados. La inspección abarcó nombres de archivos y metadatos seleccionados del historial, no el contenido completo de capas. La verificación con GNU Make 3.81 pasó sobre una exportación del manifiesto y volúmenes nuevos; no fue un host físico limpio ni un checkout completo. No se ejecutó el juez pago.
