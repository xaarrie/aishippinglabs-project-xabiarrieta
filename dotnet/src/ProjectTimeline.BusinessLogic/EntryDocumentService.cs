using DocumentConversion;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>
/// Holds the immutable original and Markdown output of a successful, size-bounded conversion.
/// Neither callers nor storage can substitute bytes after validation; browser MIME and declared length are not used.
/// </summary>
public sealed class ValidatedEntryDocument
{
    private readonly byte[] original;

    /// <summary>The validated file name supplied with the document.</summary>
    public string FileName { get; }

    /// <summary>The format identified by the converter and checked against the file extension.</summary>
    public DocumentType DocumentType { get; }

    /// <summary>The converted Markdown text.</summary>
    public string Markdown { get; }

    /// <summary>The number of bytes in the validated original.</summary>
    public long Length => original.Length;

    /// <summary>The media type derived from the verified document format.</summary>
    public string ContentType => DocumentType switch
    {
        DocumentType.Pdf => "application/pdf",
        DocumentType.Docx => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        _ => "text/plain"
    };

    /// <summary>A read-only view of the validated bytes for storage and comparison.</summary>
    internal ReadOnlyMemory<byte> Original => original;

    /// <summary>Captures the owned bytes and the result produced from those same bytes.</summary>
    private ValidatedEntryDocument(string fileName, byte[] original, DocumentConversionResult result)
    {
        FileName = fileName;
        this.original = original;
        DocumentType = result.DocumentType;
        Markdown = result.Markdown;
    }

    /// <summary>The extensions that must convert as plain text rather than PDF or DOCX.</summary>
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml",
        ".log", ".rst", ".ini", ".html", ".htm", ".text", ".adoc", ".asciidoc", ".tex"
    };

    /// <summary>Reads within the conversion limit and verifies that the detected format agrees with the file name.</summary>
    public static async Task<ValidatedEntryDocument> CreateAsync(string fileName, Stream content, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        // Reject both OS path separators, device/ADS syntax and control characters on every OS.
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255 || fileName.EndsWith('.') || fileName.EndsWith(' ')
            || fileName.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)))
            throw new ArgumentException("Unsafe document name.");

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var expected = extension switch
        {
            ".pdf" => DocumentType.Pdf,
            ".docx" => DocumentType.Docx,
            _ when TextExtensions.Contains(extension) => DocumentType.Text,
            _ => throw new DocumentConversionException(DocumentConversionError.UnsupportedFormat, "Unsupported document extension.")
        };
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            // Read at most one byte beyond the limit to distinguish exact-limit input from overflow.
            var count = await content.ReadAsync(
                chunk.AsMemory(0, Math.Min(chunk.Length, DocumentConversionLimits.MaxInputBytes + 1 - (int)buffer.Length)), ct);
            if (count == 0)
                break;
            buffer.Write(chunk, 0, count);
            if (buffer.Length > DocumentConversionLimits.MaxInputBytes)
                throw new DocumentConversionException(DocumentConversionError.InputTooLarge, "Document exceeds 4 MiB.");
        }

        // Convert the exact bytes this object will retain for storage.
        var bytes = buffer.ToArray();
        using var input = new MemoryStream(bytes, writable: false);
        var result = await new DocumentToMarkdownConverter().ConvertAsync(input, ct);
        if (result.DocumentType != expected)
            throw new DocumentConversionException(DocumentConversionError.UnsupportedFormat, "Document extension does not match its contents.");
        return new(fileName, bytes, result);
    }
}

/// <summary>Rejects reuse of a document ID when the existing artifact does not match the request.</summary>
public sealed class EntryDocumentConflictException() : Exception("The document identifier is already in use.");

/// <summary>Stores a validated upload for an entry, allowing retries with the same ID and document.</summary>
public sealed class EntryDocumentService(ProjectTimelineDbContext db, ArtifactStorage storage)
{
    /// <summary>Stores the document or returns an existing artifact if the entry, metadata, and bytes match.</summary>
    /// <remarks>The HTTP application authorizes and loads the selected entry before reading the upload.</remarks>
    public async Task<TimelineArtifact> StoreAsync(
        TimelineEntry entry, Guid documentId, ValidatedEntryDocument document, CancellationToken ct)
    {
        if (documentId == Guid.Empty)
            throw new ArgumentException("A document identifier is required.");

        var existing = await db.TimelineArtifacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == documentId, ct);
        if (existing is not null)
            return await ExistingAsync(existing, entry, document, ct);

        var timeline = entry.Timeline;
        var name = await storage.SaveDocumentAsync(timeline.Project.Code, timeline.Code, entry.EntryNumber, document, ct);
        var artifact = new TimelineArtifact
        {
            Id = documentId,
            EntryId = entry.Id,
            FileName = document.FileName,
            RelativePath = name,
            ContentType = document.ContentType,
            Length = document.Length
        };
        try
        {
            // Keep the insert uncommitted until the whole save has returned successfully.
            // Disposal rolls back failures/cancellation before file cleanup; InMemory fixtures
            // have no transactions, while the application's relational provider does.
            await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
            db.TimelineArtifacts.Add(artifact);
            await db.SaveChangesAsync(ct);
            if (transaction is not null)
                await transaction.CommitAsync(ct);
            return artifact;
        }
        catch (DbUpdateException)
        {
            db.Entry(artifact).State = EntityState.Detached;
            storage.Delete(timeline.Project.Code, timeline.Code, entry.EntryNumber, name);

            // The primary key arbitrates simultaneous PUTs across processes. A losing request
            // deletes only its own unique file, then returns the winner only if the bytes match.
            existing = await db.TimelineArtifacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == documentId, ct);
            if (existing is not null)
                return await ExistingAsync(existing, entry, document, ct);
            throw;
        }
        catch
        {
            db.Entry(artifact).State = EntityState.Detached;
            storage.Delete(timeline.Project.Code, timeline.Code, entry.EntryNumber, name);
            throw;
        }
    }

    /// <summary>Verifies the stored artifact before treating the upload as a successful retry.</summary>
    private async Task<TimelineArtifact> ExistingAsync(
        TimelineArtifact existing, TimelineEntry entry, ValidatedEntryDocument document, CancellationToken ct)
    {
        // Do not resolve another entry's storage path or return any of its metadata.
        if (existing.EntryId != entry.Id
            || existing.FileName != document.FileName
            || existing.ContentType != document.ContentType
            || existing.Length != document.Length
            || !await storage.DocumentMatchesAsync(
                entry.Timeline.Project.Code, entry.Timeline.Code, entry.EntryNumber, existing.RelativePath, document, ct))
            throw new EntryDocumentConflictException();
        return existing;
    }
}
