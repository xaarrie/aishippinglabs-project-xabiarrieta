using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
namespace ProjectTimeline.Tests;
public sealed partial class IndependentIsolatedFactProbes
{
    sealed class Host : IAsyncDisposable
    {
        readonly WebApplication app; readonly HttpClient provider; public readonly HttpClient Client;
        public Host(DbContextOptions<ProjectTimelineDbContext> options, Guid actor, Wire wire)
        {
            provider = new(wire); var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer(); builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Test", _ => { });
            builder.Services.AddAuthorization(); builder.Services.AddRouting(); builder.Services.AddScoped(_ => new ProjectTimelineDbContext(options));
            builder.Services.AddSingleton(new ProjectTimeline.BusinessLogic.TimelineFactProcessing(() => new(options), new PendingGenerationProvider()));
            builder.Services.AddScoped(sp => new TimelineFactApplication(sp.GetRequiredService<ProjectTimelineDbContext>(),
                () => throw new InvalidOperationException("Unexpected legacy route"), null, () => new CustomOpenAIClient("offline-test", provider)));
            app = builder.Build(); app.UseRouting(); app.UseAuthentication(); app.UseAuthorization(); app.UseTimelineFactBodyBounds(); app.MapTimelineFacts();
            app.StartAsync().GetAwaiter().GetResult(); Client = app.GetTestClient(); Client.DefaultRequestHeaders.Add("X-Test-Actor", actor.ToString());
        }
        public Task<HttpResponseMessage> Post(TimelineFact fact, string? explanation) => Client.PostAsync($"/api/entries/{fact.EntryId}/fact-reconciliation/{fact.Id}" + (explanation is null ? "" : "/clarify"),
            explanation is null ? null : new StringContent(JsonSerializer.Serialize(new { explanation }), Encoding.UTF8, "application/json"));
        public async ValueTask DisposeAsync() { Client.Dispose(); provider.Dispose(); await app.DisposeAsync(); }
    }
}
