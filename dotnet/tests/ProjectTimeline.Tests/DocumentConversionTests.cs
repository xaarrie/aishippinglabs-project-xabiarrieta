using System.IO.Compression;
using System.Text;
using DocumentConversion;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks content detection, Markdown fidelity, and bounded parsing for supported document formats.</summary>
public sealed class DocumentConversionTests
{
    /// <summary>Checks that the converter recognizes and preserves text without relying on a filename.</summary>
    [Fact]
    public async Task DocumentConversion_Text_preserves_markdown_and_ignores_file_names()
    {
        const string markdown = "# Notes\r\n\r\nA **bold** point — café.\n";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(markdown));
        IDocumentToMarkdownConverter converter = new TextToMarkdownConverter();

        Assert.Equal(markdown, await converter.ConvertAsync(input));
    }

    /// <summary>Verifies the Markdown representation of real Word structure and inline formatting.</summary>
    [Fact]
    public async Task DocumentConversion_Genuine_docx_preserves_structure_and_formatting()
    {
        var bytes = Docx("""
            <w:p><w:pPr><w:pStyle w:val="Heading2"/></w:pPr><w:r><w:t>Overview</w:t></w:r></w:p>
            <w:p><w:r><w:rPr><w:b/></w:rPr><w:t>Bold</w:t></w:r><w:r><w:t xml:space="preserve"> and </w:t></w:r><w:r><w:rPr><w:i/></w:rPr><w:t>italic</w:t></w:r></w:p>
            <w:p><w:pPr><w:numPr><w:ilvl w:val="0"/><w:numId w:val="1"/></w:numPr></w:pPr><w:r><w:t>First item</w:t></w:r></w:p>
            <w:tbl><w:tr><w:tc><w:p><w:r><w:t>Name</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Value</w:t></w:r></w:p></w:tc></w:tr><w:tr><w:tc><w:p><w:r><w:t>A|B</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>42</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
            """);
        Assert.Equal(DocumentType.Docx, await Detect(bytes));
        var result = await Convert(bytes);
        Assert.Equal(DocumentType.Docx, result.DocumentType);
        Assert.Contains("## Overview", result.Markdown);
        Assert.Contains("**Bold** and *italic*", result.Markdown);
        Assert.Contains("- First item", result.Markdown);
        Assert.Contains("| Name | Value |\n| --- | --- |", result.Markdown);
        Assert.Contains("A\\|B", result.Markdown);
        Assert.Equal(result.Markdown, await new WordToMarkdownConverter().ConvertAsync(new MemoryStream(bytes)));
    }

    /// <summary>Checks page extraction from PDFs with compressed and uncompressed content streams.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DocumentConversion_Genuine_pdf_has_readable_pages(bool compressed)
    {
        var bytes = Pdf("Hello PDF", pages: 2, compressed: compressed);
        Assert.Equal(DocumentType.Pdf, await Detect(bytes));
        var result = await Convert(bytes);
        Assert.Equal(DocumentType.Pdf, result.DocumentType);
        Assert.Contains("Hello PDF", result.Markdown);
        Assert.Contains("\n\n---\n\n", result.Markdown);
        Assert.Equal(result.Markdown, await new PdfToMarkdownConverter().ConvertAsync(new MemoryStream(bytes)));
    }

    /// <summary>Checks accepted UTF-8 and BOM-marked UTF-16 encodings through detection and conversion.</summary>
    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8bom")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    public async Task DocumentConversion_Strict_supported_text_encodings(string encoding)
    {
        const string text = "# Preserved\r\n\tCafé 😀 **bold**\n";
        Encoding codec = encoding switch
        {
            "utf8" => new UTF8Encoding(false, true),
            "utf8bom" => new UTF8Encoding(true, true),
            "utf16le" => new UnicodeEncoding(false, true, true),
            _ => new UnicodeEncoding(true, true, true)
        };
        var bytes = codec.GetPreamble().Concat(codec.GetBytes(text)).ToArray();
        Assert.Equal(DocumentType.Text, await Detect(bytes));
        Assert.Equal(text, (await Convert(bytes)).Markdown);
    }

    /// <summary>Gets malformed encodings, unsupported encodings, and binary control inputs.</summary>
    public static TheoryData<byte[]> InvalidText => new()
    {
        new byte[] { 0xC3, 0x28 }, new byte[] { 0xFF, 0xFE, 0x41 },
        new byte[] { 0xFE, 0xFF, 0xD8, 0x00 }, new byte[] { 0xED, 0xA0, 0x80 },
        new byte[] { 0xFF, 0xFE, 0, 0, 0x41, 0, 0, 0 },
        new byte[] { 0x41, 0, 0x42, 0 }, new byte[] { 65, 1, 66 }, new byte[] { 65, 127, 66 }
    };

    /// <summary>Requires a typed invalid-text result for malformed byte sequences and binary controls.</summary>
    [Theory]
    [MemberData(nameof(InvalidText))]
    public async Task DocumentConversion_Invalid_encodings_and_binary_controls_rejected(byte[] bytes)
    {
        await Reject(bytes, DocumentConversionError.InvalidText);
    }

    /// <summary>Gets inputs with structured-file signatures but no supported readable document.</summary>
    public static TheoryData<byte[]> StructuredImpostors => new()
    {
        Encoding.ASCII.GetBytes("%PDF-1.7\nThis is not a PDF."),
        Encoding.ASCII.GetBytes("%PDF broken but printable"),
        Encoding.ASCII.GetBytes("  %PDF-1.7\nnot a document"),
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 },
        new byte[] { 0x50, 0x4B, 3, 4, 65, 65 },
        Zip(new Dictionary<string, string> { ["notes.txt"] = "not Word" }),
        Zip(new Dictionary<string, string> { ["[Content_Types].xml"] = "<Types/>", ["_rels/.rels"] = "<Relationships/>", ["word/document.xml"] = "<document/>" })
    };

    /// <summary>Prevents broken structured documents from being salvaged as plain text.</summary>
    [Theory]
    [MemberData(nameof(StructuredImpostors))]
    public async Task DocumentConversion_Structured_impostors_never_fall_back_to_text(byte[] bytes)
    {
        await Assert.ThrowsAsync<DocumentConversionException>(() => Detect(bytes));
        await Assert.ThrowsAsync<DocumentConversionException>(() => Convert(bytes));
        await Assert.ThrowsAsync<DocumentConversionException>(() => new TextToMarkdownConverter().ConvertAsync(new MemoryStream(bytes)));
    }

    /// <summary>Pins the actual-byte size cutoff and leaves disposal of the nonseekable input with the caller.</summary>
    [Fact]
    public async Task DocumentConversion_Actual_size_boundary_and_nonseekable_stream_ownership()
    {
        var bytes = Enumerable.Repeat((byte)'x', DocumentConversionLimits.MaxInputBytes).ToArray();
        using var input = new NonSeekableStream(bytes);
        Assert.Equal(bytes.Length, (await new TextToMarkdownConverter().ConvertAsync(input)).Length);
        Assert.False(input.Disposed);
        await Reject(bytes.Append((byte)'x').ToArray(), DocumentConversionError.InputTooLarge);
        await Reject([], DocumentConversionError.EmptyInput);
        await Reject(Encoding.UTF8.GetBytes(" \r\n\t"), DocumentConversionError.EmptyContent);
    }

    /// <summary>Checks cancellation before reading and after a nonseekable read has started.</summary>
    [Fact]
    public async Task DocumentConversion_Cancellation_before_and_during_nonseekable_read()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DocumentTypeDetector().DetectAsync(new MemoryStream([65]), cancelled.Token));
        using var duringRead = new CancellationTokenSource();
        using var stream = new NonSeekableStream(Encoding.UTF8.GetBytes("some text"), duringRead);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new TextToMarkdownConverter().ConvertAsync(stream, duringRead.Token));
        Assert.False(stream.Disposed);
    }

    /// <summary>Checks that format-specific converters do not accept inputs handled by a different converter.</summary>
    [Fact]
    public async Task DocumentConversion_Specific_converter_rejects_other_valid_formats()
    {
        await Assert.ThrowsAsync<DocumentConversionException>(() => new WordToMarkdownConverter().ConvertAsync(new MemoryStream(Encoding.UTF8.GetBytes("text"))));
        await Assert.ThrowsAsync<DocumentConversionException>(() => new PdfToMarkdownConverter().ConvertAsync(new MemoryStream(Docx(Paragraph("text")))));
    }

    /// <summary>Rejects active content and invalid Word package, relationship, ZIP, or XML structures.</summary>
    [Theory]
    [InlineData("macro")]
    [InlineData("active-part")]
    [InlineData("active-relation")]
    [InlineData("external-relation")]
    [InlineData("wrong-namespace")]
    [InlineData("wrong-relationship")]
    [InlineData("wrong-content-type")]
    [InlineData("broken-xml")]
    [InlineData("dtd")]
    [InlineData("depth")]
    [InlineData("duplicate-entry")]
    [InlineData("traversal")]
    [InlineData("encrypted-zip")]
    public async Task DocumentConversion_Unsafe_or_malformed_docx_is_rejected(string attack)
    {
        var parts = DocxParts(Paragraph("safe"));
        switch (attack)
        {
            case "macro": parts["[Content_Types].xml"] = ContentTypes.Replace("wordprocessingml.document.main+xml", "ms-word.document.macroEnabled.main+xml"); break;
            case "active-part": parts["word/embeddings/payload.bin"] = "active"; break;
            case "active-relation": parts["word/_rels/document.xml.rels"] = Relationships.Replace("officeDocument", "oleObject").Replace("word/document.xml", "payload.bin"); break;
            case "external-relation": parts["word/_rels/document.xml.rels"] = Relationships.Replace("Target=", "TargetMode=\"External\" Target="); break;
            case "wrong-namespace": parts["word/document.xml"] = "<document><body>not Word</body></document>"; break;
            case "wrong-relationship": parts["_rels/.rels"] = Relationships.Replace("officeDocument", "image"); break;
            case "wrong-content-type": parts["[Content_Types].xml"] = ContentTypes.Replace("wordprocessingml.document.main+xml", "wordprocessingml.template.main+xml"); break;
            case "broken-xml": parts["word/document.xml"] = "<w:document"; break;
            case "dtd": parts["word/document.xml"] = "<!DOCTYPE document [<!ENTITY x SYSTEM 'https://invalid.example/entity'>]>" + parts["word/document.xml"]; break;
            case "depth": parts["word/document.xml"] = WordOpen + string.Concat(Enumerable.Repeat("<w:sdt>", 70)) + Paragraph("deep") + string.Concat(Enumerable.Repeat("</w:sdt>", 70)) + WordClose; break;
            case "traversal": parts["../payload.xml"] = "<payload/>"; break;
        }
        var bytes = Zip(parts, duplicate: attack == "duplicate-entry");
        if (attack == "encrypted-zip")
        {
            for (var i = 0; i < bytes.Length - 10; i++)
            {
                if (bytes[i] == 'P' && bytes[i + 1] == 'K' && bytes[i + 2] == 3 && bytes[i + 3] == 4) bytes[i + 6] |= 1;
                if (bytes[i] == 'P' && bytes[i + 1] == 'K' && bytes[i + 2] == 1 && bytes[i + 3] == 2) bytes[i + 8] |= 1;
            }
        }
        await Assert.ThrowsAsync<DocumentConversionException>(() => Detect(bytes));
        await Assert.ThrowsAsync<DocumentConversionException>(() => Convert(bytes));
    }

    /// <summary>Exercises per-entry and total decompression limits as well as the archive entry count cap.</summary>
    [Theory]
    [InlineData("entry")]
    [InlineData("total")]
    [InlineData("count")]
    public async Task DocumentConversion_Zip_actual_decompression_is_bounded(string limit)
    {
        var parts = DocxParts(Paragraph("safe"));
        if (limit == "entry") parts["padding.txt"] = new string('x', DocumentConversionLimits.MaxZipEntryBytes + 1);
        if (limit == "total")
            for (var i = 0; i < 9; i++) parts[$"padding{i}.txt"] = new string('x', DocumentConversionLimits.MaxZipEntryBytes);
        if (limit == "count")
            for (var i = 0; i < DocumentConversionLimits.MaxZipEntries; i++) parts[$"padding{i}.txt"] = "x";
        await Reject(Zip(parts), DocumentConversionError.LimitExceeded);
    }

    /// <summary>Rejects structured files with no extracted text instead of returning an empty success.</summary>
    [Fact]
    public async Task DocumentConversion_Empty_structured_extraction_is_an_error()
    {
        await Reject(Docx("<w:p/>"), DocumentConversionError.EmptyContent);
        await Reject(Pdf(""), DocumentConversionError.EmptyContent);
        await Reject(Docx("<w:tbl><w:tr><w:tc/></w:tr></w:tbl>"), DocumentConversionError.EmptyContent);
        await Reject(Docx("<w:p><w:r><w:rPr><w:b/></w:rPr><w:t> </w:t></w:r></w:p>"), DocumentConversionError.EmptyContent);
    }

    /// <summary>Checks PDF page and expansion bounds and rejects encrypted documents.</summary>
    [Fact]
    public async Task DocumentConversion_Pdf_page_and_expansion_limits_and_encryption()
    {
        await Reject(Pdf("many pages", pages: DocumentConversionLimits.MaxPdfPages + 1), DocumentConversionError.LimitExceeded);
        await Assert.ThrowsAsync<DocumentConversionException>(() => Convert(Pdf("secret", encrypted: true)));
        await Reject(Pdf(new string('x', DocumentConversionLimits.MaxZipEntryBytes + 1), compressed: true), DocumentConversionError.LimitExceeded);
    }

    /// <summary>Accepts standard package metadata and preserves numbered Word lists in Markdown.</summary>
    [Fact]
    public async Task DocumentConversion_Ordinary_OPC_properties_and_numbered_lists_are_supported()
    {
        var parts = DocxParts("""
            <w:p><w:pPr><w:numPr><w:ilvl w:val="0"/><w:numId w:val="3"/></w:numPr></w:pPr><w:r><w:rPr><w:b w:val="0"/><w:i w:val="false"/></w:rPr><w:t>Not bold</w:t></w:r><w:r><w:tab/><w:t>next</w:t><w:br/><w:t>line</w:t></w:r></w:p>
            """);
        parts["[Content_Types].xml"] = ContentTypes.Replace("</Types>", "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/></Types>");
        parts["docProps/core.xml"] = "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\"/>";
        parts["_rels/.rels"] = Relationships.Replace("</Relationships>", "<Relationship Id=\"core\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/></Relationships>");
        parts["word/numbering.xml"] = """
            <w:numbering xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:abstractNum w:abstractNumId="2"><w:lvl w:ilvl="0"><w:numFmt w:val="decimal"/></w:lvl></w:abstractNum>
              <w:num w:numId="3"><w:abstractNumId w:val="2"/></w:num>
            </w:numbering>
            """;
        Assert.Equal("1. Not bold\tnext\nline", (await Convert(Zip(parts))).Markdown);
    }

    /// <summary>Checks that forged length and checksum metadata cannot make a corrupted archive acceptable.</summary>
    [Fact]
    public async Task DocumentConversion_Zip_declared_lengths_and_crc_cannot_hide_corruption()
    {
        var bytes = Docx(Paragraph("safe"));
        // Corrupt only the central-directory CRC, leaving otherwise genuine XML and compression.
        var central = FindSignature(bytes, [0x50, 0x4B, 1, 2]);
        bytes[central + 16] ^= 0xFF;
        await Assert.ThrowsAsync<DocumentConversionException>(() => Convert(bytes));
    }

    /// <summary>Requires structured output that exceeds the limit to fail rather than be silently truncated.</summary>
    [Fact]
    public async Task DocumentConversion_Structured_output_is_bounded_without_truncation()
    {
        var table = "<w:tbl><w:tr><w:tc>" + Paragraph("value") + "</w:tc>" + string.Concat(Enumerable.Repeat("<w:tc/>", 2048)) + "</w:tr>" +
            string.Concat(Enumerable.Repeat("<w:tr><w:tc/></w:tr>", 700)) + "</w:tbl>";
        await Reject(Docx(table), DocumentConversionError.LimitExceeded);
        var truncated = Pdf("truncated");
        await Assert.ThrowsAsync<DocumentConversionException>(() => Detect(truncated[..^40]));
    }

    /// <summary>Requires a genuine Word main part rather than just a ZIP signature and plausible part names.</summary>
    [Fact]
    public async Task DocumentConversion_Docx_signature_requires_real_main_structure()
    {
        var parts = DocxParts(Paragraph("safe"));
        parts["word/document.xml"] = WordOpen.Replace("<w:body>", "") + "<w:notBody/>" + "</w:document>";
        await Assert.ThrowsAsync<DocumentConversionException>(() => Detect(Zip(parts)));
        parts = DocxParts(Paragraph("safe"));
        parts["_rels/.rels"] = Relationships.Replace("http://schemas.openxmlformats.org/package/2006/relationships", "urn:fake");
        await Assert.ThrowsAsync<DocumentConversionException>(() => Detect(Zip(parts)));
    }

    /// <summary>Checks that all supported formats can be converted from short reads without seeking.</summary>
    [Theory]
    [InlineData(DocumentType.Text)]
    [InlineData(DocumentType.Docx)]
    [InlineData(DocumentType.Pdf)]
    public async Task DocumentConversion_All_formats_support_fragmented_nonseekable_streams(DocumentType type)
    {
        var bytes = type switch
        {
            DocumentType.Docx => Docx(Paragraph("fragmented")),
            DocumentType.Pdf => Pdf("fragmented", compressed: true),
            _ => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("fragmented")).ToArray()
        };
        using var input = new NonSeekableStream(bytes, maxRead: 3);
        var result = await new DocumentToMarkdownConverter().ConvertAsync(input);
        Assert.Equal(type, result.DocumentType);
        Assert.Contains("fragmented", result.Markdown);
        Assert.False(input.Disposed);
    }

    /// <summary>Checks that the package relationship selects the main part rather than a hard-coded path.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DocumentConversion_Main_part_is_resolved_from_OPC_relationships(bool strict)
    {
        var parts = DocxParts(Paragraph("relocated"));
        var main = parts["word/document.xml"];
        parts.Remove("word/document.xml");
        parts["main.xml"] = strict ? main.Replace("http://schemas.openxmlformats.org/wordprocessingml/2006/main", "http://purl.oclc.org/ooxml/wordprocessingml/main") : main;
        parts["[Content_Types].xml"] = ContentTypes.Replace("/word/document.xml", "/main.xml");
        parts["_rels/.rels"] = Relationships.Replace("word/document.xml", "main.xml");
        parts["_rels/main.xml.rels"] = Relationships.Replace("officeDocument\"", "image\"").Replace("word/document.xml", "part.xml");
        parts["part.xml"] = "<part/>";
        Assert.Equal(DocumentType.Docx, await Detect(Zip(parts)));
        Assert.Equal("relocated", (await Convert(Zip(parts))).Markdown);
    }

    /// <summary>Checks that lying ZIP size metadata cannot hide an oversized payload.</summary>
    [Fact]
    public async Task DocumentConversion_Actual_zip_bytes_override_underreported_metadata()
    {
        var parts = DocxParts(Paragraph("safe"));
        parts["padding.txt"] = new string('x', DocumentConversionLimits.MaxZipEntryBytes + 1);
        var bytes = Zip(parts);
        var paddingName = Encoding.ASCII.GetBytes("padding.txt");
        for (var i = 0; i < bytes.Length - 57; i++)
        {
            if (bytes.AsSpan(i, 4).SequenceEqual(new byte[] { 0x50, 0x4B, 1, 2 }) && bytes.AsSpan(i + 46, paddingName.Length).SequenceEqual(paddingName))
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i + 24, 4), 1);
            if (bytes.AsSpan(i, 4).SequenceEqual(new byte[] { 0x50, 0x4B, 3, 4 }) && bytes.AsSpan(i + 30, paddingName.Length).SequenceEqual(paddingName))
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i + 22, 4), 1);
        }
        // A reader may stop at the forged length or reject its checksum before reaching the
        // expansion cap. Either structural rejection or an actual-byte limit must prevent success.
        var error = await Assert.ThrowsAsync<DocumentConversionException>(() => Convert(bytes));
        Assert.True(error.Error is DocumentConversionError.InvalidDocument or DocumentConversionError.LimitExceeded);
    }

    /// <summary>Checks that active Word fields are rejected even outside the main document part.</summary>
    [Fact]
    public async Task DocumentConversion_Active_fields_in_secondary_word_parts_are_rejected()
    {
        var parts = DocxParts(Paragraph("safe"));
        parts["word/header1.xml"] = """
            <w:hdr xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:p><w:r><w:instrText>DDEAUTO payload</w:instrText></w:r></w:p></w:hdr>
            """;
        await Assert.ThrowsAsync<DocumentConversionException>(() => Detect(Zip(parts)));
    }

    /// <summary>Finds a fixture signature and fails the test if it is missing before mutation.</summary>
    private static int FindSignature(byte[] bytes, byte[] signature)
    {
        var offset = bytes.AsSpan().IndexOf(signature);
        Assert.True(offset >= 0);
        return offset;
    }

    /// <summary>Checks the exact typed error produced when conversion rejects a fixture.</summary>
    private static async Task Reject(byte[] bytes, DocumentConversionError expected)
    {
        var exception = await Assert.ThrowsAsync<DocumentConversionException>(() => Convert(bytes));
        Assert.Equal(expected, exception.Error);
    }

    /// <summary>Runs content detection over a fresh in-memory stream.</summary>
    private static Task<DocumentType> Detect(byte[] bytes) => new DocumentTypeDetector().DetectAsync(new MemoryStream(bytes));

    /// <summary>Runs the public conversion entry point over a fresh in-memory stream.</summary>
    private static Task<DocumentConversionResult> Convert(byte[] bytes) => new DocumentToMarkdownConverter().ConvertAsync(new MemoryStream(bytes));

    /// <summary>Places fixture text inside a single Word paragraph and run.</summary>
    private static string Paragraph(string text) => $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";

    /// <summary>Opens the main Word part with the standard WordprocessingML namespace.</summary>
    private const string WordOpen = "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>";

    /// <summary>Closes the Word body and document elements.</summary>
    private const string WordClose = "</w:body></w:document>";

    /// <summary>Defines the package content types and the standard Word main-part override.</summary>
    private const string ContentTypes = """
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
          <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
          <Default Extension="xml" ContentType="application/xml"/>
          <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
        </Types>
        """;

    /// <summary>Declares the package's relationship to its main Word document.</summary>
    private const string Relationships = """
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
          <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
        </Relationships>
        """;

    /// <summary>Builds the minimal package parts around the supplied Word body markup.</summary>
    private static Dictionary<string, string> DocxParts(string body) => new()
    {
        ["[Content_Types].xml"] = ContentTypes,
        ["_rels/.rels"] = Relationships,
        ["word/document.xml"] = WordOpen + body + WordClose
    };

    /// <summary>Packages the specified Word body as a minimal DOCX fixture.</summary>
    private static byte[] Docx(string body) => Zip(DocxParts(body));

    /// <summary>Writes the specified parts as ZIP entries and can intentionally repeat the main document entry.</summary>
    private static byte[] Zip(Dictionary<string, string> parts, bool duplicate = false)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var part in parts)
            {
                using var writer = new StreamWriter(zip.CreateEntry(part.Key).Open(), new UTF8Encoding(false));
                writer.Write(part.Value);
            }
            if (duplicate)
            {
                using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
                writer.Write(WordOpen + Paragraph("duplicate") + WordClose);
            }
        }
        return buffer.ToArray();
    }

    /// <summary>Writes a complete minimal PDF with configurable page count, compression, and encryption metadata.</summary>
    private static byte[] Pdf(string text, int pages = 1, bool compressed = false, bool encrypted = false)
    {
        var objects = new List<byte[]>();
        byte[] Ascii(string value) => Encoding.ASCII.GetBytes(value);
        var pageIds = Enumerable.Range(0, pages).Select(i => 5 + i).ToArray();
        objects.Add(Ascii("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add(Ascii($"<< /Type /Pages /Kids [{string.Join(' ', pageIds.Select(i => $"{i} 0 R"))}] /Count {pages} >>"));
        objects.Add(Ascii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        var content = Ascii($"BT /F1 12 Tf 50 750 Td ({text}) Tj ET");
        if (compressed)
        {
            using var encoded = new MemoryStream();
            using (var zlib = new ZLibStream(encoded, CompressionLevel.SmallestSize, true)) zlib.Write(content);
            content = encoded.ToArray();
        }
        objects.Add(Ascii($"<< /Length {content.Length}{(compressed ? " /Filter /FlateDecode" : "")} >>\nstream\n")
            .Concat(content).Concat(Ascii("\nendstream")).ToArray());
        foreach (var id in pageIds)
            objects.Add(Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents 4 0 R >>"));
        var encryptionId = objects.Count + 1;
        if (encrypted)
            objects.Add(Ascii("<< /Filter /Standard /V 1 /R 2 /Length 40 /O <0000000000000000000000000000000000000000000000000000000000000000> /U <0000000000000000000000000000000000000000000000000000000000000000> /P -4 >>"));
        using var output = new MemoryStream();
        output.Write(Ascii("%PDF-1.4\n"));
        var offsets = new List<long> { 0 };
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            output.Write(Ascii($"{i + 1} 0 obj\n"));
            output.Write(objects[i]);
            output.Write(Ascii("\nendobj\n"));
        }
        // Cross-reference entries point to the actual byte offsets of the objects just written.
        var xref = output.Position;
        output.Write(Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets.Skip(1)) output.Write(Ascii($"{offset:D10} 00000 n \n"));
        output.Write(Ascii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R{(encrypted ? $" /Encrypt {encryptionId} 0 R /ID [<00000000000000000000000000000000><00000000000000000000000000000000>]" : "")} >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();
    }

    /// <summary>Emulates a read-only nonseekable input and makes ownership and read cancellation observable.</summary>
    /// <param name="bytes">Document bytes exposed by the stream.</param>
    /// <param name="cancelAfterRead">Optional source cancelled after an asynchronous read.</param>
    /// <param name="maxRead">Maximum bytes to return from an asynchronous read.</param>
    private sealed class NonSeekableStream(byte[] bytes, CancellationTokenSource? cancelAfterRead = null, int maxRead = int.MaxValue) : Stream
    {
        private readonly MemoryStream inner = new(bytes);

        /// <summary>Gets whether a caller has disposed the wrapper.</summary>
        public bool Disposed { get; private set; }

        /// <summary>Indicates that the fixture supports reading.</summary>
        public override bool CanRead => true;

        /// <summary>Indicates that seeking is not supported.</summary>
        public override bool CanSeek => false;

        /// <summary>Indicates that writes are not supported.</summary>
        public override bool CanWrite => false;

        /// <summary>Rejects length queries to force actual-byte counting.</summary>
        public override long Length => throw new NotSupportedException();

        /// <summary>Rejects position queries and assignments.</summary>
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>Reads at most the configured chunk size, optionally cancelling after that read.</summary>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await inner.ReadAsync(buffer[..Math.Min(buffer.Length, maxRead)], cancellationToken);
            cancelAfterRead?.Cancel();
            return count;
        }

        /// <summary>Reads synchronously from the underlying in-memory fixture.</summary>
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        /// <summary>Records disposal and releases the backing stream during managed disposal.</summary>
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }

        /// <summary>Rejects flushing because the fixture has no write buffer.</summary>
        public override void Flush() => throw new NotSupportedException();

        /// <summary>Rejects changing the read position.</summary>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <summary>Rejects resizing the read-only input.</summary>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>Rejects synchronous writes to the fixture.</summary>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
