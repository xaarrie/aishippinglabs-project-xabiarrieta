using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using ProjectTimeline.BusinessLogic.Agents;
using Xunit;
using System.Security.Claims;
using System.Text.Json;
using System.Text;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace ProjectTimeline.Tests;

/// <summary>Exercises the production legacy upload route over a bearer-only HTTP host.</summary>
public sealed class LegacyArtifactUploadTests
{
    /// <summary>Requires a bearer header and project write permission, then preserves upload metadata and bytes.</summary>
    [Fact]
    public async Task Bearer_upload_rejects_anonymous_cookie_and_foreign_project_then_stores_original()
    {
        var root = Path.Combine(Path.GetTempPath(), "legacy-artifact-tests", Guid.NewGuid().ToString("N"));
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ProjectTimelineDbContext(options);
        var owner = new User { Email = "owner@example.test", DisplayName = "Owner" };
        var stranger = new User { Email = "stranger@example.test", DisplayName = "Stranger" };
        var project = new Project { Code = "P", Name = "Project", Owner = owner, OwnerId = owner.Id };
        var timeline = new Timeline { Code = "T", Name = "Timeline", Project = project, ProjectId = project.Id };
        var entry = new TimelineEntry { Timeline = timeline, TimelineId = timeline.Id, Author = owner, AuthorId = owner.Id, EntryNumber = 1, Title = "Entry", Content = "Synthetic" };
        db.AddRange(entry, stranger);
        await db.SaveChangesAsync();
        const string key = "synthetic-test-signing-key-at-least-32-bytes";
        string Token(User u) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            claims: [new Claim(ClaimTypes.NameIdentifier, u.Id.ToString())], expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256)));
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRouting();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o => o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = false, ValidateAudience = false, ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
            NameClaimType = ClaimTypes.NameIdentifier, RoleClaimType = ClaimTypes.Role, ValidateLifetime = true
        });
        builder.Services.AddAuthorization();
        builder.Services.AddScoped(_ => new ProjectTimelineDbContext(options));
        builder.Services.AddScoped<ProjectAuthorization>();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ArtifactStorage:BasePath"] = root }).Build();
        builder.Services.AddSingleton(new ArtifactStorage(config));
        await using var app = builder.Build();
        app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
        LegacyArtifactUploadEndpoints.MapLegacyArtifactUpload(app);
        await app.StartAsync();
        using var client = app.GetTestClient();
        var bytes = Encoding.UTF8.GetBytes("# synthetic attachment\n");
        async Task<HttpResponseMessage> Upload(string? bearer = null, string? cookie = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/entries/{entry.Id}/artifacts");
            if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (cookie is not null) request.Headers.Add("Cookie", $"token={cookie}; .AspNetCore.Cookies={cookie}");
            var form = new MultipartFormDataContent();
            var content = new ByteArrayContent(bytes); content.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
            form.Add(content, "file", "proof.md"); request.Content = form;
            return await client.SendAsync(request);
        }
        async Task AssertNoWrites()
        {
            db.ChangeTracker.Clear();
            Assert.Empty(await db.TimelineArtifacts.ToArrayAsync());
            Assert.False(Directory.Exists(root) && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any());
        }
        try
        {
            using (var anonymous = await Upload()) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            await AssertNoWrites();
            using (var cookie = await Upload(cookie: Token(owner))) Assert.Equal(HttpStatusCode.Unauthorized, cookie.StatusCode);
            await AssertNoWrites();
            using (var forbidden = await Upload(Token(stranger))) Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            await AssertNoWrites();
            using var valid = await Upload(Token(owner));
            Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
            var summary = await valid.Content.ReadFromJsonAsync<ArtifactSummaryDto>();
            Assert.NotNull(summary);
            Assert.Equal("proof.md", summary.FileName);
            Assert.Equal("text/markdown", summary.ContentType);
            Assert.Equal(bytes.Length, summary.Length);
            db.ChangeTracker.Clear();
            var saved = Assert.Single(await db.TimelineArtifacts.ToArrayAsync());
            Assert.Equal(summary.Id, saved.Id);
            Assert.Equal(entry.Id, saved.EntryId);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(root, "P", "T", "1", saved.RelativePath)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}

/// <summary>Checks business rules for entries, artifacts, password recovery, and project authorization.</summary>
public sealed class BusinessTests
{
    /// <summary>Checks that the default client reports a missing key during construction.</summary>
    [Fact]
    public void OpenAI_client_requires_environment_api_key()
    {
        var original = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        try
        {
            Environment.SetEnvironmentVariable("OPENAI_API_KEY", null);
            var exception = Assert.Throws<InvalidOperationException>(() => new CustomOpenAIClient());
            Assert.Contains("OPENAI_API_KEY", exception.Message);
            Assert.DoesNotContain("sk-", exception.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPENAI_API_KEY", original);
        }
    }

    /// <summary>Requires a Unicode-safe list preview while preserving the complete content for detail views.</summary>
    [Fact]
    public void Entry_list_preview_is_unicode_bounded_and_detail_keeps_full_content()
    {
        var author = new User { Email = "author@example.test", DisplayName = "Safe Author", PasswordHash = "hash" };
        var entry = new TimelineEntry { TimelineId = Guid.NewGuid(), Author = author, Title = "Title", Content = string.Concat(Enumerable.Repeat("🙂", 501)), Status = "Draft" };
        var list = ApiMappers.ToListDto(entry);
        var detail = ApiMappers.ToDetailDto(entry);
        Assert.Equal(500, list.Preview.EnumerateRunes().Count());
        Assert.Equal(499, list.Preview[..^1].EnumerateRunes().Count());
        Assert.EndsWith("…", list.Preview);
        Assert.Equal(entry.Content, detail.Content);
        Assert.Equal("Safe Author", list.Author.DisplayName);
        Assert.Empty(list.Artifacts);
    }

    /// <summary>Checks that a copy error leaves no partial artifact behind.</summary>
    [Fact]
    public async Task Artifact_copy_failure_cleans_partial_target()
    {
        var root = Path.Combine(Path.GetTempPath(), "timeline-artifacts-tests", Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ArtifactStorage:BasePath"] = root }).Build();
        var storage = new ArtifactStorage(configuration);
        await Assert.ThrowsAsync<IOException>(() => storage.SaveAsync("P1", "T1", 1, "broken.pdf", "application/pdf", 12, new ThrowingStream(Encoding.ASCII.GetBytes("%PDF-1.7xxxx")), default));
        Assert.False(Directory.Exists(root) && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any());
    }

    /// <summary>Supplies an in-memory stream that fails at the copy boundary.</summary>
    /// <param name="bytes">Input bytes available if the caller inspects the stream before copying.</param>
    private sealed class ThrowingStream(byte[] bytes) : MemoryStream(bytes)
    {
        /// <summary>Injects an I/O error when storage attempts to copy the stream.</summary>
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) => throw new IOException("copy failed");
    }

    /// <summary>Checks PDF acceptance, file validation, and distinct storage names for repeated uploads.</summary>
    [Fact]
    public async Task Artifact_policy_accepts_pdf_rejects_invalid_empty_oversized_and_uses_unique_storage_names()
    {
        var root = Path.Combine(Path.GetTempPath(), "timeline-artifacts-tests", Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ArtifactStorage:BasePath"] = root, ["ArtifactStorage:MaxBytes"] = "16" }).Build();
        var storage = new ArtifactStorage(configuration);
        async Task<string> Save(string name, string type, byte[] bytes) => await storage.SaveAsync("P1", "T1", 1, name, type, bytes.Length, new MemoryStream(bytes), default);
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.7 test");
        var first = await Save("report.pdf", "application/pdf", pdf);
        var second = await Save("report.pdf", "application/pdf", pdf);
        Assert.NotEqual(first, second);
        await Assert.ThrowsAsync<ArgumentException>(() => Save("empty.pdf", "application/pdf", []));
        await Assert.ThrowsAsync<ArgumentException>(() => Save("bad.exe", "application/octet-stream", [1, 2]));
        await Assert.ThrowsAsync<ArgumentException>(() => Save("bad.pdf", "application/pdf", Encoding.ASCII.GetBytes("not pdf")));
        await Assert.ThrowsAsync<ArgumentException>(() => Save("large.pdf", "application/pdf", Encoding.ASCII.GetBytes("%PDF-123456789012345")));
        await Assert.ThrowsAsync<ArgumentException>(() => Save("..\\secret.pdf", "application/pdf", pdf));
    }
    /// <summary>Checks path traversal rejection and normalization of upload names.</summary>
    [Fact]
    public void Artifact_storage_rejects_traversal_and_normalizes_safe_names()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ArtifactStorage:BasePath"] = Path.Combine(Path.GetTempPath(), "timeline-tests") }).Build();
        var storage = new ArtifactStorage(configuration);
        Assert.Throws<ArgumentException>(() => storage.GetSafePath("P1", "T1", 1, "..\\secret.txt"));
        Assert.Throws<ArgumentException>(() => storage.GetSafePath("P1", "T1", 1, "nested/secret.txt"));
        Assert.EndsWith(Path.Combine("P1", "T1", "1", "safe.txt"), storage.GetSafePath("P1", "T1", 1, "safe.txt"));
    }

    /// <summary>Rejects either platform's path separator before reading or writing an upload.</summary>
    [Theory]
    [InlineData("nested/secret.pdf")]
    [InlineData("nested\\secret.pdf")]
    [InlineData("../secret.pdf")]
    [InlineData("..\\secret.pdf")]
    public async Task Artifact_storage_rejects_both_separator_styles_without_writing(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "timeline-artifacts-tests", Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ArtifactStorage:BasePath"] = root }).Build();
        var storage = new ArtifactStorage(configuration);
        using var content = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.7"));
        try
        {
            Assert.Equal("Unsafe file name.", Assert.Throws<ArgumentException>(() => storage.GetSafePath("P1", "T1", 1, name)).Message);
            Assert.Equal("Unsafe file name.", Assert.Throws<ArgumentException>(() => storage.Delete("P1", "T1", 1, name)).Message);
            var error = await Assert.ThrowsAsync<ArgumentException>(() => storage.SaveAsync("P1", "T1", 1, name, "application/pdf", content.Length, content, default));
            Assert.Equal("Unsafe file name.", error.Message);
            Assert.Equal(0, content.Position);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Preserves ordinary upload, lookup and deletion of a safe filename.</summary>
    [Fact]
    public async Task Artifact_storage_saves_and_deletes_safe_names()
    {
        var root = Path.Combine(Path.GetTempPath(), "timeline-artifacts-tests", Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ArtifactStorage:BasePath"] = root }).Build();
        var storage = new ArtifactStorage(configuration);
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.7");
        try
        {
            using var content = new MemoryStream(bytes);
            var name = await storage.SaveAsync("P1", "T1", 1, "safe-name.pdf", "application/pdf", bytes.Length, content, default);
            var path = storage.GetSafePath("P1", "T1", 1, name);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            storage.Delete("P1", "T1", 1, name);
            Assert.False(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Checks sequential entry numbers, a recorded creation time, and password verification.</summary>
    [Fact]
    public async Task Entry_numbers_are_sequential_and_audited()
    {
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ProjectTimelineDbContext(options);
        var user = new User { Email = "a@example.test", DisplayName = "A", PasswordHash = PasswordService.Hash("secret") };
        db.Users.Add(user);
        var project = new Project { Code = "P1", Name = "Project", OwnerId = user.Id };
        db.Projects.Add(project);
        var timeline = new Timeline { Code = "T1", Name = "Timeline", Project = project };
        db.Timelines.Add(timeline);
        await db.SaveChangesAsync();

        var service = new TimelineService(db);
        var one = await service.AddEntryAsync(timeline.Id, user.Id, "One", "Content", default);
        var two = await service.AddEntryAsync(timeline.Id, user.Id, "Two", "Content", default);

        Assert.Equal(1, one.EntryNumber);
        Assert.Equal(2, two.EntryNumber);
        Assert.NotEqual(default, one.CreatedAtUtc);
        Assert.True(PasswordService.Verify("secret", user.PasswordHash));
        Assert.False(PasswordService.Verify("bad", user.PasswordHash));
    }

    /// <summary>Checks snapshot sequencing, content, and scoped search against seeded timeline data.</summary>
    [Fact]
    public async Task Snapshot_numbers_content_and_scoped_search_are_deterministic()
    {
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ProjectTimelineDbContext(options);
        var user = new User { Email = "snapshot@example.test", DisplayName = "Snapshot Author", PasswordHash = "hash" };
        var project = new Project { Code = "PS", Name = "Snapshots", OwnerId = user.Id };
        var timeline = new Timeline { ProjectId = project.Id, Project = project, Code = "TS", Name = "Timeline" };
        db.Users.Add(user); db.Projects.Add(project); db.Timelines.Add(timeline); await db.SaveChangesAsync();
        var service = new TimelineService(db);
        var first = await service.AddEntryAsync(timeline.Id, user.Id, "First", "needle one", default);
        var second = await service.AddEntryAsync(timeline.Id, user.Id, "Second", "needle two", default);
        var otherTimeline = new Timeline { ProjectId = project.Id, Project = project, Code = "OTHER", Name = "Other timeline" };
        db.Timelines.Add(otherTimeline);
        await db.SaveChangesAsync();
        await service.AddEntryAsync(otherTimeline.Id, user.Id, "Other", "needle outside", default);
        var snapshot = await service.CreateSnapshotAsync(timeline.Id, null, [second.Id, first.Id], default);
        Assert.Equal(1, snapshot.SnapshotNumber);
        Assert.Contains("Entry 1: First", snapshot.SummaryContent);
        Assert.Equal([first.Id, second.Id], snapshot.Entries.OrderBy(x => x.Entry.EntryNumber).Select(x => x.EntryId).ToArray());
        var search = new SearchEntries(db, new(project.Id, timeline.Id), user.Id, false);
        // Raw source matches must never substitute for accepted facts.
        Assert.Empty((await search.search_entries("needle")).Facts);
        var scope = new TimelineFactScope(project.Id, timeline.Id, first.Id);
        var facts = new TimelineFactService(db);
        var revision = await db.Timelines.Where(x => x.Id == timeline.Id).Select(x => x.FactRevision).SingleAsync();
        var proposal = await facts.PrepareAsync(scope, user.Id, false, revision,
            new([new("needle one", "needle", "Topic", "needle one")], [], []));
        await facts.AcceptAsync(scope, proposal.Id, user.Id, false);
        var hit = Assert.Single((await search.search_entries("needle")).Facts);
        Assert.Equal(first.Id, hit.EntryId);
        Assert.Equal(proposal.Id, hit.CreationReviewId);
        Assert.Equal("needle one", hit.SourceQuote);
        Assert.Empty((await search.search_entries("no matching content")).Facts);
        Assert.Empty((await search.search_entries("outside")).Facts);
    }

    /// <summary>Requires a domain conflict instead of deleting an entry retained in a snapshot.</summary>
    [Fact]
    public async Task Entry_deletion_returns_domain_conflict_when_entry_belongs_to_snapshot()
    {
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ProjectTimelineDbContext(options);
        var user = new User { Email = "delete-snapshot@example.test", DisplayName = "Snapshot Author", PasswordHash = "hash" };
        var project = new Project { Code = "PD", Name = "Deletion", OwnerId = user.Id };
        var timeline = new Timeline { ProjectId = project.Id, Project = project, Code = "TD", Name = "Timeline" };
        db.Users.Add(user); db.Projects.Add(project); db.Timelines.Add(timeline); await db.SaveChangesAsync();
        var service = new TimelineService(db);
        var entry = await service.AddEntryAsync(timeline.Id, user.Id, "Protected", "Content", default);
        await service.CreateSnapshotAsync(timeline.Id, null, [entry.Id], default);

        var exception = await Assert.ThrowsAsync<TimelineEntrySnapshotConflictException>(() => service.DeleteEntryAsync(entry.Id, default));

        Assert.Equal("Timeline entries that belong to a snapshot cannot be deleted.", exception.Message);
        Assert.True(await db.TimelineEntries.AnyAsync(x => x.Id == entry.Id));
    }

    /// <summary>Checks recovery token expiration and single use, and verifies the resulting password hash.</summary>
    [Fact]
    public async Task Recovery_token_expires_is_one_time_and_resets_with_a_hash()
    {
        var outbox = Path.Combine(Path.GetTempPath(), "timeline-recovery-tests", Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Recovery:OutboxPath"] = outbox, ["Recovery:BaseUrl"] = "http://test" }).Build();
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ProjectTimelineDbContext(options);
        var user = new User { Email = "recover@example.test", DisplayName = "Recover", PasswordHash = PasswordService.Hash("old-password") };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var service = new RecoveryService(db, new FileRecoveryOutbox(configuration), configuration);
        await service.RequestAsync(user.Email, default);
        var payload = JsonDocument.Parse(await File.ReadAllTextAsync(Directory.GetFiles(outbox).Single())).RootElement;
        var token = new Uri(payload.GetProperty("recoveryLink").GetString()!).Query.Split('=', 2)[1];
        Assert.True(await service.ResetAsync(Uri.UnescapeDataString(token), "new-password-123", default));
        Assert.False(await service.ResetAsync(Uri.UnescapeDataString(token), "another-password", default));
        Assert.True(PasswordService.Verify("new-password-123", user.PasswordHash));

        // Remove the used-token condition so this attempt tests expiration independently.
        var state = await db.PasswordRecoveryStates.SingleAsync();
        state.IsUsed = false;
        state.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        Assert.False(await service.ResetAsync(Uri.UnescapeDataString(token), "expired-password", default));
    }

    /// <summary>Checks read, write, and management access to a project owned by another user.</summary>
    [Fact]
    public async Task Administrator_can_access_unrelated_project_descendants()
    {
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ProjectTimelineDbContext(options);
        var admin = new User { Email = "admin@example.test", DisplayName = "Admin", PasswordHash = "hash" };
        var owner = new User { Email = "owner@example.test", DisplayName = "Owner", PasswordHash = "hash" };
        db.Users.AddRange(admin, owner);
        var project = new Project { Code = "P1", Name = "Other", OwnerId = owner.Id };
        db.Projects.Add(project);
        var timeline = new Timeline { ProjectId = project.Id, Code = "T1", Name = "Timeline" };
        db.Timelines.Add(timeline);
        await db.SaveChangesAsync();

        var authorization = new ProjectAuthorization(db);
        Assert.True(await authorization.CanReadAsync(project.Id, admin.Id, administrator: true));
        Assert.True(await authorization.CanWriteAsync(project.Id, admin.Id, administrator: true));
        Assert.True(await authorization.CanManageAsync(project.Id, admin.Id, administrator: true));
    }

    /// <summary>Requires authorization to honor the current administrator role even with an older token claim.</summary>
    [Fact]
    public async Task Current_database_role_authorizes_admin_even_when_token_claim_is_stale()
    {
        var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ProjectTimelineDbContext(options);
        var role = new UserRole { RoleName = "Admin" };
        var user = new User { Email = "admin@example.test", DisplayName = "Admin", PasswordHash = "hash", IDUserRole = role.Id, UserRole = role };
        db.UserRoles.Add(role); db.Users.Add(user); await db.SaveChangesAsync();
        var claims = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Role, "Administrator")]));
        var context = new Microsoft.AspNetCore.Authorization.AuthorizationHandlerContext([new AdminRequirement()], claims, null);
        await new CurrentUserAdminHandler(db).HandleAsync(context);
        Assert.True(context.HasSucceeded);
    }

    /// <summary>Protects the current owner from removal without protecting other collaborators.</summary>
    [Fact]
    public void Current_project_owner_cannot_be_removed_but_other_collaborators_can()
    {
        var owner = new User { DisplayName = "Owner" };
        var project = new Project { OwnerId = owner.Id, Owner = owner };
        Assert.False(ProjectService.CanRemoveParticipant(project, new ProjectParticipant { UserId = owner.Id }));
        Assert.True(ProjectService.CanRemoveParticipant(project, new ProjectParticipant { UserId = Guid.NewGuid() }));
    }
}
