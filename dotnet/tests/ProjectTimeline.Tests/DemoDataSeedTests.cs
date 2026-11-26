using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class DemoDataSeedTests
{
    private static ProjectTimelineDbContext Context() => new(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task Explicit_demo_creates_one_authorized_project_without_provider_jobs_and_is_repeatable()
    {
        await using var db = Context();
        var admin = new User { Email = "x.arrieta@ibernova.com", DisplayName = "Admin", UserRole = new UserRole { RoleName = "Admin" } };
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        await DemoDataBootstrap.SeedAsync(db, true, default);
        await DemoDataBootstrap.SeedAsync(db, true, default);
        var project = await db.Projects.Include(x => x.Participants).SingleAsync();
        var timeline = await db.Timelines.SingleAsync();
        Assert.Empty(await db.TimelineEntries.ToListAsync());
        Assert.Equal(admin.Id, project.OwnerId);
        Assert.Equal(timeline.Id, project.PrimaryTimelineId);
        Assert.Contains(project.Participants, p => p.UserId == admin.Id && p.ProjectRoleName == "Creator");
        Assert.Empty(await db.TimelineFactJobs.ToListAsync());
        Assert.True(await new ProjectAuthorization(db).CanReadAsync(project.Id, admin.Id, false));
    }

    [Fact]
    public async Task Disabled_demo_and_missing_admin_do_not_create_data()
    {
        await using var db = Context();
        await DemoDataBootstrap.SeedAsync(db, false, default);
        await DemoDataBootstrap.SeedAsync(db, true, default);
        Assert.Empty(await db.Projects.ToListAsync());
        Assert.Empty(await db.Timelines.ToListAsync());
        Assert.Empty(await db.TimelineEntries.ToListAsync());
        Assert.Empty(await db.TimelineFactJobs.ToListAsync());
    }

    [Theory]
    [InlineData(false, true, "Admin")]
    [InlineData(true, false, "Admin")]
    [InlineData(true, true, "Consultant")]
    public async Task Demo_requires_opt_in_and_existing_active_admin(bool enabled, bool active, string role)
    {
        await using var db = Context();
        var user = new User { Email = "x.arrieta@ibernova.com", DisplayName = "Existing",
            PasswordHash = "unchanged-hash", IsActive = active, UserRole = new UserRole { RoleName = role } };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        await DemoDataBootstrap.SeedAsync(db, enabled, default);
        Assert.Empty(await db.Projects.ToListAsync());
        Assert.Empty(await db.Timelines.ToListAsync());
        Assert.Empty(await db.TimelineEntries.ToListAsync());
        Assert.Empty(await db.TimelineFactJobs.ToListAsync());
        var saved = await db.Users.Include(x => x.UserRole).SingleAsync();
        Assert.Equal("unchanged-hash", saved.PasswordHash);
        Assert.Equal(active, saved.IsActive);
        Assert.Equal(role, saved.UserRole.RoleName);
    }

    [Fact]
    public async Task Existing_project_code_is_never_modified_or_adopted()
    {
        await using var db = Context();
        var admin = new User { Email = "x.arrieta@ibernova.com", DisplayName = "Admin", UserRole = new UserRole { RoleName = "Admin" } };
        db.Add(new Project { Code = DemoDataBootstrap.ProjectCode, Name = "Existing", Owner = admin });
        await db.SaveChangesAsync();
        await DemoDataBootstrap.SeedAsync(db, true, default);
        Assert.Equal("Existing", (await db.Projects.SingleAsync()).Name);
        Assert.Empty(await db.Timelines.ToListAsync());
        Assert.Empty(await db.TimelineEntries.ToListAsync());
        Assert.Empty(await db.TimelineFactJobs.ToListAsync());
    }
}
