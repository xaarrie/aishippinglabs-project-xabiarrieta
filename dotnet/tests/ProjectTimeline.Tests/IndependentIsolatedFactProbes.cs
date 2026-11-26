using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises native fact reconciliation and clarification through isolated HTTP and provider fixtures.</summary>
public sealed partial class IndependentIsolatedFactProbes
{
    /// <summary>Expected safe response when the scripted provider result is rejected.</summary>
    const string ProviderError = "{\"error\":\"Fact provider unavailable. Retry later; no facts were accepted.\"}";

    /// <summary>Expected response when the operation can no longer act on the current fact state.</summary>
    const string ConflictError = "{\"error\":\"Fact state changed or clarification is incomplete. Refresh and regenerate the proposal.\"}";

    /// <summary>Gets the fixture's options so independently created contexts use the same store.</summary>
    static DbContextOptions<ProjectTimelineDbContext> Options(TimelineFactReviewFixture f) =>
        (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();

    /// <summary>Hashes the serialized persisted state for before-and-after comparisons.</summary>
    static async Task<string> Hash(DbContextOptions<ProjectTimelineDbContext> o) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(o, true))));

    /// <summary>Seeds accepted history followed by a generated draft that anchors reconciliation.</summary>
    static async Task<TimelineFact> Seed(TimelineFactReviewFixture f, bool many = false)
    {
        // In the large fixture, each search group has one more match than the per-query limit.
        var claims = many
            ? new[] { "orchard", "harbor", "summit", "meadow" }
                .SelectMany(g => Enumerable.Range(0, 11).Select(i => $"Alice {g} item{i:D2}.")).ToArray()
            : new[] { "Alice owns delivery.", "Alice coordinates testing." };
        f.Entry.Content += "\n" + string.Join("\n", claims);
        await f.Db.SaveChangesAsync();

        var revision = await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        var service = new TimelineFactService(f.Db);
        var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, revision,
            new(claims.Select(c => new TimelineFactCandidate(c, "alice", "Person", c)).ToArray(), [], []));
        await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false);
        await f.NewSourceAsync();
        if (!many)
        {
            await f.AcceptAsync("Alice owns delivery.", "alice");
            await f.NewSourceAsync();
        }

        var options = Options(f);
        var worker = new TimelineFactProcessing(() => new(options), new PendingGenerationProvider());
        var id = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
        Assert.Equal("Completed", await worker.ProcessAsync(id, "independent"));

        f.Db.ChangeTracker.Clear();
        return await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id);
    }

    /// <summary>Reads and disposes a successful JSON response, surfacing its body when the status is unexpected.</summary>
    static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, text);
            return JsonSerializer.Deserialize<JsonElement>(text);
        }
    }

    /// <summary>Runs initial reconciliation with the fixture's default conflict decision.</summary>
    static async Task MakeConflict(Host host, TimelineFact fact) => await Ok(await host.Post(fact, null));
}
