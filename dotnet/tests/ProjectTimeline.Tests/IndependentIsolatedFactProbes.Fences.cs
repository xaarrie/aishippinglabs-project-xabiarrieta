using System.Net;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;
using Xunit;
namespace ProjectTimeline.Tests;
public sealed partial class IndependentIsolatedFactProbes
{
    // S2,S5: emitted-but-uncited rows/sources, source, authorization and generation rechecked by both callers.
    [Theory]
    [InlineData(false, "uncited-fact")] [InlineData(true, "uncited-fact")]
    [InlineData(false, "uncited-source")] [InlineData(true, "uncited-source")]
    [InlineData(false, "permission")] [InlineData(true, "permission")]
    [InlineData(false, "source")] [InlineData(true, "source")]
    [InlineData(false, "provenance")] [InlineData(true, "provenance")]
    public async Task Concurrent_change_rejects_without_extra_persistence(bool clarify, string change)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync(); var fact = await Seed(f); var options = Options(f); var wire = new Wire();
        await using var host = new Host(options, f.Actor.Id, wire); if (clarify) await MakeConflict(host, fact);
        string? after = null;
        wire.BeforeFinal = async () => {
            await using var raw = f.Unguarded(); var ids = wire.Returned.SelectMany(x => x).ToArray(); Assert.Equal(3, ids.Length);
            Assert.NotEqual(ids[0], ids[1]); // Final response cites only ids[0].
            if (change == "uncited-fact") (await raw.Set<TimelineFact>().SingleAsync(x => x.Id == ids[1])).Version = Guid.NewGuid();
            if (change == "uncited-source") { var other = await raw.Set<TimelineFact>().SingleAsync(x => x.Id == ids[1]); (await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == other.EntryId)).Content += " changed"; }
            if (change == "source") (await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == fact.EntryId)).Content += " changed";
            if (change == "permission") (await raw.Set<User>().SingleAsync(x => x.Id == f.Actor.Id)).IsActive = false;
            if (change == "provenance") (await raw.Set<TimelineFactJob>().SingleAsync(x => x.Id == fact.CreationReviewId)).ExtractionResultHash = "corrupt";
            await raw.SaveChangesAsync(); after = await Hash(options);
        };
        using var response = await host.Post(fact, clarify ? "Current explanation." : null);
        Assert.Equal(change == "permission" ? HttpStatusCode.Forbidden : HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(change == "permission" ? "" : ConflictError, await response.Content.ReadAsStringAsync());
        Assert.NotNull(after); Assert.Equal(after, await Hash(options));
    }
}
