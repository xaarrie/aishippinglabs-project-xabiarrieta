# Reconciliación sensible al contexto: comportamiento y evidencia

## Comportamiento histórico de revisión de propuestas

Esta sección describe el punto de control del planificador de propuestas, no la ruta actual de reconciliación por fact
ni una puerta de pruebas integradas actual. El código actual también admite la reconciliación de facts Draft persistidos;
véase [reconciliación acotada por tokens](token-bounded-reconciliation-es.md). El optimizador selecciona ahora
`AgentModelPolicy.ChatModel` (`gpt-5.6-luna` en el código actual), no el modelo histórico indicado más abajo.

La reconciliación conecta ahora el ensamblaje independiente de lotes con la adjudicación acotada de intenciones
conocidas y competidoras de destino/sustitución. Cada cita, evaluación, causa y vínculo de procedencia original se valida
antes de reutilizar o seleccionar citas canónicas. Un componente resuelto conserva las operaciones seleccionadas; uno
no resuelto elimina las operaciones disputadas y el cierre de sus dependencias, conservando el trabajo no afectado
y preguntas sin responder veraces para cada intención aplazada de sustitución e invalidación.

**La planificación no activa facts.** La aplicación prepara una propuesta pendiente. La aceptación manual rechaza
las preguntas sin responder antes de modificar facts activos, incluso cuando existe un subconjunto no disputado ejecutable.
Las respuestas humanas reales permanecen como evidencia almacenada literalmente. Una nueva planificación aún puede encontrar ambigüedad y debe
entonces añadir preguntas de seguimiento distintas sin responder; una decisión del modelo nunca se almacena como respuesta humana.

### Seguridad y límites

- Todos los lotes, continuaciones del SDK y adjudicaciones comparten **32 solicitudes subyacentes / cinco minutos**;
  la salida es de **4.096 por llamada hoja**, no agregada. Los reintentos de revisión siguen siendo cero.
- La prueba literal acotada actual/histórica conserva el campo, el desplazamiento UTF-16 y las identidades de respuesta. Un nuevo
  registro de adjudicación debe recibir su propio ámbito histórico Complete; una caché compartida no es una entrega.
- Solo se adjudican conflictos con relaciones conocidas. Esto no es descubrimiento exhaustivo de contradicciones ni prueba
  de que los juicios del modelo sobre el mismo ámbito sean correctos.
- La ambigüedad semántica válida puede convertirse en preguntas bloqueantes. Los errores intentados de admisión/reserva/lectura/proveedor/
  JSON/herramienta, la cancelación, el plazo, las identidades obsoletas o la falta de prueba son fallos graves, nunca
  borradores parcialmente válidos. El aplazamiento por margen cero solo se permite antes de un intento opcional.
- Preguntas: como máximo **100**, de **2.000 caracteres** cada una; respuestas: **4.000 caracteres**.
  `JsonSerializer.Serialize(questions).Length <= 20000` limita **solo el array de preguntas**, no todo el Draft ni los
  bytes UTF-8. El desbordamiento falla de forma segura sin truncamiento ni un nuevo registro persistido.
- Todas las comprobaciones finales de fuente/revisión/permiso/generación/resultado/estado/candidato duradero/respuesta/destino histórico
  se mantienen antes de la publicación. Prepare ordinario y Accept manual atómico no cambian.
- En este punto de control estaba configurado **gpt-4o-mini**. Las unidades conservadoras de política no eran tokens exactos:
  entrada 128.000, salida 4.096, seguridad 2.048 y reserva de continuación 12.288. Estas mediciones históricas
  no implican capacidad del modelo actual ni garantía de ajuste universal; los fixtures mayores podían rechazar de forma segura.

Las pruebas del punto de control usaron **HTTP/agentes nativos sintéticos e InMemory**. Demuestran la conexión de componentes, el vínculo de evidencia
y las protecciones anteriores a la mutación, no la calidad semántica de un proveedor real, el aislamiento SQL real ni el comportamiento
en navegador o de pila completa. El trabajo histórico de Stage C no cambió el esquema público de propuestas, el esquema SQL ni el registro duradero de evaluaciones; el trabajo posterior de aclaración de facts añade por separado la migración `20261026000400_FactClarificationAudit` y sus registros de auditoría.
Véase [reconciliación acotada por tokens](token-bounded-reconciliation-es.md) para los contratos de solicitudes y registros.
Puertas observadas por el autor de Stage C: integración **180 aprobadas / 0 fallidas / 0 omitidas**; protecciones restantes
**448 / 0 / 0**; backend completo **2.524 / 0 / 28** (2.552 en total), ejecutado una vez después de ambas puertas focalizadas.
Todas usaron las puertas PostgreSQL/agente real `0`, `--no-restore -p:SkipClientBuild=true`, secuencialmente. Las omisiones
son 11 casos PostgreSQL y 17 de agente real, nunca pruebas aprobadas. Esto no demuestra que se corrigiera el IO histórico de Labeler.
La verificación final independiente y la disposición de todo R4 siguen siendo responsabilidad del responsable.

## Evidencia histórica de C1 (no son resultados de las puertas actuales)

Los siguientes registros describen puntos de control anteriores, incluidos sus fallos, en lugar de la validación actual
de Stage C. Se conservan para no presentar una ejecución verde posterior como prueba de una corrección histórica.

### Contrato y límite

El optimizador debe comparar ambas afirmaciones con sus contextos originales. Los requisitos independientes coexisten;
el silencio de una entrada posterior no es una contradicción. La incertidumbre sobre el ámbito o la sustitución debe producir una pregunta,
no una invalidación. Algunos ejemplos son inicio de sesión/recuperación de contraseña frente a cambios de barra de herramientas/móvil, e
instrucciones de `dotnet run` frente a una entrada posterior que no habla del inicio.

Se inspeccionaron los resultados de búsqueda/obtención: incluyen citas, fingerprints y procedencia de aclaración,
pero **no** el título/contenido original de la entrada. El planificador entrega ahora `seed_contexts`; la nueva herramienta acotada
`fetch_fact_contexts` proporciona contextos originales para resultados de seguimiento. Primero obtiene facts efectivos
y autorizados, excluye entradas fuente ausentes u obsoletas, comparte el presupuesto y control existentes de lectura
y respeta la cancelación. Los tipos existentes de respuesta de búsqueda/obtención no cambian. Las lecturas de contexto usan
una unidad de presupuesto incluso cuando no hay contexto disponible. No se añadió un mecanismo alternativo de historial completo.

Cada invalidación requiere exactamente un elemento interno `InvalidationAssessments`. La validación lo vincula
al ID del fact, índice de addition, ambas afirmaciones, fingerprint histórico y cita de sustitución;
requiere contexto histórico entregado, un extracto literal de entrada/respuesta histórica, un ámbito/explicación no vacío,
SameScope=true y Contradiction o ExplicitSupersession. Las evaluaciones ausentes, duplicadas,
adicionales, no coincidentes, independientes, ambiguas y basadas en ausencia de evidencia fallan de forma segura.
Se mantienen las comprobaciones existentes de citas, procedencia de aclaración, autorización, cronología, vigencia de fuente y
revisión. No cambió ningún esquema de base de datos ni la estructura pública de propuesta/borrador. Los metadatos de evaluación
son solo de generación, no evidencia de auditoría persistida; las API directas de propuestas manuales no cambian.

**Estas son garantías estructurales, no verificación semántica independiente.** Un modelo todavía puede
etiquetar incorrectamente un par como del mismo ámbito y producir una explicación estructuralmente válida. Ninguna
igualdad determinista de entidades ni heurística de lenguaje natural pretende demostrar la verdad semántica. Los agentes guionizados
y las aserciones de prompts no establecen calidad semántica de un modelo real. No se realizaron llamadas reales a modelo/proveedor/DB,
migraciones, reinicios de ejecución, staging ni commits.

## Línea base y trabajo incremental

Antes de editar, el árbol de trabajo tenía numerosos cambios. Los diffs existentes bajo seguimiento y todo el contenido permitido
de código/pruebas se inspeccionaron en la salida de herramientas; no se escribieron instantáneas temporales. Numstat de línea base
bajo seguimiento (+/-): optimizador 10/4, herramientas 56/6, planificador 54/13, pruebas del planificador 173/4,
pruebas del proveedor 4/3. Las pruebas de herramientas de revisión ya estaban sin seguimiento (220 líneas); se conservaron y ampliaron.
La nueva prueba de reconciliación y este documento no existían. Las pruebas del proveedor no se editaron.

Contabilidad incremental de cambios antes de este documento: aproximadamente 411 líneas modificadas, incluidas
192 líneas nuevas de pruebas de reconciliación y 66 adiciones a las pruebas existentes de herramientas sin seguimiento. Esta no es
la diferencia mucho mayor de la rama/árbol de trabajo. Los cambios existentes bajo seguimiento permanecen en su sitio.

## Pruebas observadas

Todos los comandos usaron `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj`.
A continuación se enumeran los conjuntos exactos de opciones y resultados; concatena ese prefijo con cada conjunto de opciones.

| Opciones | Resultado observado |
| --- | --- |
| `--no-restore --filter "FullyQualifiedName~TimelineFactReviewPlannerTests\|FullyQualifiedName~TimelineFactReviewToolsTests\|FullyQualifiedName~TimelineFactProviderTests\|FullyQualifiedName~TimelineFactApiTests" --verbosity quiet` | Línea base: 110 aprobadas, 1 fallida. |
| `--no-restore --filter "FullyQualifiedName~TimelineFactContextReconciliationTests" --verbosity quiet` | Primer intento: faltaban imports de espacios de nombres de pruebas; corregido. Segundo: 0 aprobadas, 3 fallidas antes de la implementación. Solo el fallo por ausencia de contexto inicial es un RED de comportamiento significativo; dos ejemplos fallaron al preparar el fixture. Tercero, tras editar el código: compilación Debug bloqueada por una DLL de WebApi en uso. |
| `--no-restore --configuration Release --filter "FullyQualifiedName~TimelineFactContextReconciliationTests" --verbosity quiet` | 1 aprobada, 2 fallos de fixture. |
| `--no-restore --configuration Release --filter "FullyQualifiedName~TimelineFactContextReconciliationTests" --logger "console;verbosity=normal"` | Se confirmó que los dos fallos eran citas no respaldadas del fixture, no el RED previsto de protección. Se corrigió la preparación. |
| `--no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~TimelineFactContextReconciliationTests\|FullyQualifiedName~TimelineFactReviewPlannerTests\|FullyQualifiedName~TimelineFactReviewToolsTests\|FullyQualifiedName~TimelineFactProviderTests\|FullyQualifiedName~TimelineFactApiTests" --logger "console;verbosity=normal"` | 133 aprobadas, 2 fallidas: aserción de lote de línea base y requisito previo de generación del fixture de API. |
| `--no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~TimelineFactContextReconciliationTests\|FullyQualifiedName~TimelineFactReviewPlannerTests\|FullyQualifiedName~TimelineFactReviewToolsTests\|FullyQualifiedName~TimelineFactProviderTests\|FullyQualifiedName~TimelineFactApiTests" --verbosity quiet` | Tras añadir casos negativos: 138 aprobadas, 3 fallidas: aserción de línea base, solapamiento léxico en fixture de contexto ausente, afirmación de API esperada antigua. |
| `--no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~Valid_looking_assessment_without_delivered_historical_context_is_rejected\|FullyQualifiedName~Invalidations_return_existing_claim_quote_and_reason" --logger "console;verbosity=normal"` | Se confirmaron dos errores de fixture; se corrigieron la separación léxica y la afirmación sustituta esperada. |
| `--no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~TimelineFactContextReconciliationTests\|FullyQualifiedName~TimelineFactReviewPlannerTests\|FullyQualifiedName~TimelineFactProviderTests\|FullyQualifiedName~TimelineFactApiTests" --verbosity quiet` | GREEN final: 118 aprobadas, 0 fallidas, 0 omitidas. Incluye los 25 casos de reconciliación. |
| `--no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~TimelineFactReviewToolsTests" --verbosity quiet` | Final: 22 aprobadas, 1 fallida, 0 omitidas. Solo la preexistente `Invalid_batches_fail_before_any_backend_work(kind: "oversize")`; la prueba espera que se rechacen 9 consultas, pero el máximo de línea base es 20. No se cambió aquí. |

El runner inicial invocó el objetivo de compilación Vite existente de WebApi, que puede reescribir salidas generadas
`wwwroot` fuera de las superficies solicitadas. Las compilaciones posteriores lo deshabilitaron explícitamente con
`SkipClientBuild=true`. El estado git final de assets generados coincide con el inicial, pero no se capturaron
hashes de contenido iniciales de esas salidas ajenas; el responsable debería comprobarlos independientemente.
No se detuvo ningún proceso para resolver bloqueos de Debug; Release usó salidas normales de compilación local.

La regresión de entrega de contexto observó RED y después GREEN. Las pruebas de protección de los ejemplos del usuario se corrigieron
después de la implementación y pasaron; no tienen evidencia válida de RED de protección anterior a la implementación.
La cobertura alternativa incluye contradicción, sustitución explícita entre distintas claves de entidad,
enrutamiento a preguntas, historial no entregado/obsoleto, campos de evaluación falsificados, límites de herramientas, presupuesto,
autorización y cancelación. La validación requerida del fixture sigue teniendo el fallo de línea base, por lo que esta
entrega es parcial en lugar de afirmar que todas las comprobaciones requeridas pasaron. La evaluación independiente C2 y
la evaluación semántica real (solo si se autoriza por separado) siguen pendientes.

## Seguimiento autorizado de cita/esquema

El usuario autorizó explícitamente solo `Agents/Framework/LocalCustomHarnessAgent.cs` como superficie adicional
de producción. Se conservaron las ediciones previas sin confirmar en ese archivo y todas las demás superficies.
El usuario rechazó explícitamente un bloqueo de aceptación de propuestas pendientes heredadas y regenerará manualmente.
Por esa decisión, las propuestas pendientes existentes permanecen fuera de la nueva protección de evaluación solo de generación;
no se cambiaron los esquemas de servicio, aplicación, aceptación, persistencia ni base de datos.

El planificador toma una instantánea de las additions del modelo antes de reutilizar citas canónicas. Cada evaluación de invalidación
debe vincularse a la cita de la addition original, que se comprueba independientemente frente a la entrada original
o las respuestas reales de aclaración. La cita canónica sigue recibiendo su validación existente y se
usa en el borrador resultante. Las evaluaciones nunca se reescriben silenciosamente. Las regresiones cubren una cita
literal más larga válida, una cita falsificada, una cita que coincide solo con la cita canónica posterior y una
cita original sin respaldo. La reutilización de citas canónicas sin invalidación conserva su comportamiento anterior.

La nueva sobrecarga de ejecución estructurada del harness requiere activación explícita; las sobrecargas existentes de texto y tipado inferido
no cambian. Solo el harness nativo del optimizador usa explícitamente el esquema estricto exacto y el serializador.
Los agentes personalizados inyectados conservan el punto de integración tipado anterior y siguen sujetos a validación del planificador. El esquema
saliente del optimizador cierra cada objeto anidado, exige todos los campos definidos y establece explícitamente strict.
Un proveedor HTTP falso ejercita el serializador real del SDK/harness, comprueba recursivamente los contratos de objetos,
reconstruye una evaluación con datos y verifica una continuación real de herramienta de contexto bajo el mismo esquema.
Otros dos casos demuestran que el hook de validación de respuesta final rechaza estados de finalización por longitud/filtro de contenido.
No cambió ningún valor predeterminado del harness compartido, modelo de resultado ni límite de lotes ajeno.

RED significativo previo a la implementación (registrado antes de detenerse por alcance): 2 aprobadas, 3 fallidas. La cita literal válida
fue rechazada incorrectamente; se aceptó incorrectamente una evaluación original/canónica no coincidente; la solicitud real del
optimizador omitía `json_schema.strict`. Tras implementar, pasaron los casos de citas; fue necesario corregir la expectativa de
mayúsculas/minúsculas de la prueba de esquema para ajustarla al contrato camelCase configurado explícitamente
(4 aprobadas, 1 fallida). Después pasaron 6/6 los nuevos casos de cita/esquema, incluida una continuación de herramienta.

Todos los comandos de seguimiento siguientes usaron este prefijo exacto:
`dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true`

| Argumentos restantes exactos | Resultado observado |
| --- | --- |
| `--filter "FullyQualifiedName~Canonical_quote_reuse_preserves_valid_original_assessment_binding\|FullyQualifiedName~Optimizer_native_harness_sends_strict_nested_assessment_schema_and_roundtrips_result" --logger "console;verbosity=normal"` | RED previo a implementación 2 aprobadas/3 fallidas; primera ejecución posterior 4 aprobadas/1 fallo de expectativa de mayúsculas/minúsculas. |
| `--filter "FullyQualifiedName~Canonical_quote_reuse_preserves_valid_original_assessment_binding\|FullyQualifiedName~Optimizer_native_harness_sends_strict_nested_assessment_schema_and_roundtrips_result" --verbosity quiet` | GREEN: 6 aprobadas/0 fallidas. |
| `--filter "FullyQualifiedName~TimelineFactContextReconciliationTests\|FullyQualifiedName~TimelineFactStrictSchemaTests" --verbosity quiet` | Primero 37 aprobadas/0 fallidas; tras añadir comprobaciones de metadatos finales, 39 aprobadas/0 fallidas (29 de contexto, 10 de esquema estricto). |
| `--filter "FullyQualifiedName~TimelineFactReviewPlannerTests\|FullyQualifiedName~TimelineFactProviderTests\|FullyQualifiedName~TimelineFactApiTests\|FullyQualifiedName~StructuredAgentRunTests\|FullyQualifiedName~AgentResearchExecutionTests" --verbosity quiet` | 160 aprobadas/0 fallidas. Incluye llamadores de harness de texto/tipados sin cambios, cancelación, presupuestos y contratos de ejecución estructurada. |
| `--filter "FullyQualifiedName~TimelineFactReviewToolsTests" --verbosity quiet` | 22 aprobadas/1 fallo de línea base sin cambios: `Invalid_batches_fail_before_any_backend_work(kind: "oversize")`. No se reparó. |

Suites finales de seguimiento sin solapamiento: **221 aprobadas, 1 fallo preexistente**, sin pruebas omitidas.
Todos los transportes fueron falsos/inyectados y los fixtures de base de datos estuvieron en memoria; no hubo llamadas reales a proveedor/base de datos,
Vite, escrituras de assets generados, detención de procesos, staging ni commits durante este seguimiento.
Las compilaciones de pruebas usaron salidas normales Release. No se ejecutó una compilación amplia separada ni la suite completa del repositorio.

Contabilidad incremental de código/pruebas frente al contenido previo al seguimiento (no HEAD), reconstruida en solo lectura
a partir de las ediciones exactas: optimizador +60/-1; harness +34/-0; planificador +19/-11; pruebas de contexto +35/-0;
pruebas de esquema estricto +111/-0: **+259/-12**, más 57 líneas de evidencia: **+316/-12 (328 líneas modificadas)** en total.
La reanudación aprobada por sí sola añade +205/-12 (217 líneas modificadas); las pruebas RED anteriores corresponden a 111 adiciones.
`git diff --check` pasó para las superficies de producción modificadas. Los cambios existentes de C1, rama y árbol de trabajo ajeno
se excluyen de esos recuentos. El fallo de prueba de línea base permanece, por lo que la entrega sigue siendo parcial.

El proveedor falso sin conexión establece la estructura del esquema saliente y la conexión del harness, no la aceptación por
un proveedor real ni la precisión semántica del modelo. La evaluación del mismo ámbito sigue siendo un juicio del modelo; estos cambios
solo aplican la vinculación de evidencia y el fallo estructural seguro. La disposición independiente de C2 es responsabilidad del responsable.
