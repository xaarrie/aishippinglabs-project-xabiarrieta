# Convertir contenido de documentos a Markdown

[English](README.md)

`DocumentConversion` es una biblioteca administrada .NET 10 independiente del almacenamiento, el dominio y la web. Acepta DOCX genuino, PDF analizado estructuralmente y texto decodificado estrictamente; nunca guarda archivos, lanza ejecutables, accede a recursos externos ni crea registros de aplicación. Su única dependencia de paquete es **PdfPig 0.1.16**. No requiere instalación de Office, convertidor nativo, configuración de servicio ni API específica del sistema operativo.

## Inicio rápido

Referencie `DocumentConversion.csproj` y use la fachada para validar y convertir una vez:

```csharp
using DocumentConversion;

// uploadedContent is a caller-owned readable Stream; cancellation comes from the caller.
DocumentConversionResult result = await new DocumentToMarkdownConverter()
    .ConvertAsync(uploadedContent, cancellationToken);

DocumentType detectedType = result.DocumentType;
string markdown = result.Markdown;
// Application code must check its declared extension against detectedType before accepting
// the result. Authorization, draft limits, persistence and original retention stay outside.
```

Los streams se consumen **desde su posición actual** y permanecen abiertos, incluso si hay un fallo. Funcionan los streams no posicionables y fragmentados; nunca se necesitan `Length`, `Position` ni `Seek`. La fachada lee una vez la entrada acotada. Una llamada de detección separada también consume la entrada: rebobine un stream posicionable o proporcione otro antes de convertir. Las instancias no tienen estado y pueden reutilizarse; no comparta simultáneamente un stream de entrada.

## API pública exacta

Todos los tipos están en el espacio de nombres `DocumentConversion`; todas las clases concretas tienen constructores sin parámetros salvo el resultado y la excepción mostrados abajo.

```csharp
public enum DocumentType { Text, Docx, Pdf }

public interface IDocumentToMarkdownConverter
{
    DocumentType DocumentType { get; }
    Task<string> ConvertAsync(Stream input, CancellationToken cancellationToken = default);
}

public sealed class TextToMarkdownConverter : IDocumentToMarkdownConverter;
public sealed class WordToMarkdownConverter : IDocumentToMarkdownConverter;
public sealed class PdfToMarkdownConverter : IDocumentToMarkdownConverter;

public sealed class DocumentTypeDetector
{
    Task<DocumentType> DetectAsync(Stream input, CancellationToken cancellationToken = default);
}
public sealed class DocumentToMarkdownConverter
{
    Task<DocumentConversionResult> ConvertAsync(Stream input, CancellationToken cancellationToken = default);
}
public sealed record DocumentConversionResult(DocumentType DocumentType, string Markdown);

public enum DocumentConversionError
{
    EmptyInput, InputTooLarge, UnsupportedFormat, InvalidDocument,
    InvalidText, LimitExceeded, EmptyContent
}
public sealed class DocumentConversionException : Exception
{
    DocumentConversionException(DocumentConversionError error, string message, Exception? innerException = null);
    DocumentConversionError Error { get; }
}
```

Las declaraciones resumen las firmas (los métodos, propiedades y constructor son públicos). Los convertidores específicos rechazan otros formatos detectados. La detección valida el contenido estructurado, no los nombres ni tipos MIME: un PDF debe abrirse y sus páginas deben analizarse en PdfPig; un DOCX debe tener metadatos OPC, relaciones, XML y espacios de nombres Word válidos. La detección no genera Markdown y puede identificar un DOCX/PDF estructuralmente válido sin texto extraíble. La conversión rechaza una extracción vacía o solo de espacios. El texto inválido también se rechaza durante la detección. Las firmas reconocibles de PDF, ZIP y OLE nunca recurren a texto tras un fallo estructural.

Use `DocumentConversionException.Error` para los fallos visibles al llamador en lugar de comparar mensajes. La cancelación sigue siendo `OperationCanceledException`; los fallos de E/S del stream del llamador y los errores de argumentos no se disfrazan como fallos de conversión. La salida solo se devuelve si tiene éxito, nunca se trunca silenciosamente ni se devuelve parcialmente.

## Límites de seguridad fijos

`DocumentConversionLimits` expone estos valores públicos `const int`:

| Constante | Valor / significado |
|---|---|
| `MaxInputBytes` | 4,194,304 bytes reales; inclusivo, entrada vacía rechazada |
| `MaxOutputCharacters` | 4,194,304 unidades de código UTF-16 |
| `MaxZipEntries` | 256, incluidas entradas de directorio |
| `MaxZipEntryBytes` | 2,097,152 bytes reales descomprimidos por entrada |
| `MaxZipExpandedBytes` | 16,777,216 bytes reales descomprimidos entre todas las entradas |
| `MaxXmlDepth` | 64 niveles de anidamiento, incluida la raíz |
| `MaxPdfPages` | 128 |
| `MaxPdfDecodedStreamBytes` | 2,097,152 bytes por stream/etapa filtrado |
| `MaxPdfDecodedBytes` | 16,777,216 bytes entre decodificaciones de filtros |
| `MaxPdfOperationsPerPage` | 100,000 |
| `MaxPdfLettersPerPage` | 100,000 |

Los archivos ZIP se inspeccionan en memoria, nunca se extraen. Las comprobaciones cubren expansión real, longitudes/CRC de entradas, coherencia de cabeceras locales/centrales, nombres de partes duplicados e inseguros, tipos de contenido OPC, destinos de relaciones internas y estructura principal Word genuina. Todas las partes XML se analizan con DTD prohibidos, sin resolvedor externo, con límites de caracteres y comprobaciones explícitas de profundidad. Se rechazan ZIP/OLE cifrados, ZIP64/multidisco, Word con macros, objetos incrustados, campos ejecutables (incluidas partes secundarias de Word), ActiveX y relaciones externas. Este subconjunto conservador también rechaza hipervínculos externos ordinarios y partes `.bin` de configuración de impresora; no es un antivirus general ni un validador completo del esquema OOXML.

PDF usa PdfPig con análisis permisivo desactivado y límite de profundidad de pila de 64. No se admiten PDF cifrados aunque puedan abrirse con contraseña vacía. Un proveedor de filtros acotado admite Flate/zlib, ASCII85 y ASCIIHex; otros códecs decodificados y `DecodeParms` no nulos (incluidos predictores) no se admiten deliberadamente. Los datos de imagen no se decodifican para OCR. Los límites de bytes, páginas, operaciones y letras reducen la exposición de recursos, pero no pueden interrumpirse las operaciones internas síncronas de PdfPig a mitad de llamada. La cancelación es cooperativa en lecturas, trabajo ZIP/XML, fragmentos de filtro y límites de página, no un aislamiento estricto de tiempo de CPU o memoria de proceso. Un futuro servicio de carga debería limitar el trabajo concurrente y aplicar políticas de recursos por solicitud.

## Garantías de conversión y codificación

- **Texto:** UTF-8 estricto con BOM UTF-8 opcional, o UTF-16 LE/BE con BOM correspondiente obligatorio. Se elimina el BOM; los demás caracteres, Markdown y finales de línea pasan sin cambios. Se rechazan secuencias de bytes mal formadas, sustitutos sin pareja, UTF-32 y caracteres de control binarios (incluidos C1/DEL, salvo tab/CR/LF). No se adivina la codificación.
- **DOCX:** párrafos, Heading1–Heading6, listas básicas numeradas o con viñetas, negrita/cursiva, tabulaciones/saltos y tablas Markdown sencillas. Se escapan los metacaracteres Markdown literales de los fragmentos y las barras de las tablas. La numeración se reinicia en `1.` en Markdown y puede mostrarse secuencialmente.
- **PDF:** `ContentOrderTextExtractor` produce texto de página legible; las páginas no vacías se separan mediante una regla horizontal Markdown delimitada por líneas en blanco. El orden de lectura es heurístico.

No hay OCR, transcripción de imágenes, `.doc` heredado, fidelidad de diseño con cambios controlados, formato exacto de páginas, reconstrucción de tablas/listas complejas ni promesa de compatibilidad completa con funciones DOCX/PDF. Se validan encabezados, pies y otros contenidos secundarios de Word, pero no se importan. Sanitizar el Markdown/HTML renderizado es responsabilidad del llamador; el texto plano conserva Markdown deliberadamente. El límite de 20,000 caracteres para guardar entradas de la aplicación es independiente del límite de seguridad de salida de esta biblioteca; la biblioteca no trunca importaciones para ajustarlas a una entrada.

## Verificar la frontera

Desde `dotnet/`:

```text
dotnet test tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj -p:SkipClientBuild=true --filter FullyQualifiedName~DocumentConversion --logger "console;verbosity=minimal"
```

Las fixtures se generan en memoria. Las pruebas cubren formatos genuinos, codificación/conservación, entrada exacta/superior a 4 MiB, streams no posicionables/cancelación, ataques OPC/ZIP/XML, documentos cifrados y mal formados, límites de descompresión/páginas/salida y extracción vacía.
