# Evidencia de evaluación y rúbrica provisional
[English](evaluation-evidence.md) · [Inicio](../README-es.md) · [Pruebas](agent-testing-es.md) · [Monitorización](monitoring-es.md)

Esta es una **estimación basada en evidencia, no la nota de los revisores**. Los máximos de las ocho categorías base suman **18** (2+2+3+2+2+3+2+2); las bonificaciones suman **14** (evaluación 4, monitorización 3, prácticas 7), con **32** posibles si todos los puntos de lista se suman. Una **estimación condicional ilustrativa es 13–17/32**: base **11–15/18** más **2/14** puntos de bonificación candidatos. Supone los puntos candidatos de las tablas, considera organización entre 0 y 2 porque la rúbrica menciona Python y la aplicación es .NET, monitorización entre 1 y 2 y reproducibilidad entre 0 y 1. Asigna cero a las bonificaciones no demostradas, sin afirmar que sean imposibles. Si los revisores rechazan otros puntos candidatos, la nota puede ser menor; no es un intervalo garantizado ni una nota final. Rúbrica exacta en la [especificación](../odd/tasks/peer-review-guide.md).

## Artefactos observados, no un benchmark nuevo

Los [hallazgos históricos](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/findings.md) indican que extractor, verificador y jueces usaron `gpt-4o-mini`:

| Suite | Escenarios | Parejas Human/LLM capturadas | Good / Bad automáticos | Sin captura |
|---|---:|---:|---:|---:|
| Extracción | 30 | 29 | 23 / 6 | 1 hueco técnico |
| Verificación | 53 | 45 | 27 / 18 | 6 huecos técnicos, 2 NoModel |

Son recuentos condicionados a respuestas capturadas, no exactitud. Las 74 entradas Human estaban sin calificar según ese informe; no se establece acuerdo humano. Juez y agente comparten modelo y existen errores documentados del juez. Los [resultados e informes de origen](../Evaluations/JsonFiles/agent-judgments-20261114T111753Z/) conservan la procedencia por caso. El enriquecimiento posterior de Input reconstruyó contexto CSV sin repetir modelos; véase [trazabilidad](../dotnet/docs/evaluation-comparison.md). Los comandos históricos no son la CLI actual. La [ejecución solicitada](search-run-es.md) terminó con código 2: 13 capturas Human, 12 juicios LLM Good y nueve capturas fallidas hasta el caso 22. Es parcial, no un benchmark exitoso.

Las semillas de hechos se generan determinísticamente a partir de especificaciones saneadas, variantes contradictorias y casos sintéticos; las exclusiones y hashes están en el [registro de cobertura](../evals/fact_evaluation_coverage.md). La generación no demuestra por sí sola verdad de referencia totalmente manual ni etiquetas humanas independientes. El piloto sintético de búsqueda (`evals/runs/synthetic-search-pilot/pilot-20261122-03/completed.json`, solo local) registra 8 búsquedas completadas, 8 intentos de juez, 8 Human sin calificar y 8 LLM calificados; no demuestra acuerdo humano ni calidad representativa en producción. Los hallazgos y JSONL históricos de hechos enlazados están versionados. El resumen del piloto sintético es actualmente **local y no versionado**, por lo que el enlace no funcionará en un clon limpio salvo que se añada o distribuya el artefacto; no debe considerarse evidencia accesible desde el clon.

## Valoración de la rúbrica

| Criterio | Máx. | Evidencia / estimación provisional y laguna |
|---|---:|---|
| Problema | 2 | **2 candidato**: [README](../README.md) explica conocimiento disperso y respuestas respaldadas. |
| Base de conocimiento y recuperación | 2 | **1 demostrado; 2 no demostrado**: existen PostgreSQL y búsqueda, pero no se ha probado que la estrategia elegida sea la mejor. [Búsqueda](search-agent-es.md). |
| Agentes y LLM | 3 | **3 candidato**: búsqueda y revisión ofrecen varias herramientas sujetas a autorización; [framework](agent-framework-es.md). |
| Organización del código | 2 | **Decisión del revisor**: estructura .NET clara, pero la rúbrica menciona expresamente un proyecto Python; no se afirma el 2 específico. [Mapa](../README.md). |
| Pruebas de agentes | 2 | **2 candidato**: pruebas unitarias y jueces documentados en [pruebas](agent-testing-es.md); no se ejecutó de nuevo la suite de pago. |
| Evaluación | 3 | **2 candidato, 3 no demostrado**: juicios automáticos contra expectativas y comandos documentados; deben revisarse independencia de referencia y evidencia de ajuste de parámetros. |
| Monitorización | 2 | **1–2 condicional**: hay exportación de trazas e instrucciones de panel, pero no se verificaron entrega/acceso ni proceso completo en README; [monitorización](monitoring-es.md). |
| Reproducibilidad | 2 | **Como máximo 1 evidenciado actualmente**: el [backup](../installation/README-es.md) se generó y restauró correctamente (11 entradas, 134 hechos); faltan arranque limpio, acceso a cuentas y adjuntos externos. [Estado](../README.md). |

### Lista de bonificaciones

| Bonificación | Máx. | Evidencia / laguna |
|---|---:|---|
| Verdad de referencia manual | 2 | **No demostrado**: semillas diseñadas/derivadas incluyen casos sintéticos; falta confirmar procedencia manual independiente de toda la referencia. |
| Evaluación manual | 2 | **No demostrado**: los Human históricos estaban sin calificar; la capacidad del visor no es evaluación completada. |
| Feedback de usuarios | 1 | **1 candidato**: existen mecanismos de feedback; verificar recogida desplegada y documentación. [Monitorización](monitoring-es.md). |
| Convertir automáticamente logs en referencia y evaluar | 2 | **No demostrado**: no hay canalización completa acreditada. |
| Contenedores para todas las dependencias | 1 | **No demostrado**: no se verificaron todas las dependencias. |
| Compose arranca todo el sistema | 2 | **No demostrado**: no se verificó el arranque completo. |
| Makefile | 1 | **No demostrado**: no se verificó evidencia de Makefile del proyecto. |
| Gestión de dependencias/entorno virtual | 1 | **1 candidato**: [proyecto uv](../pyproject.toml) y [lock](../uv.lock); la aplicación principal es .NET. |
| CI/CD de pruebas/evaluación/despliegue | 2 | **No demostrado**: no se verificó ninguna canalización. |

Prioridades: reproducir desde cero y resolver acceso a cuentas restauradas; documentar referencia humana independiente y anotar capturas; verificar acceso al panel y privacidad; demostrar comparación de recuperación y ajuste si se aspira a más puntos; diagnosticar el fallo parcial de búsqueda antes de nuevas llamadas pagas. El README enlaza estos resultados.
