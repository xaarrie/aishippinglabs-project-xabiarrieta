using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class ProjectTimelineProvisioningTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Empty_and_sole_legacy_projects_resolve_once(int timelineCount)
    {
        await using var h = await Host.CreateAsync(timelineCount);
        var first = await h.ResolveAsync();
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var result = (await first.Content.ReadFromJsonAsync<Resolution>())!;
        Assert.Equal(h.Project.Id, result.ProjectId);
        var id = result.TimelineId;
        var again = await h.ResolveAsync(new { timelineId = id });
        Assert.Equal(id, (await again.Content.ReadFromJsonAsync<Resolution>())!.TimelineId);
        Assert.Equal(id, (await (await h.ResolveAsync(new { })).Content.ReadFromJsonAsync<Resolution>())!.TimelineId);
        h.Db.ChangeTracker.Clear();
        Assert.Equal(id, (await h.Db.Projects.SingleAsync()).PrimaryTimelineId);
        Assert.Equal(id, (await h.Db.Timelines.SingleAsync()).Id);
        Assert.Equal(timelineCount, await h.Db.TimelineEntries.CountAsync());
        if (timelineCount == 1) Assert.Equal(h.Timelines[0].Id, id);
    }

    [Fact]
    public async Task Multiple_legacy_timelines_require_explicit_choice_and_preserve_all_rows()
    {
        await using var h = await Host.CreateAsync(2);
        var response = await h.ResolveAsync();
        var body = await AssertErrorAsync(response, HttpStatusCode.Conflict, "timeline_selection_required");
        Assert.Equal(2, body.GetProperty("candidates").GetArrayLength());
        await h.AssertUnresolvedAsync(2);

        var chosen = h.Timelines[1].Id;
        var resolved = await h.ResolveAsync(new { timelineId = chosen });
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        Assert.Equal(chosen, (await resolved.Content.ReadFromJsonAsync<Resolution>())!.TimelineId);
        await AssertErrorAsync(await h.ResolveAsync(new { timelineId = h.Timelines[0].Id }),
            HttpStatusCode.Conflict, "timeline_already_resolved");
        Assert.Equal(chosen, (await (await h.ResolveAsync()).Content.ReadFromJsonAsync<Resolution>())!.TimelineId);
        h.Db.ChangeTracker.Clear();
        Assert.Equal(2, await h.Db.Timelines.CountAsync());
        Assert.Equal(2, await h.Db.TimelineEntries.CountAsync());
        Assert.Equal(new[] { "Legacy 0", "Legacy 1" }, await h.Db.TimelineEntries.OrderBy(x => x.Title).Select(x => x.Title).ToArrayAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invalid_or_foreign_selection_never_changes_project(bool foreign)
    {
        await using var h = await Host.CreateAsync(1);
        var other = new Project { Code = "OTHER", Name = "Other", OwnerId = h.Owner.Id };
        var timeline = new Timeline { Project = other, ProjectId = other.Id, Code = "OTHER", Name = "Other" };
        h.Db.Add(timeline);
        await h.Db.SaveChangesAsync();
        await AssertErrorAsync(await h.ResolveAsync(new { timelineId = foreign ? timeline.Id : Guid.Empty }),
            HttpStatusCode.BadRequest, "invalid_timeline_selection");
        await h.AssertUnresolvedAsync(2);
    }

    [Fact]
    public async Task Valid_primary_is_retained_and_readable_without_writes()
    {
        await using var h = await Host.CreateAsync(2);
        h.Project.PrimaryTimelineId = h.Timelines[1].Id;
        await h.Db.SaveChangesAsync();
        var updated = h.Project.UpdatedAtUtc;
        h.As(h.Reviewer);
        var response = await h.ResolveAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(h.Timelines[1].Id, (await response.Content.ReadFromJsonAsync<Resolution>())!.TimelineId);
        h.Db.ChangeTracker.Clear();
        Assert.Equal(updated, (await h.Db.Projects.SingleAsync()).UpdatedAtUtc);
        Assert.Equal(2, await h.Db.Timelines.CountAsync());
        await AssertErrorAsync(await h.ResolveAsync(new { timelineId = Guid.NewGuid() }),
            HttpStatusCode.BadRequest, "invalid_timeline_selection");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Read_only_collaborator_cannot_provision_adopt_or_select(int count)
    {
        await using var h = await Host.CreateAsync(count);
        h.As(h.Reviewer);
        await AssertErrorAsync(await h.ResolveAsync(), HttpStatusCode.Forbidden, "project_write_required");
        if (count > 0)
            await AssertErrorAsync(await h.ResolveAsync(new { timelineId = h.Timelines[0].Id }),
                HttpStatusCode.Forbidden, "project_write_required");
        await h.AssertUnresolvedAsync(count);
    }

    [Theory]
    [InlineData("Contributor")]
    [InlineData("Admin")]
    public async Task Existing_write_roles_can_resolve(string role)
    {
        await using var h = await Host.CreateAsync(0);
        h.As(role == "Admin" ? h.Admin : h.Contributor);
        Assert.Equal(HttpStatusCode.OK, (await h.ResolveAsync()).StatusCode);
        Assert.Single(await h.Db.Timelines.ToArrayAsync());
    }

    [Theory]
    [InlineData("anonymous", 401)]
    [InlineData("malformed", 401)]
    [InlineData("unknown", 401)]
    [InlineData("inactive", 401)]
    [InlineData("stranger", 403)]
    [InlineData("forged-admin", 403)]
    public async Task Persisted_identity_and_access_are_required_without_side_effects(string actor, int status)
    {
        await using var h = await Host.CreateAsync(0);
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        if (actor != "anonymous") h.Client.DefaultRequestHeaders.Add("X-Test-Actor", actor switch
        {
            "malformed" => "not-a-guid", "unknown" => Guid.NewGuid().ToString(),
            "inactive" => h.Inactive.Id.ToString(), _ => h.Stranger.Id.ToString()
        });
        if (actor == "forged-admin") h.Client.DefaultRequestHeaders.Add("X-Test-Admin", "true");
        Assert.Equal(status, (int)(await h.ResolveAsync()).StatusCode);
        await h.AssertUnresolvedAsync(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Foreign_or_missing_primary_is_not_treated_as_a_valid_resolution(bool foreign)
    {
        await using var h = await Host.CreateAsync(2);
        var other = new Project { Code = "OTHER", Name = "Other", OwnerId = h.Owner.Id };
        var timeline = new Timeline { Project = other, ProjectId = other.Id, Code = "OTHER", Name = "Other" };
        h.Db.Add(timeline);
        // InMemory permits an orphaned legacy reference; a cross-project reference is also invalid.
        h.Project.PrimaryTimelineId = foreign ? timeline.Id : Guid.NewGuid();
        await h.Db.SaveChangesAsync();
        await AssertErrorAsync(await h.ResolveAsync(), HttpStatusCode.Conflict, "timeline_selection_required");
        var response = await h.ResolveAsync(new { timelineId = h.Timelines[1].Id });
        Assert.Equal(h.Timelines[1].Id, (await response.Content.ReadFromJsonAsync<Resolution>())!.TimelineId);
    }

    [Fact]
    public async Task Concurrent_empty_project_resolution_creates_only_one_timeline()
    {
        await using var h = await Host.CreateAsync(0);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => h.ResolveAsync()));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var resolved = await Task.WhenAll(responses.Select(x => x.Content.ReadFromJsonAsync<Resolution>()));
        Assert.Single(resolved.Select(x => x!.TimelineId).Distinct());
        Assert.Single(await h.Db.Timelines.ToArrayAsync());
    }

    [Fact]
    public async Task Competing_initial_choices_do_not_overwrite_the_winner()
    {
        await using var h = await Host.CreateAsync(2);
        var responses = await Task.WhenAll(h.Timelines.Select(x => h.ResolveAsync(new { timelineId = x.Id })));
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
        await AssertErrorAsync(Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "timeline_already_resolved");
        Assert.Equal(2, await h.Db.Timelines.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Project_edits_with_missing_or_null_primary_preserve_existing_selection(bool explicitNull)
    {
        await using var h = await Host.CreateAsync(1);
        h.Project.PrimaryTimelineId = h.Timelines[0].Id;
        await h.Db.SaveChangesAsync();
        object payload = explicitNull ? new { name = "Edited", description = "New", primaryTimelineId = (Guid?)null }
            : new { name = "Edited", description = "New" };
        var response = await h.Client.PutAsJsonAsync($"/api/projects/{h.Project.Id}", payload);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        h.Db.ChangeTracker.Clear();
        var project = await h.Db.Projects.SingleAsync();
        Assert.Equal(h.Timelines[0].Id, project.PrimaryTimelineId);
        Assert.Equal("Edited", project.Name);
    }

    [Fact]
    public async Task Malformed_selection_is_rejected_before_any_mutation()
    {
        await using var h = await Host.CreateAsync(0);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.ResolveAsync(new { timelineId = "not-a-guid" })).StatusCode);
        await h.AssertUnresolvedAsync(0);
    }

    [Fact]
    public async Task Legacy_explicit_primary_update_remains_manager_only_and_project_scoped()
    {
        await using var h = await Host.CreateAsync(2);
        h.Project.PrimaryTimelineId = h.Timelines[0].Id;
        await h.Db.SaveChangesAsync();
        var url = $"/api/projects/{h.Project.Id}";
        var payload = new { name = "Edited", primaryTimelineId = h.Timelines[1].Id };
        h.As(h.Contributor);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.PutAsJsonAsync(url, payload)).StatusCode);
        h.As(h.Owner);
        var invalid = await h.Client.PutAsJsonAsync(url, new { name = "Invalid", primaryTimelineId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        h.Db.ChangeTracker.Clear();
        Assert.Equal(h.Timelines[0].Id, (await h.Db.Projects.SingleAsync()).PrimaryTimelineId);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(url, payload)).StatusCode);
        h.Db.ChangeTracker.Clear();
        Assert.Equal(h.Timelines[1].Id, (await h.Db.Projects.SingleAsync()).PrimaryTimelineId);
        Assert.Equal(2, await h.Db.Timelines.CountAsync());
        Assert.Equal(2, await h.Db.TimelineEntries.CountAsync());
    }

    private sealed record Resolution(Guid ProjectId, Guid TimelineId);
    private static async Task<JsonElement> AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string error)
    {
        Assert.Equal(status, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(error, body.GetProperty("error").GetString());
        return body;
    }

    private sealed class Host : IAsyncDisposable
    {
        private readonly WebApplication app;
        public ProjectTimelineDbContext Db { get; }
        public HttpClient Client { get; private set; } = null!;
        public User Owner { get; } = Actor("Owner");
        public User Contributor { get; } = Actor("Contributor");
        public User Reviewer { get; } = Actor("Reviewer");
        public User Stranger { get; } = Actor("Stranger");
        public User Admin { get; } = Actor("Admin");
        public User Inactive { get; } = Actor("Inactive");
        public Project Project { get; } = new() { Code = "LEGACY", Name = "Legacy" };
        public List<Timeline> Timelines { get; } = [];

        private Host()
        {
            var options = new DbContextOptionsBuilder<ProjectTimelineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
            Db = new(options);
            // No Program startup, configuration sources, live DB, migrations, storage, or model calls.
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Services.AddRouting();
            builder.Services.AddAuthentication("Test").AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, HeaderAuthentication>("Test", _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddScoped(_ => new ProjectTimelineDbContext(options));
            builder.Services.AddScoped<ProjectAuthorization>();
            builder.Services.AddScoped<ProjectTimelineProvisioning>();
            app = builder.Build();
            app.UseRouting();
            app.UseAuthentication();
            app.Use(async (context, next) =>
            {
                if (context.Request.Headers.ContainsKey("X-Test-Admin") && context.User.Identity is ClaimsIdentity identity)
                    identity.AddClaim(new Claim(ClaimTypes.Role, "Admin"));
                await next();
            });
            app.UseAuthorization();
            app.MapProjectTimelines();
        }

        public static async Task<Host> CreateAsync(int count)
        {
            var h = new Host();
            var consultant = new UserRole { RoleName = "Consultant" };
            foreach (var user in new[] { h.Owner, h.Contributor, h.Reviewer, h.Stranger, h.Inactive }) user.UserRole = consultant;
            h.Admin.UserRole = new UserRole { RoleName = "Admin" };
            h.Inactive.IsActive = false;
            h.Project.Owner = h.Owner;
            h.Project.OwnerId = h.Owner.Id;
            h.Project.Participants.Add(new ProjectParticipant { User = h.Contributor, ProjectRoleName = "Contributor" });
            h.Project.Participants.Add(new ProjectParticipant { User = h.Reviewer, ProjectRoleName = "Reviewer" });
            h.Db.AddRange(h.Project, h.Stranger, h.Admin, h.Inactive);
            for (var i = 0; i < count; i++)
            {
                var timeline = new Timeline { Project = h.Project, Code = $"T{i}", Name = $"Legacy {i}" };
                h.Timelines.Add(timeline);
                h.Db.Add(new TimelineEntry { Timeline = timeline, Author = h.Owner, Title = $"Legacy {i}", Content = "Keep this evidence", EntryNumber = 1 });
            }
            await h.Db.SaveChangesAsync();
            await h.app.StartAsync();
            h.Client = h.app.GetTestClient();
            h.As(h.Owner);
            return h;
        }

        public void As(User user)
        {
            Client.DefaultRequestHeaders.Remove("X-Test-Actor");
            Client.DefaultRequestHeaders.Add("X-Test-Actor", user.Id.ToString());
        }

        public Task<HttpResponseMessage> ResolveAsync(object? body = null) => body is null
            ? Client.PostAsync($"/api/projects/{Project.Id}/timeline/resolve", null)
            : Client.PostAsJsonAsync($"/api/projects/{Project.Id}/timeline/resolve", body);

        public async Task AssertUnresolvedAsync(int timelines)
        {
            Db.ChangeTracker.Clear();
            var project = await Db.Projects.SingleAsync(x => x.Id == Project.Id);
            Assert.Null(project.PrimaryTimelineId);
            Assert.Equal(Project.UpdatedAtUtc, project.UpdatedAtUtc);
            Assert.Equal(timelines, await Db.Timelines.CountAsync());
            Assert.Equal(Timelines.Count, await Db.TimelineEntries.CountAsync());
            Assert.Empty(await Db.TimelineFactJobs.ToArrayAsync());
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
            await Db.DisposeAsync();
        }

        private static User Actor(string name) => new() { Email = $"{name}@example.test", DisplayName = name };
    }
}
