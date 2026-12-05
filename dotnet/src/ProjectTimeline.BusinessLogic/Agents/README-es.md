# Navegación del código de agentes

Empezá por el [README principal](../../../../README-es.md).

- [Framework](../../../../documentation/agent-framework-es.md)
- [Extracción y verificación](../../../../documentation/extraction-verification-es.md)
- [Búsqueda](../../../../documentation/search-agent-es.md)
- [Revisión y reconciliación](../../../../documentation/review-agents-es.md)
- [Pruebas y jueces](../../../../documentation/agent-testing-es.md)

Para orientarte, piensa en etapas separadas: extracción propone candidatos a partir de una entrada; el verificador evalúa el lote y su evidencia; la revisión prepara cambios que requieren aceptación explícita. Búsqueda responde con evidencia autorizada, sin convertir por sí sola el texto recuperado en una prueba de verdad. El framework conecta estos agentes con el proveedor y aplica políticas de ejecución; un juez de evaluación valora resultados, no sustituye al verificador de producción.

Las guías enlazan implementaciones y contratos. El código actual prevalece si las notas antiguas discrepan. [English](README.md).
