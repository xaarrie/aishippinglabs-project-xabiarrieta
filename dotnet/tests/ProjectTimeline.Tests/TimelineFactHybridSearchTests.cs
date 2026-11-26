using Microsoft.EntityFrameworkCore;
using Pgvector;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests hybrid retrieval and its evidence fences in memory, plus PostgreSQL SQL translation without execution.</summary>
public sealed class TimelineFactHybridSearchTests
{
    /// <summary>Adds a test-only vector conversion to the in-memory model, which omits the production vector column.</summary>
    public sealed class VectorModelCustomizer(Microsoft.EntityFrameworkCore.Infrastructure.ModelCustomizerDependencies dependencies)
        : Microsoft.EntityFrameworkCore.Infrastructure.ModelCustomizer(dependencies)
    {
        /// <summary>Applies normal mappings and adds a JSON conversion for the fixture's vectors.</summary>
        public override void Customize(ModelBuilder builder, DbContext context)
        {
            base.Customize(builder, context);
            builder.Entity<TimelineFact>().Property(x => x.Embedding).HasConversion(
                value => System.Text.Json.JsonSerializer.Serialize(value!.ToArray(), (System.Text.Json.JsonSerializerOptions?)null),
                value => new Vector(System.Text.Json.JsonSerializer.Deserialize<float[]>(value, (System.Text.Json.JsonSerializerOptions?)null)!));
        }
    }

    /// <summary>Seeds an isolated timeline whose fact vectors can be persisted and queried in memory.</summary>
    private sealed class HybridFixture : IAsyncDisposable
    {
        private readonly string database = Guid.NewGuid().ToString();
        private readonly Microsoft.EntityFrameworkCore.Storage.InMemoryDatabaseRoot root = new();

        /// <summary>Guarded context with the fixture's vector conversion.</summary>
        public ProjectTimelineDbContext Db { get; }

        /// <summary>Ordinary user who owns the project and authored the entry.</summary>
        public User Actor { get; } = new() { Email = "hybrid@example.test", DisplayName = "Author", PasswordHash = "test" };

        /// <summary>Project used to delimit information searches.</summary>
        public Project Project { get; } = new() { Code = "H", Name = "Hybrid" };

        /// <summary>Timeline containing the facts under test.</summary>
        public Timeline Timeline { get; } = new() { Code = "T", Name = "Timeline" };

        /// <summary>Original entry providing the literal evidence for accepted fixtures.</summary>
        public TimelineEntry Entry { get; } = new() { EntryNumber = 1, Title = "Source", Content = "Alice owns delivery." };

        /// <summary>Opens a fresh in-memory store with the custom vector mapping.</summary>
        private HybridFixture() => Db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(database, root)
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer, VectorModelCustomizer>().Options);

        /// <summary>Opens the same store without write guards for seeding vectors or simulating competing changes.</summary>
        public DbContext Unguarded() => new(new DbContextOptionsBuilder().UseInMemoryDatabase(database, root).UseModel(Db.Model).Options);

        /// <summary>Persists the role, actor, project, timeline, and source with their normal relationships.</summary>
        public static async Task<HybridFixture> CreateAsync()
        {
            var f = new HybridFixture();
            f.Project.OwnerId = f.Actor.Id;
            f.Timeline.ProjectId = f.Project.Id;
            f.Entry.TimelineId = f.Timeline.Id;
            f.Entry.AuthorId = f.Actor.Id;
            var role = new UserRole { RoleName = "User" };
            f.Actor.UserRole = role;
            f.Actor.IDUserRole = role.Id;
            f.Db.AddRange(role, f.Actor, f.Project, f.Timeline, f.Entry);
            await f.Db.SaveChangesAsync();
            return f;
        }

        /// <summary>Creates a fact through regular proposal preparation and acceptance and returns the saved result.</summary>
        public async Task<TimelineFact> AcceptAsync(string quote, string entity)
        {
            var scope = new TimelineFactScope(Project.Id, Timeline.Id, Entry.Id);
            var service = new TimelineFactService(Db);
            var revision = await Db.Timelines.Select(x => x.FactRevision).SingleAsync();
            var proposal = await service.PrepareAsync(scope, Actor.Id, false, revision,
                new([new(quote, entity, "Person", quote)], [], []));
            await service.AcceptAsync(scope, proposal.Id, Actor.Id, false);
            return await Db.TimelineFacts.SingleAsync(x => x.CreationReviewId == proposal.Id);
        }

        /// <summary>Disposes the fixture's guarded context.</summary>
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    /// <summary>Counts embedding operations and lets the script produce a vector, error, or concurrent mutation.</summary>
    private sealed class Embeddings(Func<CancellationToken, Task<float[]>> run) : ICustomEmbeddingClient
    {
        /// <summary>Number of embedding invocations, including failures.</summary>
        public int Calls { get; private set; }

        /// <summary>Records the call and passes its cancellation token to the script.</summary>
        public Task<float[]> EmbedAsync(string input, CancellationToken ct)
        {
            Calls++;
            return run(ct);
        }
    }

    /// <summary>Returns a 1,536-element unit vector for deterministic similarity fixtures.</summary>
    private static float[] Vector()
    {
        var values = new float[1536];
        values[0] = 1;
        return values;
    }

    /// <summary>Scopes information search to the fixture's timeline and the supplied or default actor.</summary>
    private static TimelineFactInformationSearch Search(HybridFixture f, Guid? actor = null) =>
        new(f.Db, new(f.Project.Id, f.Timeline.Id), actor ?? f.Actor.Id, false);

    /// <summary>Seeds a fact's vector and model directly without invoking an embedding provider.</summary>
    private static async Task Embed(HybridFixture f, Guid id, string model = "text-embedding-3-small")
    {
        await using var raw = f.Unguarded();
        var fact = await raw.Set<TimelineFact>().SingleAsync(x => x.Id == id);
        fact.Embedding = new Vector(Vector());
        fact.EmbeddingModel = model;
        await raw.SaveChangesAsync();
    }

    /// <summary>Checks that a query with no lexical hit still finds a matching vector through the hybrid path only.</summary>
    [Fact]
    public async Task VectorOnlyHitIsRetrievedButLegacySearchRemainsLexical()
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await Embed(f, fact.Id);
        var client = new Embeddings(_ => Task.FromResult(Vector()));
        var result = await Search(f).SearchHybridAsync("shipping accountability", client);
        Assert.Equal(fact.Id, Assert.Single(result.Facts).Id);
        Assert.Equal(1, client.Calls);
        Assert.Empty((await Search(f).SearchAsync("shipping accountability")).Facts);
        Assert.DoesNotContain(result.Coverage.Warnings, x => x.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Checks that missing or incompatible stored vectors preserve lexical hits and explain incomplete coverage.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("model")]
    public async Task MissingOrIncompatibleVectorsRetainLexicalHitsWithWarning(string kind)
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        if (kind == "model") await Embed(f, fact.Id, "incompatible-model");
        var result = await Search(f).SearchHybridAsync("Alice", new Embeddings(_ => Task.FromResult(Vector())));
        Assert.Equal(fact.Id, Assert.Single(result.Facts).Id);
        Assert.Contains(result.Coverage.Warnings, x => x.Contains("vector coverage", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Checks sanitized lexical fallback when query embedding is unavailable or returns an invalid vector.</summary>
    [Theory]
    [InlineData("absent")]
    [InlineData("provider")]
    [InlineData("zero")]
    [InlineData("dimension")]
    [InlineData("nonfinite")]
    public async Task EmbeddingUnavailableOrInvalidFallsBackWithoutLeakingDiagnostics(string kind)
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await Embed(f, fact.Id);
        var vector = kind == "dimension" ? new float[3] : kind == "zero" ? new float[1536] : Vector();
        if (kind == "nonfinite") vector[0] = float.NaN;
        var client = kind == "absent" ? null : new Embeddings(_ => kind == "provider"
            ? Task.FromException<float[]>(new TimelineFactProviderException("PRIVATE_PROVIDER")) : Task.FromResult(vector));
        var result = await Search(f).SearchHybridAsync("Alice", client);
        Assert.Equal(fact.Id, Assert.Single(result.Facts).Id);
        Assert.Contains(result.Coverage.Warnings, x => x.Contains("lexical fallback", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.Coverage.Warnings, x => x.Contains("PRIVATE"));
    }

    /// <summary>Checks that cancellation and unexpected exceptions propagate instead of silently returning lexical results.</summary>
    [Fact]
    public async Task CancellationAndUnexpectedErrorsAreNotFallback()
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await Embed(f, fact.Id);
        using var cancellation = new CancellationTokenSource();
        var client = new Embeddings(ct => { cancellation.Cancel(); ct.ThrowIfCancellationRequested(); return Task.FromResult(Vector()); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Search(f).SearchHybridAsync("Alice", client, ct: cancellation.Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Search(f).SearchHybridAsync("Alice",
            new Embeddings(_ => Task.FromException<float[]>(new InvalidOperationException("storage/programming failure")))));
    }

    /// <summary>Inspects offline SQL for vector distance, compatible models, scope and eligibility filters, ranking, and limits.</summary>
    [Fact]
    public void PostgreSqlVectorQueryKeepsScopeAndEffectiveFiltersBeforeLimit()
    {
        var project = Guid.NewGuid();
        var timeline = Guid.NewGuid();
        using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseNpgsql("Host=localhost;Database=offline_translation_only", options => options.UseVector()).Options);
        var search = new TimelineFactInformationSearch(db, new(project, timeline), Guid.NewGuid(), false);
        var method = typeof(TimelineFactInformationSearch).GetMethod("HybridVectorQuery",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var query = (IQueryable<TimelineFactSearchHit>)method.Invoke(search, [new Vector(Vector()), 101])!;
        var sql = query.ToQueryString();
        Assert.Contains("<=>", sql);
        Assert.Contains("text-embedding-3-small", sql);
        Assert.Contains(project.ToString(), sql);
        Assert.Contains(timeline.ToString(), sql);
        Assert.Contains("\"Valid\"", sql);
        Assert.Contains("Accepted", sql);
        Assert.Contains("Completed", sql);
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("LIMIT", sql);
        var eligibleMethod = typeof(TimelineFactInformationSearch).GetMethod("UsableHybridVectors",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var eligible = (IQueryable)eligibleMethod.Invoke(search, null)!;
        var eligibleSql = eligible.ToQueryString();
        Assert.Contains("<=>", eligibleSql);
        Assert.Contains(">= 0", eligibleSql);
        Assert.Contains("<= 2", eligibleSql);
        Assert.Contains("text-embedding-3-small", eligibleSql);
        Assert.Contains(project.ToString(), eligibleSql);
        Assert.Contains(timeline.ToString(), eligibleSql);
        Assert.Contains("Accepted", eligibleSql);
        Assert.Contains("Completed", eligibleSql);
    }

    /// <summary>Checks that no query embedding is needed when the only stored vector belongs to an ineligible fact.</summary>
    [Theory]
    [InlineData("invalid")]
    [InlineData("pending")]
    [InlineData("foreign")]
    public async Task SemanticChannelCannotExposeIneffectiveOrForeignFacts(string kind)
    {
        await using var f = await HybridFixture.CreateAsync();
        var accepted = await f.AcceptAsync("Alice owns delivery.", "alice");
        await Embed(f, accepted.Id);
        await using (var raw = f.Unguarded())
        {
            var fact = await raw.Set<TimelineFact>().SingleAsync();
            if (kind == "invalid") fact.Valid = false;
            if (kind == "pending") (await raw.Set<TimelineFactProposal>().SingleAsync()).Status = "Pending";
            if (kind == "foreign")
            {
                var project = new Project { OwnerId = f.Actor.Id, Code = "OTHER", Name = "Other" };
                var timeline = new Timeline { ProjectId = project.Id, Code = "OTHER", Name = "Other" };
                var entry = new TimelineEntry { TimelineId = timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 1,
                    Title = "Other", Content = f.Entry.Content };
                raw.AddRange(project, timeline, entry); fact.EntryId = entry.Id;
            }
            await raw.SaveChangesAsync();
        }
        var client = new Embeddings(_ => Task.FromResult(Vector()));
        Assert.Empty((await Search(f).SearchHybridAsync("shipping accountability", client)).Facts);
        Assert.Equal(0, client.Calls);
    }

    /// <summary>Disables the actor during query embedding and checks that search returns no evidence.</summary>
    [Fact]
    public async Task AccessRevokedDuringEmbeddingCannotReturnEvidence()
    {
        await using var f = await HybridFixture.CreateAsync();
        var accepted = await f.AcceptAsync("Alice owns delivery.", "alice"); await Embed(f, accepted.Id);
        var client = new Embeddings(async _ =>
        {
            await using var raw = f.Unguarded();
            (await raw.Set<User>().SingleAsync()).IsActive = false;
            await raw.SaveChangesAsync(); return Vector();
        });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Search(f).SearchHybridAsync("Alice", client));
        Assert.Equal(1, client.Calls);
    }

    /// <summary>Compares the standalone and legacy batch tools using a query whose only match is semantic.</summary>
    [Fact]
    public async Task StandaloneToolUsesHybridWhileLegacyBatchStaysLexical()
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice"); await Embed(f, fact.Id);
        var client = new Embeddings(_ => Task.FromResult(Vector()));
        using var tools = await ProjectTimeline.BusinessLogic.Agents.Tools.TimelineFactInformationTools.CreateAsync(
            f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, embeddingClient: client);
        await tools.SearchFunctions[0].InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments
            { ["query"] = "shipping accountability", ["limit"] = 10 });
        Assert.Equal(fact.Id, Assert.Single((await tools.ValidateLedgerAsync()).Facts).Id);
        Assert.Equal(1, client.Calls);
        using var legacy = await ProjectTimeline.BusinessLogic.Agents.Tools.TimelineFactInformationTools.CreateAsync(
            f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, embeddingClient: client);
        var result = await legacy.search_facts_batch(["shipping accountability"]);
        Assert.DoesNotContain(fact.Id.ToString(), result.GetRawText());
        Assert.Equal(1, client.Calls);
    }

    /// <summary>Checks that fallback keeps current fact references and exposes only the safe warning to both application and agent.</summary>
    [Fact]
    public async Task ApplicationPropagatesSafeFallbackWarningsAndCurrentCitations()
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice"); await Embed(f, fact.Id);
        var client = new Embeddings(_ => Task.FromException<float[]>(new TimelineFactProviderException("PRIVATE")));
        var agent = new InformationFakeAgent { Result = new() { Content = "Alice owns delivery.", CitedFactIds = [fact.Id] } };
        var app = new ProjectTimeline.UI.WebApi.TimelineFactInformationApplication(f.Db, () => agent, embeddingClient: client);
        var response = await app.SearchAsync(f.Timeline.Id, f.Actor.Id, "Alice");
        Assert.Equal(fact.Id, Assert.Single(response.Facts).Id);
        Assert.Equal(1, client.Calls);
        Assert.Contains(response.Coverage.Warnings, x => x.Contains("lexical fallback"));
        Assert.Contains("lexical fallback", agent.SearchReply!.Value.GetRawText());
        Assert.DoesNotContain("PRIVATE", agent.SearchReply.Value.GetRawText());
    }

    /// <summary>Checks that a lazy embedding provider is resolved only for a non-cancelled request.</summary>
    [Fact]
    public async Task DeferredEmbeddingDoesNotResolveBeforeUseOrAfterCancellation()
    {
        var resolutions = 0;
        var fake = new Embeddings(_ => Task.FromResult(Vector()));
        var deferred = new ProjectTimeline.UI.WebApi.TimelineFactSearchEmbeddingClient(() => { resolutions++; return fake; });
        Assert.Equal(0, resolutions);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => deferred.EmbedAsync("question", canceled.Token));
        Assert.Equal(0, resolutions); Assert.Equal(0, fake.Calls);
        Assert.Equal(Vector(), await deferred.EmbedAsync("question", CancellationToken.None));
        Assert.Equal(1, resolutions); Assert.Equal(1, fake.Calls);
    }

    /// <summary>Checks the four-attempt limit and shows that malformed tool input uses an attempt without calling embeddings.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FourAttemptAdmissionPreventsExtraEmbeddingsIncludingMalformedAttempts(bool malformed)
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice"); await Embed(f, fact.Id);
        var client = new Embeddings(_ => Task.FromResult(Vector()));
        using var tools = await ProjectTimeline.BusinessLogic.Agents.Tools.TimelineFactInformationTools.CreateAsync(
            f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, embeddingClient: client);
        var function = tools.SearchFunctions[0];
        if (malformed)
        {
            Assert.NotNull(await Record.ExceptionAsync(async () => await function.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments())));
            Assert.Equal(0, client.Calls);
        }
        var allowed = malformed ? 3 : 4;
        for (var i = 0; i < allowed; i++)
            await function.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments { ["query"] = "Alice" });
        var denied = (System.Text.Json.JsonElement)(await function.InvokeAsync(
            new Microsoft.Extensions.AI.AIFunctionArguments { ["query"] = "Alice" }))!;
        Assert.Contains("BudgetExceeded", denied.GetRawText());
        Assert.DoesNotContain(fact.Id.ToString(), denied.GetRawText());
        Assert.Equal(allowed, client.Calls);
    }

    /// <summary>Checks that a stored zero vector contributes no semantic hits and is not changed by lexical fallback.</summary>
    [Fact]
    public async Task StoredZeroVectorReportsPartialCoverageWithoutChangingFacts()
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await using (var raw = f.Unguarded())
        {
            var stored = await raw.Set<TimelineFact>().SingleAsync();
            stored.Embedding = new Vector(new float[1536]);
            stored.EmbeddingModel = "text-embedding-3-small";
            await raw.SaveChangesAsync();
        }
        var revision = await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync();
        var client = new Embeddings(_ => Task.FromResult(Vector()));
        var result = await Search(f).SearchHybridAsync("Alice", client);
        Assert.Equal(fact.Id, Assert.Single(result.Facts).Id);
        Assert.Contains(result.Coverage.Warnings, x => x.Contains("Partial vector coverage"));
        Assert.Empty((await Search(f).SearchHybridAsync("shipping accountability", client)).Facts);
        Assert.Equal(0, client.Calls);
        Assert.Equal(revision, await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync());
        await using var check = f.Unguarded();
        Assert.Equal(new float[1536], (await check.Set<TimelineFact>().SingleAsync()).Embedding!.ToArray());
    }

    /// <summary>Checks that citations remain stable and coverage text accurately identifies hybrid or lexical retrieval.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApplicationCoverageMatchesConfiguredRetrieval(bool hybrid)
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        await Embed(f, fact.Id);
        var client = new Embeddings(_ => Task.FromResult(Vector()));
        var agent = new InformationFakeAgent { Result = new() { Content = "Alice owns delivery.", CitedFactIds = [fact.Id] } };
        var app = new ProjectTimeline.UI.WebApi.TimelineFactInformationApplication(f.Db, () => agent,
            embeddingClient: hybrid ? client : null);
        var result = await app.SearchAsync(f.Timeline.Id, f.Actor.Id, "Alice");
        Assert.Equal(fact.Id, Assert.Single(result.Citations).FactId);
        Assert.Equal(hybrid ? 1 : 0, client.Calls);
        Assert.Equal(hybrid, result.Coverage.Warnings.Any(x => x.Contains("Hybrid retrieval")));
        Assert.Equal(!hybrid, result.Coverage.Warnings.Any(x => x.Contains("lexical/entity matching")));
        Assert.Equal(!hybrid, result.Coverage.Warnings.Any(x => x.Contains("no stemming, typo tolerance, synonyms")));
        Assert.Contains((await Search(f).CaptureCoverageAsync("Alice")).Coverage.Warnings,
            x => x.Contains("lexical/entity matching"));
    }

    /// <summary>Changes the timeline revision during embedding and checks that the stale search fails without mutating stored fact evidence.</summary>
    [Fact]
    public async Task RevisionChangeDuringEmbeddingRejectsStaleSearch()
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice"); await Embed(f, fact.Id);
        var revision = await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        var client = new Embeddings(async _ =>
        {
            await using var raw = f.Unguarded();
            (await raw.Set<Timeline>().SingleAsync()).FactRevision++;
            await raw.SaveChangesAsync(); return Vector();
        });
        var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() => Search(f).SearchHybridAsync("shipping accountability", client));
        Assert.Equal("Fact state changed during information search.", error.Message);
        Assert.Equal(1, client.Calls);
        await using var check = f.Unguarded();
        Assert.Equal(revision + 1, (await check.Set<Timeline>().SingleAsync()).FactRevision);
        Assert.Equal(fact.Id, (await check.Set<TimelineFact>().SingleAsync()).Id);
        Assert.Equal(Vector(), (await check.Set<TimelineFact>().SingleAsync()).Embedding!.ToArray());
    }

    /// <summary>Changes a fact or its source after semantic retrieval and checks that ledger validation detects the exact stale evidence.</summary>
    [Theory]
    [InlineData("fact")]
    [InlineData("source")]
    public async Task VectorOnlyLedgerRevalidatesMutatedEvidence(string mutation)
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice"); await Embed(f, fact.Id);
        var client = new Embeddings(_ => Task.FromResult(Vector()));
        using var tools = await ProjectTimeline.BusinessLogic.Agents.Tools.TimelineFactInformationTools.CreateAsync(
            f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, embeddingClient: client);
        var payload = (System.Text.Json.JsonElement)(await tools.SearchFunctions[0].InvokeAsync(
            new Microsoft.Extensions.AI.AIFunctionArguments { ["query"] = "shipping accountability" }))!;
        Assert.Equal(fact.Id, payload.GetProperty("Results")[0].GetProperty("Facts")[0].GetProperty("Id").GetGuid());
        var before = await tools.ValidateLedgerAsync();
        Assert.Equal(fact.Id, Assert.Single(before.Facts).Id);
        Assert.Single(before.Contexts); Assert.Equal(1, before.ToolCalls); Assert.Equal(1, before.SearchQueries);
        await using (var raw = f.Unguarded())
        {
            if (mutation == "fact") (await raw.Set<TimelineFact>().SingleAsync()).Valid = false;
            else (await raw.Set<TimelineEntry>().SingleAsync()).Content = "Changed source";
            await raw.SaveChangesAsync();
        }
        var error = await Assert.ThrowsAsync<TimelineFactResearchException>(() => tools.ValidateLedgerAsync());
        Assert.Equal(mutation == "fact" ? "EvidenceChanged" : "SourceContextUnavailable", error.Code);
        Assert.Equal(1, client.Calls);
        await using var check = f.Unguarded();
        Assert.Equal(mutation != "fact", (await check.Set<TimelineFact>().SingleAsync()).Valid);
        Assert.Equal(mutation == "source" ? "Changed source" : "Alice owns delivery.", (await check.Set<TimelineEntry>().SingleAsync()).Content);
        Assert.Equal(before.InitialFactRevision, (await check.Set<Timeline>().SingleAsync()).FactRevision);
    }

    /// <summary>Revokes the membership or admin role during embedding and verifies that the stale authorization cannot disclose evidence.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MembershipRemovalOrAdminDemotionDuringEmbeddingRejectsSearch(bool admin)
    {
        await using var f = await HybridFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice"); await Embed(f, fact.Id);
        var role = new UserRole { RoleName = admin ? "Admin" : "User" };
        var actor = new User { Email = "reader@example.test", DisplayName = "Reader", PasswordHash = "test", UserRole = role, IDUserRole = role.Id };
        f.Db.AddRange(role, actor);
        if (!admin) f.Db.Add(new ProjectParticipant { ProjectId = f.Project.Id, UserId = actor.Id, ProjectRoleName = "Reviewer" });
        await f.Db.SaveChangesAsync();
        var revision = await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        var client = new Embeddings(async _ =>
        {
            await using var raw = f.Unguarded();
            if (admin) (await raw.Set<UserRole>().SingleAsync(x => x.Id == role.Id)).RoleName = "User";
            else raw.Remove(await raw.Set<ProjectParticipant>().SingleAsync(x => x.UserId == actor.Id));
            await raw.SaveChangesAsync(); return Vector();
        });
        var search = new TimelineFactInformationSearch(f.Db, new(f.Project.Id, f.Timeline.Id), actor.Id, admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => search.SearchHybridAsync("shipping accountability", client));
        Assert.Equal(1, client.Calls);
        await using var check = f.Unguarded();
        Assert.False(await check.Set<ProjectParticipant>().AnyAsync(x => x.UserId == actor.Id));
        Assert.Equal("User", (await check.Set<UserRole>().SingleAsync(x => x.Id == role.Id)).RoleName);
        Assert.Equal(revision, (await check.Set<Timeline>().SingleAsync()).FactRevision);
        Assert.Equal(fact.Id, (await check.Set<TimelineFact>().SingleAsync()).Id);
    }

    /// <summary>Checks semantic candidate limits and stable ranking in the presence of many lower-ID but ineligible decoys.</summary>
    [Theory]
    [InlineData(99)]
    [InlineData(100)]
    [InlineData(101)]
    public async Task SemanticCandidateCapFiltersIneligibleDecoysBeforeRanking(int count)
    {
        await using var f = await HybridFixture.CreateAsync();
        var original = await f.AcceptAsync("Alice owns delivery.", "alice");
        var target = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        var decoys = new List<Guid>();
        await using (var raw = f.Unguarded())
        {
            TimelineFact Copy(Guid id, bool valid, string claim) => new()
            {
                Id = id, EntryId = original.EntryId, CreationReviewId = original.CreationReviewId,
                AdditionId = id, Claim = claim, EntityKey = original.EntityKey, EntityType = original.EntityType,
                SourceQuote = original.SourceQuote, SourceKind = original.SourceKind, SourceFingerprint = original.SourceFingerprint,
                ClarificationEvidence = original.ClarificationEvidence, Status = "Accepted", Valid = valid,
                Embedding = new Vector(Vector()), EmbeddingModel = "text-embedding-3-small"
            };
            for (var i = 1; i < count; i++)
                raw.Add(Copy(Guid.Parse($"10000000-0000-0000-0000-{i:D12}"), true, "ordinary"));
            raw.Add(Copy(target, true, "needle"));
            // Invalid decoys would fill the cap if filtering happened after vector ranking.
            for (var i = 1; i <= 110; i++)
            {
                var id = Guid.Parse($"00000000-0000-0000-0000-{i:D12}");
                decoys.Add(id); raw.Add(Copy(id, false, "needle"));
            }
            await raw.SaveChangesAsync();
        }
        var client = new Embeddings(_ => Task.FromResult(Vector()));
        var result = await Search(f).SearchHybridAsync("needle", client, 50);
        Assert.Equal(50, result.Facts.Count);
        Assert.Equal(count <= 100 ? target : Guid.Parse("10000000-0000-0000-0000-000000000001"), result.Facts[0].Id);
        Assert.Contains(result.Facts, x => x.Id == target);
        Assert.DoesNotContain(result.Facts, x => decoys.Contains(x.Id));
        Assert.True(result.Coverage.Truncated);
        Assert.Equal(count + 1, result.Coverage.AcceptedValidFacts);
        Assert.Equal(1, client.Calls);
    }

    /// <summary>Checks that authorization fails before any request can reach the embedding client.</summary>
    [Fact]
    public async Task UnauthorizedActorCannotInvokeEmbeddings()
    {
        await using var f = await HybridFixture.CreateAsync();
        var client = new Embeddings(_ => Task.FromResult(Vector()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Search(f, Guid.NewGuid()).SearchHybridAsync("Alice", client));
        Assert.Equal(0, client.Calls);
    }
}
