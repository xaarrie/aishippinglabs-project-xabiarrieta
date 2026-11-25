using System.IO.Compression;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace DocumentConversion;

/// <summary>Converts PDF streams to Markdown using the shared document engine.</summary>
public sealed class PdfToMarkdownConverter : IDocumentToMarkdownConverter
{
    /// <summary>Gets the PDF format required by this converter.</summary>
    public DocumentType DocumentType => DocumentType.Pdf;

    /// <summary>Validates a PDF and returns its readable page text as Markdown.</summary>
    public async Task<string> ConvertAsync(Stream input, CancellationToken cancellationToken = default) =>
        // The engine identifies the format from the bytes; the PDF parser validates the header and pages.
        (await DocumentEngine.ProcessAsync(input, DocumentType, true, cancellationToken)).Markdown;
}

/// <summary>Validates PDF structure and extracts text within bounded resource limits.</summary>
internal static class PdfDocumentContent
{
    /// <summary>Validates a PDF and optionally extracts its non-empty pages as Markdown.</summary>
    internal static string Process(byte[] bytes, bool extract, CancellationToken cancellationToken)
    {
        if (!bytes.AsSpan().StartsWith("%PDF-"u8))
            throw Invalid("PDF header is malformed or misplaced.");
        try
        {
            // Share one decompression budget across all streams in this document.
            var budget = new DecodeBudget(cancellationToken);
            using var document = PdfDocument.Open(bytes, new ParsingOptions
            {
                UseLenientParsing = false,
                SkipMissingFonts = false,
                MaxStackDepth = 64,
                FilterProvider = new BoundedFilterProvider(budget)
            });
            if (document.IsEncrypted)
                throw Invalid("Encrypted PDF is unsupported.");
            if (document.NumberOfPages > DocumentConversionLimits.MaxPdfPages)
                throw Limit("PDF page limit exceeded.");
            if (document.NumberOfPages < 1)
                throw Invalid("PDF contains no pages.");

            var output = new BoundedMarkdown();
            for (var number = 1; number <= document.NumberOfPages; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Load one page at a time and reject pages that exceed the complexity limits.
                var page = document.GetPage(number);
                if (page.Operations.Count > DocumentConversionLimits.MaxPdfOperationsPerPage ||
                    page.Letters.Count > DocumentConversionLimits.MaxPdfLettersPerPage)
                    throw Limit("PDF page complexity limit exceeded.");
                if (!extract)
                    continue;

                // Extract text in content order before adding this page to the Markdown output.
                var text = ContentOrderTextExtractor.GetText(page).Trim();
                if (text.Length == 0)
                    continue;

                // Separate non-empty pages without adding a leading separator.
                if (output.Length > 0)
                    output.Append("\n\n---\n\n");
                output.Append(text);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return output.ToString();
        }
        catch (Exception ex) when (ex is not (DocumentConversionException or OperationCanceledException or OutOfMemoryException))
        {
            throw new DocumentConversionException(DocumentConversionError.InvalidDocument, "PDF is malformed, encrypted or unsupported.", ex);
        }
    }

    /// <summary>Tracks total decoded bytes across all PDF streams.</summary>
    private sealed class DecodeBudget(CancellationToken cancellationToken)
    {
        private int total;

        /// <summary>Gets the cancellation token shared by all stream filters in the document.</summary>
        internal CancellationToken CancellationToken => cancellationToken;

        /// <summary>Charges decoded bytes to the document budget, rejecting totals above the limit.</summary>
        internal void Add(int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += count;
            if (total > DocumentConversionLimits.MaxPdfDecodedBytes)
                throw Limit("PDF decompression budget exceeded.");
        }
    }

    /// <summary>Supplies only the supported filters, wrapped with the shared decode budget.</summary>
    private sealed class BoundedFilterProvider(DecodeBudget budget) : BaseFilterProvider(
        new[] { "FlateDecode", "Fl", "ASCII85Decode", "A85", "ASCIIHexDecode", "AHx" }.ToDictionary(name => name,
            name => (IFilter)new BoundedFilter(name,
                DefaultFilterProvider.Instance.GetNamedFilters([NameToken.Create(name)]).Single(), budget)));

    /// <summary>Limits individual decoded streams and contributes to the document-wide budget.</summary>
    private sealed class BoundedFilter(string name, IFilter inner, DecodeBudget budget) : IFilter
    {
        /// <summary>Indicates that this registered filter is supported.</summary>
        public bool IsSupported => true;

        /// <summary>Decodes a PDF stream and enforces the per-filter and document-wide byte limits.</summary>
        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            budget.CancellationToken.ThrowIfCancellationRequested();
            Memory<byte> decoded;
            // Decode Flate streams incrementally so limits apply during decompression.
            if (name is "FlateDecode" or "Fl")
            {
                // Predictors can allocate according to attacker-controlled dimensions. This bounded
                // text-only subset deliberately refuses them rather than using an unbounded codec.
                if (streamDictionary.TryGet(NameToken.Create("DecodeParms"), out var parameters) && parameters is not NullToken)
                    throw Invalid("PDF filter decode parameters are unsupported.");
                using var source = new MemoryStream(input.ToArray(), writable: false);
                using var zlib = new ZLibStream(source, CompressionMode.Decompress);
                using var output = new MemoryStream();
                var chunk = new byte[16_384];
                int count;
                while ((count = zlib.Read(chunk)) > 0)
                {
                    budget.Add(count);
                    if (output.Length + count > DocumentConversionLimits.MaxPdfDecodedStreamBytes)
                        throw Limit("PDF decoded stream limit exceeded.");
                    output.Write(chunk, 0, count);
                }
                decoded = output.ToArray();
            }
            else if (name is "ASCII85Decode" or "A85" or "ASCIIHexDecode" or "AHx")
            {
                // The ASCII filters delegate decoding, then account for their decoded output.
                decoded = inner.Decode(input, streamDictionary, filterProvider, filterIndex);
                budget.Add(decoded.Length);
            }
            else
                throw Invalid("PDF uses an unsupported stream codec.");
            if (decoded.Length > DocumentConversionLimits.MaxPdfDecodedStreamBytes)
                throw Limit("PDF decoded stream limit exceeded.");
            return decoded;
        }
    }

    /// <summary>Creates an error for a malformed PDF or an unsupported PDF feature.</summary>
    private static DocumentConversionException Invalid(string message) => new(DocumentConversionError.InvalidDocument, message);

    /// <summary>Creates an error for an exceeded PDF resource limit.</summary>
    private static DocumentConversionException Limit(string message) => new(DocumentConversionError.LimitExceeded, message);
}
