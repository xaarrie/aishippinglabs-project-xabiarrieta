using System.Security.Claims;
using DocumentConversion;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Handles draft document conversion and storage of an original against an existing entry.</summary>
public static class EntryDocumentEndpoints
{
    /// <summary>Caps the multipart envelope, allowing 64 KiB beyond the maximum document payload.</summary>
    public const int MaxRequestBytes = DocumentConversionLimits.MaxInputBytes + 64 * 1024;

    /// <summary>Registers the authenticated draft-import and original-storage routes.</summary>
    public static void MapEntryDocuments(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/timelines/{timelineId:guid}/document-imports", ConvertAsync).RequireAuthorization();
        app.MapPut("/api/entries/{entryId:guid}/documents/{documentId:guid}", StoreAsync).RequireAuthorization();
    }

    /// <summary>Converts an upload into a draft response without persisting an entry or original.</summary>
    private static async Task<IResult> ConvertAsync(
        Guid timelineId, HttpContext context, ProjectTimelineDbContext db,
        ProjectAuthorization authorization, CancellationToken ct)
    {
        var timeline = await db.Timelines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == timelineId, ct);
        if (timeline is null)
            return Results.NotFound();
        if (!await CanWriteAsync(context, authorization, timeline.ProjectId, ct))
            return Results.Forbid();

        try
        {
            // Read and convert only after checking the timeline and the caller's project access.
            var document = await ReadDocumentAsync(context.Request, ct);
            // No service, storage, entry creation or fact-generation calls on the draft path.
            return Results.Ok(new
            {
                document.Markdown,
                DocumentType = document.DocumentType.ToString(),
                document.FileName,
                document.ContentType,
                document.Length
            });
        }
        catch (Exception ex) when (IsUploadError(ex))
        {
            return UploadError(ex);
        }
    }

    /// <summary>Stores the validated original and returns its artifact summary.</summary>
    private static async Task<IResult> StoreAsync(
        Guid entryId, Guid documentId, HttpContext context, ProjectTimelineDbContext db,
        ProjectAuthorization authorization, EntryDocumentService service, CancellationToken ct)
    {
        var entry = await db.TimelineEntries
            .Include(x => x.Timeline)
            .ThenInclude(x => x.Project)
            .SingleOrDefaultAsync(x => x.Id == entryId, ct);
        if (entry is null)
            return Results.NotFound();
        if (!await CanWriteAsync(context, authorization, entry.Timeline.ProjectId, ct))
            return Results.Forbid();
        if (documentId == Guid.Empty)
            return Error(400, "A non-empty document identifier is required.");

        ValidatedEntryDocument document;
        try
        {
            document = await ReadDocumentAsync(context.Request, ct);
        }
        catch (Exception ex) when (IsUploadError(ex))
        {
            return UploadError(ex);
        }

        try
        {
            // Keep persistence failures separate from upload validation failures.
            var artifact = await service.StoreAsync(entry, documentId, document, ct);
            return Results.Ok(ApiMappers.ToSummary(artifact));
        }
        catch (EntryDocumentConflictException)
        {
            return Error(409, "The document identifier conflicts with an existing original.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException)
        {
            return Error(500, "The original could not be saved. Retry with the same document identifier.");
        }
    }

    /// <summary>Checks project write access using the authenticated request's user ID and admin role.</summary>
    private static Task<bool> CanWriteAsync(
        HttpContext context, ProjectAuthorization authorization, Guid projectId, CancellationToken ct) =>
        authorization.CanWriteAsync(
            projectId, Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!), context.User.IsInRole("Admin"), ct);

    /// <summary>Reads one multipart file and validates it for entry document operations.</summary>
    private static async Task<ValidatedEntryDocument> ReadDocumentAsync(HttpRequest request, CancellationToken ct)
    {
        // Called only AFTER target lookup and project write authorization. No IFormFile model
        // binding/ReadFormAsync: neither framework temp-file spooling nor unbounded form parsing.
        if (request.ContentLength > MaxRequestBytes)
            throw new UploadTooLargeException();
        var bodySize = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodySize is { IsReadOnly: false })
            bodySize.MaxRequestBodySize = MaxRequestBytes;
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) || type.MediaType != "multipart/form-data")
            throw new InvalidDataException();
        var boundary = HeaderUtilities.RemoveQuotes(type.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128)
            throw new InvalidDataException();

        // Buffer the entire actual envelope, including epilogue, in memory under a hard cap.
        // Declared length is only an early rejection hint; chunked/false lengths get this same cap.
        using var body = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await request.Body.ReadAsync(
                chunk.AsMemory(0, Math.Min(chunk.Length, MaxRequestBytes + 1 - (int)body.Length)), ct);
            if (read == 0)
                break;
            body.Write(chunk, 0, read);
            if (body.Length > MaxRequestBytes)
                throw new UploadTooLargeException();
        }

        body.Position = 0;
        var reader = new MultipartReader(boundary, body)
        {
            HeadersCountLimit = 16,
            HeadersLengthLimit = 16 * 1024
        };
        var section = await reader.ReadNextSectionAsync(ct);
        if (section is null
            || !ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
            || disposition.DispositionType != "form-data"
            || HeaderUtilities.RemoveQuotes(disposition.Name) != "file"
            || (!disposition.FileName.HasValue && !disposition.FileNameStar.HasValue))
            throw new InvalidDataException();

        var fileName = HeaderUtilities.RemoveQuotes(
            disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value;
        var document = await ValidatedEntryDocument.CreateAsync(fileName ?? "", section.Body, ct);
        // The first part's headers were capped at 16 KiB. The final drain can contain a MIME
        // epilogue; it is already bounded by the actual envelope cap, not a header-size limit.
        reader.HeadersLengthLimit = MaxRequestBytes;
        if (await reader.ReadNextSectionAsync(ct) is not null)
            throw new InvalidDataException();
        return document;
    }

    /// <summary>Signals that the declared or observed upload envelope exceeded the request limit.</summary>
    private sealed class UploadTooLargeException : Exception;

    /// <summary>Identifies exceptions translated to upload responses during request reading.</summary>
    private static bool IsUploadError(Exception ex) => ex is UploadTooLargeException or DocumentConversionException
        or InvalidDataException or ArgumentException or IOException or BadHttpRequestException;

    /// <summary>Maps upload failures to the endpoint's size, media-type, or invalid-request response.</summary>
    private static IResult UploadError(Exception ex) => ex switch
    {
        UploadTooLargeException => Error(413, "The upload exceeds the allowed request size."),
        BadHttpRequestException bad when bad.StatusCode == 413 => Error(413, "The upload exceeds the allowed request size."),
        DocumentConversionException { Error: DocumentConversionError.InputTooLarge or DocumentConversionError.LimitExceeded } =>
            Error(413, "The document exceeds processing limits."),
        DocumentConversionException { Error: DocumentConversionError.UnsupportedFormat or DocumentConversionError.InvalidText } =>
            Error(415, "The document type or contents are unsupported or do not match its extension."),
        _ => Error(400, "Upload one non-empty, readable document in the file field of a valid multipart form.")
    };

    /// <summary>Creates the document endpoint's JSON error envelope with the specified status code.</summary>
    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
}
