# Desarrollo agéntico: experimento y retrospectiva

[English](agentic-development.md) · [Índice de documentación](index-es.md)

Me propuse desarrollar este proyecto de forma agéntica para conocer dónde falla un flujo de desarrollo autónomo y sin estructurar. Mi principal aprendizaje es que ni los modelos capaces ni un buen harness convierten una especificación vaga en una precisa. Este es mi relato y mi interpretación de la experiencia, no una auditoría ni una comparación de rendimiento.

## Objetivo y contexto

En mi organización somos más de 30 desarrolladores trabajando sobre un mismo proyecto y queremos potenciar el uso de la IA. Quería hacer preguntas y experimentar desde cero para identificar problemas que evitar y debilidades de un flujo de trabajo normal y sin estructurar antes de extender este enfoque.

Distingo cuatro niveles de adopción:

1. Hacer preguntas a un LLM y realizar el trabajo manualmente.
2. Crear cambios o artefactos pequeños, independientes y de bajo riesgo, revisables por una persona.
3. Crear bloques de código mayores o pequeños prototipos, revisados por personas con mucho contexto.
4. Desarrollar autónomamente, sin programación manual, con un volumen de cambios difícil de seguir para una persona.

Tenía experiencia diaria en los niveles 1 y 2 y había hecho algunos prototipos del nivel 3, siempre de forma aislada del trabajo de otras personas. Con este proyecto intenté llegar al nivel 4. Lo describo como desarrollado íntegramente de forma agéntica, **con una excepción explícita**: durante el curso creé manualmente una pequeña pieza inicial del framework de agentes; después, los agentes completaron el ejemplo del framework.

Los agentes de codificación modifican el repositorio. Son distintos de los agentes que se ejecutan *dentro* de la aplicación para extraer, revisar o buscar información. Otro objetivo del curso era crear un framework propio sobre Microsoft Agent Framework para estructurar esos servicios en ejecución. Según nuestra experiencia en la organización, distintas personas y frameworks habían dado lugar a cinco o seis formas de implementar los mismos casos: el código de agentes estaba disperso, no había una forma centralizada de gestionar consumos o sesiones y teníamos una dependencia no deseada de servicios de Foundry. El framework de este proyecto es un ejemplo mucho más reducido de lo que conseguimos a partir del curso; la [guía del framework](agent-framework-es.md) describe su alcance real.

## Qué salió mal

Al empezar, consideraba que nuestra organización era inmadura en el uso de la IA. Elegíamos modelos pequeños de Foundry buscando menor coste en lugar de mejores resultados. Entre los modelos utilizados estaban DeepSeek Flash y, como modelo más avanzado, gpt-luna-5.6; son nombres de mi relato, no una correspondencia con identificadores de proveedor ni una afirmación sobre su disponibilidad.

La idea del proyecto tampoco estaba clara porque muchas de las materias eran nuevas para mí. Apliqué mi flujo habitual: desarrollar una idea, ver que funciona y refactorizarla. A este volumen no se trasladó bien al desarrollo autónomo. Al principio no tenía un harness apropiado ni reglas específicas de codificación, y mis instrucciones, especificaciones y prompts eran vagos. La cantidad de información generada por los agentes y su falta de estructura dificultaron recuperar el control.

Vi patrones difíciles de entender y una complejidad excesiva tanto en el código como en el funcionamiento de la aplicación. El agente manipulaba JSON con frecuencia en vez de utilizar métodos tipados del framework. Mi hipótesis es que la relativa novedad de Microsoft Agent Framework pudo influir, pero no puedo establecerla como causa. Los ejemplos de Python del curso presentes en el repositorio también confundieron al agente de codificación con los lenguajes.

El mayor problema fue la sobrecomplejidad de los procesos de búsqueda, evaluación y extracción. El agente intentaba resolverlo todo de una vez sin tener en cuenta el volumen de texto, resultados de búsqueda y hechos que reconciliar. Según mi experiencia, la aplicación fallaba repetidamente por los límites de llamadas a herramientas y de contenido para hechos y revisiones.

## Recuperación dirigida por una persona

En la organización conseguimos suscripciones de OpenAI y empezamos a utilizar modelos más potentes. En gentle-shell configuré inicialmente perfiles de modelos con cautela para controlar el consumo; el estado del proyecto acabó llevándome a subir los perfiles y usar **Sol** como orquestador. Durante ese período, los agentes dentro de la aplicación seguían usando el gpt-4o-mini del curso. Por separado, para cuando la construcción de la aplicación se volvió viable, ya utilizábamos modelos **Astra** para el desarrollo con la suscripción de OpenAI. Sol y Astra son etiquetas de mi relato, no afirmaciones sobre identificadores de proveedor ni sobre su disponibilidad actual.

La intervención decisiva fue humana: tuve que volver a especificar los flujos de la aplicación. En mi valoración, el modelo estaba condicionado por el contenido existente y seguía intentando optimizar sin éxito los límites de herramientas y contexto, en lugar de cambiar el flujo.

Decidí que los snapshots no eran necesarios para el enfoque que buscaba: los hechos identificados debían ser la fuente de verdad. Evitar la relectura de entradas también reduciría el contexto y el riesgo de incoherencias cuando una entrada contiene hechos correctos e incorrectos tras la reconciliación. Rediseñé la reconciliación hecho a hecho: un hecho considerado correcto se marcaría como aceptado y entraría en la reconciliación del siguiente; los conflictos se resolverían preguntando al usuario e invalidando los hechos necesarios. En mi experiencia, esto redujo considerablemente el contexto y las llamadas del agente y facilitó la resolución individual de conflictos; este relato no presenta un benchmark numérico de esa mejora. Después de este trabajo, la aplicación empezó a mejorar y su construcción se volvió viable.

Estas son decisiones de diseño retrospectivas, **no** una afirmación de que se hayan eliminado todos los snapshots ni de que la aceptación sea ahora automática. Para el comportamiento actual, consultá el [ciclo de vida de los hechos](../dotnet/docs/timeline-facts-es.md), la [guía de revisión y reconciliación](review-agents-es.md) y la [guía del framework](agent-framework-es.md).

## Modelos, tiempo y pérdida de contexto

En mi opinión, el tamaño del modelo importa: intento elegir uno capaz de abordar el trabajo sin agotar el consumo disponible hasta la renovación. En mi experiencia de uso, los límites de OpenAI y otros proveedores se renovaban semanalmente, lo que me ayudaba a planificar; no es una promesa universal de las suscripciones. Creamos perfiles barato, medio, alto y extra. Ahora uso extra para el trabajo exigente y bajo al barato para traducciones y tareas similares. Noto la diferencia, pero la especificación sigue siendo la clave.

Según mi cuenta, ordenar todo llevó **más de 60 horas**. Corregir los problemas acumulados fue difícil. Otra preocupación pendiente es cómo mantiene una persona el contexto de lo que hace la aplicación mientras los agentes la modifican. Creo que, si hubiéramos sido 30 desarrolladores en lugar de uno, la situación habría sido imposible de resolver; es mi valoración, no un resultado medido.

## Lecciones y acciones

1. **Redactar especificaciones concisas y pensadas, con arquitectura y diseño definidos.** No me refiero específicamente a SDD. Gentle-shell usa ODD, pero ODD no corrige especificaciones vagas.
2. **Establecer una metodología de equipo**, sobre todo para proyectos grandes. También en proyectos pequeños una buena especificación puede facilitar el trabajo autónomo de los agentes.
3. **Integrar los agentes y sus artefactos en todo el SDLC.** Hay que estudiar cómo cada etapa proporciona y utiliza los artefactos necesarios, sin limitarse a la codificación.
4. **Usar el harness para estandarizar prácticas, no para sustituir la especificación.** Puede ayudar a que 30 personas trabajen de forma consistente e incorporar buenas prácticas de desarrollo y calidad del código; esas prácticas no se aplicaron en este proyecto. El meta-harness gentle-shell sobre pi me resultó cómodo y mejor que desarrollar desde VS Code o Visual Studio, pero no fue ni la principal limitación ni el principal responsable del éxito. Distribuiría la guía del harness por proyecto desde un repositorio estándar y la prepararía para distintas herramientas: empezamos con VS Code, probamos OpenCode y ahora usamos pi con gentle-shell. Las herramientas cambian.
