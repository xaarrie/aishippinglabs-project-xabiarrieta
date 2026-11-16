using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class EntryDocumentTests
{
    private const int MaxFile = 4 * 1024 * 1024;
    private const int MaxBody = MaxFile + 64 * 1024;

    [Theory]
    [InlineData("txt", "Text", "text/plain")]
    [InlineData("md", "Text", "text/plain")]
    [InlineData("docx", "Docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("pdf", "Pdf", "application/pdf")]
    public async Task Conversion_is_authorized_content_detected_and_has_no_persistence(string extension, string type, string mime)
    {
        await using var h = await Host.CreateAsync();
        var content = extension switch { "docx" => Docx(), "pdf" => Pdf(), _ => Bytes("# Hello **document**") };
        using var response = await h.Upload(h.Import, "notes." + extension, content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("Hello", json.GetProperty("markdown").GetString());
        Assert.Equal(type, json.GetProperty("documentType").GetString());
        Assert.Equal(mime, json.GetProperty("contentType").GetString());
        Assert.Equal("notes." + extension, json.GetProperty("fileName").GetString());
        Assert.Equal(content.Length, json.GetProperty("length").GetInt64());
        Assert.Empty(await h.Db.TimelineArtifacts.ToListAsync());
        Assert.Single(await h.Db.TimelineEntries.ToListAsync());
        Assert.Empty(await h.Db.TimelineFacts.ToListAsync());
        Assert.Empty(h.Files);
        Assert.Equal("Unchanged draft", (await h.Db.TimelineEntries.SingleAsync()).Content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Authorization_and_missing_targets_precede_body_parsing(bool put)
    {
        await using var h = await Host.CreateAsync();
        string route = put ? h.Attach(Guid.NewGuid()) : h.Import;
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        using var anonymous = await h.Raw(route, Bytes("malformed"), "not/multipart", put);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        h.Client.DefaultRequestHeaders.Add("X-Test-Actor", Guid.NewGuid().ToString());
        using var denied = await h.Raw(route, new byte[MaxBody + 1], "not/multipart", put);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        h.Client.DefaultRequestHeaders.Add("X-Test-Actor", h.Actor.Id.ToString());
        string missing = put ? $"/api/entries/{Guid.NewGuid()}/documents/{Guid.NewGuid()}" : $"/api/timelines/{Guid.NewGuid()}/document-imports";
        using var notFound = await h.Raw(missing, Bytes("malformed"), "not/multipart", put);
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.Empty(h.Files);
    }

    [Theory]
    [InlineData("Reviewer", false)]
    [InlineData("Contributor", true)]
    [InlineData("Creator", true)]
    public async Task Project_write_roles_are_required(string role, bool allowed)
    {
        await using var h = await Host.CreateAsync();
        var actor = new User { Email = "participant@example.test", DisplayName = "Participant" };
        h.Db.AddRange(actor, new ProjectParticipant { ProjectId = h.Project.Id, UserId = actor.Id, ProjectRoleName = role });
        await h.Db.SaveChangesAsync();
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        h.Client.DefaultRequestHeaders.Add("X-Test-Actor", actor.Id.ToString());
        using var result = await h.Upload(h.Import, "notes.txt", Bytes("Hello"));
        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, result.StatusCode);
    }

    [Theory]
    [InlineData("empty.txt", "", 400)]
    [InlineData("space.txt", " \r\n\t", 400)]
    [InlineData("fake.pdf", "Hello", 415)]
    [InlineData("fake.docx", "Hello", 415)]
    [InlineData("broken.pdf", "%PDF-1.7\nnot a PDF", 400)]
    [InlineData("legacy.doc", "Hello", 415)]
    [InlineData("program.exe", "Hello", 415)]
    [InlineData("../escape.txt", "Hello", 400)]
    [InlineData("..\\escape.txt", "Hello", 400)]
    public async Task Invalid_conversion_never_retains_an_original(string name, string content, int status)
    {
        await using var h = await Host.CreateAsync();
        using var response = await h.Upload(h.Attach(Guid.NewGuid()), name, Bytes(content), put: true);
        Assert.Equal(status, (int)response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(error.TryGetProperty("error", out _));
        Assert.DoesNotContain(h.Root, await response.Content.ReadAsStringAsync());
        Assert.Empty(await h.Db.TimelineArtifacts.ToListAsync());
        Assert.Empty(h.Files);
    }

    [Theory]
    [InlineData("pdf-as-text")]
    [InlineData("docx-as-text")]
    [InlineData("binary")]
    [InlineData("zip")]
    public async Task Spoofed_and_corrupt_contents_are_rejected(string attack)
    {
        await using var h = await Host.CreateAsync();
        var bytes = attack switch { "pdf-as-text" => Pdf(), "docx-as-text" => Docx(), "zip" => new byte[] { 80, 75, 3, 4, 65, 65 }, _ => new byte[] { 0, 1, 2, 255 } };
        using var result = await h.Upload(h.Import, "notes.txt", bytes);
        Assert.True(result.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType);
        Assert.Empty(h.Files);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public async Task Actual_file_limit_is_inclusive_even_with_chunked_or_lying_length(bool chunked, bool lying, bool put)
    {
        await using var h = await Host.CreateAsync();
        var bytes = Enumerable.Repeat((byte)'x', MaxFile).ToArray();
        var route = put ? h.Attach(Guid.NewGuid()) : h.Import;
        using var exact = await h.Upload(route, "limit.txt", bytes, put: put, chunked: chunked, lying: lying);
        Assert.Equal(HttpStatusCode.OK, exact.StatusCode);
        Assert.Equal(MaxFile, (await exact.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("length").GetInt64());
        using var over = await h.Upload(put ? h.Attach(Guid.NewGuid()) : h.Import, "limit.txt", [.. bytes, (byte)'x'], put: put, chunked: chunked, lying: lying);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, over.StatusCode);
        Assert.Equal(put ? 1 : 0, h.Files.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Total_actual_envelope_limit_includes_epilogue(bool lying)
    {
        await using var h = await Host.CreateAsync();
        var body = Multipart("notes.txt", Bytes("Hello"));
        using var exact = await h.Raw(h.Import, [.. body, .. Enumerable.Repeat((byte)' ', MaxBody - body.Length)], "multipart/form-data; boundary=test-boundary", false, chunked: !lying, lying: lying);
        Assert.Equal(HttpStatusCode.OK, exact.StatusCode);
        using var over = await h.Raw(h.Import, [.. body, .. new byte[MaxBody + 1 - body.Length]], "multipart/form-data; boundary=test-boundary", false, chunked: !lying, lying: lying);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, over.StatusCode);
    }

    [Theory]
    [InlineData("two-files")]
    [InlineData("extra-field")]
    [InlineData("wrong-field")]
    [InlineData("missing-file")]
    [InlineData("malformed")]
    public async Task Multipart_requires_exactly_one_file_field(string attack)
    {
        await using var h = await Host.CreateAsync();
        byte[] body = attack switch
        {
            "two-files" => Multipart("a.txt", Bytes("Hello"), extra: "Content-Disposition: form-data; name=\"file\"; filename=\"b.txt\"\r\n\r\nsecond\r\n"),
            "extra-field" => Multipart("a.txt", Bytes("Hello"), extra: "Content-Disposition: form-data; name=\"title\"\r\n\r\ntitle\r\n"),
            "wrong-field" => Multipart("a.txt", Bytes("Hello"), field: "upload"),
            "missing-file" => Bytes("--test-boundary--\r\n"),
            _ => Bytes("--test-boundary\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.txt\"\r\n\r\nunterminated")
        };
        using var response = await h.Raw(h.Import, body, "multipart/form-data; boundary=test-boundary", false);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(h.Files);
    }

    [Theory]
    [InlineData("txt", "text/plain")]
    [InlineData("pdf", "application/pdf")]
    [InlineData("docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    public async Task Original_roundtrip_is_idempotent_and_conflicting_reuse_never_overwrites(string extension, string mime)
    {
        await using var h = await Host.CreateAsync();
        var id = Guid.NewGuid();
        var name = "source." + extension;
        var bytes = extension switch { "docx" => Docx(), "pdf" => Pdf(), _ => Bytes("Hello document") };
        using var first = await h.Upload(h.Attach(id), name, bytes, put: true);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var result = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, result.GetProperty("id").GetGuid());
        using var retry = await h.Upload(h.Attach(id), name, bytes, put: true);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(id, (await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        var different = extension == "docx" ? Docx("Different document") : [.. bytes, (byte)' '];
        using var conflict = await h.Upload(h.Attach(id), name, different, put: true);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var renamed = await h.Upload(h.Attach(id), "renamed." + extension, bytes, put: true);
        Assert.Equal(HttpStatusCode.Conflict, renamed.StatusCode);
        var row = Assert.Single(await h.Db.TimelineArtifacts.AsNoTracking().ToListAsync());
        Assert.Equal(mime, row.ContentType);
        var path = Assert.Single(h.Files);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        Assert.True(Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _));
        Assert.Equal(path, h.Storage.GetSafePath(h.Project.Code, h.Timeline.Code, h.Entry.EntryNumber, row.RelativePath));
    }

    [Fact]
    public async Task Same_length_different_original_is_a_conflict_and_cross_entry_ids_are_not_exposed()
    {
        await using var h = await Host.CreateAsync();
        var id = Guid.NewGuid();
        using var first = await h.Upload(h.Attach(id), "same.txt", Bytes("Hello"), put: true);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var changed = await h.Upload(h.Attach(id), "same.txt", Bytes("World"), put: true);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        var other = new TimelineEntry { TimelineId = h.Timeline.Id, EntryNumber = 3, AuthorId = h.Actor.Id, Title = "Other", Content = "Other" };
        h.Db.Add(other); await h.Db.SaveChangesAsync();
        using var collision = await h.Upload($"/api/entries/{other.Id}/documents/{id}", "same.txt", Bytes("Hello"), put: true);
        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        Assert.DoesNotContain("same.txt", await collision.Content.ReadAsStringAsync());
        Assert.Single(await h.Db.TimelineArtifacts.ToListAsync());
        Assert.Single(h.Files);
    }

    [Fact]
    public async Task Save_failure_cleans_original_and_retry_with_same_id_recovers()
    {
        await using var h = await Host.CreateAsync(); var id = Guid.NewGuid();
        h.Failure.Fail = true;
        using var failed = await h.Upload(h.Attach(id), "notes.txt", Bytes("Hello"), put: true);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("PRIVATE_SENTINEL", await failed.Content.ReadAsStringAsync());
        Assert.Empty(await h.Db.TimelineArtifacts.ToListAsync()); Assert.Empty(h.Files);
        h.Failure.Fail = false;
        using var retry = await h.Upload(h.Attach(id), "notes.txt", Bytes("Hello"), put: true);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Single(h.Files);
    }

    [Fact]
    public async Task Copy_failure_has_no_database_row_or_retained_original()
    {
        await using var h = await Host.CreateAsync();
        Directory.CreateDirectory(h.Root);
        await File.WriteAllTextAsync(Path.Combine(h.Root, h.Project.Code), "fixture-owned obstruction");
        using var response = await h.Upload(h.Attach(Guid.NewGuid()), "notes.txt", Bytes("Hello"), put: true);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await h.Db.TimelineArtifacts.ToListAsync());
        Assert.Single(h.Files); // Only the fixture's deliberate obstruction, not an original.
    }

    [Fact]
    public async Task Cancellation_during_database_save_cleans_original_and_propagates()
    {
        await using var h = await Host.CreateAsync(); h.Failure.Cancel = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Upload(h.Attach(Guid.NewGuid()), "notes.txt", Bytes("Hello"), put: true));
        Assert.Empty(await h.Db.TimelineArtifacts.ToListAsync()); Assert.Empty(h.Files);
    }

    [Theory]
    [InlineData(255, 200)]
    [InlineData(256, 400)]
    public async Task Document_name_respects_existing_database_column_limit(int length, int status)
    {
        await using var h = await Host.CreateAsync();
        using var response = await h.Upload(h.Attach(Guid.NewGuid()), new string('a', length - 4) + ".txt", Bytes("Hello"), put: true);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(status == 200 ? 1 : 0, h.Files.Length);
    }

    [Theory]
    [InlineData(".markdown")]
    [InlineData(".csv")]
    [InlineData(".json")]
    [InlineData(".xml")]
    [InlineData(".yaml")]
    [InlineData(".yml")]
    [InlineData(".log")]
    [InlineData(".rst")]
    [InlineData(".ini")]
    [InlineData(".html")]
    [InlineData(".htm")]
    public async Task Safe_text_extensions_have_detected_plain_text_mime(string extension)
    {
        await using var h = await Host.CreateAsync();
        using var result = await h.Upload(h.Import, "notes" + extension, Bytes("Hello"));
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal("text/plain", (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("contentType").GetString());
    }

    [Fact]
    public async Task Cross_project_uuid_collision_does_not_resolve_or_return_foreign_original()
    {
        await using var h = await Host.CreateAsync(); var id = Guid.NewGuid();
        using var first = await h.Upload(h.Attach(id), "private-source.txt", Bytes("Private source"), put: true);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        h.Project.OwnerId = Guid.NewGuid(); // Current actor can no longer access the original's project.
        var project = new Project { Code = "P2", Name = "Destination", OwnerId = h.Actor.Id };
        var timeline = new Timeline { Code = "T2", Name = "Destination", ProjectId = project.Id };
        var entry = new TimelineEntry { TimelineId = timeline.Id, EntryNumber = 1, AuthorId = h.Actor.Id };
        h.Db.AddRange(project, timeline, entry); await h.Db.SaveChangesAsync();
        using var collision = await h.Upload($"/api/entries/{entry.Id}/documents/{id}", "destination.txt", Bytes("Different data"), put: true);
        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        var error = await collision.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private-source", error); Assert.DoesNotContain(h.Entry.Id.ToString(), error);
        Assert.Single(h.Files); Assert.Single(await h.Db.TimelineArtifacts.ToListAsync());
    }

    [Fact]
    public async Task Storage_accepts_only_immutable_validated_original_and_propagates_cancellation()
    {
        await using var h = await Host.CreateAsync(); var bytes = Bytes("Original");
        using var stream = new MemoryStream(bytes);
        var document = await ValidatedEntryDocument.CreateAsync("notes.txt", stream);
        Assert.True(stream.CanRead); bytes[0] = (byte)'X';
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Storage.SaveDocumentAsync("P", "T", 1, document, cancellation.Token));
        Assert.Empty(h.Files);
        var name = await h.Storage.SaveDocumentAsync("P", "T", 1, document, default);
        Assert.Equal(Bytes("Original"), await File.ReadAllBytesAsync(h.Storage.GetSafePath("P", "T", 1, name)));
        Assert.Single(h.Files);
    }

    [Fact]
    public async Task Cancellation_during_validation_keeps_stream_open_and_never_persists()
    {
        await using var h = await Host.CreateAsync(); using var cancellation = new CancellationTokenSource();
        using var input = new CancelOnRead(cancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ValidatedEntryDocument.CreateAsync("notes.txt", input, cancellation.Token));
        Assert.True(input.CanRead); Assert.Empty(h.Files); Assert.Empty(await h.Db.TimelineArtifacts.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Racing_database_insert_returns_matching_winner_or_conflict_and_cleans_loser(bool conflict)
    {
        await using var h = await Host.CreateAsync(); var id = Guid.NewGuid();
        h.Failure.BeforeSave = async ct =>
        {
            using var input = new MemoryStream(Bytes(conflict ? "World" : "Hello"));
            var document = await ValidatedEntryDocument.CreateAsync("notes.txt", input, ct);
            var name = await h.Storage.SaveDocumentAsync("P", "T", 1, document, ct);
            await using var other = h.OpenDb();
            other.Add(new TimelineArtifact { Id = id, EntryId = h.Entry.Id, FileName = document.FileName, ContentType = document.ContentType, Length = document.Length, RelativePath = name });
            await other.SaveChangesAsync(ct);
            throw new DbUpdateException("Fixture simulates a concurrent primary-key winner.");
        };
        using var response = await h.Upload(h.Attach(id), "notes.txt", Bytes("Hello"), put: true);
        Assert.Equal(conflict ? HttpStatusCode.Conflict : HttpStatusCode.OK, response.StatusCode);
        Assert.Single(await h.Db.TimelineArtifacts.AsNoTracking().ToListAsync());
        Assert.Equal(Bytes(conflict ? "World" : "Hello"), await File.ReadAllBytesAsync(Assert.Single(h.Files)));
    }

    [Fact]
    public async Task Legacy_artifact_storage_keeps_its_ten_MiB_and_old_type_policy()
    {
        await using var h = await Host.CreateAsync(); Assert.Equal(10 * 1024 * 1024, h.Storage.MaxBytes);
        byte[] legacy = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        foreach (var extension in new[] { ".doc", ".xls" })
            await h.Storage.SaveAsync("P", "T", 1, "legacy" + extension, "application/octet-stream", legacy.Length, new MemoryStream(legacy), default);
        var bytes = Enumerable.Repeat((byte)'x', MaxFile + 1).ToArray();
        var name = await h.Storage.SaveAsync("P", "T", 1, "large.md", "text/markdown", bytes.Length, new MemoryStream(bytes), default);
        Assert.Equal(bytes.Length, new FileInfo(h.Storage.GetSafePath("P", "T", 1, name)).Length);
        await Assert.ThrowsAsync<ArgumentException>(() => h.Storage.SaveAsync("P", "T", 1, "notes.txt", "text/plain", 5, new MemoryStream(Bytes("Hello")), default));
    }

    private sealed class CancelOnRead(CancellationTokenSource cancellation) : MemoryStream(Bytes("Hello"))
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        { cancellation.Cancel(); return base.ReadAsync(buffer, ct); }
    }

    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
    private static byte[] Multipart(string name, byte[] bytes, string field = "file", string? extra = null) =>
        [.. Bytes($"--test-boundary\r\nContent-Disposition: form-data; name=\"{field}\"; filename=\"{name}\"\r\nContent-Type: application/x-untrusted\r\n\r\n"), .. bytes,
         .. Bytes($"\r\n--test-boundary{(extra is null ? "--\r\n" : "\r\n" + extra + "--test-boundary--\r\n")}")];

    private static byte[] Docx(string text = "Hello document")
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            var parts = new Dictionary<string, string>
            {
                ["[Content_Types].xml"] = "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>",
                ["_rels/.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>",
                ["word/document.xml"] = $"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body></w:document>"
            };
            foreach (var part in parts) { using var writer = new StreamWriter(zip.CreateEntry(part.Key).Open(), new UTF8Encoding(false)); writer.Write(part.Value); }
        }
        return buffer.ToArray();
    }

    private static byte[] Pdf()
    {
        const string text = "BT /F1 12 Tf 50 750 Td (Hello PDF) Tj ET";
        string[] objects = ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [5 0 R] /Count 1 >>", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", $"<< /Length {text.Length} >>\nstream\n{text}\nendstream", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents 4 0 R >>"];
        var builder = new StringBuilder("%PDF-1.4\n"); var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++) { offsets.Add(builder.Length); builder.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        var xref = builder.Length;
        builder.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (var offset in offsets) builder.Append($"{offset:D10} 00000 n \n");
        builder.Append($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(builder.ToString());
    }

    private sealed class SaveFailure : SaveChangesInterceptor
    {
        public bool Fail; public bool Cancel;
        public Func<CancellationToken, Task>? BeforeSave;
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<TimelineArtifact>().Any(x => x.State == EntityState.Added))
            {
                if (Cancel) throw new OperationCanceledException("Fixture cancellation", cancellationToken);
                if (Fail) throw new DbUpdateException("PRIVATE_SENTINEL");
                if (BeforeSave is { } before) { BeforeSave = null; await before(cancellationToken); }
            }
            return result;
        }
    }

    private sealed class Host : IAsyncDisposable
    {
        private readonly WebApplication app;
        private readonly DbContextOptions<ProjectTimelineDbContext> options;
        public ProjectTimelineDbContext OpenDb() => new(options);
        public readonly string Root = Path.Combine(Path.GetTempPath(), "entry-document-tests", Guid.NewGuid().ToString("N"));
        public ProjectTimelineDbContext Db { get; }
        public HttpClient Client { get; private set; } = null!;
        public User Actor { get; } = new() { Email = "documents@example.test", DisplayName = "Author" };
        public Project Project { get; } = new() { Code = "P", Name = "Project" };
        public Timeline Timeline { get; } = new() { Code = "T", Name = "Timeline" };
        public TimelineEntry Entry { get; } = new() { EntryNumber = 1, Title = "Saved entry", Content = "Unchanged draft" };
        public ArtifactStorage Storage { get; }
        public SaveFailure Failure { get; } = new();
        public string Import => $"/api/timelines/{Timeline.Id}/document-imports";
        public string Attach(Guid id) => $"/api/entries/{Entry.Id}/documents/{id}";
        public string[] Files => Directory.Exists(Root) ? Directory.GetFiles(Root, "*", SearchOption.AllDirectories) : [];
        private Host()
        {
            options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(Failure).Options;
            Db = new(options);
            Storage = new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ArtifactStorage:BasePath"] = Root }).Build());
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer(); builder.Services.AddRouting();
            builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Test", _ => { });
            builder.Services.AddAuthorization(); builder.Services.AddScoped(_ => new ProjectTimelineDbContext(options));
            builder.Services.AddScoped<ProjectAuthorization>(); builder.Services.AddSingleton(Storage);
            builder.Services.AddScoped<EntryDocumentService>();
            app = builder.Build(); app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
            app.MapEntryDocuments();
        }
        public static async Task<Host> CreateAsync()
        {
            var h = new Host(); h.Project.OwnerId = h.Actor.Id; h.Timeline.ProjectId = h.Project.Id; h.Entry.TimelineId = h.Timeline.Id; h.Entry.AuthorId = h.Actor.Id;
            h.Db.AddRange(h.Actor, h.Project, h.Timeline, h.Entry); await h.Db.SaveChangesAsync(); await h.app.StartAsync();
            h.Client = h.app.GetTestClient(); h.Client.DefaultRequestHeaders.Add("X-Test-Actor", h.Actor.Id.ToString()); return h;
        }
        public Task<HttpResponseMessage> Upload(string route, string name, byte[] bytes, bool put = false, bool chunked = false, bool lying = false) => Raw(route, Multipart(name, bytes), "multipart/form-data; boundary=test-boundary", put, chunked, lying);
        public async Task<HttpResponseMessage> Raw(string route, byte[] bytes, string type, bool put, bool chunked = false, bool lying = false)
        {
            using var request = new HttpRequestMessage(put ? HttpMethod.Put : HttpMethod.Post, route) { Content = new UploadContent(bytes, chunked) };
            request.Content.Headers.ContentType = new(type.Split(';')[0]);
            if (type.Contains(';')) request.Content.Headers.ContentType.Parameters.Add(new("boundary", "test-boundary"));
            if (chunked) request.Headers.TransferEncodingChunked = true;
            if (lying) request.Content.Headers.ContentLength = 1;
            return await Client.SendAsync(request);
        }
        public async ValueTask DisposeAsync()
        {
            Client.Dispose(); await app.DisposeAsync(); await Db.Database.EnsureDeletedAsync(); await Db.DisposeAsync();
            if (Directory.Exists(Root)) Directory.Delete(Root, true); // Only this fixture's unique artifact root.
        }
    }
    private sealed class UploadContent(byte[] bytes, bool chunked) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = bytes.Length; return !chunked; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes).AsTask();
    }
}
