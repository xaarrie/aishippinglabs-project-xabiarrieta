using System.Net;
using System.Text;
using System.Text.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises the clarification HTTP routes and their generation, authorization, and evidence boundaries with an in-process host.</summary>
public sealed class TimelineEntryClarificationApiTests
{
    /// <summary>Builds fixture identities from test-only headers, including an optional administrator claim.</summary>
    private sealed class ClarificationAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        /// <summary>Returns no identity without an actor header; otherwise creates the claims for that test request.</summary>
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Actor", out var actor)) return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, actor.ToString()) };
            if (Request.Headers.ContainsKey("X-Test-Admin")) claims.Add(new(ClaimTypes.Role, "Admin"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }

    /// <summary>Supplies UTF-8 JSON without advertising its length for streaming body-limit tests.</summary>
    private sealed class UnknownLengthJson(string text) : HttpContent
    {
        /// <summary>Forces the request body to be measured as it is read.</summary>
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        /// <summary>Writes the supplied text as UTF-8 bytes.</summary>
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();
    }

    /// <summary>Owns the test server, isolated store, and scripted extraction and reconciliation behavior.</summary>
    private sealed class Host : IAsyncDisposable, ITimelineFactProvider
    {
        private readonly string database = Guid.NewGuid().ToString();

        /// <summary>Options that let each request open a context on the same fixture store.</summary>
        public DbContextOptions<ProjectTimelineDbContext> Options => new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(database).Options;

        /// <summary>Creates a guarded context for fixture setup or verification.</summary>
        public ProjectTimelineDbContext Db() => new(Options);
        public User Actor = new() { Email = "clarification-api@example.test", DisplayName = "Writer", PasswordHash = "test" };
        public Project Project = new() { Code = "P", Name = "Project" };
        public Timeline Timeline = new() { Code = "T", Name = "Timeline" };
        public TimelineEntry Entry = null!;
        public WebApplication App = null!;
        public HttpClient Client = null!;
        public int Calls;
        public int ReconciliationCalls;
        private HttpClient reconciliationTransport = null!;
        public TimelineFactExtraction? Seen;
        public Func<TimelineFactExtraction, TimelineFactExtractionOutcome>? OnExtract;
        public FactReviewFakeAgent Agent = new();
        public TimelineFactExtractionOutcome Outcome = new([], [new("owner", "Who owns delivery?"), new("date", "When is delivery?")], []);

        /// <summary>Base clarification route for the seeded entry.</summary>
        public string Path => $"/api/entries/{Entry.Id}/fact-clarifications";

        /// <summary>Model label stored by the offline extraction fixture.</summary>
        public string ExtractionModel => "offline-clarification";

        /// <summary>Rejects dispatch through the candidates-only extraction path.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) =>
            throw new InvalidOperationException("Structured extraction must be forwarded.");

        /// <summary>Records the frozen input and returns the configured structured outcome.</summary>
        public Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            Calls++;
            Seen = source.Freeze();
            return Task.FromResult(OnExtract?.Invoke(source) ?? Outcome);
        }

        /// <summary>Fails if a route unexpectedly requests an embedding.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new InvalidOperationException("No embeddings.");

        /// <summary>Seeds the initial entry and starts the real route pipeline with fixture-only dependencies.</summary>
        public static async Task<Host> Create()
        {
            var h = new Host();
            h.reconciliationTransport = new HttpClient(new ReconciliationHandler(h));
            await using (var db = h.Db())
            {
                h.Project.OwnerId = h.Actor.Id; h.Timeline.ProjectId = h.Project.Id;
                db.AddRange(h.Actor, h.Project, h.Timeline); await db.SaveChangesAsync();
                h.Entry = await new TimelineService(db).AddEntryAsync(h.Timeline.Id, h.Actor.Id, "Delivery", "Delivery is planned.", default);
            }
            var b = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            b.WebHost.UseTestServer();
            b.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, ClarificationAuthentication>("Test", _ => { });
            b.Services.AddAuthorization(); b.Services.AddRouting();
            b.Services.AddSingleton(h.Options); b.Services.AddScoped(_ => h.Db());
            b.Services.AddTimelineFacts(new ConfigurationBuilder().Build());
            // Register the adapter; request scope disposal must not shut down the whole test host.
            b.Services.AddScoped<ITimelineFactProvider>(_ => new Provider(h));
            b.Services.AddScoped(sp => new TimelineFactApplication(sp.GetRequiredService<ProjectTimelineDbContext>(), () => h.Agent,
                sp.GetRequiredService<TimelineFactProcessing>(),
                () => new CustomOpenAIClient("offline-test", h.reconciliationTransport)));
            h.App = b.Build();
            h.App.UseRouting();
            h.App.UseAuthentication();
            h.App.UseAuthorization();
            h.App.UseTimelineFactBodyBounds();
            h.App.MapTimelineFacts();
            await h.App.StartAsync();

            h.Client = h.App.GetTestClient();
            h.Client.DefaultRequestHeaders.Add("X-Test-Actor", h.Actor.Id.ToString());
            return h;
        }

        /// <summary>Opens the same model and store without write guards to seed deliberately inconsistent data.</summary>
        public DbContext Raw()
        {
            using var db = Db();
            return new(new DbContextOptionsBuilder().UseInMemoryDatabase(database).UseModel(db.Model).Options);
        }

        /// <summary>Sends a serialized JSON POST and leaves response disposal to the caller.</summary>
        public Task<HttpResponseMessage> Post(string path, object body) => Client.PostAsync(path,
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));

        /// <summary>Reads and parses the successful clarification state response.</summary>
        public async Task<JsonElement> Read()
        {
            using var response = await Client.GetAsync(Path);
            return await Json(response);
        }

        /// <summary>Starts generation, verifies that it is blocked on answers, and returns the IDs from the read route.</summary>
        public async Task<(Guid Generation, Guid[] Questions)> Pause()
        {
            using var response = await Post($"/api/entries/{Entry.Id}/fact-generation", new { });
            var state = await Json(response);
            Assert.Equal("AwaitingClarification", state.GetProperty("lifecycleState").GetString());
            Assert.False(state.GetProperty("canGenerate").GetBoolean());
            Assert.False(state.GetProperty("canRegenerate").GetBoolean());
            var read = await Read();
            Assert.False(read.GetProperty("canResume").GetBoolean());
            return (read.GetProperty("generationId").GetGuid(), read.GetProperty("current").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray());
        }

        /// <summary>Posts answer text bound to a specific generation and question.</summary>
        public Task<HttpResponseMessage> Answer(Guid generation, Guid question, string answer) =>
            Post(Path + $"/{question}/answer", new { expectedGenerationId = generation, answer });

        /// <summary>Disposes the test client, server, and scripted reconciliation transport.</summary>
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
            reconciliationTransport.Dispose();
        }
    }

    /// <summary>Scripts a search tool request and an accepted reconciliation decision without network calls.</summary>
    private sealed class ReconciliationHandler(Host host) : HttpMessageHandler
    {
        /// <summary>Returns the next completion based on whether the request already includes a tool result.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            host.ReconciliationCalls++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var messages = body.RootElement.GetProperty("messages");
            using var input = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
            var candidate = input.RootElement.GetProperty("candidate");
            object envelope;
            if (!messages.EnumerateArray().Any(x => x.GetProperty("role").GetString() == "tool"))
            {
                var call = new { id = "search-1", type = "function", function = new {
                    name = "search_accepted_facts", arguments = JsonSerializer.Serialize(new {
                        query = candidate.GetProperty("claim").GetString(), limit = 10 }) } };
                envelope = new { id = "offline", model = "gpt-4o-mini", created = 0,
                    choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new {
                        role = "assistant", content = (string?)null, tool_calls = new[] { call } } } } };
            }
            else
            {
                var reply = new { inputId = input.RootElement.GetProperty("inputId"),
                    candidateId = candidate.GetProperty("id"), state = "Accepted", reason = (string?)null,
                    relatedIds = Array.Empty<Guid>(), invalidations = Array.Empty<object>() };
                envelope = new { id = "offline", model = "gpt-4o-mini", created = 0,
                    choices = new[] { new { index = 0, finish_reason = "stop", message = new {
                        role = "assistant", content = JsonSerializer.Serialize(reply) } } } };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(envelope), Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Adapts the host to a scoped provider without tying the host's lifetime to a request scope.</summary>
    private sealed class Provider(Host host) : ITimelineFactProvider
    {
        /// <summary>Exposes the host's offline model label.</summary>
        public string ExtractionModel => host.ExtractionModel;

        /// <summary>Forwards legacy extraction so the fixture can detect unexpected use.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) => host.ExtractAsync(source, ct);

        /// <summary>Forwards structured extraction to the host's scripted outcome.</summary>
        public Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct) => host.ExtractOutcomeAsync(source, ct);

        /// <summary>Forwards embedding to the host, which rejects it in this fixture.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => host.EmbedAsync(claim, ct);
    }

    /// <summary>Asserts HTTP 200 before parsing an owned response body as JSON.</summary>
    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
    }

    /// <summary>Checks that only explicit resume with all recorded answers starts a new generation carrying frozen answer evidence.</summary>
    [Fact]
    public async Task Current_questions_answers_and_explicit_resume_use_server_identity_and_frozen_carry()
    {
        await using var h = await Host.Create();
        // Before generation, the route exists but has no current clarification questions.
        var initial = await h.Read();
        Assert.Empty(initial.GetProperty("current").EnumerateArray());
        var (generation, questions) = await h.Pause(); Assert.Equal(1, h.Calls);
        using (var unanswered = await h.Post(h.Path + "/resume", new { expectedGenerationId = generation }))
            Assert.Equal(HttpStatusCode.Conflict, unanswered.StatusCode);
        using (var answer = await h.Answer(generation, questions[0], "Friday")) await Json(answer);
        Assert.Equal(1, h.Calls);
        using (var partial = await h.Post(h.Path + "/resume", new { expectedGenerationId = generation }))
            Assert.Equal(HttpStatusCode.Conflict, partial.StatusCode);
        using (var plan = await h.Post($"/api/entries/{h.Entry.Id}/fact-proposals", new { }))
            Assert.Equal(HttpStatusCode.Conflict, plan.StatusCode);
        using (var generate = await h.Post($"/api/entries/{h.Entry.Id}/fact-generation", new { regenerate = true, expectedGenerationId = generation }))
            Assert.Equal(HttpStatusCode.Conflict, generate.StatusCode);
        using (var answer = await h.Answer(generation, questions[1], "Alice")) await Json(answer);
        var ready = await h.Read(); Assert.True(ready.GetProperty("canResume").GetBoolean());
        Assert.All(ready.GetProperty("current").EnumerateArray(), x =>
        { Assert.False(x.GetProperty("canAnswer").GetBoolean()); Assert.Equal(h.Actor.Id, x.GetProperty("answeredById").GetGuid()); });
        Assert.Equal(1, h.Calls);
        h.Outcome = new([], [], []);
        using (var resume = await h.Post(h.Path + "/resume", new { expectedGenerationId = generation }))
            Assert.Equal("Empty", (await Json(resume)).GetProperty("lifecycleState").GetString());
        Assert.Equal(2, h.Calls); Assert.Equal(2, h.Seen!.Input!.Answers.Count);
        var carried = await h.Read();
        Assert.NotEqual(generation, carried.GetProperty("generationId").GetGuid());
        Assert.Equal(2, carried.GetProperty("current").GetArrayLength());
        Assert.All(carried.GetProperty("current").EnumerateArray(), x => Assert.Equal("CarriedAnswer", x.GetProperty("binding").GetString()));
        using (var stale = await h.Post(h.Path + "/resume", new { expectedGenerationId = generation }))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        await using var db = h.Db(); Assert.Equal(h.Entry.Content, (await db.TimelineEntries.SingleAsync()).Content);
        Assert.Empty(await db.TimelineFacts.ToListAsync());
    }

    /// <summary>Distinguishes anonymous, inactive, foreign, and read-only reviewer access to the clarification routes.</summary>
    [Theory]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    [InlineData("inactive", HttpStatusCode.Forbidden)]
    [InlineData("foreign", HttpStatusCode.Forbidden)]
    [InlineData("reviewer", HttpStatusCode.OK)]
    public async Task Scope_and_active_account_are_authoritative(string identity, HttpStatusCode readCode)
    {
        await using var h = await Host.Create(); var (generation, questions) = await h.Pause();
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        await using (var db = h.Db())
        {
            if (identity == "inactive")
            { var actor = await db.Users.SingleAsync(); actor.IsActive = false; await db.SaveChangesAsync(); h.Client.DefaultRequestHeaders.Add("X-Test-Actor", actor.Id.ToString()); }
            if (identity is "foreign" or "reviewer")
            {
                var user = new User { Email = "other@example.test", DisplayName = "Other", PasswordHash = "test" };
                db.Add(user);
                if (identity == "reviewer") db.ProjectParticipants.Add(new() { ProjectId = h.Project.Id, UserId = user.Id, ProjectRoleName = "Reviewer" });
                await db.SaveChangesAsync(); h.Client.DefaultRequestHeaders.Add("X-Test-Actor", user.Id.ToString());
            }
        }
        using var read = await h.Client.GetAsync(h.Path); Assert.Equal(readCode, read.StatusCode);
        if (identity == "reviewer")
        { var state = await Json(read); Assert.False(state.GetProperty("canAnswer").GetBoolean()); Assert.False(state.GetProperty("canResume").GetBoolean()); }
        using var answer = await h.Answer(generation, questions[0], "Actual answer");
        using var resume = await h.Post(h.Path + "/resume", new { expectedGenerationId = generation });
        var denied = identity == "anonymous" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
        Assert.Equal(denied, answer.StatusCode); Assert.Equal(denied, resume.StatusCode); Assert.Equal(1, h.Calls);
    }

    /// <summary>Checks that an administrator claim does not bypass the persisted active-account or entry lookup checks.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Administrator_claim_still_requires_active_persisted_account_and_existing_scope(bool inactive)
    {
        await using var h = await Host.Create(); var (generation, questions) = await h.Pause();
        var role = new UserRole { RoleName = "Admin" };
        var admin = new User { Email = "admin@example.test", DisplayName = "Admin", PasswordHash = "test", IDUserRole = role.Id, IsActive = !inactive };
        await using (var db = h.Db()) { db.AddRange(role, admin); await db.SaveChangesAsync(); }
        h.Client.DefaultRequestHeaders.Remove("X-Test-Actor");
        h.Client.DefaultRequestHeaders.Add("X-Test-Actor", admin.Id.ToString()); h.Client.DefaultRequestHeaders.Add("X-Test-Admin", "true");
        using var read = await h.Client.GetAsync(h.Path); Assert.Equal(inactive ? HttpStatusCode.Forbidden : HttpStatusCode.OK, read.StatusCode);
        using var answer = await h.Answer(generation, questions[0], "Actual admin answer");
        Assert.Equal(inactive ? HttpStatusCode.Forbidden : HttpStatusCode.OK, answer.StatusCode);
        using var foreign = await h.Client.GetAsync($"/api/entries/{Guid.NewGuid()}/fact-clarifications");
        Assert.Equal(inactive ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(1, h.Calls);
    }

    /// <summary>Checks request bounds and generation and question mismatches without saving answers or restarting extraction.</summary>
    [Theory]
    [InlineData("empty", HttpStatusCode.BadRequest)]
    [InlineData("long", HttpStatusCode.BadRequest)]
    [InlineData("foreign", HttpStatusCode.NotFound)]
    [InlineData("generation", HttpStatusCode.Conflict)]
    public async Task Invalid_answer_requests_fail_closed(string kind, HttpStatusCode expected)
    {
        await using var h = await Host.Create(); var (generation, questions) = await h.Pause();
        using var response = await h.Answer(kind == "generation" ? Guid.NewGuid() : generation,
            kind == "foreign" ? Guid.NewGuid() : questions[0], kind == "empty" ? " " : kind == "long" ? new string('x', 4001) : "Alice");
        Assert.Equal(expected, response.StatusCode); Assert.Equal(1, h.Calls);
        await using var db = h.Db(); Assert.All(await db.TimelineEntryClarifications.ToListAsync(), x => Assert.Null(x.Answer));
    }

    /// <summary>Checks that callers cannot supply server-owned provenance, readiness, or snapshot fields.</summary>
    [Theory]
    [InlineData("answer", "author")]
    [InlineData("answer", "sourceFingerprint")]
    [InlineData("answer", "ready")]
    [InlineData("resume", "snapshot")]
    public async Task Strict_bodies_reject_forged_fields(string action, string field)
    {
        await using var h = await Host.Create(); var (generation, questions) = await h.Pause();
        using var response = await h.Post(h.Path + (action == "answer" ? $"/{questions[0]}/answer" : "/resume"),
            new Dictionary<string, object> { ["expectedGenerationId"] = generation, [field] = "forged", [action == "answer" ? "answer" : "support"] = "Alice" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Equal(1, h.Calls);
    }

    /// <summary>Checks that null and incomplete JSON fail before any extraction dispatch.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("{")]
    public async Task Malformed_clarification_requests_are_bad_requests(string json)
    {
        await using var h = await Host.Create();
        using var response = await h.Client.PostAsync(h.Path + "/resume", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Equal(0, h.Calls);
    }

    /// <summary>Checks that both fixed-length and chunked bodies over the limit return HTTP 413 without extraction.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clarification_routes_retain_body_bounds(bool chunked)
    {
        await using var h = await Host.Create();
        using HttpContent body = chunked ? new UnknownLengthJson(new string('x', 65537)) : new StringContent(new string('x', 65537));
        body.Headers.ContentType = new("application/json");
        if (chunked) h.Client.DefaultRequestHeaders.TransferEncodingChunked = true;
        using var response = await h.Client.PostAsync(h.Path + "/resume", body);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode); Assert.Equal(0, h.Calls);
    }

    /// <summary>Corrupts one part of persisted proof and checks conflict responses and the facts route's refresh flag.</summary>
    [Theory]
    [InlineData("input")]
    [InlineData("source")]
    [InlineData("answer")]
    public async Task Corrupt_current_proof_returns_conflict_not_empty_success(string kind)
    {
        await using var h = await Host.Create(); var (generation, questions) = await h.Pause();
        using (var answer = await h.Answer(generation, questions[0], "Friday")) await Json(answer);
        await using (var raw = h.Raw())
        {
            var job = await raw.Set<TimelineFactJob>().SingleAsync(x => x.Id == generation);
            if (kind == "input") job.ExtractionInputJson = "{}";
            if (kind == "source") job.SourceFingerprint = new string('A', 64);
            if (kind == "answer") (await raw.Set<TimelineEntryClarification>().SingleAsync(x => x.Id == questions[0])).AnsweredById = null;
            await raw.SaveChangesAsync();
        }
        using var read = await h.Client.GetAsync(h.Path); Assert.Equal(HttpStatusCode.Conflict, read.StatusCode);
        using var write = await h.Answer(generation, questions[1], "Alice"); Assert.Equal(HttpStatusCode.Conflict, write.StatusCode);
        using var resume = await h.Post(h.Path + "/resume", new { expectedGenerationId = generation });
        Assert.Equal(HttpStatusCode.Conflict, resume.StatusCode); Assert.Equal(1, h.Calls);
        using var facts = await h.Client.GetAsync($"/api/entries/{h.Entry.Id}/facts");
        var state = await Json(facts); Assert.True(state.GetProperty("refreshRequired").GetBoolean());
    }

    /// <summary>Races two answer requests and checks that one wins and a fresh read shows exactly one answer.</summary>
    [Fact]
    public async Task Concurrent_human_requests_never_replace_the_winner_and_fresh_read_recovers()
    {
        await using var h = await Host.Create(); var (generation, questions) = await h.Pause();
        var responses = await Task.WhenAll(h.Answer(generation, questions[0], "Friday"), h.Answer(generation, questions[0], "Monday"));
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
            var read = await h.Read();
            Assert.Single(read.GetProperty("current").EnumerateArray(), x => x.GetProperty("answer").ValueKind == JsonValueKind.String);
            Assert.Equal(1, h.Calls);
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    /// <summary>Verifies that truncating historical rows does not truncate the current questions or make them unanswerable.</summary>
    [Fact]
    public async Task Bounded_history_cannot_hide_current_questions()
    {
        await using var h = await Host.Create(); var (generation, questions) = await h.Pause();
        // Raw historical padding is not trusted current evidence and never participates in the job snapshot.
        await using (var raw = h.Raw())
        {
            for (var i = 0; i < 101; i++) raw.Add(new TimelineEntryClarification { EntryId = h.Entry.Id,
                GenerationId = Guid.NewGuid(), QuestionKey = "old-" + i, Question = "Historical question?",
                SourceFingerprint = TimelineFactEvidence.Fingerprint(h.Entry) });
            await raw.SaveChangesAsync();
        }
        var read = await h.Read(); Assert.True(read.GetProperty("truncated").GetBoolean());
        Assert.Equal(100, read.GetProperty("history").GetArrayLength());
        Assert.Equal(2, read.GetProperty("current").GetArrayLength());
        Assert.All(read.GetProperty("current").EnumerateArray(), x => Assert.Equal(generation, x.GetProperty("generationId").GetGuid()));
        using var answer = await h.Answer(generation, questions[0], "Friday"); await Json(answer);
    }

    /// <summary>Resumes from actual answers and verifies that acceptance leaves them visible but no longer writable.</summary>
    [Fact]
    public async Task Actual_answers_remain_visible_after_normal_review_acceptance_and_lock_further_writes()
    {
        await using var h = await Host.Create(); var (generation, questions) = await h.Pause();
        foreach (var id in questions) { using var answer = await h.Answer(generation, id, "Alice owns delivery."); await Json(answer); }
        h.OnExtract = source =>
        {
            var span = TimelineFactSourceEvidence.Create(source).First(x => x.SourceKind == "Clarification");
            return new([new("Alice owns delivery.", "alice", "Person", span.Text, "Clarification")], [], [new(0, span.Id, [span])]);
        };
        using (var resume = await h.Post(h.Path + "/resume", new { expectedGenerationId = generation }))
            Assert.Equal("Pending", (await Json(resume)).GetProperty("lifecycleState").GetString());
        using var stateResponse = await h.Client.GetAsync($"/api/entries/{h.Entry.Id}/facts");
        var draft = Assert.Single((await Json(stateResponse)).GetProperty("pendingFacts").EnumerateArray());
        Assert.Equal("Draft", draft.GetProperty("status").GetString());
        var factId = draft.GetProperty("id").GetGuid();
        using var accept = await h.Client.PostAsync($"/api/entries/{h.Entry.Id}/fact-reconciliation/{factId}", null);
        var receipt = await Json(accept);
        Assert.Equal(factId, receipt.GetProperty("factId").GetGuid());
        Assert.Equal("Accepted", receipt.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, receipt.GetProperty("reason").ValueKind);
        Assert.Empty(receipt.GetProperty("relatedIds").EnumerateArray());
        Assert.Equal("BoundedLexicalSearchNotExhaustive", receipt.GetProperty("coverage").GetProperty("searchStatus").GetString());
        Assert.Equal(2, h.ReconciliationCalls);
        var read = await h.Read(); Assert.Equal("Reconciled", read.GetProperty("lifecycleState").GetString());
        Assert.Equal(2, read.GetProperty("current").GetArrayLength());
        Assert.All(read.GetProperty("current").EnumerateArray(), x =>
        { Assert.Equal("Alice owns delivery.", x.GetProperty("answer").GetString()); Assert.False(x.GetProperty("canAnswer").GetBoolean()); });
        Assert.False(read.GetProperty("canResume").GetBoolean()); Assert.Equal(2, h.Calls);
        using var locked = await h.Answer(generation, questions[0], "Changed"); Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
        await using var db = h.Db(); var fact = await db.TimelineFacts.SingleAsync();
        Assert.True(fact.Valid); Assert.Equal("Clarification", fact.SourceKind);
        Assert.Equal(factId, fact.Id); Assert.Equal("Accepted", fact.Status);
        Assert.Null(fact.Embedding); Assert.Null(fact.EmbeddedAtUtc);
        Assert.Equal(questions.Order(), read.GetProperty("current").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).Order());
        Assert.Equal(h.Entry.Content, (await db.TimelineEntries.SingleAsync()).Content);
    }

    /// <summary>Checks that replacing an answer fails and that editing and restoring the source leaves only read-only history.</summary>
    [Fact]
    public async Task Append_once_answers_and_source_edit_restore_preserve_read_only_history()
    {
        await using var h = await Host.Create(); var (generation, questions) = await h.Pause();
        using (var answer = await h.Answer(generation, questions[0], "Friday")) await Json(answer);
        using (var overwrite = await h.Answer(generation, questions[0], "Monday")) Assert.Equal(HttpStatusCode.Conflict, overwrite.StatusCode);
        await using (var db = h.Db())
        {
            var source = await db.TimelineEntries.SingleAsync(); source.Content = "Edited"; await db.SaveChangesAsync();
            source.Content = h.Entry.Content; await db.SaveChangesAsync();
        }
        var history = await h.Read(); Assert.Empty(history.GetProperty("current").EnumerateArray());
        Assert.Equal(2, history.GetProperty("history").GetArrayLength());
        Assert.Contains(history.GetProperty("history").EnumerateArray(), x => x.GetProperty("answer").GetString() == "Friday");
        Assert.All(history.GetProperty("history").EnumerateArray(), x => Assert.False(x.GetProperty("canAnswer").GetBoolean()));
        using var stale = await h.Answer(generation, questions[1], "Alice"); Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }
}
