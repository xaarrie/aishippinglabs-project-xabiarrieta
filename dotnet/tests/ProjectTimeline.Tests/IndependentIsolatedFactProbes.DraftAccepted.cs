using System.Net;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Covers the successful native draft acceptance path and its replay guard.</summary>
public sealed partial class IndependentIsolatedFactProbes
{
    /// <summary>Checks acceptance after a search with or without matches, then verifies replay leaves persisted state unchanged.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_draft_acceptance_requires_search_and_preserves_other_facts(bool empty)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await Seed(f);
        var options = Options(f);
        var wire = new Wire { State = "Accepted", Queries = [empty ? "nonexistentlexeme" : "Alice"] };
        await using var host = new Host(options, f.Actor.Id, wire);
        var result = await Ok(await host.Post(fact, null));
        Assert.Equal(fact.Id, result.GetProperty("factId").GetGuid());
        Assert.Equal("Accepted", result.GetProperty("status").GetString());
        Assert.Equal(2, wire.Requests.Count);
        Assert.Single(wire.Returned);
        Assert.Equal(empty ? 0 : 3, wire.Returned[0].Length);

        await using var db = new ProjectTimelineDbContext(options);
        Assert.Equal(4, await db.TimelineFacts.CountAsync(x => x.Valid && x.Status == "Accepted"));
        Assert.Empty(await db.Set<TimelineFactClarificationAttempt>().ToArrayAsync());
        Assert.Single(await db.TimelineFactJobs.Where(x => x.FactId == fact.Id && x.Kind == "Embedding").ToArrayAsync());

        // A replay must not make another provider call or add any durable changes.
        var before = await Hash(options);
        using var replay = await host.Post(fact, null);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        Assert.Equal(ConflictError, await replay.Content.ReadAsStringAsync());
        Assert.Equal(2, wire.Requests.Count);
        Assert.Equal(before, await Hash(options));
    }
}
