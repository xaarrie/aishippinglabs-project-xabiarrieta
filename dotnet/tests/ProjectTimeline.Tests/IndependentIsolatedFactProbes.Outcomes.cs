using System.Net;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;
using Xunit;
namespace ProjectTimeline.Tests;
public sealed partial class IndependentIsolatedFactProbes
{
    static async Task AssertAccepted(DbContextOptions<ProjectTimelineDbContext> options, TimelineFact fact, string first, string current, Host host)
    {
        await using var db = new ProjectTimelineDbContext(options);
        var attempts = await db.Set<TimelineFactClarificationAttempt>().AsNoTracking().ToArrayAsync();
        Assert.Equal(3, attempts.Length); Assert.Contains(attempts, a => a.Explanation == first && a.Changed);
        Assert.Contains(attempts, a => a.Explanation == current && !a.Changed);
        Assert.Equal(2, await db.Set<TimelineFactClarificationRevision>().CountAsync());
        Assert.Equal(1, await db.TimelineFactJobs.CountAsync(x => x.FactId == fact.Id && x.Kind == "Embedding"));
        Assert.Equal("Accepted", (await db.TimelineEntries.SingleAsync(x => x.Id == fact.EntryId)).Status);
        Assert.Single(await db.TimelineFacts.Where(x => x.InvalidatedByFactId == fact.Id && x.InvalidationClarificationRevisionId != null).ToArrayAsync());
        using var read = await host.Client.GetAsync($"/api/entries/{fact.EntryId}/facts");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode); Assert.Contains(fact.Id.ToString(), await read.Content.ReadAsStringAsync());
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Unauthenticated_operation_never_calls_provider_or_mutates(bool clarify)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync(); var fact = await Seed(f); var wire = new Wire(); var options = Options(f);
        await using var host = new Host(options, f.Actor.Id, wire); if (clarify) await MakeConflict(host, fact);
        var count = wire.Requests.Count; var before = await Hash(options); host.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        using var response = await host.Post(fact, clarify ? "Untrusted request" : null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode); Assert.Equal("", await response.Content.ReadAsStringAsync());
        Assert.Equal(count, wire.Requests.Count); Assert.Equal(before, await Hash(options));
    }
}
