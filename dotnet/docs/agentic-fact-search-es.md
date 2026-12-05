# Buscar facts del timeline con contexto de fuente separado

Search Facts realiza investigación acotada y de solo lectura sobre facts elegibles del timeline. `SearchEntriesAgent` inicia un bucle de modelo con la herramienta de solo lectura `search_accepted_facts` y después revalida el registro de evidencia antes de devolver una respuesta. El modelo usa `AgentModelPolicy.ChatModel`; cuando se proporciona un cliente de embeddings, la recuperación puede combinar búsqueda léxica y semántica. La respuesta final cita facts devueltos, no contextos de fuente. Una negativa tipada usa texto fijo del servidor. La recuperación y las citas no garantizan que cada frase esté respaldada ni que se haya encontrado toda la información relevante. Las rutas de código son `dotnet/src/ProjectTimeline.BusinessLogic/Agents/SearchEntriesAgent.cs` y `dotnet/src/ProjectTimeline.BusinessLogic/Agents/Tools/TimelineFactInformationTools.cs`; esto no verifica un despliegue.

## Ruta rápida

1. Abre **Search Facts** en el proyecto/timeline deseado e introduce una pregunta (1–300 caracteres).
2. Lee primero **Research outcome** y **Search coverage**. Comprueba los avisos de resultado parcial, evidencia insuficiente, presupuesto, truncamiento y servidor.
3. Compara la narración del modelo con **Facts cited in answer**. La interfaz actual muestra las afirmaciones citadas y el resumen, no los cuerpos de fuente sin procesar ni la procedencia.
4. Para detener una búsqueda pendiente, navega fuera o cambia de timeline. No hay botón de cancelación dedicado; la entrada y el envío de preguntas están deshabilitados mientras está pendiente. Espera a que termine antes de enviar otra pregunta. No hay visualización de progreso en streaming.

## Interpretar correctamente la evidencia

| Evidencia o resultado | Significado |
|---|---|
| Cita de fact | Hace referencia a un fact efectivo devuelto con exactamente un origen de revisión o extracción. Se excluyen las propuestas pendientes y los facts inválidos. |
| Fact de aclaración | Su cita/evidencia es una respuesta de revisión, **no texto original de la entrada**. Su enlace a la entrada no convierte esa respuesta en texto de entrada. |
| Contexto de entrada fuente | Texto de entrada separado, explícitamente **no es prueba de fact aceptado**. Los ID de evidencia del servidor identifican contextos; los ID de entrada no son ID de cita de contexto. Cada contexto debe conservar anclajes de facts devueltos con entrada, número de entrada y fingerprint coincidentes. |
| Respuesta solo de contexto | La respuesta de búsqueda actual exige citas de facts para una narración y rechaza citas de contexto; el contexto por sí solo no puede fundamentar una respuesta. |
| Complete | La operación acotada terminó, no es garantía de búsqueda exhaustiva ni de implicación semántica. La recuperación puede combinar clasificación léxica y semántica cuando está configurada. |
| Partial | La investigación se detuvo en un límite o se truncó evidencia. Un límite de llamadas al proveedor antes de la respuesta final suprime la narración y muestra solo la evidencia disponible. |
| Empty / InsufficientEvidence | No se muestra una respuesta fundamentada del modelo. Los avisos de cobertura siguen importando; la ausencia de coincidencias no demuestra ausencia de información o contradicciones. |
| Refused / SafeRefusal | Solo se admiten decisiones tipadas `OutOfScope` o `UnsafeRequest`. Texto fijo del servidor: `This request cannot be answered by read-only timeline fact search.` Los facts, citas, contextos y citas de contexto están vacíos. Se rechaza una negativa posterior a llamadas a herramientas. La negativa nativa del proveedor sigue siendo un error de ejecución. |

La interfaz rechaza evidencia de contexto mal formada y oculta la narración cuando no se pueden verificar la identidad o procedencia de la cita de contexto. Se siguen admitiendo respuestas heredadas solo de facts; los arrays de contexto omitidos pasan a estar vacíos y los metadatos de investigación pueden ser nulos.

### Texto actual de la entrada, no instantáneas históricas

El servidor vuelve a comprobar la elegibilidad, el acceso, la revisión y la evidencia actuales antes de responder. Un enlace de fuente abre la entrada actual, no un cuerpo histórico garantizado. Vuelve a ejecutar la investigación tras los cambios. La proyección de búsqueda independiente visible al modelo contiene afirmaciones e identificadores de facts aceptados, no texto de la entrada fuente ni evidencia de revisión.

## Límites, cancelación y observabilidad

Límites predeterminados del servidor (los metadatos de límites de la respuesta son autoritativos):

| Recurso | Asignación predeterminada |
|---|---:|
| Salvaguarda de admisión de modelo/proveedor | 20 llamadas al proveedor durante la operación, incluidas las continuaciones del bucle de herramientas |
| Intentos de herramienta | 20 durante la operación; el modelo recibe la herramienta de solo lectura `search_accepted_facts` |
| Expresiones de búsqueda | Hasta 4 búsquedas intentadas, o el límite configurado de herramientas si es menor; cuentan los intentos fallidos de enlace |
| Facts distintos / resultados por expresión | 40 / 10 |
| Contextos de fuente | La herramienta de modelo independiente no entrega contextos de fuente |
| Metadatos de límite de contexto | Los campos heredados se derivan de los límites de facts y evidencia |
| Caracteres totales de evidencia serializada de herramientas | 32.000 |
| Tokens de salida por llamada al modelo | 1.500 |
| Plazo de la operación | 60 segundos |

Los contadores de herramientas y búsqueda incluyen intentos rechazados y fallos de enlace de argumentos del SDK. Los campos heredados de límite de contexto son límites conservadores derivados de los límites de facts/globales, no asignaciones adicionales. Los errores fatales de validación rechazan la síntesis. Los recuentos pueden superar las asignaciones sin indicar que se admitió evidencia adicional. Los límites de caracteres no son techos exactos de tokens de entrada. Los reintentos del proveedor están deshabilitados en la ruta de construcción acotada de producción; la cancelación o el plazo pueden terminar la operación sin una respuesta completa.

El bucle de modelo del SDK puede producir spans nativos `execute_tool`; un span de este tipo no implica recuperación satisfactoria ni verificación independiente de una afirmación. La exportación de contenido depende de la configuración de telemetría del host: véase [privacidad de telemetría](agent-telemetry-logfire-es.md). El proveedor del modelo recibe evidencia seleccionada para la investigación. Los precios de modelo ausentes siguen siendo **desconocidos**, no cero, y las llamadas acotadas no implican un coste monetario conocido.

## Verificación sin conexión y siguiente paso

`ClientApp/tests/timelineFactResearch.fixtures.json` contiene una respuesta `mixed` completa sintética más pequeñas superposiciones `cases` para `contextOnly`, `partial` y `malformed`. Aplica una superposición en el nivel superior; combina su objeto `research` con el objeto de investigación base y sustituye los arrays. Los ID/fingerprints son ilustrativos; no hay datos de fuente reales. Los campos corresponden al DTO público R3; no se incluye ningún ID público de autor.

El resultado estructurado del modelo y el registro final se validan antes de publicar. Las negativas nativas del proveedor, los motivos de finalización inválidos y las citas desconocidas o inventadas son errores, no negativas seguras. Si el límite de llamadas al proveedor detiene el bucle, solo se devuelve la evidencia disponible revalidada; se oculta la prosa inacabada del modelo.

Las pruebas Node ejercitan la normalización y el SSR real de React, incluida la visibilidad y contradicciones de negativas seguras fijas, orígenes heredados, respuestas solo de contexto o mixtas, manipulación, avisos, escape y barreras de solicitudes. La verificación independiente también debe ejercitar la interfaz compilada para producción con API completamente simuladas y cobertura TestServer sin conexión:

- Mixto/solo contexto: el contexto nunca se convierte en cita de fact aceptado; la interfaz actual mantiene los cuerpos sin procesar, fingerprints y procedencia oculta fuera de la vista de resultados.
- Parcial: mostrar límites, recuentos de intentos y avisos; conservar la narración final válida ante límites de herramienta/evidencia o truncamiento. Los resultados por límite de proveedor, vacíos o insuficientes no muestran conjeturas del modelo.
- Mal formado: las citas de contexto no vistas o manipuladas no pueden fundamentar una narración; la evidencia de contexto mal formada produce un error.
- Cancelación por navegación: las respuestas tardías, incluso de transportes que ignoran el aborto, no deben rellenar otro proyecto/timeline; el ciclo de feedback/acción existente permanece intacto.

Compila la interfaz en una salida test-bin aislada e ignorada con el `--outDir` de Vite autorizado por la tarea y verifica ese bundle de producción, no solo el código fuente o la salida SSR. No sobrescribas assets `wwwroot` con cambios ajenos durante la verificación. Compilar no reinicia la aplicación en ejecución. Estas pruebas sin conexión **no** han verificado modelos reales, llamadas reales a API de proveedores, exportaciones de telemetría en vivo ni comportamiento de extremo a extremo con datos reales.
