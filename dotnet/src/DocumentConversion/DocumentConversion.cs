using System.Text;

namespace DocumentConversion;

public enum DocumentType
{
    Text,
    Docx,
    Pdf
}

public enum DocumentConversionError
{
    EmptyInput,
    InputTooLarge,
    UnsupportedFormat,
    InvalidDocument,
    InvalidText,
    LimitExceeded,
    EmptyContent
}

public sealed class DocumentConversionException(DocumentConversionError error, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public DocumentConversionError Error { get; } = error;
}

public static class DocumentConversionLimits
{
    public const int MaxInputBytes = 4_194_304;
    public const int MaxOutputCharacters = 4_194_304;
    public const int MaxZipEntries = 256;
    public const int MaxZipEntryBytes = 2_097_152;
    public const int MaxZipExpandedBytes = 16_777_216;
    public const int MaxXmlDepth = 64;
    public const int MaxPdfPages = 128;
    public const int MaxPdfDecodedStreamBytes = 2_097_152;
    public const int MaxPdfDecodedBytes = 16_777_216;
    public const int MaxPdfOperationsPerPage = 100_000;
    public const int MaxPdfLettersPerPage = 100_000;
}

public interface IDocumentToMarkdownConverter
{
    DocumentType DocumentType { get; }
    Task<string> ConvertAsync(Stream input, CancellationToken cancellationToken = default);
}

public sealed class TextToMarkdownConverter : IDocumentToMarkdownConverter
{
    public DocumentType DocumentType => DocumentType.Text;

    public async Task<string> ConvertAsync(Stream input, CancellationToken cancellationToken = default) =>
        (await DocumentEngine.ProcessAsync(input, DocumentType, true, cancellationToken)).Markdown;
}

public sealed record DocumentConversionResult(DocumentType DocumentType, string Markdown);

public sealed class DocumentTypeDetector
{
    public async Task<DocumentType> DetectAsync(Stream input, CancellationToken cancellationToken = default) =>
        (await DocumentEngine.ProcessAsync(input, null, false, cancellationToken)).DocumentType;
}

public sealed class DocumentToMarkdownConverter
{
    public Task<DocumentConversionResult> ConvertAsync(Stream input, CancellationToken cancellationToken = default) =>
        DocumentEngine.ProcessAsync(input, null, true, cancellationToken);
}

internal static class DocumentEngine
{
    internal static async Task<DocumentConversionResult> ProcessAsync(Stream input, DocumentType? expected, bool extract,
        CancellationToken cancellationToken)
    {
        var bytes = await DocumentInput.ReadAsync(input, cancellationToken);
        var type = Classify(bytes);
        if (expected.HasValue && expected != type)
            throw new DocumentConversionException(DocumentConversionError.UnsupportedFormat, "Content does not match this converter.");
        try
        {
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

    private static DocumentType Classify(byte[] bytes)
    {
        var span = bytes.AsSpan();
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

internal static class DocumentInput
{
    internal static async Task<byte[]> ReadAsync(Stream input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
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

internal static class TextDocument
{
    internal static string Decode(byte[] bytes, CancellationToken cancellationToken)
    {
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
