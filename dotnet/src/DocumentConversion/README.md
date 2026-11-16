# Convert document contents to Markdown

`DocumentConversion` is a storage-, domain- and web-independent managed .NET 10 library.
It accepts genuine DOCX, structurally parsed PDF and strictly decoded text; it never saves
files, launches executables, accesses external resources or creates application records.
Its only package dependency is **PdfPig 0.1.16**. No Office installation, native converter,
service configuration or OS-specific API is required.

## Quick path

Reference `DocumentConversion.csproj`, then use the facade to validate and convert once:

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

Streams are consumed **from their current position** and left open, including on failure.
Nonseekable and fragmented streams work; `Length`, `Position` and `Seek` are never needed.
The facade reads the bounded input once. A separate detection call also consumes input:
rewind a seekable stream or supply another stream before subsequently converting it.
Instances are stateless and may be reused; do not concurrently share an input stream.

## Exact public API

All types are in namespace `DocumentConversion`; all concrete classes have parameterless
constructors except the result and exception shown below.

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

The declarations above summarize signatures (the methods/properties/constructor are public).
Specific converters reject other detected formats. Detection validates structured contents,
not filenames or MIME types: a PDF must open and its pages must parse in PdfPig; a DOCX must
have valid OPC metadata, relationships, XML and Word namespaces. Detection does not generate
Markdown and can identify a structurally valid DOCX/PDF with no extractable text. Conversion
rejects empty/whitespace-only extraction. Invalid text is rejected during detection too.
Recognizable PDF, ZIP and OLE signatures never fall back to text after structural failure.

Use `DocumentConversionException.Error` for caller-visible failures rather than matching
messages. Cancellation remains `OperationCanceledException`; caller stream I/O failures and
argument errors are not disguised as conversion failures. Output is returned only on success,
never silently truncated or partially returned.

## Fixed safety limits

These public `const int` values are exposed by `DocumentConversionLimits`:

| Constant | Value / meaning |
|---|---|
| `MaxInputBytes` | 4,194,304 actual bytes; inclusive, empty input rejected |
| `MaxOutputCharacters` | 4,194,304 UTF-16 code units |
| `MaxZipEntries` | 256, including directory entries |
| `MaxZipEntryBytes` | 2,097,152 actual decompressed bytes per entry |
| `MaxZipExpandedBytes` | 16,777,216 actual decompressed bytes across all entries |
| `MaxXmlDepth` | 64 nesting levels, including the root |
| `MaxPdfPages` | 128 |
| `MaxPdfDecodedStreamBytes` | 2,097,152 bytes per filtered stream/stage |
| `MaxPdfDecodedBytes` | 16,777,216 bytes across filter decodes |
| `MaxPdfOperationsPerPage` | 100,000 |
| `MaxPdfLettersPerPage` | 100,000 |

ZIP files are inspected in memory, never extracted. Checks cover actual expansion, entry
lengths/CRCs, local/central header consistency, duplicate and unsafe part names, OPC content
types, internal relationship targets and genuine main Word structure. All XML parts are
parsed with DTDs prohibited, no external resolver, character limits and explicit depth checks.
Encrypted ZIP/OLE, ZIP64/multidisk, macro-enabled Word, embedded objects, executable fields
(including secondary Word parts), ActiveX and external relationships are rejected. This
conservative subset also rejects ordinary external hyperlinks and printer-settings `.bin`
parts; it is not a general antivirus scanner or a complete OOXML schema validator.

PDF uses PdfPig with lenient parsing disabled and a stack-depth limit of 64. Encrypted PDFs
are unsupported even if they could open with an empty password. A bounded filter provider
supports Flate/zlib, ASCII85 and ASCIIHex; other decoded codecs and non-null `DecodeParms`
(including predictors) are deliberately unsupported. Image data is not decoded for OCR.
The byte, page, operation and letter bounds reduce resource exposure, but synchronous PdfPig
internals cannot be interrupted mid-call. Cancellation is cooperative at reads, ZIP/XML work,
filter chunks and page boundaries, not a hard CPU-time or process-memory sandbox. A future
upload service should bound concurrent work and apply request-level resource policy.

## Conversion and encoding guarantees

- **Text:** strict UTF-8 with optional UTF-8 BOM, or UTF-16 LE/BE with a mandatory matching
  BOM. The BOM is removed; all other characters, Markdown and line endings pass through
  unchanged. Malformed byte sequences, unpaired surrogates, UTF-32 and binary control
  characters (including C1/DEL, except tab/CR/LF) are rejected. No encoding guessing.
- **DOCX:** paragraphs, Heading1–Heading6, basic numbered/bulleted lists, bold/italic,
  tabs/breaks and simple Markdown tables. Literal Markdown metacharacters in runs and table
  pipes are escaped. Numbering restarts at `1.` in Markdown and may be rendered sequentially.
- **PDF:** `ContentOrderTextExtractor` produces readable page text; nonempty pages are
  separated by a blank-line-delimited Markdown horizontal rule. Reading order is heuristic.

No OCR, image transcription, legacy `.doc`, tracked-layout fidelity, exact page formatting,
complex table/list reconstruction or promise of complete DOCX/PDF feature support. Headers,
footers and other secondary Word content are validated but not imported. Sanitizing rendered
Markdown/HTML is the caller's responsibility; plain text intentionally preserves Markdown.
The application's 20,000-character entry-save limit is separate from this library's output
safety cap; the library does not truncate imports to fit an entry.

## Verify the boundary

From `dotnet/`:

```text
dotnet test tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj -p:SkipClientBuild=true --filter FullyQualifiedName~DocumentConversion --logger "console;verbosity=minimal"
```

Fixtures are generated in memory. Tests cover genuine formats, encoding/preservation,
4 MiB exact/oversize input, nonseekable streams/cancellation, OPC/ZIP/XML attacks, encrypted
and malformed documents, decompression/page/output limits and empty extraction.
