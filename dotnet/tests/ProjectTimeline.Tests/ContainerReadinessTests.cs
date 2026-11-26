using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class ContainerReadinessTests
{
    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    public async Task Readiness_reports_database_availability(bool available, HttpStatusCode expected)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseTestServer();
        builder.Services.AddRouting();
        await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase("PRIVATE_DATABASE_" + Guid.NewGuid()).Options);
        if (!available) await db.DisposeAsync();
        var app = builder.Build();
        // A disposed context exercises the exception boundary without a real external database.
        app.MapGet("/health/ready", (CancellationToken ct) => ContainerReadiness.CheckAsync(db, ct));
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(available ? "ready" : "not ready", await response.Content.ReadAsStringAsync());
        await app.DisposeAsync();
    }
}
