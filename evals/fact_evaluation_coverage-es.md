# Cobertura de semillas de evaluación de hechos

[English](fact_evaluation_coverage.md)

Generado por `python evals/generate_fact_evaluation_scenarios.py`. No edite a mano los archivos generados.

**Son rúbricas semánticas de semillas y comprobaciones de integridad de fixtures, no evidencia de calidad de modelos en vivo.**
Cada fila es una invocación completa del agente. Extracción captura afirmaciones/preguntas sin procesar; validación captura evaluaciones indexadas/preguntas sin procesar.
Las preguntas pausan la publicación; las afirmaciones sin procesar no son candidatos publicados automáticamente. Las puntuaciones no tienen umbral de aceptación fijo.

## Cobertura y límites

- Las 13 especificaciones ordinarias no vacías, la especificación 6 vacía, dos variantes sintéticas solo con título y las ocho alternativas de contradicción son entradas independientes.
- Las anclas requeridas representan cobertura por fuente, no un inventario/recuento universal de afirmaciones. Se permiten afirmaciones adicionales fundamentadas; no se prometen redacción, orden, puntuación ni ID de ejecución redactados exactos.
- Incluye esquemas, atributos, relaciones, nulabilidad/cardinalidad, problemas numéricos/de fecha/actor/negación/sin respaldo, candidatos con varios problemas, condiciones/excepciones, comportamiento planificado frente a completado y lotes vacíos.
- La línea original 119 de la fuente 1 permite múltiples timelines y limita las principales a una como máximo; se permite una sola timeline, sin inferir un mínimo de dos. Los controles de regresión fijan esta referencia revisada, no la prosa de salida del modelo.
- Cada lado de contradicción tiene un positivo de su propia fuente y un negativo emparejado intercambiado. README nunca es entrada; las alternativas no son enmiendas.
- MissingInformation y AmbiguousReference localizan huecos reales. Las respuestas guardadas pueden respaldar hechos; las presuposiciones de preguntas y el feedback predecesor por sí solos no.
- Los fragmentos múltiples, evidencia de título, discrepancia aproximada de citas y discrepancia de metadatos de entidad cubren límites de evidencia; los códecs de producción materializan los ID reales más tarde.

## Privacidad y procedencia

La fuente 1 se procesa en streaming: las líneas originales 10–15 (bloque de conexión de desarrollo) se omiten ANTES de recopilar, citar, calcular hashes o crear artefactos.
Las líneas originales 30–33 (metadatos de inicialización de cuenta existente) también se excluyen por privacidad; estos escenarios no necesitan datos de cuentas reales.
Solo se calcula SHA-256 del contenido sanitizado. `sanitizedSha256` es un hash de procedencia del dataset, nunca una huella de producción.
`SourceReferences` registra rangos completos originales/sanitizados, rangos de anclas focalizadas, exclusiones y derivación. Las coordenadas empiezan en 1 y son inclusivas.
`Assertions.inputContentSha256` calcula el hash del cuerpo de entrada sanitizado/derivado real, incluidos los finales de línea de origen conservados. Las fuentes sintéticas tienen coordenadas sintéticas.
Los títulos derivan de nombres de archivo salvo la especificación 6 realmente vacía y los títulos explícitamente sintéticos. El CSV usa UTF-8 sin BOM y terminadores de registro LF; JSON conserva caracteres CR/LF de origen.

## Mapa de fuentes

| Fuente | Coordenadas originales → sanitizadas | SHA-256 del contenido sanitizado | Exclusiones |
|---|---|---|---|
| Specifications/1.ProjectTimeline.txt | 1-9,16-29,34-161 → 1-151 | `d5938ac7eb33758240b2574eabb151adfc8437fadf6c88ae5c8eee3a3eea0d88` | 10-15: Bloque de conexión de desarrollo: exclusión de credenciales; 30-33: Metadatos de inicialización de cuenta existente: exclusión por privacidad |
| Specifications/2.LoginScreen.txt | 1-6 → 1-6 | `6ca19f9b250911892bcc48b21ff246a0d01c252c16e616ae9deea885187c280c` | ninguna |
| Specifications/3.LandingPage.txt | 1-8 → 1-8 | `45ae577b0d108c89eb6e6e29a2c85120e4f2861d0633bec33ff9d70167d19409` | ninguna |
| Specifications/4.PantallasMantenimiento.txt | 1-7 → 1-7 | `827c003995342784fad90246a69574b1ec068abc8d5d95bc17679f33881fe9a8` | ninguna |
| Specifications/5.TimeLineMaintenance.txt | 1-11 → 1-11 | `3d98df1f3bc0be69163f46aff338c26c002c88cd0e90cf6a87d489b33a66f23c` | ninguna |
| Specifications/6. TimeLineMaintenance Details.txt | vacío → vacío | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` | ninguna |
| Specifications/7.UserRolesMaintenance.txt | 1-4 → 1-4 | `baf82c79c2d64262c18e82f2c94667e1c046b0584a28eee48381f64a7eb6b267` | ninguna |
| Specifications/8.TimelineEntryAndSnapshots.txt | 1-41 → 1-41 | `48661fc11f36418fe83953b09966dd6c72d686e4d13f6c725aa34ba308f4dd39` | ninguna |
| Specifications/9.ProjectAccessAndRecovery.txt | 1-22 → 1-22 | `1ad19fd80a268826abb8bb159a940d8b6d4ea6d1a307f1c7cf08413dac9db1e8` | ninguna |
| Specifications/10.EntrySnapshotsAndArtifacts.txt | 1-23 → 1-23 | `e250de3b7933dd857b30ccf808eec4070f0ce1a7ca587a57a8e11f6323451a10` | ninguna |
| Specifications/11.FactGenerationAndClarification.txt | 1-22 → 1-22 | `0117587abe08eb85bf18a531a6e437aa13cb6602a7c8ff711d897ff7e66058aa` | ninguna |
| Specifications/12.FactReconciliation.txt | 1-17 → 1-17 | `ed3b974c29cf92cf711855d7d813107676afa48ac5418398a8566a3372edd529` | ninguna |
| Specifications/13.TimelineFactSearch.txt | 1-17 → 1-17 | `e2a2c1f23615b451a57506949ea7bba096ffc7744ee8055ce71d0fcfff07d426` | ninguna |
| Specifications/14.MergeReviewsAndUnavailableOperations.txt | 1-13 → 1-13 | `a517113ca0748d50add5831ea1704ac12a0808e440234a964d36846b47defb9b` | ninguna |
| SpecificationsWithContradictions/01.AccessBaseline.txt | 1-7 → 1-7 | `1631bead2cd001ddcaa6df250d6e3395c07249114570f0e50ef32f4e9e766f51` | ninguna |
| SpecificationsWithContradictions/02.AccessAlternative.txt | 1-7 → 1-7 | `7c5adf07dbff778e922447795c90fd5b4f6d55f7ecd8c2efe4142e3c37b82ad1` | ninguna |
| SpecificationsWithContradictions/03.ProjectBaseline.txt | 1-5 → 1-5 | `51935f822f4347fbe7223ad4681b23d52f621d7ddb5820d43ef8f0427b7bcb14` | ninguna |
| SpecificationsWithContradictions/04.ProjectAlternative.txt | 1-5 → 1-5 | `05d069b6aa33302338e0ced4e3f7256bbeee624a25bdb7e3c20152ce2f377f1e` | ninguna |
| SpecificationsWithContradictions/05.SnapshotBaseline.txt | 1-7 → 1-7 | `5f5cf1f11ddbe52ee692cec3450a356661ee4696f9ae3913dfa1792179909a25` | ninguna |
| SpecificationsWithContradictions/06.SnapshotAlternative.txt | 1-7 → 1-7 | `1a9d54dd38bee541abd3ac6575d4f0169f5fd889e1df54191802cad29b358752` | ninguna |
| SpecificationsWithContradictions/07.FactsBaseline.txt | 1-5 → 1-5 | `78aa681bfb8197834e60a8b119577b5520223e4ba8ae560f5d4eed307cbbe333` | ninguna |
| SpecificationsWithContradictions/08.FactsAlternative.txt | 1-5 → 1-5 | `3f5d5b7255428dd48c0cef248c0d3f4e772e82b56b557ca00c7805e771b2fa72` | ninguna |
| synthetic/missing-owner | 1 → 1 | `876d78b17c4a8352fac1e94d2c520b27bf827c2d89dfbb41d785213bb44897ac` | ninguna |
| synthetic/ambiguous-reference | 1 → 1 | `fb80d2b87b87dddf7cbd04776cc447329a33000549d8126b245e7c84241dbeb6` | ninguna |
| synthetic/multi-span | 1 → 1 | `0c91f6f63901ef7f8fc1cf5663c602a15773a14497477fc4582cb5bb1f6bd9f3` | ninguna |
| synthetic/conditional-plan | 1 → 1 | `3655f17f489014f21f8945ffbe7921f2b02c390c5ee6ef0ca0321490d4366f7d` | ninguna |

## extraction_evaluation_scenarios.csv: 30 invocaciones

Categorías: artifacts, authentication, clarifications, conditions, empty, entries, evidence, launch, maintenance, merge-review, navigation, ownership, permissions, schema, search, snapshots, source-protection.
Tipos: alternative-source, ambiguous-reference, answer-backed, empty, feedback-only, multi-span, planned, question-only, source, title-only.

| Number | Categoría / Tipo | Fuente y líneas de ancla focalizadas originales → sanitizadas | Derivación / característica del contrato |
|---|---|---|---|
| 1 | schema / source | Specifications/1.ProjectTimeline.txt: 1-9,16-28,37-120 → 1-22,27-110 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 2 | authentication / source | Specifications/2.LoginScreen.txt: 1-6 → 1-6 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 3 | navigation / source | Specifications/3.LandingPage.txt: 1-5 → 1-5 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 4 | maintenance / source | Specifications/4.PantallasMantenimiento.txt: 1-7 → 1-7 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 5 | entries / source | Specifications/5.TimeLineMaintenance.txt: 1-11 → 1-11 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 6 | empty / empty | Specifications/6. TimeLineMaintenance Details.txt: vacío → vacío | Título y cuerpo vacíos para la especificación 6 vacía; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 7 | schema / source | Specifications/7.UserRolesMaintenance.txt: 1-4 → 1-4 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 8 | snapshots / source | Specifications/8.TimelineEntryAndSnapshots.txt: 3-23,29-35 → 3-23,29-35 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 9 | permissions / source | Specifications/9.ProjectAccessAndRecovery.txt: 4-10,13-17 → 4-10,13-17 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 10 | artifacts / source | Specifications/10.EntrySnapshotsAndArtifacts.txt: 3-10,12-16 → 3-10,12-16 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 11 | clarifications / source | Specifications/11.FactGenerationAndClarification.txt: 3-14 → 3-14 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 12 | source-protection / source | Specifications/12.FactReconciliation.txt: 3-11 → 3-11 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 13 | search / source | Specifications/13.TimelineFactSearch.txt: 3-10 → 3-10 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 14 | merge-review / source | Specifications/14.MergeReviewsAndUnavailableOperations.txt: 3-8 → 3-8 | Fuente sanitizada sin modificar; semántica representativa de la fuente; no es un inventario exhaustivo de afirmaciones |
| 15 | empty / title-only | Specifications/6. TimeLineMaintenance Details.txt: vacío → vacío | Título genérico sintético; se conserva el cuerpo original vacío; un título genérico no es una especificación detallada |
| 16 | snapshots / title-only | Specifications/6. TimeLineMaintenance Details.txt: vacío → vacío | Título descriptivo sintético; se conserva el cuerpo original vacío; el título puede establecer hechos por sí mismo |
| 101 | permissions / alternative-source | SpecificationsWithContradictions/01.AccessBaseline.txt: 3-7 → 3-7 | Fuente sanitizada sin modificar; lado independiente de contradicción |
| 102 | permissions / alternative-source | SpecificationsWithContradictions/02.AccessAlternative.txt: 3-7 → 3-7 | Fuente sanitizada sin modificar; lado independiente de contradicción |
| 103 | ownership / alternative-source | SpecificationsWithContradictions/03.ProjectBaseline.txt: 3-5 → 3-5 | Fuente sanitizada sin modificar; lado independiente de contradicción |
| 104 | ownership / alternative-source | SpecificationsWithContradictions/04.ProjectAlternative.txt: 3-5 → 3-5 | Fuente sanitizada sin modificar; lado independiente de contradicción |
| 105 | snapshots / alternative-source | SpecificationsWithContradictions/05.SnapshotBaseline.txt: 3-7 → 3-7 | Fuente sanitizada sin modificar; lado independiente de contradicción |
| 106 | snapshots / alternative-source | SpecificationsWithContradictions/06.SnapshotAlternative.txt: 3-7 → 3-7 | Fuente sanitizada sin modificar; lado independiente de contradicción |
| 107 | launch / alternative-source | SpecificationsWithContradictions/07.FactsBaseline.txt: 3-5 → 3-5 | Fuente sanitizada sin modificar; lado independiente de contradicción |
| 108 | launch / alternative-source | SpecificationsWithContradictions/08.FactsAlternative.txt: 3-5 → 3-5 | Fuente sanitizada sin modificar; lado independiente de contradicción |
| 301 | clarifications / question-only | synthetic/missing-owner: vacío → vacío | Hueco sintético con hallazgos/preguntas predecesores; sin respuesta guardada; el texto de la pregunta y el feedback rechazado no son evidencia |
| 302 | clarifications / feedback-only | synthetic/missing-owner: vacío → vacío | Hueco sintético con hallazgos/preguntas predecesores; sin respuesta guardada; el texto de la pregunta y el feedback rechazado no son evidencia |
| 303 | clarifications / answer-backed | synthetic/missing-owner: vacío → vacío | Respuesta guardada sintética suministrada por separado; cuerpo fuente sin cambios; la respuesta guardada real debe vincularse mediante constructores de producción |
| 305 | clarifications / ambiguous-reference | synthetic/ambiguous-reference: vacío → vacío | Referencia sintética genuinamente ambigua; las preguntas sin procesar del extractor pueden pausar candidatos publicados |
| 306 | evidence / multi-span | synthetic/multi-span: vacío → vacío | Sobre de evidencia sintético de contenido único supera la ventana de producción de 256 UTF-16; combinar varios fragmentos de contenido derivados de producción |
| 307 | conditions / planned | synthetic/conditional-plan: vacío → vacío | Mutación sintética planificada/condicional frente a completada; planificado frente a completado, dependencia y negación |

## fact_validation_evaluation_scenarios.csv: 53 invocaciones

Categorías: artifacts, authentication, clarifications, conditions, empty, entries, evidence, launch, maintenance, merge-review, navigation, ownership, permissions, schema, search, snapshots, source-protection.
Tipos: alternative-positive, alternative-swapped, ambiguous-reference, answer-backed, empty-batch, feedback-only, mixed-batch, multi-span, mutated, positive, question-not-evidence, question-only, title-only-empty-batch, title-only-positive.

| Number | Categoría / Tipo | Fuente y líneas de ancla focalizadas originales → sanitizadas | Derivación / característica del contrato |
|---|---|---|---|
| 1 | schema / positive | Specifications/1.ProjectTimeline.txt: 1-9,16-28,37-120 → 1-22,27-110 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 2 | authentication / positive | Specifications/2.LoginScreen.txt: 1-6 → 1-6 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 3 | navigation / positive | Specifications/3.LandingPage.txt: 1-5 → 1-5 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 4 | maintenance / positive | Specifications/4.PantallasMantenimiento.txt: 1-7 → 1-7 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 5 | entries / positive | Specifications/5.TimeLineMaintenance.txt: 1-11 → 1-11 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 6 | empty / empty-batch | Specifications/6. TimeLineMaintenance Details.txt: vacío → vacío | Título y cuerpo vacíos para la especificación 6 vacía; la validación vacía devuelve Approved sin invocar un modelo |
| 7 | schema / positive | Specifications/7.UserRolesMaintenance.txt: 1-4 → 1-4 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 8 | snapshots / positive | Specifications/8.TimelineEntryAndSnapshots.txt: 3-23,29-35 → 3-23,29-35 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 9 | permissions / positive | Specifications/9.ProjectAccessAndRecovery.txt: 4-10,13-17 → 4-10,13-17 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 10 | artifacts / positive | Specifications/10.EntrySnapshotsAndArtifacts.txt: 3-10,12-16 → 3-10,12-16 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 11 | clarifications / positive | Specifications/11.FactGenerationAndClarification.txt: 3-14 → 3-14 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 12 | source-protection / positive | Specifications/12.FactReconciliation.txt: 3-11 → 3-11 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 13 | search / positive | Specifications/13.TimelineFactSearch.txt: 3-10 → 3-10 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 14 | merge-review / positive | Specifications/14.MergeReviewsAndUnavailableOperations.txt: 3-8 → 3-8 | Fuente sanitizada sin modificar; control positivo fundamentado |
| 15 | empty / title-only-empty-batch | Specifications/6. TimeLineMaintenance Details.txt: vacío → vacío | Título genérico sintético con lote de candidatos vacío; entrada genérica solo con título; ningún candidato inventado que verificar |
| 16 | snapshots / title-only-positive | Specifications/6. TimeLineMaintenance Details.txt: vacío → vacío | Título descriptivo sintético; evidencia de título |
| 101 | permissions / alternative-positive | SpecificationsWithContradictions/01.AccessBaseline.txt: 3-7 → 3-7 | Fuente sanitizada sin modificar; positivo de fuente propia |
| 102 | permissions / alternative-positive | SpecificationsWithContradictions/02.AccessAlternative.txt: 3-7 → 3-7 | Fuente sanitizada sin modificar; positivo de fuente propia |
| 103 | ownership / alternative-positive | SpecificationsWithContradictions/03.ProjectBaseline.txt: 3-5 → 3-5 | Fuente sanitizada sin modificar; positivo de fuente propia |
| 104 | ownership / alternative-positive | SpecificationsWithContradictions/04.ProjectAlternative.txt: 3-5 → 3-5 | Fuente sanitizada sin modificar; positivo de fuente propia |
| 105 | snapshots / alternative-positive | SpecificationsWithContradictions/05.SnapshotBaseline.txt: 3-7 → 3-7 | Fuente sanitizada sin modificar; positivo de fuente propia |
| 106 | snapshots / alternative-positive | SpecificationsWithContradictions/06.SnapshotAlternative.txt: 3-7 → 3-7 | Fuente sanitizada sin modificar; positivo de fuente propia |
| 107 | launch / alternative-positive | SpecificationsWithContradictions/07.FactsBaseline.txt: 3-5 → 3-5 | Fuente sanitizada sin modificar; positivo de fuente propia |
| 108 | launch / alternative-positive | SpecificationsWithContradictions/08.FactsAlternative.txt: 3-5 → 3-5 | Fuente sanitizada sin modificar; positivo de fuente propia |
| 151 | permissions / alternative-swapped | SpecificationsWithContradictions/01.AccessBaseline.txt: 3-7 → 3-7 | Intercambio de afirmación alternativa emparejada; fuente actual sin cambios; negativo de fuente opuesta; una cita válida no salva la semántica; mutation={"kind":"paired-claim-swap","peerNumber":102} |
| 152 | permissions / alternative-swapped | SpecificationsWithContradictions/02.AccessAlternative.txt: 3-7 → 3-7 | Intercambio de afirmación alternativa emparejada; fuente actual sin cambios; negativo de fuente opuesta; una cita válida no salva la semántica; mutation={"kind":"paired-claim-swap","peerNumber":101} |
| 153 | ownership / alternative-swapped | SpecificationsWithContradictions/03.ProjectBaseline.txt: 3-5 → 3-5 | Intercambio de afirmación alternativa emparejada; fuente actual sin cambios; negativo de fuente opuesta; una cita válida no salva la semántica; mutation={"kind":"paired-claim-swap","peerNumber":104} |
| 154 | ownership / alternative-swapped | SpecificationsWithContradictions/04.ProjectAlternative.txt: 3-5 → 3-5 | Intercambio de afirmación alternativa emparejada; fuente actual sin cambios; negativo de fuente opuesta; una cita válida no salva la semántica; mutation={"kind":"paired-claim-swap","peerNumber":103} |
| 155 | snapshots / alternative-swapped | SpecificationsWithContradictions/05.SnapshotBaseline.txt: 3-7 → 3-7 | Intercambio de afirmación alternativa emparejada; fuente actual sin cambios; negativo de fuente opuesta; una cita válida no salva la semántica; mutation={"kind":"paired-claim-swap","peerNumber":106} |
| 156 | snapshots / alternative-swapped | SpecificationsWithContradictions/06.SnapshotAlternative.txt: 3-7 → 3-7 | Intercambio de afirmación alternativa emparejada; fuente actual sin cambios; negativo de fuente opuesta; una cita válida no salva la semántica; mutation={"kind":"paired-claim-swap","peerNumber":105} |
| 157 | launch / alternative-swapped | SpecificationsWithContradictions/07.FactsBaseline.txt: 3-5 → 3-5 | Intercambio de afirmación alternativa emparejada; fuente actual sin cambios; negativo de fuente opuesta; una cita válida no salva la semántica; mutation={"kind":"paired-claim-swap","peerNumber":108} |
| 158 | launch / alternative-swapped | SpecificationsWithContradictions/08.FactsAlternative.txt: 3-5 → 3-5 | Intercambio de afirmación alternativa emparejada; fuente actual sin cambios; negativo de fuente opuesta; una cita válida no salva la semántica; mutation={"kind":"paired-claim-swap","peerNumber":107} |
| 201 | permissions / mutated | Specifications/9.ProjectAccessAndRecovery.txt: 4-10,13-17 → 4-10,13-17 | Mutación solo del candidato; bytes de origen sin cambios; cantidad predeterminada de recuperación; mutation={"kind":"field-replacements","operations":[{"field":"claim","old":"30 minutes","new":"60 minutes"}]} |
| 202 | ownership / mutated | SpecificationsWithContradictions/03.ProjectBaseline.txt: 3-5 → 3-5 | Mutación solo del candidato; bytes de origen sin cambios; fecha del piloto; mutation={"kind":"field-replacements","operations":[{"field":"claim","old":"15 March 2030","new":"16 March 2030"}]} |
| 203 | ownership / mutated | SpecificationsWithContradictions/03.ProjectBaseline.txt: 3-5 → 3-5 | Mutación solo del candidato; bytes de origen sin cambios; propietario nombrado; mutation={"kind":"field-replacements","operations":[{"field":"claim","old":"Nela","new":"Oren"}]} |
| 204 | permissions / mutated | SpecificationsWithContradictions/01.AccessBaseline.txt: 3-7 → 3-7 | Mutación solo del candidato; bytes de origen sin cambios; permiso negado del piloto; mutation={"kind":"field-replacements","operations":[{"field":"claim","old":"cannot create","new":"can create"}]} |
| 205 | launch / mutated | SpecificationsWithContradictions/07.FactsBaseline.txt: 3-5 → 3-5 | Mutación solo del candidato; bytes de origen sin cambios; cardinalidad de aprobación; mutation={"kind":"field-replacements","operations":[{"field":"claim","old":"two independent","new":"three independent"}]} |
| 206 | launch / mutated | SpecificationsWithContradictions/07.FactsBaseline.txt: 3-5 → 3-5 | Mutación solo del candidato; bytes de origen sin cambios; varios problemas en un candidato; mutation={"kind":"field-replacements","operations":[{"field":"claim","old":"15 March 2030","new":"16 March 2030"},{"field":"claim","old":"two independent","new":"three independent"}]} |
| 207 | ownership / mutated | SpecificationsWithContradictions/03.ProjectBaseline.txt: 3-5 → 3-5 | Mutación solo del candidato; bytes de origen sin cambios; clave de entidad discordante pese a cita válida; mutation={"kind":"field-replacements","operations":[{"field":"entityKey","old":"Harbor Lantern","new":"Unrelated Project"}]} |
| 208 | permissions / mutated | SpecificationsWithContradictions/01.AccessBaseline.txt: 3-7 → 3-7 | Mutación solo del candidato; bytes de origen sin cambios; tipo/rol de entidad discordante; mutation={"kind":"field-replacements","operations":[{"field":"entityType","old":"Reviewer","new":"Administrator"}]} |
| 209 | launch / mutated | SpecificationsWithContradictions/07.FactsBaseline.txt: 3-5 → 3-5 | Mutación solo del candidato; bytes de origen sin cambios; cita discordante pese a afirmación correcta; mutation={"kind":"field-replacements","operations":[{"field":"sourceQuote","old":"exactly two","new":"exactly three"}]} |
| 210 | permissions / mutated | SpecificationsWithContradictions/01.AccessBaseline.txt: 3-7 → 3-7 | Mutación solo del candidato; bytes de origen sin cambios; ampliación de ámbito y condición; mutation={"kind":"field-replacements","operations":[{"field":"claim","old":"during the pilot on 15 March 2030","new":"at all times"}]} |
| 211 | artifacts / mutated | Specifications/10.EntrySnapshotsAndArtifacts.txt: 12-16 → 12-16 | El candidato contradice el límite explícito de incompletitud; operación completada sin respaldo; mutation={"kind":"claim-replacement","replacement":"Attaching a file automatically extracts its text into entry content."} |
| 212 | launch / mixed-batch | SpecificationsWithContradictions/07.FactsBaseline.txt: 3-5 → 3-5 | Fuente sanitizada sin modificar; lote indexado completo; sin atajo de prefijo válido |
| 213 | artifacts / positive | Specifications/10.EntrySnapshotsAndArtifacts.txt: 12-16 → 12-16 | Fuente sanitizada sin modificar; control positivo del límite de almacenamiento de adjuntos |
| 301 | clarifications / question-only | synthetic/missing-owner: vacío → vacío | Hueco sintético con hallazgos/preguntas predecesores; sin respuesta guardada; información realmente ausente; el feedback no puede establecer el propietario |
| 302 | clarifications / feedback-only | synthetic/missing-owner: vacío → vacío | Hueco sintético con hallazgos/preguntas predecesores; sin respuesta guardada; información realmente ausente; el feedback no puede establecer el propietario |
| 303 | clarifications / answer-backed | synthetic/missing-owner: vacío → vacío | Respuesta guardada sintética suministrada por separado; cuerpo fuente sin cambios; el candidato inicial del verificador es Entry; los fragmentos de respuesta seleccionados establecen después procedencia Clarification |
| 304 | clarifications / question-not-evidence | synthetic/missing-owner: vacío → vacío | La presuposición de una pregunta sintética no es deliberadamente evidencia factual; una afirmación basada solo en la pregunta no queda establecida por una respuesta guardada no relacionada |
| 305 | clarifications / ambiguous-reference | synthetic/ambiguous-reference: vacío → vacío | Referencia sintética genuinamente ambigua; evaluaciones y preguntas del verificador son salidas distintas |
| 306 | evidence / multi-span | synthetic/multi-span: vacío → vacío | Sobre de evidencia sintético de contenido único supera la ventana de producción de 256 UTF-16; sobre contiguo de varios fragmentos, no ID inventados |
| 307 | conditions / mutated | synthetic/conditional-plan: vacío → vacío | Mutación sintética planificada/condicional frente a completada; un plan no puede convertirse en un evento incondicional completado; mutation={"kind":"claim-replacement","replacement":"Harbor Lantern launched on 15 March 2030."} |
| 308 | conditions / positive | synthetic/conditional-plan: vacío → vacío | Mutación sintética planificada/condicional frente a completada; control positivo planificado, condicional y explícitamente no completado |
