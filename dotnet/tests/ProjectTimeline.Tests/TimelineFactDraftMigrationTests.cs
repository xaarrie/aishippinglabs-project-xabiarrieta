using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Protects draft status, migration provenance, and visibility across search and review APIs.</summary>
public sealed class TimelineFactDraftMigrationTests
{
    /// <summary>Checks both the CLR draft default and the persisted status mapping.</summary>
    [Fact]
    public void New_fact_defaults_to_draft_and_model_persists_its_status()
    {
        var property = typeof(TimelineFact).GetProperty("Status");
        Assert.NotNull(property);
        Assert.Equal("Draft", property.GetValue(new TimelineFact()));
        using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        Assert.NotNull(db.Model.FindEntityType(typeof(TimelineFact))!.FindProperty("Status"));
    }

    /// <summary>Checks the generated upgrade script for provenance preservation and the downgrade for an explicit refusal.</summary>
    [Fact]
    public void Offline_migration_preserves_provenance_and_fails_closed_on_down()
    {
        using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused", x => x.MigrationsAssembly("ProjectTimeline.Database")).Options);
        Assert.False(db.Database.HasPendingModelChanges());
        var migrations = db.GetService<IMigrationsAssembly>();
        Assert.Equal("20261026000400_FactClarificationAudit", migrations.Migrations.Keys.Last());
        // Generate both scripts without opening a database connection or applying either migration.
        var migrator = db.GetService<IMigrator>();
        var up = migrator.GenerateScript("20261026000100_ExtractionGenerationFeedback", "20261026000200_PersistedFactDrafts");
        var down = migrator.GenerateScript("20261026000200_PersistedFactDrafts", "20261026000100_ExtractionGenerationFeedback");
        Assert.Contains("CASE WHEN \"Valid\" THEN 'Accepted' ELSE 'Invalidated' END", up);
        Assert.Contains("identity or provenance collision", up);
        Assert.Contains("a.\"Id\", p.\"EntryId\", p.\"Id\", a.\"Id\"", up);
        Assert.Contains("p.\"ClarificationEvidence\", 'Draft'", up);
        Assert.Contains("r.\"Status\" = 'Accepted'", up);
        Assert.Contains("CK_TimelineEntryFacts_Status", up);
        Assert.DoesNotContain("DELETE FROM \"TimelineFactInvalidations\"", up);
        Assert.DoesNotContain("UPDATE \"TimelineFactProposals\"", up);
        Assert.DoesNotContain("UPDATE \"TimelineFactJobs\"", up);
        Assert.Contains("RAISE EXCEPTION", down);
        Assert.DoesNotContain("DROP COLUMN", down);
        Assert.DoesNotContain("DROP TABLE", down);
    }

    /// <summary>Checks that search and direct fetch admit only accepted facts from the seeded provenance.</summary>
    [Theory]
    [InlineData("Accepted", true)]
    [InlineData("Draft", false)]
    [InlineData("Conflict", false)]
    [InlineData("Invalidated", false)]
    public async Task Search_requires_accepted_status_and_original_provenance(string status, bool expected)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        Assert.Equal("Accepted", fact.Status); // Legacy accepted-proposal path still promotes its addition.
        await using (var raw = f.Unguarded())
        {
            var stored = await raw.Set<TimelineFact>().SingleAsync();
            stored.Status = status;
            stored.Valid = status != "Invalidated";
            await raw.SaveChangesAsync();
        }
        var hits = await f.Search.SearchAsync("alice");
        Assert.Equal(expected, hits.Any(x => x.Id == fact.Id));
        Assert.Equal(expected, (await f.Search.FetchAsync([fact.Id])).Any());
    }

    /// <summary>Checks that legacy acceptance links an invalidation to its replacement and rejects a direct status rewrite.</summary>
    [Fact]
    public async Task Legacy_acceptance_invalidates_atomically_and_cannot_forge_status()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var original = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var revision = await f.Db.Timelines.Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync();
        var service = new TimelineFactService(f.Db);
        var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, revision,
            new([new("Bob owns testing.", "bob", "Person", "Bob owns testing.")], [new(original.Id, "Correction", 0)], []));
        await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false);
        await f.Db.Entry(original).ReloadAsync();
        var replacement = await f.Db.TimelineFacts.SingleAsync(x => x.EntryId == f.Entry.Id);
        Assert.Equal("Invalidated", original.Status);
        Assert.False(original.Valid);
        Assert.Equal(replacement.Id, original.InvalidatedByFactId);
        Assert.Equal("Accepted", replacement.Status);
        replacement.Status = "Draft";
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.Db.SaveChangesAsync());
    }

    /// <summary>Shows draft and conflict rows as pending without treating them as active or allowing acceptance.</summary>
    [Theory]
    [InlineData("Draft")]
    [InlineData("Conflict")]
    public async Task Pending_rows_are_visible_without_legacy_active_or_reconciled_claims(string status)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
        var review = await f.PrepareAsync("Alice owns delivery.", "alice");
        var generated = await f.Db.TimelineFactProposals.SingleAsync(x => x.Status == "Generated");
        var addition = await f.Db.TimelineFactAdditions.SingleAsync(x => x.ProposalId == generated.Id);
        await using (var raw = f.Unguarded())
        {
            raw.Add(new TimelineFact { Id = addition.Id, EntryId = f.Entry.Id, CreationReviewId = generated.Id, AdditionId = addition.Id,
                Claim = addition.Claim, EntityKey = addition.EntityKey, EntityType = addition.EntityType,
                SourceQuote = addition.SourceQuote, SourceKind = addition.SourceKind, SourceFingerprint = generated.SourceFingerprint,
                ClarificationEvidence = generated.ClarificationEvidence, Status = status });
            await raw.SaveChangesAsync();
        }
        var api = new TimelineFactApplication(f.Db, () => throw new Exception("No model call expected"));
        var state = await api.ReadAsync(f.Entry.Id, f.Actor.Id, false);
        Assert.Equal("Pending", state.LifecycleState);
        Assert.False(state.CanEdit);
        Assert.False(state.CanGenerate);
        Assert.False(state.CanRegenerate);
        Assert.Empty(state.Facts);
        Assert.Equal(status, Assert.Single(state.PendingFacts!).Status);
        Assert.Contains(state.Proposals, p => p.ProposalId == generated.Id && p.State == "Generated");
        Assert.Equal("Pending", (await api.ReadClarificationsAsync(f.Entry.Id, f.Actor.Id, false)).LifecycleState);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => api.PlanAsync(f.Entry.Id, f.Actor.Id, false, new(null, [])));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => api.AcceptAsync(f.Entry.Id, review.Id, f.Actor.Id, false));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => api.AcceptAsync(f.Entry.Id, generated.Id, f.Actor.Id, false));
        Assert.Empty(await f.Search.SearchAsync("alice"));
        Assert.Equal("Pending", (await f.Db.TimelineFactProposals.AsNoTracking().SingleAsync(x => x.Id == review.Id)).Status);
    }
}
