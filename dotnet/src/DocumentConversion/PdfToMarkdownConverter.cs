using System.IO.Compression;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace DocumentConversion;

public sealed class PdfToMarkdownConverter : IDocumentToMarkdownConverter
{
    public DocumentType DocumentType => DocumentType.Pdf;

    public async Task<string> ConvertAsync(Stream input, CancellationToken cancellationToken = default) =>
        (await DocumentEngine.ProcessAsync(input, DocumentType, true, cancellationToken)).Markdown;
}

internal static class PdfDocumentContent
{
    internal static string Process(byte[] bytes, bool extract, CancellationToken cancellationToken)
    {
        if (!bytes.AsSpan().StartsWith("%PDF-"u8)) throw Invalid("PDF header is malformed or misplaced.");
        try
        {
            var budget = new DecodeBudget(cancellationToken);
            using var document = PdfDocument.Open(bytes, new ParsingOptions
            {
                UseLenientParsing = false, SkipMissingFonts = false, MaxStackDepth = 64,
                FilterProvider = new BoundedFilterProvider(budget)
            });
            if (document.IsEncrypted) throw Invalid("Encrypted PDF is unsupported.");
            if (document.NumberOfPages > DocumentConversionLimits.MaxPdfPages)
                throw Limit("PDF page limit exceeded.");
            if (document.NumberOfPages < 1) throw Invalid("PDF contains no pages.");
            var output = new BoundedMarkdown();
            for (var number = 1; number <= document.NumberOfPages; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = document.GetPage(number);
                if (page.Operations.Count > DocumentConversionLimits.MaxPdfOperationsPerPage ||
                    page.Letters.Count > DocumentConversionLimits.MaxPdfLettersPerPage)
                    throw Limit("PDF page complexity limit exceeded.");
                if (!extract) continue;
                var text = ContentOrderTextExtractor.GetText(page).Trim();
                if (text.Length == 0) continue;
                if (output.Length > 0) output.Append("\n\n---\n\n");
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

    private sealed class DecodeBudget(CancellationToken cancellationToken)
    {
        private int total;
        internal CancellationToken CancellationToken => cancellationToken;
        internal void Add(int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += count;
            if (total > DocumentConversionLimits.MaxPdfDecodedBytes) throw Limit("PDF decompression budget exceeded.");
        }
    }

    private sealed class BoundedFilterProvider(DecodeBudget budget) : BaseFilterProvider(
        new[] { "FlateDecode", "Fl", "ASCII85Decode", "A85", "ASCIIHexDecode", "AHx" }.ToDictionary(name => name,
            name => (IFilter)new BoundedFilter(name,
                DefaultFilterProvider.Instance.GetNamedFilters([NameToken.Create(name)]).Single(), budget)));

    private sealed class BoundedFilter(string name, IFilter inner, DecodeBudget budget) : IFilter
    {
        public bool IsSupported => true;

        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            budget.CancellationToken.ThrowIfCancellationRequested();
            Memory<byte> decoded;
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
                decoded = inner.Decode(input, streamDictionary, filterProvider, filterIndex);
                budget.Add(decoded.Length);
            }
            else throw Invalid("PDF uses an unsupported stream codec.");
            if (decoded.Length > DocumentConversionLimits.MaxPdfDecodedStreamBytes)
                throw Limit("PDF decoded stream limit exceeded.");
            return decoded;
        }
    }

    private static DocumentConversionException Invalid(string message) => new(DocumentConversionError.InvalidDocument, message);
    private static DocumentConversionException Limit(string message) => new(DocumentConversionError.LimitExceeded, message);
}
