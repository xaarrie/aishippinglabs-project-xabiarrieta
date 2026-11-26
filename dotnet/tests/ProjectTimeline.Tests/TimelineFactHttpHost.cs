using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;

namespace ProjectTimeline.Tests;

/// <summary>Hosts fact endpoints in process with fixture authentication, scripted dependencies, and captured logs.</summary>
internal sealed class TimelineFactHttpHost : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly DbContextOptions<ProjectTimelineDbContext> options;
    private readonly bool ownsDatabase;

    /// <summary>Context used to seed the host and inspect its persisted state.</summary>
    public ProjectTimelineDbContext Db { get; }

    /// <summary>In-process client initialized with the fixture actor's header.</summary>
    public HttpClient Client { get; private set; } = null!;

    /// <summary>Actor seeded as project owner and entry author.</summary>
    public User Actor { get; } = new() { Email = "http@example.test", DisplayName = "Author", PasswordHash = "HTTP_SECRET_SENTINEL" };

    /// <summary>Project containing the test timeline.</summary>
    public Project Project { get; } = new() { Code = "H", Name = "HTTP" };

    /// <summary>Timeline used by the fact and backfill endpoints.</summary>
    public Timeline Timeline { get; } = new() { Code = "H", Name = "HTTP" };

    /// <summary>Original entry whose fact endpoints are exercised.</summary>
    public TimelineEntry Entry { get; } = new() { EntryNumber = 2, Title = "Original", Content = "Alice owns delivery." };

    /// <summary>Scripted review agent returned by the host's factory.</summary>
    public FactReviewFakeAgent Agent { get; } = new();

    /// <summary>Forces review-agent resolution to throw an error containing the redaction sentinel.</summary>
    public bool FailFactory { get; set; }

    /// <summary>Number of review-agent factory invocations, including failed ones.</summary>
    public int AgentConstructions { get; private set; }

    /// <summary>Number of reconciliation client factory invocations.</summary>
    public int ReconciliationClientConstructions { get; private set; }

    /// <summary>Number of requests received by the reconciliation handler, including failures.</summary>
    public int ReconciliationCalls { get; private set; }

    /// <summary>Decision state emitted by the reconciliation handler after the tool step.</summary>
    public string ReconciliationState { get; set; } = "Accepted";

    /// <summary>Optional related fact ID included in the decision.</summary>
    public Guid? ReconciliationRelatedId { get; set; }

    /// <summary>Forces the scripted reconciliation transport to return HTTP 429.</summary>
    public bool FailReconciliation { get; set; }

    /// <summary>Enables scripted responses for clarification regeneration and invalidation.</summary>
    public bool EnableClarificationFixture { get; set; }

    /// <summary>Optional target to invalidate in a scripted clarification decision.</summary>
    public Guid? ClarificationInvalidationId { get; set; }

    /// <summary>Copies of the parsed reconciliation requests that reached the scripted reply path.</summary>
    public List<JsonNode> ReconciliationRequests { get; } = [];

    private readonly HttpClient reconciliationTransport;

    /// <summary>Formatted messages and exception text captured from the test host.</summary>
    public List<string> Logs { get; } = [];

    /// <summary>Route for the current entry's facts.</summary>
    public string Facts => $"/api/entries/{Entry.Id}/facts";

    /// <summary>Route for planning a review of the current entry.</summary>
    public string Plan => $"/api/entries/{Entry.Id}/fact-proposals";

    /// <summary>Route for backfilling facts on the fixture timeline.</summary>
    public string Backfill => $"/api/timelines/{Timeline.Id}/fact-backfill";

    /// <summary>Builds the acceptance route for a proposal ID.</summary>
    public string Accept(Guid id) => $"{Plan}/{id}/accept";

    /// <summary>Builds the host around supplied options or a unique in-memory store, without starting it yet.</summary>
    private TimelineFactHttpHost(DbContextOptions<ProjectTimelineDbContext>? externalOptions, ITimelineFactProvider? provider)
    {
        reconciliationTransport = new HttpClient(new ReconciliationHandler(this));
        ownsDatabase = externalOptions is null;
        options = externalOptions ?? new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        Db = new(options);
        // Empty configuration sources: no application settings, user secrets, JWT keys or Program.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.AddProvider(new CaptureLogs(Logs));
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Test", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRouting();
        builder.Services.AddScoped(_ => new ProjectTimelineDbContext(options));
        builder.Services.AddScoped(sp => new TimelineFactApplication(sp.GetRequiredService<ProjectTimelineDbContext>(), () =>
        {
            AgentConstructions++;
            if (FailFactory) throw new InvalidOperationException("HTTP_SECRET_SENTINEL provider credential");
            return Agent;
        }, sp.GetRequiredService<TimelineFactProcessing>(), () =>
        {
            ReconciliationClientConstructions++;
            return new CustomOpenAIClient("offline-test", reconciliationTransport);
        }));
        builder.Services.AddSingleton(new TimelineFactProcessing(() => new(options), provider ?? new NeverProvider()));
        app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseTimelineFactBodyBounds();
        app.MapTimelineFacts();
    }

    /// <summary>Seeds the fixture and starts the test server without provisioning or migrating a caller-owned store.</summary>
    public static async Task<TimelineFactHttpHost> CreateAsync(DbContextOptions<ProjectTimelineDbContext>? externalOptions = null,
        ITimelineFactProvider? provider = null)
    {
        var h = new TimelineFactHttpHost(externalOptions, provider);
        try
        {
            if (h.Db.Database.IsRelational()) h.Actor.IDUserRole = await h.Db.UserRoles.Select(x => x.Id).FirstAsync();
            h.Project.OwnerId = h.Actor.Id;
            h.Timeline.ProjectId = h.Project.Id;
            h.Entry.TimelineId = h.Timeline.Id;
            h.Entry.AuthorId = h.Actor.Id;
            h.Db.AddRange(h.Actor, h.Project, h.Timeline, h.Entry);
            await h.Db.SaveChangesAsync();
            await h.app.StartAsync();
            h.Client = h.app.GetTestClient();
            h.Client.DefaultRequestHeaders.Add("X-Test-Actor", h.Actor.Id.ToString());
            return h;
        }
        catch
        {
            await h.DisposeAsync();
            throw;
        }
    }

    /// <summary>Sends a POST with optional JSON and can force chunked transfer for body-limit tests.</summary>
    public async Task<HttpResponseMessage> PostAsync(string url, string? json = null, bool unknownLength = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (json is not null) request.Content = unknownLength ? new UnknownLengthJson(json) : new StringContent(json, Encoding.UTF8, "application/json");
        if (request.Content is not null) request.Content.Headers.ContentType = new("application/json");
        if (unknownLength) request.Headers.TransferEncodingChunked = true;
        return await Client.SendAsync(request);
    }

    /// <summary>Disposes the host and clients, removing only the default store owned by this fixture.</summary>
    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        reconciliationTransport.Dispose();
        try { await app.DisposeAsync(); }
        finally
        {
            try
            {
                if (ownsDatabase) await Db.Database.EnsureDeletedAsync(); // Only the default unique InMemory store.
            }
            finally { await Db.DisposeAsync(); }
        }
    }

    /// <summary>Supplies clarification, tool-call, and decision envelopes for offline reconciliation.</summary>
    private sealed class ReconciliationHandler(TimelineFactHttpHost host) : HttpMessageHandler
    {
        /// <summary>Records the request and returns the appropriate scripted completion or configured failure.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            host.ReconciliationCalls++;
            if (host.FailReconciliation)
                return new(HttpStatusCode.TooManyRequests) { Content = new StringContent("HTTP_SECRET_SENTINEL provider failure") };
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            var messages = body["messages"]!.AsArray();
            var input = JsonNode.Parse(messages[1]!["content"]!.GetValue<string>())!;
            host.ReconciliationRequests.Add(body.DeepClone());
            if (host.EnableClarificationFixture && input["explanation"] is not null)
            {
                var regeneration = new JsonObject { ["inputId"] = input["inputId"]!.DeepClone(),
                    ["candidateId"] = input["candidate"]!["id"]!.DeepClone(), ["fact"] = new JsonObject {
                        ["claim"] = input["candidate"]!["claim"]!.DeepClone(), ["entityKey"] = input["candidate"]!["entityKey"]!.DeepClone(),
                        ["entityType"] = input["candidate"]!["entityType"]!.DeepClone(), ["sourceQuote"] = input["candidate"]!["sourceQuote"]!.DeepClone(),
                        ["sourceKind"] = input["candidate"]!["sourceKind"]!.DeepClone() } };
                var generated = new { id = "offline", model = "gpt-4o-mini", created = 0,
                    choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = regeneration.ToJsonString() } } } };
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(generated), Encoding.UTF8, "application/json") };
            }
            // Ask for accepted evidence first; only issue a decision after the tool result comes back.
            if (!messages.Any(x => x!["role"]!.GetValue<string>() == "tool"))
            {
                var query = input["candidate"]!["claim"]!.GetValue<string>();
                if (query.Length > 300) query = query[..300];
                var call = new { id = "search-1", type = "function", function = new {
                    name = "search_accepted_facts", arguments = JsonSerializer.Serialize(new { query, limit = 10 }) } };
                var toolEnvelope = new { id = "offline", model = "gpt-4o-mini", created = 0,
                    choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new { role = "assistant", content = (string?)null, tool_calls = new[] { call } } } } };
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(toolEnvelope), Encoding.UTF8, "application/json") };
            }
            var reply = new JsonObject
            {
                ["inputId"] = input["inputId"]!.DeepClone(),
                ["candidateId"] = input["candidate"]!["id"]!.DeepClone(),
                ["state"] = host.ReconciliationState,
                ["reason"] = host.ReconciliationState == "Conflict" ? "Claims conflict." : null,
                ["relatedIds"] = host.ReconciliationRelatedId is Guid id ? new JsonArray(id.ToString("D")) : new JsonArray(),
                ["invalidations"] = host.EnableClarificationFixture && input["clarification"]!.GetValue<bool>() && host.ClarificationInvalidationId is Guid invalidated
                    ? new JsonArray(new JsonObject { ["factId"] = invalidated.ToString("D"), ["reason"] = "Explicit clarification supersedes this fact." }) : new JsonArray()
            };
            var envelope = new { id = "offline", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = reply.ToJsonString() } } } };
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(envelope), Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Streams JSON without an advertised content length.</summary>
    private sealed class UnknownLengthJson(string json) : HttpContent
    {
        /// <summary>Reports an unknown length even though the fixture text is already available.</summary>
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        /// <summary>Writes the source JSON as UTF-8 to the request stream.</summary>
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(Encoding.UTF8.GetBytes(json)).AsTask();
    }

    /// <summary>Fails on any provider use in tests that do not supply an extraction dependency.</summary>
    private sealed class NeverProvider : ITimelineFactProvider
    {
        /// <summary>Detects unexpected access to the provider's model label.</summary>
        public string ExtractionModel => throw new InvalidOperationException("Enqueue must not resolve provider");

        /// <summary>Rejects any extraction call.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) => throw new InvalidOperationException("No provider calls");

        /// <summary>Rejects any embedding call.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => throw new InvalidOperationException("No provider calls");
    }

    /// <summary>Collects logs for response and exception redaction assertions.</summary>
    private sealed class CaptureLogs(List<string> logs) : ILoggerProvider, ILogger
    {
        /// <summary>Returns this shared collector regardless of category.</summary>
        public ILogger CreateLogger(string categoryName) => this;

        /// <summary>Does not track scope state.</summary>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <summary>Accepts messages at any level passed to this collector.</summary>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <summary>Appends a formatted message and any exception text under the list lock.</summary>
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (logs) logs.Add(formatter(state, exception) + exception?.ToString());
        }

        /// <summary>Leaves the caller-owned log collection available for assertions.</summary>
        public void Dispose() { }
    }
}

/// <summary>Authenticates fixture requests from an actor header rather than production credentials.</summary>
internal sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    /// <summary>Creates a principal with the supplied actor ID, or returns no result when the header is absent.</summary>
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Test-Actor", out var actor)) return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, actor.ToString())], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
