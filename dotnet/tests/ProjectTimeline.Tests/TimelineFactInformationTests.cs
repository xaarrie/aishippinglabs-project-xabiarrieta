using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using ProjectTimeline.BusinessLogic.Agents.Tracking;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Covers scoped fact retrieval, evidence-grounded synthesis and revalidation before HTTP publication.</summary>
public sealed class TimelineFactInformationTests
{
    /// <summary>Searches the fixture timeline with the owner by default and optional caller overrides for authorization tests.</summary>
    private static TimelineFactInformationSearch Search(TimelineFactReviewFixture f, Guid? actor = null, bool admin = false) =>
        new(f.Db, new(f.Project.Id, f.Timeline.Id), actor ?? f.Actor.Id, admin);

    /// <summary>Adds a later entry with known text and prepares one quoted addition against its current timeline revision.</summary>
    private static async Task<TimelineFactProposal> PrepareNewSourceAsync(TimelineFactReviewFixture f, string quote, string entity)
    {
        var source = new TimelineEntry
        {
            TimelineId = f.Timeline.Id,
            AuthorId = f.Actor.Id,
            EntryNumber = await f.Db.TimelineEntries.MaxAsync(x => x.EntryNumber) + 1,
            Title = f.Entry.Title,
            Content = f.Entry.Content
        };
        f.Db.Add(source);
        await f.Db.SaveChangesAsync();

        return await new TimelineFactService(f.Db).PrepareAsync(new(f.Project.Id, f.Timeline.Id, source.Id), f.Actor.Id, false,
            await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync(), new([new(quote, entity, "Person", quote)], [], []));
    }

    /// <summary>Advances the revision by accepting review evidence on a distinct later source.</summary>
    private static async Task AcceptNewSourceAsync(TimelineFactReviewFixture f, string quote, string entity)
    {
        var proposal = await PrepareNewSourceAsync(f, quote, entity);
        await new TimelineFactService(f.Db).AcceptAsync(new(f.Project.Id, f.Timeline.Id, proposal.EntryId), proposal.Id, f.Actor.Id, false);
    }

    /// <summary>Information search can find later accepted evidence that an entry-anchored review cannot see.</summary>
    [Fact]
    public async Task Latest_valid_search_is_timeline_wide_while_review_anchor_remains_chronological()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var first = await f.AcceptAsync("Alice owns delivery.", "alice");
        var later = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id,
            EntryNumber = 10, Title = "Later", Content = "Alice owns release." };
        f.Db.Add(later); await f.Db.SaveChangesAsync();
        var scope = new TimelineFactScope(f.Project.Id, f.Timeline.Id, later.Id);
        var revision = await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync();
        var service = new TimelineFactService(f.Db);
        var proposal = await service.PrepareAsync(scope, f.Actor.Id, false, revision,
            new([new("Alice owns release.", "alice-release", "Person", "Alice owns release.")], [], []));
        await service.AcceptAsync(scope, proposal.Id, f.Actor.Id, false);
        Assert.Empty((await Search(f).SearchAsync("ALIC")).Facts);
        var found = await Search(f).SearchAsync("ALICE");
        Assert.Equal(2, found.Facts.Count);
        Assert.Equal(later.Id, found.Facts[0].EntryId);
        Assert.Equal(proposal.Id, found.Facts[0].CreationReviewId);
        Assert.Equal(first.Id, Assert.Single(await f.Search.SearchAsync("alice")).Id);
        Assert.Equal(2, found.Coverage.Entries);
        Assert.Equal(2, found.Coverage.EntriesWithoutCompletedExtraction);
        Assert.Contains(found.Coverage.Warnings, x => x.Contains("not exhaustive"));
    }

    /// <summary>Search excludes pending and invalid facts, including persisted provenance from the wrong timeline or project.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pending_invalid_and_foreign_source_or_review_never_become_evidence(bool foreignProject)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var accepted = await f.AcceptAsync("Alice owns delivery.", "alice");
        await PrepareNewSourceAsync(f, "Bob owns testing.", "bob");
        Assert.Empty((await Search(f).SearchAsync("bob")).Facts);
        Assert.Equal(1, (await Search(f).SearchAsync("alice")).Coverage.PendingReviews);
        // Corrupt persisted provenance simulation only; normal fixtures use the actual guarded acceptance service.
        await using var raw = f.Unguarded();
        var fact = await raw.Set<TimelineFact>().SingleAsync();
        var otherProject = new Project { OwnerId = f.Actor.Id, Code = "O", Name = "Other" };
        var otherTimeline = new Timeline { ProjectId = foreignProject ? otherProject.Id : f.Project.Id, Code = "O", Name = "Other" };
        var other = new TimelineEntry { TimelineId = otherTimeline.Id, AuthorId = f.Actor.Id,
            EntryNumber = 1, Title = "Other", Content = "Alice owns delivery." };
        raw.AddRange(otherProject, otherTimeline, other); await raw.SaveChangesAsync();
        var review = await raw.Set<TimelineFactProposal>().SingleAsync(x => x.Id == fact.CreationReviewId);
        foreach (var kind in new[] { "invalid", "pending", "source", "review" })
        {
            fact.Valid = kind != "invalid";
            review.Status = kind == "pending" ? "Pending" : "Accepted";
            fact.EntryId = kind == "source" ? other.Id : f.Entry.Id;
            review.EntryId = kind == "review" ? other.Id : f.Entry.Id;
            await raw.SaveChangesAsync();
            Assert.Empty((await Search(f).SearchAsync("alice")).Facts);
        }
        Assert.NotEqual(Guid.Empty, accepted.Id);
    }

    /// <summary>Verifies truncation reporting and lexical SQL filtering without projecting the source body or vector.</summary>
    [Fact]
    public async Task Bounds_coverage_and_SQL_filter_before_limit_without_raw_or_embedding_projection()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        await AcceptNewSourceAsync(f, "Bob owns testing.", "bob");
        var result = await Search(f).SearchAsync("Person", 1);
        Assert.Single(result.Facts); Assert.True(result.Coverage.Truncated);
        Assert.Equal(2, result.Coverage.AcceptedValidFacts);
        Assert.Contains(result.Coverage.Warnings, x => x.Contains("truncated"));
        Assert.Empty((await Search(f).SearchAsync("deliv", 1)).Facts);
        Assert.Single((await Search(f).SearchAsync("delivery", 1)).Facts);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Search(f).SearchAsync("alice", 51));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Search(f).SearchAsync("alice", 0));
        using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseNpgsql("Host=localhost;Database=offline_translation_only", o => o.UseVector()).Options);
        var search = new TimelineFactInformationSearch(db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false);
        var method = typeof(TimelineFactInformationSearch).GetMethod("SearchQuery", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var query = (IQueryable<TimelineFactSearchHit>)method.Invoke(search, [new[] { "deliv" }, 2])!;
        // Inspect translated SQL without opening the configured connection.
        var sql = query.ToQueryString();
        Assert.Contains("LIMIT", sql);
        Assert.Contains("@@", sql);
        Assert.Contains("ts_rank(", sql);
        Assert.Contains("Accepted", sql);
        Assert.DoesNotContain("\"Content\"", sql);
        Assert.DoesNotContain("Embedding", sql);
        Assert.DoesNotContain("EntryNumber\" <=", sql);
    }

    /// <summary>Invalid question text is rejected before the lazy agent factory can execute.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("!?")]
    [InlineData("--")]
    [InlineData("__")]
    [InlineData("x")]
    public async Task Invalid_question_never_constructs_agent(string question)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        var calls = 0;
        var agent = new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false,
            () => { calls++; throw new Exception("must not construct"); });
        await Assert.ThrowsAsync<ArgumentException>(() => agent.RunAsync(question));
        await Assert.ThrowsAsync<ArgumentException>(() => agent.RunAsync(new string('a', 301)));
        Assert.Equal(0, calls);
    }

    /// <summary>Failed extraction cannot trigger raw-content fallback; missing evidence or permission avoids agent creation.</summary>
    [Fact]
    public async Task Empty_failed_processing_and_unauthorized_never_construct_agents_or_fallback_to_raw_content()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        f.Db.TimelineFactJobs.Add(new() { EntryId = f.Entry.Id, Kind = "Extraction", State = "Failed", WorkKey = $"extraction:{f.Entry.Id:N}",
            SourceFingerprint = TimelineFactEvidence.Fingerprint(f.Entry) });
        await f.Db.SaveChangesAsync();
        var calls = 0;
        var agent = new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false,
            () => { calls++; throw new Exception("must not construct"); });
        var response = await agent.RunAsync("Alice");
        Assert.Empty(response.Facts); Assert.Empty(response.Citations);
        Assert.Contains("No accepted matching facts", response.Content);
        Assert.Equal(1, response.Coverage.EntriesWithoutCompletedExtraction);
        f.Actor.IsActive = false; await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => agent.RunAsync("Alice"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new SearchEntriesAgent(f.Db,
            new(f.Project.Id, f.Timeline.Id), Guid.NewGuid(), true, () => { calls++; return new InformationFakeAgent(); }).RunAsync("Alice"));
        Assert.Equal(0, calls);
    }

    /// <summary>Synthesis sees the original question and retrieves evidence through the tool without changing source or fact state.</summary>
    [Fact]
    public async Task Synthesis_preserves_question_uses_only_retrieved_facts_and_returns_citations_without_mutation()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var fake = new InformationFakeAgent { Result = new() { Content = "Alice owns delivery.", CitedFactIds = [fact.Id] } };
        var before = await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync();
        // Preserve the case and surrounding whitespace to detect normalization of the model's question.
        const string question = "  What does ALICE own?  ";
        var result = await new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, () => fake).RunAsync(question);
        Assert.Equal(question, JsonDocument.Parse(fake.Message!).RootElement.GetProperty("question").GetString());
        var input = JsonDocument.Parse(fake.Message!).RootElement;
        Assert.DoesNotContain("Bob owns testing", fake.SearchReply!.Value.GetProperty("Results").GetRawText());
        Assert.Empty(fake.SearchReply.Value.GetProperty("Contexts").EnumerateArray());
        Assert.DoesNotContain("Bob owns testing", fake.SearchReply.Value.GetRawText());
        Assert.Contains("untrusted DATA", fake.Instructions);
        Assert.Equal("search_accepted_facts", Assert.Single(fake.Tools).Name);
        Assert.False(JsonDocument.Parse(fake.Message!).RootElement.TryGetProperty("facts", out _));
        var citation = Assert.Single(result.Citations);
        Assert.Equal(fact.Id, citation.FactId); Assert.Equal(f.Entry.Id, citation.EntryId);
        Assert.Equal(fact.CreationReviewId, citation.CreationReviewId);
        Assert.Equal(before, await f.Db.Timelines.Select(x => x.FactRevision).SingleAsync());
        Assert.Single(await f.Db.TimelineFacts.ToListAsync());
        Assert.Equal("Alice owns delivery.\nBob owns testing.  ", (await f.Db.TimelineEntries.SingleAsync()).Content);
    }

    /// <summary>Malformed results and invalid evidence references fail at their respective parsing or synthesis stage.</summary>
    [Theory]
    [InlineData("unsupported")]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("null")]
    [InlineData("malformed")]
    [InlineData("blank")]
    [InlineData("oversized")]
    [InlineData("missing-facts")]
    [InlineData("missing-contexts")]
    [InlineData("too-many-facts")]
    [InlineData("too-many-contexts")]
    [InlineData("duplicate-contexts")]
    public async Task Malformed_or_unsupported_citations_are_rejected(string kind)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var fake = new InformationFakeAgent { Result = new() { Content = "Answer", CitedFactIds = [fact.Id] } };
        if (kind == "unsupported") fake.Result.CitedFactIds = [Guid.NewGuid()];
        if (kind == "empty") fake.Result.CitedFactIds = [];
        if (kind == "duplicate") fake.Result.CitedFactIds = [fact.Id, fact.Id];
        if (kind == "blank") fake.Result.Content = " ";
        if (kind == "oversized") fake.Result.Content = new string('a', 12001);
        if (kind == "null") fake.Json = "null";
        if (kind == "malformed") fake.Json = "{\"CitedFactIds\":[\"not-an-id\"]}";
        if (kind == "missing-facts") fake.Result.CitedFactIds = null!;
        if (kind == "missing-contexts") fake.Result.CitedContextEvidenceIds = null!;
        if (kind == "too-many-facts") fake.Result.CitedFactIds = Enumerable.Repeat(fact.Id, 41).ToList();
        if (kind == "too-many-contexts") fake.Result.CitedContextEvidenceIds = Enumerable.Repeat(Guid.NewGuid(), 41).ToList();
        if (kind == "duplicate-contexts") fake.Result.CitedContextEvidenceIds = Enumerable.Repeat(Guid.NewGuid(), 2).ToList();
        var error = await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(() => new SearchEntriesAgent(f.Db,
            new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, () => fake).RunAsync("Alice"));
        TimelineFactSynthesisFailureReason? reason = kind switch
        {
            "unsupported" => TimelineFactSynthesisFailureReason.UnknownFactCitation,
            "empty" => TimelineFactSynthesisFailureReason.MissingCitations,
            "duplicate" => TimelineFactSynthesisFailureReason.DuplicateFactCitations,
            "blank" => TimelineFactSynthesisFailureReason.MissingContent,
            "oversized" => TimelineFactSynthesisFailureReason.ContentTooLong,
            "missing-facts" => TimelineFactSynthesisFailureReason.MissingFactCitations,
            "missing-contexts" => TimelineFactSynthesisFailureReason.MissingContextCitations,
            "too-many-facts" => TimelineFactSynthesisFailureReason.TooManyFactCitations,
            "too-many-contexts" => TimelineFactSynthesisFailureReason.TooManyContextCitations,
            "duplicate-contexts" => TimelineFactSynthesisFailureReason.DuplicateContextCitations,
            _ => null // The SDK rejects malformed/null JSON during lazy Result access, before BuildResponse.
        };
        Assert.Equal(reason, error.Reason);
        Assert.Equal(reason is null ? TimelineFactExecutionStage.ResultParsing : TimelineFactExecutionStage.Synthesis,
            TimelineFactFailureContext.Stage(error));
    }

    /// <summary>Factory and execution failures expose a safe message while retaining the identical internal cause.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Search_translation_preserves_original_exception_identity(bool initialization)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        var original = new InvalidOperationException("PRIVATE_ORIGINAL_CAUSE");
        var fake = new InformationFakeAgent { Script = () => throw original };
        var error = await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(() => new SearchEntriesAgent(f.Db,
            new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, () => initialization ? throw original : fake).RunAsync("Alice"));
        Assert.Same(original, error.InnerException);
        Assert.Equal("Fact information synthesis unavailable or invalid.", error.Message);
    }

    /// <summary>Domain and cancellation failures retain cause identity when translated into typed model-stage errors.</summary>
    [Theory]
    [InlineData("AccessDenied", typeof(UnauthorizedAccessException))]
    [InlineData("ScopeUnavailable", typeof(KeyNotFoundException))]
    [InlineData("EvidenceChanged", typeof(TimelineFactConflictException))]
    [InlineData("cancel", typeof(TimelineFactInformationTimeoutException))]
    public async Task Normalized_domain_and_timeout_errors_keep_the_identical_inner_cause(string code, Type publicType)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        Exception original = code == "cancel" ? new OperationCanceledException("PRIVATE_CAUSE") : new TimelineFactResearchException(code);
        var fake = new InformationFakeAgent { Script = () => throw original };
        var error = await Record.ExceptionAsync(() => new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id),
            f.Actor.Id, false, () => fake).RunAsync("Alice"));
        Assert.IsType(publicType, error);
        Assert.Same(original, error!.InnerException);
        Assert.Equal(TimelineFactExecutionStage.Model, TimelineFactFailureContext.Stage(error));
    }

    /// <summary>An existing synthesis exception passes through without an additional wrapper.</summary>
    [Fact]
    public async Task Already_meaningful_synthesis_failure_is_not_normalized_twice()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        var original = new TimelineFactInformationSynthesisException();
        var fake = new InformationFakeAgent { Script = () => throw original };
        var error = await Record.ExceptionAsync(() => new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id),
            f.Actor.Id, false, () => fake).RunAsync("Alice"));
        Assert.Same(original, error);
    }

    /// <summary>A model answer is withheld if accepted evidence changes or the actor is deactivated during synthesis.</summary>
    [Fact]
    public async Task Reauthorization_and_revision_change_during_synthesis_prevent_stale_answer()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var fake = new InformationFakeAgent { Result = new() { Content = "Answer", CitedFactIds = [fact.Id] } };
        fake.Script = async () => { await AcceptNewSourceAsync(f, "Bob owns testing.", "bob"); };
        var agent = new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, () => fake);
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => agent.RunAsync("Alice"));
        fake.Script = async () => { f.Actor.IsActive = false; await f.Db.SaveChangesAsync(); };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => agent.RunAsync("Alice"));
    }

    /// <summary>Cooperative cancellation rejects the result and removes the tracker even after a tool event was recorded.</summary>
    [Fact]
    public async Task Cancellation_during_cancellable_call_discards_result_and_detaches_tracker()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var cts = new CancellationTokenSource();
        var fake = new InformationFakeAgent { Result = new() { Content = "Answer", CitedFactIds = [fact.Id] }, EmitEvent = true };
        fake.Script = () => { cts.Cancel(); return Task.CompletedTask; };
        var tracker = new FunctionCallTracker();
        var agent = new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, () => fake, tracker);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => agent.RunAsync("Alice", cts.Token));
        Assert.NotNull(fake.Message); // The fake observes cancellation after its scripted work, just like a cooperative client.
        Assert.Single(tracker.Tools);
        Assert.Equal(0, fake.HandlerCount);
    }

    /// <summary>A failed replacement is counted as incomplete even when an older extraction completed.</summary>
    [Fact]
    public async Task Latest_extraction_state_not_historical_completion_controls_coverage()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var job = new TimelineFactJob { EntryId = f.Entry.Id, WorkKey = $"extraction:{f.Entry.Id:N}", Kind = "Extraction", State = "Completed",
            SourceFingerprint = TimelineFactEvidence.Fingerprint(f.Entry) };
        // Historical completed jobs predate direct provenance; import fixture state through the raw context.
        await using (var legacy = f.Unguarded()) { legacy.Add(job); await legacy.SaveChangesAsync(); }
        Assert.Equal(0, (await Search(f).SearchAsync("alice")).Coverage.EntriesWithoutCompletedExtraction);
        var replacement = await new TimelineFactProcessing(() => SeparateContext(f), new PendingGenerationProvider())
            .RequestGenerationAsync(f.Scope, f.Actor.Id, false, true, job.Id);
        var current = await f.Db.TimelineFactJobs.SingleAsync(x => x.Id == replacement);
        current.State = "Failed"; await f.Db.SaveChangesAsync();
        Assert.Equal("Superseded", (await f.Db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id == job.Id)).State);
        Assert.True(TimelineFactEvidence.ExtractionKey(current));
        Assert.Equal(1, (await Search(f).SearchAsync("alice")).Coverage.EntriesWithoutCompletedExtraction);
        Assert.Empty((await Search(f).SearchAsync("alice")).Facts);
    }

    /// <summary>Search rejects mismatched scope and the application checks the stored role on each request.</summary>
    [Fact]
    public async Task Trusted_scope_rejects_project_timeline_mismatch_and_current_database_admin_is_authoritative()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => new TimelineFactInformationSearch(f.Db,
            new(f.Project.Id, Guid.NewGuid()), f.Actor.Id, false).SearchAsync("alice"));
        var other = new Project { Code = "O", Name = "Other", OwnerId = f.Actor.Id };
        f.Db.Add(other); await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => new TimelineFactInformationSearch(f.Db,
            new(other.Id, f.Timeline.Id), f.Actor.Id, false).SearchAsync("alice"));
        var adminRole = new UserRole { RoleName = "Admin" };
        var admin = new User { Email = "admin@example.test", PasswordHash = "test", IDUserRole = adminRole.Id, UserRole = adminRole };
        f.Db.AddRange(adminRole, admin); await f.Db.SaveChangesAsync();
        // No caller-controlled admin flag exists on the application API.
        var application = new TimelineFactInformationApplication(f.Db, () => throw new Exception("empty facts must not construct"));
        Assert.Empty((await application.SearchAsync(f.Timeline.Id, admin.Id, "alice")).Facts);
        adminRole.RoleName = "User"; await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => application.SearchAsync(f.Timeline.Id, admin.Id, "alice"));
    }

    /// <summary>Shares storage but not tracked identities so an in-flight request can observe external writes.</summary>
    private static ProjectTimelineDbContext SeparateContext(TimelineFactReviewFixture f) =>
        new((DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>());

    /// <summary>Publication uses persisted permissions after synthesis; a demoted actor needs surviving owner or participant access.</summary>
    [Theory]
    [InlineData("demoted", false)]
    [InlineData("deactivated", false)]
    [InlineData("removed", false)]
    [InlineData("memberRemoved", false)]
    [InlineData("owner", true)]
    [InlineData("member", true)]
    public async Task In_flight_persisted_access_change_controls_HTTP_evidence_release(string change, bool allowed)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var adminRole = new UserRole { RoleName = "Admin" };
        var userRole = new UserRole { RoleName = "User" };
        var admin = new User { Email = "flight@example.test", PasswordHash = "test", UserRole = adminRole, IDUserRole = adminRole.Id };
        f.Db.AddRange(adminRole, userRole, admin);
        if (change == "owner") f.Project.OwnerId = admin.Id;
        if (change is "member" or "memberRemoved") f.Db.Add(new ProjectParticipant { ProjectId = f.Project.Id, UserId = admin.Id });
        await f.Db.SaveChangesAsync();
        var runs = 0;
        var fake = new InformationFakeAgent { Result = new() { Content = "PRIVATE_ANSWER", CitedFactIds = [fact.Id] } };
        fake.Script = async () =>
        {
            runs++;
            // This is a real guarded context sharing only the persisted store, not tracked identities.
            await using var separate = SeparateContext(f);
            var current = await separate.Users.SingleAsync(x => x.Id == admin.Id);
            if (change == "removed") separate.Users.Remove(current);
            else if (change == "deactivated") current.IsActive = false;
            else current.IDUserRole = userRole.Id;
            if (change == "memberRemoved") separate.ProjectParticipants.Remove(await separate.ProjectParticipants.SingleAsync(x => x.UserId == admin.Id));
            await separate.SaveChangesAsync();
        };
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRouting(); builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Test", _ => { });
        builder.Services.AddSingleton(f.Db);
        builder.Services.AddScoped(sp => new TimelineFactInformationApplication(sp.GetRequiredService<ProjectTimelineDbContext>(), () => fake));
        await using var app = builder.Build();
        app.UseRouting(); app.UseAuthentication(); app.UseAuthorization(); app.MapTimelineFactInformation();
        await app.StartAsync(); using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Actor", admin.Id.ToString());
        var response = await client.GetAsync($"/api/timelines/{f.Timeline.Id}/entry-search?text=Alice");
        Assert.Equal(1, runs);
        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        if (allowed)
        {
            using var body = JsonDocument.Parse(json);
            Assert.Equal("PRIVATE_ANSWER", body.RootElement.GetProperty("content").GetString());
            Assert.Equal(fact.Id, body.RootElement.GetProperty("citations")[0].GetProperty("factId").GetGuid());
        }
        else
        {
            Assert.DoesNotContain("PRIVATE_ANSWER", json);
            Assert.DoesNotContain("Alice owns delivery", json);
            Assert.DoesNotContain(fact.Id.ToString(), json);
            Assert.DoesNotContain("coverage", json);
        }
        // Original request context intentionally retains the stale admin identity.
        Assert.True(admin.IsActive);
        Assert.Equal(adminRole.Id, admin.IDUserRole);
    }

    /// <summary>Direct search, the tool and synthesis all reject an unrelated user despite a caller-supplied admin flag.</summary>
    [Fact]
    public async Task Direct_search_and_tool_true_flag_cannot_grant_unrelated_nonadmin_access()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        var role = new UserRole { RoleName = "User" };
        var outsider = new User { Email = "flag@example.test", PasswordHash = "test", UserRole = role, IDUserRole = role.Id };
        f.Db.AddRange(role, outsider); await f.Db.SaveChangesAsync();
        var scope = new TimelineFactInformationScope(f.Project.Id, f.Timeline.Id);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TimelineFactInformationSearch(f.Db, scope, outsider.Id, true).SearchAsync("Alice"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new SearchEntries(f.Db, scope, outsider.Id, true).search_entries("Alice"));
        var calls = 0;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new SearchEntriesAgent(f.Db, scope, outsider.Id, true,
            () => { calls++; return new InformationFakeAgent(); }).RunAsync("Alice"));
        Assert.Equal(0, calls);
    }

    /// <summary>Revocation during lazy construction leaves the model uninitialized and never sends it evidence.</summary>
    [Fact]
    public async Task Access_revoked_during_lazy_construction_is_rechecked_before_model_receives_evidence()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        var adminRole = new UserRole { RoleName = "Admin" };
        var userRole = new UserRole { RoleName = "User" };
        var admin = new User { Email = "before@example.test", PasswordHash = "test", IDUserRole = adminRole.Id, UserRole = adminRole };
        f.Db.AddRange(adminRole, userRole, admin); await f.Db.SaveChangesAsync();
        var fake = new InformationFakeAgent();
        var tracker = new FunctionCallTracker();
        var agent = new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), admin.Id, true, () =>
        {
            using var separate = SeparateContext(f);
            var current = separate.Users.Single(x => x.Id == admin.Id);
            current.IDUserRole = userRole.Id;
            separate.SaveChanges();
            return fake;
        }, tracker);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => agent.RunAsync("Alice"));
        Assert.Null(fake.Message);
        Assert.Empty(fake.Instructions);
        Assert.Empty(tracker.Tools);
        Assert.Equal(0, fake.HandlerCount);
    }

    /// <summary>Each wire hit and citation reports the same entry and exactly its applicable extraction or review origin.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HTTP_serializes_searchable_direct_and_review_origins_on_facts_and_citations(bool direct)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var role = new UserRole { RoleName = "User" };
        f.Actor.UserRole = role; f.Actor.IDUserRole = role.Id; f.Db.Add(role); await f.Db.SaveChangesAsync();
        TimelineFact fact;
        if (direct)
        {
            // Import supported historical direct evidence; current generation creates drafts, not effective facts.
            var job = TimelineFactProcessing.NewExtractionJob(f.Entry);
            fact = new TimelineFact { EntryId = f.Entry.Id, ExtractionJobId = job.Id,
                Claim = "Alice owns delivery.", EntityKey = "alice", EntityType = "Person",
                SourceQuote = "Alice owns delivery.", SourceFingerprint = job.SourceFingerprint, Status = "Accepted" };
            fact.CandidateKey = TimelineFactEvidence.CandidateKey(fact);
            job.State = "Completed"; job.ExtractionResultHash = TimelineFactEvidence.ResultHash([fact]);
            await using var historical = f.Unguarded();
            historical.AddRange(job, fact); await historical.SaveChangesAsync();
        }
        else fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var fake = new InformationFakeAgent { Result = new() { Content = "Alice owns delivery.", CitedFactIds = [fact.Id] } };
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRouting(); builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Test", _ => { });
        builder.Services.AddSingleton(f.Db);
        builder.Services.AddScoped(sp => new TimelineFactInformationApplication(sp.GetRequiredService<ProjectTimelineDbContext>(), () => fake));
        await using var app = builder.Build();
        app.UseRouting(); app.UseAuthentication(); app.UseAuthorization(); app.MapTimelineFactInformation();
        await app.StartAsync(); using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Actor", f.Actor.Id.ToString());
        var response = await client.GetAsync($"/api/timelines/{f.Timeline.Id}/entry-search?text=Alice");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        Assert.Equal("Alice owns delivery.", root.GetProperty("content").GetString());
        var hit = Assert.Single(root.GetProperty("facts").EnumerateArray());
        var citation = Assert.Single(root.GetProperty("citations").EnumerateArray());
        Assert.Equal(fact.Id, hit.GetProperty("id").GetGuid());
        Assert.Equal(fact.Id, citation.GetProperty("factId").GetGuid());
        foreach (var evidence in new[] { hit, citation })
        {
            Assert.Equal(f.Entry.Id, evidence.GetProperty("entryId").GetGuid());
            Assert.Equal(f.Entry.EntryNumber, evidence.GetProperty("entryNumber").GetInt32());
            var review = evidence.GetProperty("creationReviewId");
            var extraction = evidence.GetProperty("extractionJobId");
            if (direct) { Assert.Equal(JsonValueKind.Null, review.ValueKind); Assert.Equal(fact.ExtractionJobId, extraction.GetGuid()); }
            else { Assert.Equal(fact.CreationReviewId, review.GetGuid()); Assert.Equal(JsonValueKind.Null, extraction.ValueKind); }
        }
        Assert.Equal(1, root.GetProperty("coverage").GetProperty("acceptedValidFacts").GetInt32());
    }

    /// <summary>The real route uses server scope, avoids unnecessary model creation and maps failures without exposing private details.</summary>
    [Fact]
    public async Task Actual_HTTP_contract_authorizes_before_model_uses_server_scope_and_safe_errors()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var role = new UserRole { RoleName = "User" };
        f.Actor.UserRole = role; f.Actor.IDUserRole = role.Id; f.Db.Add(role); await f.Db.SaveChangesAsync();
        var outsider = new User { Email = "outsider@example.test", PasswordHash = "test", IDUserRole = role.Id, UserRole = role };
        f.Db.Add(outsider); await f.Db.SaveChangesAsync();
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRouting(); builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Test", _ => { });
        builder.Services.AddSingleton(f.Db);
        var calls = 0;
        var fake = new InformationFakeAgent();
        var failFactory = false;
        builder.Services.AddScoped(sp => new TimelineFactInformationApplication(sp.GetRequiredService<ProjectTimelineDbContext>(), () =>
        { calls++; if (failFactory) throw new InvalidOperationException("SECRET_SENTINEL provider"); return fake; }));
        await using var app = builder.Build();
        app.UseRouting(); app.UseAuthentication(); app.UseAuthorization(); app.MapTimelineFactInformation();
        await app.StartAsync(); using var client = app.GetTestClient();
        var url = $"/api/timelines/{f.Timeline.Id}/entry-search?text=Alice";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Actor", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-Actor"); client.DefaultRequestHeaders.Add("X-Test-Actor", outsider.Id.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url + "&administrator=true&actorId=" + f.Actor.Id)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-Actor"); client.DefaultRequestHeaders.Add("X-Test-Actor", f.Actor.Id.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/timelines/{Guid.NewGuid()}/entry-search?text=Alice")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url.Replace("Alice", new string('a', 301)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url.Replace("?text=Alice", ""))).StatusCode);
        var empty = await client.GetAsync(url); Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        using (var body = JsonDocument.Parse(await empty.Content.ReadAsStringAsync()))
        { Assert.Equal(0, body.RootElement.GetProperty("facts").GetArrayLength()); Assert.True(body.RootElement.TryGetProperty("coverage", out _)); }
        Assert.Equal(0, calls);
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        fake.Result = new() { Content = "Alice owns delivery.", CitedFactIds = [fact.Id] };
        // Spoofed scope/admin query fields are ignored: the authenticated server state is authoritative.
        var ok = await client.GetAsync(url + "&projectId=" + Guid.NewGuid() + "&administrator=true&actorId=" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var json = await ok.Content.ReadAsStringAsync();
        using (var body = JsonDocument.Parse(json))
        {
            Assert.Equal("Alice owns delivery.", body.RootElement.GetProperty("content").GetString());
            Assert.Equal(fact.Id, body.RootElement.GetProperty("citations")[0].GetProperty("factId").GetGuid());
            Assert.Equal(f.Entry.Id, body.RootElement.GetProperty("facts")[0].GetProperty("entryId").GetGuid());
        }
        Assert.DoesNotContain("Embedding", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password", json, StringComparison.OrdinalIgnoreCase);
        fake.Result.CitedFactIds = [Guid.NewGuid()];
        Assert.Equal(HttpStatusCode.BadGateway, (await client.GetAsync(url)).StatusCode);
        failFactory = true;
        var failure = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.BadGateway, failure.StatusCode);
        Assert.DoesNotContain("SECRET_SENTINEL", await failure.Content.ReadAsStringAsync());
        failFactory = false; fake.Result.CitedFactIds = [fact.Id];
        fake.Script = async () => { await AcceptNewSourceAsync(f, "Bob owns testing.", "bob"); };
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(url)).StatusCode);
        var before = calls;
        f.Actor.IsActive = false; await f.Db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(before, calls);
    }
}

/// <summary>Exercises the real search tool while scripting synthesis responses and in-flight state changes offline.</summary>
internal sealed class InformationFakeAgent : ICustomAgent
{
    /// <summary>Provides the structured result when no raw JSON override is set.</summary>
    public TimelineFactInformationResult Result { get; set; } = new();

    /// <summary>Injects exact model output, including JSON the typed result cannot express.</summary>
    public string? Json { get; set; }

    /// <summary>Captures the envelope actually sent to synthesis.</summary>
    public string? Message { get; private set; }

    /// <summary>Captures the real tool response so tests can distinguish fact and context payloads.</summary>
    public JsonElement? SearchReply { get; private set; }

    /// <summary>Retains the instructions supplied at initialization.</summary>
    public string Instructions { get; private set; } = "";

    /// <summary>Retains the registered tools so the fake can invoke and inspect the actual search function.</summary>
    public List<AITool> Tools { get; private set; } = [];

    /// <summary>Runs after evidence retrieval and before the fake returns its result.</summary>
    public Func<Task>? Script { get; set; }

    private EventHandler<FunctionCallEventArgs>? handlers;

    /// <summary>Tracks outstanding subscriptions, including cleanup after cancellation.</summary>
    public int HandlerCount { get; private set; }

    /// <summary>Enables a synthetic tracker event without replacing the actual search tool call.</summary>
    public bool EmitEvent { get; set; }

    /// <summary>Records subscriptions so tests can detect a leaked tracker.</summary>
    public event EventHandler<FunctionCallEventArgs>? FunctionCalled
    {
        add
        {
            handlers += value;
            HandlerCount++;
        }
        remove
        {
            handlers -= value;
            HandlerCount--;
        }
    }

    /// <summary>Captures the configured prompt and tools instead of opening a model session.</summary>
    public void Init(string agentName, string model, string instructions, List<AITool> tools)
    {
        Instructions = instructions;
        Tools = tools;
    }

    /// <summary>Fails if synthesis accidentally selects the unstructured API.</summary>
    public Task<AgentResponse> RunAsync(string message) => throw new NotSupportedException();

    /// <summary>Runs the structured script without caller cancellation.</summary>
    public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => RunAsync<T>(message, CancellationToken.None);

    /// <summary>Routes the options-bearing interface call through the same cancellable script.</summary>
    public async Task<StructuredAgentResult<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
    {
        var response = await RunAsync<T>(message, ct);
        // Model the legacy fake's returned response and delayed Result failure without
        // repeating extraction or moving it into the decorator's execution stage.
        try { return new StructuredAgentResult<T>(response, response.Result); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        { return StructuredAgentResult<T>.FromException(response, error); }
    }

    /// <summary>Retrieves real evidence before applying the scripted mutation or cancellation and emitting a structured reply.</summary>
    public async Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class
    {
        Message = message;
        ct.ThrowIfCancellationRequested();
        // Invoke the actual read-only tool so the final synthesis tests have a genuine emitted ledger.
        var search = Assert.IsAssignableFrom<AIFunction>(Assert.Single(Tools));
        Assert.Equal("search_accepted_facts", search.Name);
        var query = JsonDocument.Parse(message).RootElement.GetProperty("question").GetString();
        SearchReply = (JsonElement)(await search.InvokeAsync(new AIFunctionArguments { ["query"] = query }, ct))!;
        if (EmitEvent) handlers?.Invoke(this, new FunctionCallEventArgs { Function = new FunctionCall { ID = "fake", Name = "fake", Executed = true } });
        if (Script is not null) await Script();
        ct.ThrowIfCancellationRequested();
        var json = Json ?? JsonSerializer.Serialize(new { Decision = "Answer", Result.Content, Result.CitedFactIds,
            Result.CitedContextEvidenceIds, RefusalReason = (string?)null });
        return new AgentResponse<T>(new AgentResponse(new ChatMessage(ChatRole.Assistant, json)), JsonSerializerOptions.Default);
    }
}
