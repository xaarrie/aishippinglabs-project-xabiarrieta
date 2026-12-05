# Evidencia de evaluación y rúbrica provisional
[English](eval.md) · [Inicio](README-es.md) · [Pruebas](documentation/agent-testing-es.md) · [Monitorización](documentation/monitoring-es.md)

Esta es una **estimación basada en evidencia, no la nota de los revisores**. Los máximos de las ocho categorías base suman **18** (2+2+3+2+2+3+2+2); las bonificaciones suman **14** (evaluación 4, monitorización 3, prácticas 7), con **32** posibles si todos los puntos de lista se suman. Una **estimación condicional ilustrativa es 13–17/32**: base **11–15/18** más **2/14** puntos de bonificación candidatos. Supone los puntos candidatos de las tablas, considera organización entre 0 y 2 porque la rúbrica menciona Python y la aplicación es .NET, monitorización entre 1 y 2 y reproducibilidad entre 0 y 1. Asigna cero a las bonificaciones no demostradas, sin afirmar que sean imposibles. Si los revisores rechazan otros puntos candidatos, la nota puede ser menor; no es un intervalo garantizado ni una nota final. Rúbrica exacta en la [especificación](odd/tasks/peer-review-guide.md).

Leé la puntuación como una interpretación condicionada de la rúbrica, no como resultado de una prueba. En las tablas, un candidato es un punto posible que debe decidir el revisor; no demostrado significa que la evidencia disponible no acredita esa afirmación.

## Artefactos observados, no un benchmark nuevo

Los [hallazgos históricos](Evaluations/JsonFiles/agent-judgments-20261114T111753Z/findings.md) indican que extractor, verificador y jueces usaron `gpt-4o-mini`:

| Suite | Escenarios | Parejas Human/LLM capturadas | Good / Bad automáticos | Sin captura |
|---|---:|---:|---:|---:|
| Extracción | 30 | 29 | 23 / 6 | 1 hueco técnico |
| Verificación | 53 | 45 | 27 / 18 | 6 huecos técnicos, 2 NoModel |

Son recuentos condicionados a respuestas capturadas, no exactitud. El informe describía 74 entradas Human sin calificar en aquel momento; los archivos actuales contienen calificaciones Human de autoría declarada y [acuerdo cualificado](documentation/evaluation-evidence-es.md). Juez y agente comparten modelo y existen errores documentados del juez. Los [resultados e informes de origen](Evaluations/JsonFiles/agent-judgments-20261114T111753Z/) conservan la procedencia por caso. El enriquecimiento posterior de Input reconstruyó contexto CSV sin repetir modelos; véase [trazabilidad](dotnet/docs/evaluation-comparison.md). Los comandos históricos no son la CLI actual. La [ejecución solicitada](documentation/search-run-es.md) terminó con código 2: 13 capturas Human, 12 juicios LLM Good y nueve capturas fallidas hasta el caso 22. Es parcial, no un benchmark exitoso.

Las semillas de hechos se generan determinísticamente a partir de especificaciones saneadas, variantes contradictorias y casos sintéticos; las exclusiones y hashes están en el [registro de cobertura](evals/fact_evaluation_coverage.md). La generación no demuestra por sí sola verdad de referencia totalmente manual ni etiquetas humanas independientes. El piloto sintético de búsqueda (`evals/runs/synthetic-search-pilot/pilot-20261122-03/completed.json`, solo local) registra 8 búsquedas completadas, 8 intentos de juez, 8 Human sin calificar y 8 LLM calificados; no demuestra acuerdo humano ni calidad representativa en producción. Los hallazgos y JSONL históricos de hechos enlazados están versionados. El resumen del piloto sintético es actualmente **local y no versionado**, por lo que el enlace no funcionará en un clon limpio salvo que se añada o distribuya el artefacto; no debe considerarse evidencia accesible desde el clon.

## Valoración de la rúbrica

| Criterio | Máx. | Evidencia / estimación provisional y laguna |
|---|---:|---|
| Problema | 2 | **2 candidato**: [README](README.md) explica conocimiento disperso y respuestas respaldadas. |
| Base de conocimiento y recuperación | 2 | **1 demostrado; 2 no demostrado**: existen PostgreSQL y búsqueda, pero no se ha probado que la estrategia elegida sea la mejor. [Búsqueda](documentation/search-agent-es.md). |
| Agentes y LLM | 3 | **3 candidato**: búsqueda y revisión ofrecen varias herramientas sujetas a autorización; [framework](documentation/agent-framework-es.md). |
| Organización del código | 2 | **Decisión del revisor**: estructura .NET clara, pero la rúbrica menciona expresamente un proyecto Python; no se afirma el 2 específico. [Mapa](README.md). |
| Pruebas de agentes | 2 | **2 candidato**: pruebas unitarias y jueces documentados en [pruebas](documentation/agent-testing-es.md); no se ejecutó de nuevo la suite de pago. |
| Evaluación | 3 | **2 candidato, 3 no demostrado**: juicios automáticos contra expectativas y comandos documentados; deben revisarse independencia de referencia y evidencia de ajuste de parámetros. |
| Monitorización | 2 | **1–2 condicional**: hay exportación de trazas e instrucciones de panel, pero no se verificaron entrega/acceso ni proceso completo en README; [monitorización](documentation/monitoring-es.md). |
| Reproducibilidad | 2 | **Como máximo 1 evidenciado actualmente**: el [backup](installation/README-es.md) se generó y restauró correctamente (11 entradas, 134 hechos); faltan arranque limpio, acceso a cuentas y adjuntos externos. [Estado](README.md). |

### Lista de bonificaciones

| Bonificación | Máx. | Evidencia / laguna |
|---|---:|---|
| Verdad de referencia manual | 2 | **No demostrado**: semillas diseñadas/derivadas incluyen casos sintéticos; falta confirmar procedencia manual independiente de toda la referencia. |
| Evaluación manual | 2 | **Parcial, puntuación sin decidir**: hay calificaciones Human de autoría declarada y acuerdo documentados, pero faltan los motivos de los desacuerdos y la publicación. [Evidencia](documentation/evaluation-evidence-es.md). |
| Feedback de usuarios | 1 | **1 candidato**: existen mecanismos de feedback; verificar recogida desplegada y documentación. [Monitorización](documentation/monitoring-es.md). |
| Convertir automáticamente logs en referencia y evaluar | 2 | **No demostrado**: no hay canalización completa acreditada. |
| Contenedores para todas las dependencias | 1 | **1 candidato**: build en contenedores y stack Linux de aplicación/pgvector ejecutados desde una exportación limpia del manifiesto sin SDK en el host; los servicios de modelos siguen siendo externos. [Evidencia](odd/evidence/linux-make-verification.md). |
| Compose arranca todo el sistema | 2 | **2 candidato**: `make up` construye y arranca aplicación/base mediante Compose; login y demo pasaron con volúmenes nuevos y down/up conservó los IDs. Fue una exportación parcial, no un checkout completo ni un host físico limpio. [Evidencia](odd/evidence/linux-make-verification.md). |
| Makefile | 1 | **1 candidato, decisión del evaluador**: el ciclo de vida, tests y rechazo del juez del [Makefile](Makefile) pasaron en [job-13](odd/evidence/linux-make-verification.md); no se probó ejecución paga. Este candidato no se incluye en la estimación conservadora anterior. |
| Gestión de dependencias/entorno virtual | 1 | **1 candidato**: [proyecto uv](pyproject.toml) y [lock](uv.lock); la aplicación principal es .NET. |
| CI/CD de pruebas/evaluación/despliegue | 2 | **No demostrado**: no se verificó ninguna canalización. |

Prioridades: reproducir desde cero y resolver acceso a cuentas restauradas; documentar referencia humana independiente y explicar los desacuerdos de las capturas; verificar acceso al panel y privacidad; demostrar comparación de recuperación y ajuste si se aspira a más puntos; diagnosticar el fallo parcial de búsqueda antes de nuevas llamadas pagas. El README enlaza estos resultados.

## Resultados sin clave API

La ejecución solicitada generó **13 respuestas Human y 12 juicios LLM**, pero terminó con **código 2** y está incompleta. Los 12 juicios registrados son Good; **no constituyen una medida de precisión**. No hay etiquetas humanas todavía. La [guía de ejecución](documentation/search-run-es.md) explica cómo abrir la comparación.

Resultados históricos: extracción 23 Good/6 Bad entre 29 capturas; verificación 27 Good/18 Bad entre 45 capturas. Son juicios de modelo, no precisión del corpus completo. Para las calificaciones Human posteriores de autoría declarada y los límites del acuerdo, consultá la [evidencia](documentation/evaluation-evidence-es.md).

El backup se restauró en una base nueva del host existente: **11 entradas y 134 hechos**. No se verificó instalación completa en máquina limpia ni acceso de un nuevo revisor a las cuentas restauradas. Los adjuntos están fuera del archivo de base.

## Estado y autoevaluación

Estimación condicionada: **13–17/32**, según interpretación de la rúbrica y evidencia efectiva de dashboard/reproducibilidad. Consultá el [desglose](eval-es.md). No se atribuyen bonos no demostrados por evaluación manual, ground truth humano, ajuste de recuperación, conversión de logs o CI. Los candidatos Docker no se incluyen en esta estimación conservadora.

Las guías incluyen contratos enlazados y diccionario de 21 tablas; no son una prueba formal de todas las reglas de aplicación. La evaluación de búsqueda sigue parcial por un fallo con diagnóstico oculto. No se reintentó para ocultarlo. Faltan video/capturas de demostración e imágenes del dashboard. Los diagramas Mermaid están incluidos en Markdown; no requieren draw.io.

La rúbrica menciona expresamente Python; no se debe atribuir automáticamente ese crédito a la aplicación .NET. Disponer de búsqueda híbrida tampoco demuestra por sí solo que sea la mejor estrategia.


### Seguimiento de recuperación de search

La continuación diagnóstica `Evaluations/search-judge-diagnostic-20261126/reviewer-docs-20261126/search/` alcanzó los 50 intentos de captura: 36 capturas completadas tienen sus 36 evaluaciones LLM (72 filas comparadas), y 14 capturas fallaron. El código 2 refleja esos huecos; la interrupción fatal anterior no reapareció. Los artefactos originales se conservan. Las excepciones observadas durante la ejecución no son diagnósticos por caso ni explican retrospectivamente los fallos históricos. IMP-01 sigue abierta: la causa fatal original no está probada y este subconjunto no estima la precisión global. Los nuevos fallos de captura conservan un código de proveedor de vocabulario cerrado, sin mensajes de excepción ni repetición de intentos anteriores.

## Tareas de mejora

Lista acordada para avanzar por tareas. Las casillas se marcarán únicamente cuando exista evidencia verificable; los puntos son potenciales, no se suman a la nota actual. Añadir esta lista no implica implementar ahora todas las mejoras.

### Prioridad 0 — Resolver la ejecución parcial

- [ ] **IMP-01 — Corregir el fallo del search judge (en curso).** Reproducir el fallo, añadir regresión, corregirlo sin debilitar controles y verificar la recuperación segura. Conservar resultados originales y no ampliar el dataset. **Cierre:** pruebas de regresión aprobadas y estado de ejecución documentado, sin confundir fallos técnicos con valoraciones Bad. Sin puntos extra directos.

### Prioridad 1 — Reproducibilidad y automatización

Implementación Docker: disponibles el [stack Linux](installation/containers-es.md), Compose de aplicación/PostgreSQL-pgvector, readiness, volúmenes persistentes, demo opcional, targets Make y [dependencias bloqueadas](installation/dependencies-es.md). La [evidencia Linux](odd/evidence/linux-docker-runtime-20261129.md) registra persistencia de adjuntos. El padre informa que [job-13](odd/evidence/linux-make-verification.md) pasó desde una exportación de 491 archivos del manifiesto y volúmenes nuevos: build/arranque Make, login/demo, logs acotados, tests y persistencia down/up. Se conserva el timeout anterior. No se ejecutan evaluaciones pagas ni se restaura la base histórica automáticamente; pasó el rechazo del juez, pero no se probó ejecución paga. Test: código 0, 5.806 aprobadas, 27 omitidas y cero fallos. No fue un checkout completo ni un host físico limpio. No se verificaron restablecimiento de contraseña, auditoría integral de secretos/contenido/capas ni inicialización concurrente.

- [x] **IMP-02 — Contenerizar la aplicación y dependencias (+1).** Dockerfile multietapa para React y ASP.NET Core; PostgreSQL con pgvector. **Cierre:** construcción reproducible y funcionamiento sin SDK instalado en el host, salvo herramientas de contenedores. Una exportación del manifiesto de un commit se construyó y ejecutó con SDK en contenedores; no se probó en un host físico limpio.
- [x] **IMP-03 — Arranque integral con Compose (+2).** Aplicación y base, comprobaciones de disponibilidad, inicialización y datos de demostración. **Cierre:** `docker compose up --build` permite iniciar sesión y consultar datos desde una instalación limpia; secretos fuera del repositorio, acceso de prueba documentado y adjuntos resueltos. Job-13 pasó build/arranque Compose de Make con exportación nueva, volúmenes nuevos, configuración sintética privada, login y consultas; dos rutas de adjuntos pasaron por separado. No fue un checkout completo ni un host físico limpio.
- [ ] **IMP-04 — Makefile (+1).** Comandos `make up`, `make down`, `make test`, `make judge` y `make logs`. **Cierre:** comandos documentados y probados; llamadas pagas explícitas, sin borrado implícito de datos. Se observaron up, down, test, logs acotados y rechazo del juez; no se ejecutó el juez pago optativo. El criterio más estricto de probar todos los comandos sigue abierto.
- [ ] **IMP-05 — CI de compilación y pruebas (+2).** Compilar .NET/React y ejecutar pruebas offline en cada PR; evaluaciones pagas solo mediante ejecución manual con secretos protegidos. **Cierre:** pipeline real aprobado, sin claves ni dependencia de la base del desarrollador.
- [x] **IMP-06 — Dependencias y aislamiento reproducibles (+1 sujeto a interpretación).** Fijar SDK con `global.json`, versiones/bloqueos NuGet y npm, y documentar aislamiento mediante contenedores. **Cierre:** restauración bloqueada reproducible y explicación de equivalencia para el evaluador. NuGet no es un entorno virtual; no contar dos veces el punto ya candidato por uv.

### Prioridad 2 — Evidencia de evaluación humana

- [ ] **IMP-07 — Ground truth elaborado manualmente (+2).** Dataset versionado con preguntas, respuestas esperadas, fuentes, casos sin evidencia y procedencia de autoría. **Cierre:** expectativas revisadas por una persona y trazables, no respuestas LLM presentadas como verdad.
- [ ] **IMP-08 — Evaluación manual completada (+2; parcial).** Las calificaciones Human de autoría declarada y métricas cualificadas están [documentadas](documentation/evaluation-evidence-es.md); faltan los motivos Human de los dos desacuerdos y la publicación. **Cierre:** etiquetas Human guardadas, cobertura y métricas publicadas con sus limitaciones y errores/desacuerdos explicados; disponer del visor por sí solo no cuenta.

### Prioridad 3 — Monitorización y mejora continua

- [ ] **IMP-09 — Feedback de respuestas verificable (+1).** Relacionar pregunta, respuesta, ejecución, valoración y comentario. **Cierre:** demostrar recogida y consulta; distinguir este feedback de aclaraciones de hechos. No sumar otra vez un bono ya concedido.
- [ ] **IMP-10 — Convertir logs en casos evaluables (+2).** Exportar ejecuciones seleccionadas, filtrar/anonimizar y generar casos candidatos para revisión humana y ejecución posterior. **Cierre:** flujo extremo a extremo reproducible desde logs hasta dataset versionado y resultados, sin convertir automáticamente la respuesta del agente en ground truth.

**Orden y dependencias:** IMP-01 antes de nuevas evaluaciones; IMP-02 antes de IMP-03; IMP-07 sigue siendo necesario para referencia independiente, no para el acuerdo cualificado entre capturas documentado en IMP-08; IMP-09 aporta selección útil a IMP-10. La rúbrica permite hasta 14 puntos de bonificación; esta lista no representa 14 puntos adicionales a los ya candidatos.
