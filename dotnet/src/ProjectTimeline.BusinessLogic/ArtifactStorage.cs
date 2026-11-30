using Microsoft.Extensions.Configuration;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Writes, locates, and deletes entry artifacts under the configured root directory.</summary>
public sealed class ArtifactStorage(IConfiguration configuration)
{
    /// <summary>The default limit in bytes checked against a legacy upload's declared length.</summary>
    public const long DefaultMaxBytes = 10 * 1024 * 1024;

    private readonly string basePath = Path.GetFullPath(configuration["ArtifactStorage:BasePath"] ?? "./artifacts");

    /// <summary>The configured limit in bytes checked against a legacy upload's declared length.</summary>
    public long MaxBytes => configuration.GetValue("ArtifactStorage:MaxBytes", DefaultMaxBytes);

    /// <summary>Builds an absolute entry artifact path after checking the name, codes, and root prefix.</summary>
    public string GetSafePath(string projectCode, string timelineCode, int entryNumber, string storageName)
    {
        var safeName = Path.GetFileName(storageName);
        if (safeName != storageName || string.IsNullOrWhiteSpace(safeName) || storageName.Contains('\\') || storageName.Contains('/'))
            throw new ArgumentException("Unsafe file name.");

        foreach (var segment in new[] { projectCode, timelineCode })
            if (segment.Any(c => !char.IsLetterOrDigit(c) && c != '-' && c != '_'))
                throw new ArgumentException("Unsafe path segment.");

        // Normalize the combined path before checking that it stays under the configured root.
        var path = Path.GetFullPath(Path.Combine(basePath, projectCode, timelineCode, entryNumber.ToString(), safeName));
        if (!path.StartsWith(basePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Path traversal is not allowed.");

        return path;
    }

    /// <summary>Validates a legacy upload's declared length, extension, MIME type, and, where applicable, file signature.</summary>
    /// <returns>The generated storage name after writing the artifact.</returns>
    public async Task<string> SaveAsync(
        string projectCode,
        string timelineCode,
        int entryNumber,
        string originalName,
        string? contentType,
        long length,
        Stream content,
        CancellationToken ct)
    {
        if (length <= 0)
            throw new ArgumentException("The artifact must not be empty.");
        if (length > MaxBytes)
            throw new ArgumentException($"The artifact exceeds the configured maximum of {MaxBytes} bytes.");

        var name = Path.GetFileName(originalName);
        if (name != originalName || string.IsNullOrWhiteSpace(name) || originalName.Contains('\\') || originalName.Contains('/'))
            throw new ArgumentException("Unsafe file name.");

        var extension = Path.GetExtension(name).ToLowerInvariant();
        var allowed = new[] { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".md", ".markdown" };
        if (!allowed.Contains(extension))
            throw new ArgumentException("The artifact file type is not allowed.");

        // Compare the media type without optional parameters such as charset.
        var normalized = (contentType ?? "").Split(';', 2)[0].Trim().ToLowerInvariant();
        var expected = extension switch
        {
            ".pdf" => new[] { "application/pdf" },
            ".doc" => new[] { "application/msword", "application/octet-stream" },
            ".docx" => new[]
            {
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "application/zip", "application/octet-stream"
            },
            ".xls" => new[] { "application/vnd.ms-excel", "application/octet-stream" },
            ".xlsx" => new[]
            {
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "application/zip", "application/octet-stream"
            },
            _ => new[] { "text/markdown", "text/plain", "application/octet-stream" }
        };
        if (!expected.Contains(normalized))
            throw new ArgumentException("The artifact content type is not valid for its extension.");

        var bytes = new byte[Math.Min(length, 8)];
        var read = await content.ReadAsync(bytes.AsMemory(), ct);
        if (read == 0)
            throw new ArgumentException("The artifact must not be empty.");
        if (extension == ".pdf" && !bytes.AsSpan(0, read).StartsWith("%PDF-"u8))
            throw new ArgumentException("The PDF signature is invalid.");
        if (new[] { ".doc", ".xls" }.Contains(extension) && !bytes.AsSpan(0, read).StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }))
            throw new ArgumentException("The Office binary signature is invalid.");
        if (new[] { ".docx", ".xlsx" }.Contains(extension) && !bytes.AsSpan(0, read).StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 }))
            throw new ArgumentException("The Office container signature is invalid.");

        var storageName = $"{Guid.NewGuid():N}{extension}";
        var path = GetSafePath(projectCode, timelineCode, entryNumber, storageName);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var output = File.Create(path);

            // Write back the signature bytes already consumed, then copy the rest of the stream.
            await output.WriteAsync(bytes.AsMemory(0, read), ct);
            await content.CopyToAsync(output, ct);
            return storageName;
        }
        catch
        {
            if (File.Exists(path)) File.Delete(path);
            throw;
        }
    }

    /// <summary>
    /// Writes the immutable, size-bounded original of a successfully converted document.
    /// This path does not use the legacy extension-driven 10 MiB default upload policy.
    /// </summary>
    /// <returns>The generated storage name.</returns>
    public async Task<string> SaveDocumentAsync(
        string projectCode, string timelineCode, int entryNumber, ValidatedEntryDocument document, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var storageName = $"{Guid.NewGuid():N}{Path.GetExtension(document.FileName).ToLowerInvariant()}";
        var path = GetSafePath(projectCode, timelineCode, entryNumber, storageName);
        var created = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true))
            {
                created = true;
                await output.WriteAsync(document.Original, ct);
                await output.FlushAsync(ct);
                ct.ThrowIfCancellationRequested();
            }
            return storageName;
        }
        catch
        {
            // If creation failed, the path may belong to an existing file rather than this write.
            if (created)
                File.Delete(path);
            throw;
        }
    }

    /// <summary>Checks that a stored artifact contains exactly the validated original bytes.</summary>
    internal async Task<bool> DocumentMatchesAsync(
        string projectCode, string timelineCode, int entryNumber, string storageName, ValidatedEntryDocument document, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = GetSafePath(projectCode, timelineCode, entryNumber, storageName);
        if (!File.Exists(path))
            return false;

        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, useAsync: true);
        if (input.Length != document.Length)
            return false;

        var buffer = new byte[16 * 1024];
        var offset = 0;
        while (offset < document.Length)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, document.Length - offset)), ct);
            if (read == 0 || !buffer.AsSpan(0, read).SequenceEqual(document.Original.Span.Slice(offset, read)))
                return false;
            offset += read;
        }

        // Confirm the matched content ends at the actual end of the stream.
        return await input.ReadAsync(buffer.AsMemory(0, 1), ct) == 0;
    }

    /// <summary>Deletes the named entry artifact if it exists.</summary>
    public void Delete(string projectCode, string timelineCode, int entryNumber, string storageName)
    {
        var path = GetSafePath(projectCode, timelineCode, entryNumber, storageName);
        if (File.Exists(path))
            File.Delete(path);
    }
}
