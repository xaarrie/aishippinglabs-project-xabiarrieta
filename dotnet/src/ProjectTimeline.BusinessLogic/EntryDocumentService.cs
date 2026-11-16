using DocumentConversion;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

// Only successful bounded conversion can construct this immutable original. Neither callers
// nor storage can substitute bytes after validation; browser MIME and declared length are absent.
public sealed class ValidatedEntryDocument
{
    private readonly byte[] original;
    public string FileName { get; }
    public DocumentType DocumentType { get; }
    public string Markdown { get; }
    public long Length => original.Length;
    public string ContentType => DocumentType switch
    {
        DocumentType.Pdf => "application/pdf",
        DocumentType.Docx => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        _ => "text/plain"
    };
    internal ReadOnlyMemory<byte> Original => original;

    private ValidatedEntryDocument(string fileName, byte[] original, DocumentConversionResult result)
    {
        FileName = fileName; this.original = original;
        DocumentType = result.DocumentType; Markdown = result.Markdown;
    }

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml",
        ".log", ".rst", ".ini", ".html", ".htm", ".text", ".adoc", ".asciidoc", ".tex"
    };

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
            var count = await content.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length,
                DocumentConversionLimits.MaxInputBytes + 1 - (int)buffer.Length)), ct);
            if (count == 0) break;
            buffer.Write(chunk, 0, count);
            if (buffer.Length > DocumentConversionLimits.MaxInputBytes)
                throw new DocumentConversionException(DocumentConversionError.InputTooLarge, "Document exceeds 4 MiB.");
        }
        var bytes = buffer.ToArray();
        using var input = new MemoryStream(bytes, writable: false);
        var result = await new DocumentToMarkdownConverter().ConvertAsync(input, ct);
        if (result.DocumentType != expected)
            throw new DocumentConversionException(DocumentConversionError.UnsupportedFormat, "Document extension does not match its contents.");
        return new(fileName, bytes, result);
    }
}

public sealed class EntryDocumentConflictException() : Exception("The document identifier is already in use.");

public sealed class EntryDocumentService(ProjectTimelineDbContext db, ArtifactStorage storage)
{
    // The HTTP application authorizes and loads the selected entry before reading the upload.
    public async Task<TimelineArtifact> StoreAsync(TimelineEntry entry, Guid documentId, ValidatedEntryDocument document, CancellationToken ct)
    {
        if (documentId == Guid.Empty) throw new ArgumentException("A document identifier is required.");
        var existing = await db.TimelineArtifacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == documentId, ct);
        if (existing is not null) return await ExistingAsync(existing, entry, document, ct);

        var timeline = entry.Timeline;
        var name = await storage.SaveDocumentAsync(timeline.Project.Code, timeline.Code, entry.EntryNumber, document, ct);
        var artifact = new TimelineArtifact
        {
            Id = documentId, EntryId = entry.Id, FileName = document.FileName,
            RelativePath = name, ContentType = document.ContentType, Length = document.Length
        };
        try
        {
            // Keep the insert uncommitted until the whole save has returned successfully.
            // Disposal rolls back failures/cancellation before file cleanup; InMemory fixtures
            // have no transactions, while the application's relational provider does.
            await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
            db.TimelineArtifacts.Add(artifact);
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return artifact;
        }
        catch (DbUpdateException)
        {
            db.Entry(artifact).State = EntityState.Detached;
            storage.Delete(timeline.Project.Code, timeline.Code, entry.EntryNumber, name);
            // The primary key arbitrates simultaneous PUTs across processes. A losing request
            // deletes only its own unique file, then returns the winner only if the bytes match.
            existing = await db.TimelineArtifacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == documentId, ct);
            if (existing is not null) return await ExistingAsync(existing, entry, document, ct);
            throw;
        }
        catch
        {
            db.Entry(artifact).State = EntityState.Detached;
            storage.Delete(timeline.Project.Code, timeline.Code, entry.EntryNumber, name);
            throw;
        }
    }

    private async Task<TimelineArtifact> ExistingAsync(TimelineArtifact existing, TimelineEntry entry, ValidatedEntryDocument document, CancellationToken ct)
    {
        // Do not resolve another entry's storage path or return any of its metadata.
        if (existing.EntryId != entry.Id || existing.FileName != document.FileName || existing.ContentType != document.ContentType
            || existing.Length != document.Length || !await storage.DocumentMatchesAsync(entry.Timeline.Project.Code,
                entry.Timeline.Code, entry.EntryNumber, existing.RelativePath, document, ct))
            throw new EntryDocumentConflictException();
        return existing;
    }
}
