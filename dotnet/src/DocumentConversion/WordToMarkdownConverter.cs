using System.Buffers.Binary;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace DocumentConversion;

/// <summary>Converts DOCX streams to Markdown using the shared document engine.</summary>
public sealed class WordToMarkdownConverter : IDocumentToMarkdownConverter
{
    /// <summary>Gets the DOCX format required by this converter.</summary>
    public DocumentType DocumentType => DocumentType.Docx;

    /// <summary>Validates a DOCX package and renders its supported Word content as Markdown.</summary>
    public async Task<string> ConvertAsync(Stream input, CancellationToken cancellationToken = default) =>
        // A ZIP signature selects the Word parser; OPC package validation confirms the input is DOCX.
        (await DocumentEngine.ProcessAsync(input, DocumentType, true, cancellationToken)).Markdown;
}

/// <summary>Validates DOCX packages and renders their supported Word content as Markdown.</summary>
internal static class WordDocument
{
    /// <summary>Lookup table for incremental CRC-32 checks on expanded ZIP entries.</summary>
    private static readonly uint[] CrcTable = CreateCrcTable();

    /// <summary>XML namespace for OPC content type declarations.</summary>
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";

    /// <summary>XML namespace for OPC relationship declarations.</summary>
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>XML namespace for Transitional WordprocessingML elements.</summary>
    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <summary>XML namespace for Strict WordprocessingML elements.</summary>
    private const string StrictWordNamespace = "http://purl.oclc.org/ooxml/wordprocessingml/main";

    /// <summary>Required OPC content type for the main part of a DOCX document.</summary>
    private const string MainContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";

    /// <summary>Transitional relationship type that identifies the main office document part.</summary>
    private const string OfficeRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";

    /// <summary>Strict relationship type that identifies the main office document part.</summary>
    private const string StrictOfficeRelationship = "http://purl.oclc.org/ooxml/officeDocument/relationships/officeDocument";

    /// <summary>Validates the ZIP container and DOCX package, then renders the body if requested.</summary>
    internal static string Process(byte[] bytes, bool extract, CancellationToken cancellationToken)
    {
        // A DOCX is an OPC package inside a ZIP: validate the container before parsing its parts.
        ValidateZipHeaders(bytes);
        // Expand the package under per-entry and total size limits before inspecting XML.
        var parts = ReadParts(bytes, cancellationToken);
        if (!parts.ContainsKey("[Content_Types].xml") || !parts.ContainsKey("_rels/.rels"))
            throw Invalid("ZIP is not a DOCX OPC package.");
        var xml = new Dictionary<string, XDocument>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Parse both document XML and relationship files using the bounded XML reader.
            if (part.Key.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || part.Key.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
                xml.Add(part.Key, ParseXml(part.Value, cancellationToken));
        }
        var types = xml["[Content_Types].xml"];
        if (types.Root?.Name != ContentTypes + "Types")
            throw Invalid("Invalid OPC content types namespace.");
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in types.Root.Elements())
        {
            var contentType = (string?)item.Attribute("ContentType") ?? "";
            if (IsActive(contentType))
                throw Invalid("Active or macro-enabled content is unsupported.");
            if (item.Name == ContentTypes + "Override")
            {
                var name = (string?)item.Attribute("PartName") ?? "";
                if (!name.StartsWith('/') || !overrides.TryAdd(name[1..], contentType) || !parts.ContainsKey(name[1..]))
                    throw Invalid("Invalid OPC content type override.");
            }
            else if (item.Name != ContentTypes + "Default" ||
                !defaults.TryAdd((string?)item.Attribute("Extension") ?? "", contentType))
                throw Invalid("Invalid OPC content type declaration.");
        }
        if (!defaults.TryGetValue("rels", out var relType) || relType != "application/vnd.openxmlformats-package.relationships+xml")
            throw Invalid("Missing OPC relationship content type.");
        foreach (var part in parts.Keys.Where(p => p != "[Content_Types].xml"))
            if (!overrides.ContainsKey(part) && !defaults.ContainsKey(Path.GetExtension(part).TrimStart('.')))
                throw Invalid("An OPC part has no declared content type.");

        // Relationships identify the main document and must stay inside the package.
        string? mainPart = null;
        foreach (var part in xml.Where(p => p.Key.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
        {
            if (part.Value.Root?.Name != Relationships + "Relationships")
                throw Invalid("Invalid OPC relationship namespace.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var relationship in part.Value.Root.Elements())
            {
                var id = (string?)relationship.Attribute("Id") ?? "";
                var type = (string?)relationship.Attribute("Type") ?? "";
                var target = (string?)relationship.Attribute("Target") ?? "";
                if (relationship.Name != Relationships + "Relationship" || id.Length == 0 || !ids.Add(id) ||
                    !Uri.TryCreate(type, UriKind.Absolute, out _) || IsActive(type) ||
                    relationship.Attribute("TargetMode") is { Value: not "Internal" })
                    throw Invalid("External, active or malformed OPC relationships are unsupported.");
                // Resolve relative targets safely before checking that the referenced part exists.
                var resolved = ResolveTarget(part.Key, target);
                if (!parts.ContainsKey(resolved))
                    throw Invalid("OPC relationship target is missing.");
                if (part.Key == "_rels/.rels" && type is OfficeRelationship or StrictOfficeRelationship)
                {
                    if (mainPart is not null)
                        throw Invalid("Multiple main Word parts.");
                    mainPart = resolved;
                }
            }
        }
        if (mainPart is null || !overrides.TryGetValue(mainPart, out var mainType) || mainType != MainContentType ||
            !xml.TryGetValue(mainPart, out var document) || document.Root is null)
            throw Invalid("Package has no genuine DOCX main part.");
        var ns = document.Root.Name.Namespace;
        if (ns.NamespaceName is not (WordNamespace or StrictWordNamespace) || document.Root.Name.LocalName != "document" ||
            document.Root.Elements(ns + "body").Count() != 1)
            throw Invalid("Invalid Word document namespace or body.");
        foreach (var element in xml.Values.SelectMany(part => part.Descendants()))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element.Name.NamespaceName is WordNamespace or StrictWordNamespace &&
                element.Name.LocalName is "object" or "control" or "altChunk" or "instrText" or "fldSimple")
                throw Invalid("Embedded objects and executable fields are unsupported.");
        }
        var body = document.Root.Element(ns + "body")!;
        if (extract && !body.Descendants(ns + "t").Any(t => !string.IsNullOrWhiteSpace(t.Value) && !t.Ancestors(ns + "del").Any()))
            throw new DocumentConversionException(DocumentConversionError.EmptyContent, "Word document contains no readable text.");
        // Detection validates the package but avoids rendering when extraction was not requested.
        return extract ? Render(body, ns, xml, cancellationToken) : "";
    }

    /// <summary>Expands ZIP entries under the size limits, verifies their length and CRC, and returns the file parts.</summary>
    private static Dictionary<string, byte[]> ReadParts(byte[] bytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream(bytes, writable: false);
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
        if (zip.Entries.Count > DocumentConversionLimits.MaxZipEntries)
            throw Limit("Too many ZIP entries.");
        var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var total = 0;
        var chunk = new byte[16_384];
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.FullName;
            if (!names.Add(name) || !SafePartName(name.TrimEnd('/')) || IsActive(name))
                throw Invalid("Unsafe, duplicate or active ZIP part.");
            using var source = entry.Open();
            using var expanded = new MemoryStream();
            var crc = uint.MaxValue;
            int count;
            while ((count = source.Read(chunk)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                total += count;
                if (total > DocumentConversionLimits.MaxZipExpandedBytes || expanded.Length + count > DocumentConversionLimits.MaxZipEntryBytes)
                    throw Limit("ZIP decompression limit exceeded.");
                // Update the checksum incrementally while copying the decompressed bytes.
                foreach (var value in chunk.AsSpan(0, count))
                    crc = (crc >> 8) ^ CrcTable[(crc ^ value) & 255];
                expanded.Write(chunk, 0, count);
            }
            if (expanded.Length != entry.Length || ~crc != entry.Crc32)
                throw Invalid("ZIP entry length or CRC is inconsistent.");

            if (!name.EndsWith('/'))
                parts.Add(name, expanded.ToArray());
            else if (expanded.Length != 0)
                throw Invalid("ZIP directory contains data.");
        }
        return parts;
    }

    /// <summary>
    /// Rejects encrypted entries, inconsistent headers, and ZIP64 metadata before relying on ZIP decompression.
    /// </summary>
    private static void ValidateZipHeaders(byte[] bytes)
    {
        var data = bytes.AsSpan();

        // ZIP header fields are stored in little-endian byte order.
        int U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
        uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
        // The end record is at least 22 bytes; its optional comment can add up to 65,535.
        var end = -1;
        for (var i = bytes.Length - 22; i >= Math.Max(0, bytes.Length - 65_557); i--)
        {
            if (U32(i) == 0x06054b50 && i + 22 + U16(i + 20) == bytes.Length)
            {
                end = i;
                break;
            }
        }
        if (end < 0 || U16(end + 4) != 0 || U16(end + 6) != 0 || U16(end + 8) != U16(end + 10))
            throw Invalid("Invalid or multi-disk ZIP directory.");
        var entries = U16(end + 10);
        if (entries > DocumentConversionLimits.MaxZipEntries)
            throw Limit("Too many ZIP entries.");

        var offset = (long)U32(end + 16);
        if (offset + U32(end + 12) != end)
            throw Invalid("Invalid or ZIP64 directory.");
        for (var index = 0; index < entries; index++)
        {
            if (offset < 0 || offset + 46 > end)
                throw Invalid("Truncated ZIP directory.");

            var position = (int)offset;
            if (U32(position) != 0x02014b50)
                throw Invalid("Invalid ZIP directory entry.");
            var flags = U16(position + 8);
            var method = U16(position + 10);
            if ((flags & 0x0041) != 0 || method is not (0 or 8) || U16(position + 34) != 0)
                throw Invalid("Encrypted or unsupported ZIP entry.");
            var nameLength = U16(position + 28);
            var next = offset + 46 + nameLength + U16(position + 30) + U16(position + 32);
            var local = (long)U32(position + 42);
            if (next > end || local < 0 || local + 30 + nameLength > U32(end + 16))
                throw Invalid("Invalid ZIP entry offsets.");
            var localPosition = (int)local;

            // Cross-check the local header against the central directory before reading content.
            if (local + 30 + nameLength + U16(localPosition + 28) + U32(position + 20) > U32(end + 16) ||
                U32(position + 20) == uint.MaxValue || U32(position + 24) == uint.MaxValue)
                throw Invalid("Invalid or ZIP64 entry extent.");
            if ((flags & 8) == 0 && (U32(localPosition + 14) != U32(position + 16) ||
                U32(localPosition + 18) != U32(position + 20) || U32(localPosition + 22) != U32(position + 24)))
                throw Invalid("Inconsistent ZIP checksums or sizes.");
            if (U32(localPosition) != 0x04034b50 || U16(localPosition + 6) != flags || U16(localPosition + 8) != method ||
                U16(localPosition + 26) != nameLength ||
                !data.Slice(localPosition + 30, nameLength).SequenceEqual(data.Slice(position + 46, nameLength)))
                throw Invalid("Inconsistent ZIP local header.");
            offset = next;
        }
        if (offset != end)
            throw Invalid("Inconsistent ZIP entry count.");
    }

    /// <summary>Checks XML depth and loads the document tree without resolving external resources.</summary>
    private static XDocument ParseXml(byte[] bytes, CancellationToken cancellationToken)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = DocumentConversionLimits.MaxZipEntryBytes
        };
        using var stream = new MemoryStream(bytes, writable: false);

        // First enforce the nesting limit, then rewind and load the validated XML.
        using (var reader = XmlReader.Create(stream, settings))
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.Depth >= DocumentConversionLimits.MaxXmlDepth)
                    throw Limit("XML nesting limit exceeded.");
            }
        stream.Position = 0;
        using var loader = XmlReader.Create(stream, settings);
        return XDocument.Load(loader, LoadOptions.PreserveWhitespace);
    }

    /// <summary>Checks that an OPC part name is relative and contains no traversal segments or disallowed characters.</summary>
    private static bool SafePartName(string name) => name.Length > 0 && !name.StartsWith('/') &&
        name.IndexOfAny(['\\', ':', '%', '?', '#']) < 0 && name.Split('/').All(p => p.Length > 0 && p is not ("." or ".."));

    /// <summary>Resolves an OPC relationship target to a part name relative to the package root.</summary>
    private static string ResolveTarget(string relationshipsPart, string target)
    {
        if (target.Length == 0 || target.IndexOfAny(['\\', ':', '%', '?', '#']) >= 0)
            throw Invalid("Unsafe OPC target.");
        var separator = relationshipsPart.LastIndexOf("/_rels/", StringComparison.Ordinal);
        var baseName = relationshipsPart.StartsWith("_rels/", StringComparison.Ordinal) ? "" :
            separator >= 0 ? relationshipsPart[..separator] : throw Invalid("Invalid relationship part name.");
        var segments = new List<string>();
        foreach (var segment in (target.StartsWith('/') ? target[1..] : baseName.Length == 0 ? target : baseName + "/" + target).Split('/'))
        {
            if (segment == "..")
            {
                if (segments.Count == 0)
                    throw Invalid("OPC target escapes the package.");
                segments.RemoveAt(segments.Count - 1);
            }
            else if (segment != ".")
                segments.Add(segment);
        }
        var resolved = string.Join('/', segments);
        if (!SafePartName(resolved))
            throw Invalid("Invalid OPC target.");
        return resolved;
    }

    /// <summary>Checks for known markers of active content in package part names, content types, and relationships.</summary>
    private static bool IsActive(string value)
    {
        var lower = value.ToLowerInvariant();
        return new[] { "macroenabled", "vbaproject", "activex", "oleobject", "/embeddings/", "/attachedtemplate", "/afchunk", "/control" }
            .Any(lower.Contains) || lower.EndsWith("/package", StringComparison.Ordinal) || lower.EndsWith(".bin", StringComparison.Ordinal) || lower.EndsWith(".exe", StringComparison.Ordinal);
    }

    /// <summary>Renders supported Word body blocks as Markdown in document order.</summary>
    private static string Render(XElement body, XNamespace ns, Dictionary<string, XDocument> xml, CancellationToken cancellationToken)
    {
        var output = new BoundedMarkdown();
        // Build the numbering lookup once, then render each body block in document order.
        var listMarker = ListMarkers(ns, xml, cancellationToken);
        foreach (var block in body.Elements())
            RenderBlock(block, output);
        return output.ToString().Trim();

        // Render paragraphs and tables directly; recurse into other elements to find nested blocks.
        void RenderBlock(XElement block, BoundedMarkdown target)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (block.Name == ns + "p")
            {
                // Convert the paragraph's runs before applying its block-level style.
                var text = Paragraph(block, ns, cancellationToken);
                if (text.Length == 0)
                    return;
                // Word paragraph properties distinguish headings and list items from plain text.
                var properties = block.Element(ns + "pPr");
                var style = (string?)properties?.Element(ns + "pStyle")?.Attribute(ns + "val");
                var number = properties?.Element(ns + "numPr");
                if (style is { Length: 8 } && style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) && style[7] is >= '1' and <= '6')
                    target.Append(new string('#', style[7] - '0') + " ");
                else if (number is not null)
                {
                    // Clamp nesting to Word's supported levels before indenting the list marker.
                    var level = int.TryParse((string?)number.Element(ns + "ilvl")?.Attribute(ns + "val"), out var parsed)
                        ? Math.Clamp(parsed, 0, 8)
                        : 0;
                    target.Append(new string(' ', level * 2) + listMarker(number));
                }
                target.Append(text + "\n\n");
            }
            else if (block.Name == ns + "tbl")
            {
                var rows = block.Elements(ns + "tr").ToArray();
                var columns = rows.Select(r => r.Elements(ns + "tc").Count()).DefaultIfEmpty().Max();
                foreach (var (row, index) in rows.Select((r, i) => (r, i)))
                {
                    // Render cell paragraphs, then escape separators and preserve line breaks as HTML.
                    var cells = row.Elements(ns + "tc")
                        .Select(c => string.Join("<br>", c.Elements(ns + "p")
                                .Select(p => Paragraph(p, ns, cancellationToken)))
                            .Replace("|", "\\|", StringComparison.Ordinal)
                            .Replace("\n", "<br>", StringComparison.Ordinal))
                        .ToArray();

                    // Pad short rows to the maximum width; the first row becomes the Markdown header.
                    target.Append("| " + string.Join(" | ", Enumerable.Range(0, columns)
                        .Select(i => i < cells.Length ? cells[i] : "")) + " |\n");
                    if (index == 0)
                        target.Append("| " + string.Join(" | ", Enumerable.Repeat("---", columns)) + " |\n");
                }
                target.Append("\n");
            }
            else
            {
                // Visit nested containers so supported paragraphs and tables are not missed.
                foreach (var child in block.Elements())
                    RenderBlock(child, target);
            }
        }
    }

    /// <summary>Builds a lookup that maps Word numbering properties to Markdown list markers.</summary>
    private static Func<XElement, string> ListMarkers(XNamespace ns, Dictionary<string, XDocument> xml, CancellationToken cancellationToken)
    {
        // Index once: repeatedly scanning numbering definitions for each paragraph is quadratic.
        var numbers = new Dictionary<string, string>(StringComparer.Ordinal);
        var formats = new Dictionary<(string AbstractId, string Level), string>();
        var numbering = xml.Values.Select(d => d.Root).FirstOrDefault(r => r?.Name == ns + "numbering");
        foreach (var definition in numbering?.Elements() ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (definition.Name == ns + "num")
                numbers.Add((string?)definition.Attribute(ns + "numId") ?? "",
                    (string?)definition.Element(ns + "abstractNumId")?.Attribute(ns + "val") ?? "");
            else if (definition.Name == ns + "abstractNum")
                foreach (var level in definition.Elements(ns + "lvl"))
                    formats.Add(((string?)definition.Attribute(ns + "abstractNumId") ?? "", (string?)level.Attribute(ns + "ilvl") ?? "0"),
                        (string?)level.Element(ns + "numFmt")?.Attribute(ns + "val") == "bullet" ? "- " : "1. ");
        }
        return number =>
        {
            var id = (string?)number.Element(ns + "numId")?.Attribute(ns + "val") ?? "";
            var level = (string?)number.Element(ns + "ilvl")?.Attribute(ns + "val") ?? "0";
            return numbers.TryGetValue(id, out var abstractId) && formats.TryGetValue((abstractId, level), out var marker) ? marker : "- ";
        };
    }

    /// <summary>Renders Word runs with supported inline formatting, excluding deleted revisions.</summary>
    private static string Paragraph(XElement paragraph, XNamespace ns, CancellationToken cancellationToken)
    {
        var output = new BoundedMarkdown();
        foreach (var run in paragraph.Descendants(ns + "r"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Deleted Word revisions are not part of the visible text.
            if (run.Ancestors(ns + "del").Any())
                continue;
            var text = new BoundedMarkdown();
            foreach (var node in run.Elements())
            {
                if (node.Name == ns + "t")
                {
                    // Escape selected inline Markdown characters.
                    var escaped = node.Value.Replace("\\", "\\\\", StringComparison.Ordinal);
                    foreach (var character in new[] { "*", "_", "[", "]", "<", ">", "`" })
                        escaped = escaped.Replace(character, "\\" + character, StringComparison.Ordinal);
                    text.Append(escaped);
                }
                else if (node.Name == ns + "tab")
                    text.Append("\t");
                else if (node.Name == ns + "br" || node.Name == ns + "cr")
                    text.Append("\n");
            }
            // Apply bold and italic markers after collecting the run's escaped text.
            var value = text.ToString();
            var properties = run.Element(ns + "rPr");

            // A present formatting element enables emphasis unless its value explicitly turns it off.
            bool Enabled(string name) => properties?.Element(ns + name) is { } property && (string?)property.Attribute(ns + "val") is not ("0" or "false" or "off");
            if (value.Length > 0)
            {
                var marker = (Enabled("b") ? "**" : "") + (Enabled("i") ? "*" : "");
                output.Append(marker + value + marker);
            }
        }
        return output.ToString();
    }

    /// <summary>Builds the CRC-32 lookup table used to verify expanded ZIP entries.</summary>
    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) == 0 ? 0 : 0xEDB88320u);
            table[index] = value;
        }
        return table;
    }

    /// <summary>Creates an error for a malformed or unsupported ZIP or DOCX package.</summary>
    private static DocumentConversionException Invalid(string message) => new(DocumentConversionError.InvalidDocument, message);

    /// <summary>Creates an error for an exceeded ZIP or DOCX resource limit.</summary>
    private static DocumentConversionException Limit(string message) => new(DocumentConversionError.LimitExceeded, message);
}
