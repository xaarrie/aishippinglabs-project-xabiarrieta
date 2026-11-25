using System.Text;

namespace DocumentConversion;

/// <summary>Lists the input formats supported by the document conversion engine.</summary>
public enum DocumentType
{
    /// <summary>Plain Unicode text.</summary>
    Text,

    /// <summary>A Word Open XML document.</summary>
    Docx,

    /// <summary>A Portable Document Format file.</summary>
    Pdf
}

/// <summary>Identifies why a document could not be detected or converted.</summary>
public enum DocumentConversionError
{
    /// <summary>The input stream contains no bytes to read.</summary>
    EmptyInput,

    /// <summary>The input exceeds the byte limit.</summary>
    InputTooLarge,

    /// <summary>The input format is unsupported or does not match the selected converter.</summary>
    UnsupportedFormat,

    /// <summary>The document is malformed or uses an unsupported feature.</summary>
    InvalidDocument,

    /// <summary>The text has an invalid encoding or contains disallowed control characters.</summary>
    InvalidText,

    /// <summary>The document exceeds a parsing or output limit.</summary>
    LimitExceeded,

    /// <summary>The document contains no readable text.</summary>
    EmptyContent
}

/// <summary>Reports a document conversion failure with a machine-readable error category.</summary>
/// <param name="error">The category callers can use to distinguish failures.</param>
/// <param name="message">The human-readable explanation of the failure.</param>
/// <param name="innerException">The underlying exception, if one is available.</param>
public sealed class DocumentConversionException(DocumentConversionError error, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>Gets the category of the conversion failure.</summary>
    public DocumentConversionError Error { get; } = error;
}

/// <summary>Defines resource limits used when reading and converting untrusted documents.</summary>
public static class DocumentConversionLimits
{
    /// <summary>Maximum number of bytes accepted from the input stream.</summary>
    public const int MaxInputBytes = 4_194_304;

    /// <summary>Maximum length of output accumulated by the Markdown builder.</summary>
    public const int MaxOutputCharacters = 4_194_304;

    /// <summary>Maximum number of entries in a DOCX ZIP archive, including directories.</summary>
    public const int MaxZipEntries = 256;

    /// <summary>Maximum expanded size of one ZIP entry, in bytes.</summary>
    public const int MaxZipEntryBytes = 2_097_152;

    /// <summary>Maximum total expanded size of all ZIP entries, in bytes.</summary>
    public const int MaxZipExpandedBytes = 16_777_216;

    /// <summary>Exclusive upper bound on the depth reported by the XML reader for DOCX parts.</summary>
    public const int MaxXmlDepth = 64;

    /// <summary>Maximum number of pages accepted in one PDF.</summary>
    public const int MaxPdfPages = 128;

    /// <summary>Maximum number of bytes produced by one PDF stream filter invocation.</summary>
    public const int MaxPdfDecodedStreamBytes = 2_097_152;

    /// <summary>Maximum total number of bytes produced by PDF stream filters in one document.</summary>
    public const int MaxPdfDecodedBytes = 16_777_216;

    /// <summary>Maximum number of content operations accepted on a PDF page.</summary>
    public const int MaxPdfOperationsPerPage = 100_000;

    /// <summary>Maximum number of parsed letters accepted on a PDF page.</summary>
    public const int MaxPdfLettersPerPage = 100_000;
}

/// <summary>Describes a converter for one document type.</summary>
public interface IDocumentToMarkdownConverter
{
    /// <summary>Gets the input format required by this converter.</summary>
    DocumentType DocumentType { get; }

    /// <summary>Validates and converts a stream of the required document type to Markdown.</summary>
    /// <param name="input">The document stream, read from its current position.</param>
    /// <param name="cancellationToken">A token to cancel the conversion.</param>
    /// <returns>A task whose result is the converted Markdown.</returns>
    Task<string> ConvertAsync(Stream input, CancellationToken cancellationToken = default);
}

/// <summary>Converts text streams to Markdown through the shared document engine.</summary>
public sealed class TextToMarkdownConverter : IDocumentToMarkdownConverter
{
    /// <summary>Gets the plain-text format required by this converter.</summary>
    public DocumentType DocumentType => DocumentType.Text;

    /// <summary>Validates the input as plain text and returns its decoded contents as Markdown.</summary>
    public async Task<string> ConvertAsync(Stream input, CancellationToken cancellationToken = default) =>
        // Require the text format rather than accepting another format detected by the shared engine.
        (await DocumentEngine.ProcessAsync(input, DocumentType, true, cancellationToken)).Markdown;
}

/// <summary>Pairs the detected input type with its converted Markdown.</summary>
/// <param name="DocumentType">The format identified from the document contents.</param>
/// <param name="Markdown">The Markdown produced by the conversion.</param>
public sealed record DocumentConversionResult(DocumentType DocumentType, string Markdown);

/// <summary>Identifies the document type from its contents and returns only the type.</summary>
public sealed class DocumentTypeDetector
{
    /// <summary>Validates the input and returns its detected format.</summary>
    /// <param name="input">The document stream, read from its current position.</param>
    /// <param name="cancellationToken">A token to cancel detection.</param>
    /// <returns>A task whose result is the detected document type.</returns>
    public async Task<DocumentType> DetectAsync(Stream input, CancellationToken cancellationToken = default) =>
        // Skip PDF and DOCX extraction; text is still decoded to validate the input.
        (await DocumentEngine.ProcessAsync(input, null, false, cancellationToken)).DocumentType;
}

/// <summary>Detects the input format and converts its contents to Markdown.</summary>
public sealed class DocumentToMarkdownConverter
{
    /// <summary>Converts the document using the format identified from its contents.</summary>
    /// <param name="input">The document stream, read from its current position.</param>
    /// <param name="cancellationToken">A token to cancel the conversion.</param>
    /// <returns>A task whose result includes both the detected type and the converted Markdown.</returns>
    public Task<DocumentConversionResult> ConvertAsync(Stream input, CancellationToken cancellationToken = default) =>
        // A null expected type lets the engine select the parser based on the input bytes.
        DocumentEngine.ProcessAsync(input, null, true, cancellationToken);
}

/// <summary>Coordinates input limits, format detection, and format-specific processing.</summary>
internal static class DocumentEngine
{
    /// <summary>Detects and validates the input, optionally requiring a specific type and extracting Markdown.</summary>
    internal static async Task<DocumentConversionResult> ProcessAsync(Stream input, DocumentType? expected, bool extract,
        CancellationToken cancellationToken)
    {
        // Read with a size limit first, then identify the format from the bytes themselves.
        var bytes = await DocumentInput.ReadAsync(input, cancellationToken);
        var type = Classify(bytes);

        // A format-specific converter must not silently accept a different document type.
        if (expected.HasValue && expected != type)
            throw new DocumentConversionException(DocumentConversionError.UnsupportedFormat, "Content does not match this converter.");

        try
        {
            // Delegate to the parser for the detected format; detection can skip extraction.
            var markdown = type switch
            {
                DocumentType.Docx => WordDocument.Process(bytes, extract, cancellationToken),
                DocumentType.Pdf => PdfDocumentContent.Process(bytes, extract, cancellationToken),
                _ => TextDocument.Decode(bytes, cancellationToken)
            };
            cancellationToken.ThrowIfCancellationRequested();

            if (extract && string.IsNullOrWhiteSpace(markdown))
                throw new DocumentConversionException(DocumentConversionError.EmptyContent, "Document contains no readable text.");

            return new(type, markdown);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException or FormatException or ArgumentException)
        {
            throw new DocumentConversionException(DocumentConversionError.InvalidDocument, "Document structure is malformed or unsupported.", ex);
        }
    }

    /// <summary>Selects a candidate format from the input bytes before format-specific validation.</summary>
    private static DocumentType Classify(byte[] bytes)
    {
        var span = bytes.AsSpan();

        // Inspect file signatures rather than trusting a filename or extension.
        if (span.StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }))
            throw new DocumentConversionException(DocumentConversionError.UnsupportedFormat, "OLE containers and legacy Word are unsupported.");
        if (span.StartsWith("PK"u8) && bytes.Length > 2 && bytes[2] is 3 or 5 or 7)
            return DocumentType.Docx;
        // A recognizable PDF header, even misplaced or broken, must not become plain text.
        if (span[..Math.Min(span.Length, 1024)].IndexOf("%PDF"u8) >= 0)
            return DocumentType.Pdf;
        return DocumentType.Text;
    }
}

/// <summary>Reads an input stream while enforcing the document size limit.</summary>
internal static class DocumentInput
{
    /// <summary>Buffers the input and rejects empty streams or inputs that exceed the byte limit.</summary>
    internal static async Task<byte[]> ReadAsync(Stream input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        // Buffer the stream in chunks so all format parsers receive the same bounded input.
        using var buffer = new MemoryStream();
        var chunk = new byte[16_384];

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = await input.ReadAsync(chunk.AsMemory(0,
                Math.Min(chunk.Length, DocumentConversionLimits.MaxInputBytes + 1 - (int)buffer.Length)), cancellationToken);
            if (count == 0)
                break;
            buffer.Write(chunk, 0, count);
            // Read one byte past the limit so oversized input cannot be mistaken for a complete document.
            if (buffer.Length > DocumentConversionLimits.MaxInputBytes)
                throw new DocumentConversionException(DocumentConversionError.InputTooLarge, "Input exceeds 4 MiB.");
        }
        if (buffer.Length == 0)
            throw new DocumentConversionException(DocumentConversionError.EmptyInput, "Input is empty.");
        return buffer.ToArray();
    }
}

/// <summary>Decodes supported Unicode text and rejects malformed or binary input.</summary>
internal static class TextDocument
{
    /// <summary>Decodes UTF-8 or BOM-marked UTF-16 and rejects unreadable text.</summary>
    internal static string Decode(byte[] bytes, CancellationToken cancellationToken)
    {
        // Honor UTF-16 byte-order marks; otherwise interpret the input as strict UTF-8.
        string text;
        try
        {
            if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }))
                text = new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2);
            else if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }))
                text = new UnicodeEncoding(true, false, true).GetString(bytes, 2, bytes.Length - 2);
            else
            {
                var offset = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
                text = new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
            }
        }
        catch (DecoderFallbackException ex)
        {
            throw new DocumentConversionException(DocumentConversionError.InvalidText, "Text encoding is malformed or unsupported.", ex);
        }
        // Check cancellation periodically while rejecting binary control characters.
        for (var i = 0; i < text.Length; i++)
        {
            if ((i & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (char.IsControl(text[i]) && text[i] is not ('\r' or '\n' or '\t'))
                throw new DocumentConversionException(DocumentConversionError.InvalidText, "Binary control characters are not text.");
        }
        if (string.IsNullOrWhiteSpace(text))
            throw new DocumentConversionException(DocumentConversionError.EmptyContent, "Document contains no readable text.");
        return text;
    }
}
