using System.Net;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks evidence search limits and request-local authorization.</summary>
public sealed partial class IndependentIsolatedFactProbes
{
    /// <summary>Checks the ten-per-search limit, forty unique results, and exclusion of evidence after the entry anchor.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Searches_use_entry_anchor_and_bounded_returned_evidence(bool clarify)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await Seed(f, true);
        var options = Options(f);
        var wire = new Wire();
        await using var host = new Host(options, f.Actor.Id, wire);
        if (clarify)
            await MakeConflict(host, fact);

        // This fact matches the query but sits strictly after the draft's anchor.
        await f.NewSourceAsync();
        var future = await f.AcceptAsync("Alice orchard item00.", "alice");
        wire.Searches = 4;
        wire.Queries = ["orchard", "harbor", "summit", "meadow"];
        var boundary = wire.Requests.Count;

        var outcome = await Ok(await host.Post(fact, clarify ? "Current clarification." : null));
        Assert.Equal("Conflict", outcome.GetProperty("status").GetString());
        Assert.Equal(4, wire.Returned.Count);
        Assert.All(wire.Returned, ids => Assert.Equal(10, ids.Length));
        Assert.Equal(40, wire.Returned.SelectMany(x => x).Distinct().Count());
        Assert.DoesNotContain(future.Id, wire.Returned.SelectMany(x => x));
        var expected = await f.Db.TimelineFacts.AsNoTracking().Where(x => x.EntryId != fact.EntryId && x.EntryId != future.EntryId).ToArrayAsync();
        for (var i = 0; i < 4; i++)
            Assert.Equal(expected.Where(x => x.Claim.Contains(wire.Queries[i], StringComparison.Ordinal))
                .OrderBy(x => x.Id).Take(10).Select(x => x.Id), wire.Returned[i]);

        var initial = wire.Requests[boundary + (clarify ? 1 : 0)]["messages"]!.AsArray();
        Assert.Equal(2, initial.Count);
        Assert.DoesNotContain("orchard item", initial[1]!["content"]!.GetValue<string>());

        // Effective and in scope is insufficient: this operation must actually return the ID.
        wire.Searches = 1;
        wire.Queries = ["harbor"];
        wire.Target = expected.First(x => x.Claim.Contains("orchard", StringComparison.Ordinal)).Id;
        var before = await Hash(options);
        using var rejected = await host.Post(fact, "No implicit identifier authorization.");
        Assert.Equal(HttpStatusCode.BadGateway, rejected.StatusCode);
        Assert.Equal(ProviderError, await rejected.Content.ReadAsStringAsync());
        Assert.Equal(before, await Hash(options));
    }
}
