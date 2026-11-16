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
public sealed partial class IndependentIsolatedFactProbes
{
    const string ProviderError = "{\"error\":\"Fact provider unavailable. Retry later; no facts were accepted.\"}";
    const string ConflictError = "{\"error\":\"Fact state changed or clarification is incomplete. Refresh and regenerate the proposal.\"}";
    static DbContextOptions<ProjectTimelineDbContext> Options(TimelineFactReviewFixture f) => (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
    static async Task<string> Hash(DbContextOptions<ProjectTimelineDbContext> o) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(o, true))));
    static async Task<TimelineFact> Seed(TimelineFactReviewFixture f, bool many = false)
    {
        var claims = many ? new[] { "orchard", "harbor", "summit", "meadow" }.SelectMany(g => Enumerable.Range(0, 11).Select(i => $"Alice {g} item{i:D2}.")).ToArray() : new[] { "Alice owns delivery.", "Alice coordinates testing." };
        f.Entry.Content += "\n" + string.Join("\n", claims); await f.Db.SaveChangesAsync();
        var revision = await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync(); var service = new TimelineFactService(f.Db);
        var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, revision, new(claims.Select(c => new TimelineFactCandidate(c, "alice", "Person", c)).ToArray(), [], []));
        await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false); await f.NewSourceAsync();
        if (!many) { await f.AcceptAsync("Alice owns delivery.", "alice"); await f.NewSourceAsync(); }
        var options = Options(f); var worker = new TimelineFactProcessing(() => new(options), new PendingGenerationProvider());
        var id = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false); Assert.Equal("Completed", await worker.ProcessAsync(id, "independent"));
        f.Db.ChangeTracker.Clear(); return await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id);
    }
    static async Task<JsonElement> Ok(HttpResponseMessage response)
    { using (response) { var text = await response.Content.ReadAsStringAsync(); Assert.True(response.StatusCode == HttpStatusCode.OK, text); return JsonSerializer.Deserialize<JsonElement>(text); } }
    static async Task MakeConflict(Host host, TimelineFact fact) => await Ok(await host.Post(fact, null));
}
