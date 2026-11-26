using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using Microsoft.Extensions.AI;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises persisted fact clarification, authenticated historical context, and native search bounds through the API.</summary>
public sealed class TimelineFactClarificationTests
{
    /// <summary>Uses leading and trailing whitespace, CRLF, and a surrogate pair to make evidence rewriting visible.</summary>
    private const string Explanation = "  In 2020, Alice owned delivery.\r\n🧭  ";

    /// <summary>Provides the revised claim independently of the exact explanation literal.</summary>
    private const string RevisedClaim = "Alice owned delivery in 2020.";

    /// <summary>Scripts regeneration and reconciliation replies, including native searches and deliberately invalid outcomes.</summary>
    private sealed class ClarificationTransport : HttpMessageHandler
    {
        /// <summary>Selects acceptance with invalidation instead of an unresolved conflict.</summary>
        public bool Resolve { get; set; }

        /// <summary>Forces the transport to respond with a rate-limit status.</summary>
        public bool Fail { get; set; }

        /// <summary>Counts every transport attempt, including forced HTTP failures.</summary>
        public int Calls { get; private set; }

        /// <summary>Captures the last request input that carried an explanation.</summary>
        public JsonNode? Input { get; private set; }

        /// <summary>Retains raw request bodies so tests can check what reached the native conversation.</summary>
        public List<string> Requests { get; } = [];

        /// <summary>Identifies the historical fact named in the final decision.</summary>
        public Guid PriorId { get; set; }

        /// <summary>Overrides the quote; null echoes the candidate's input quote.</summary>
        public string? SourceQuote { get; set; }

        /// <summary>Selects the provenance kind claimed by the regenerated fact.</summary>
        public string SourceKind { get; set; } = "Entry";

        /// <summary>Supplies the regenerated claim text.</summary>
        public string Claim { get; set; } = RevisedClaim;

        /// <summary>Explains why the scripted unresolved result remains a conflict.</summary>
        public string ConflictReason { get; set; } = "Time scope remains uncertain.";

        /// <summary>Selects a malformed response, refusal, or foreign invalidation fixture.</summary>
        public string? Attack { get; set; }

        /// <summary>Controls how many tool turns the script requests before the final decision.</summary>
        public int SearchAttempts { get; set; } = 1;

        /// <summary>Controls how many initial queries are empty and therefore invalid.</summary>
        public int InvalidQueries { get; set; }

        /// <summary>Uses the wrong JSON argument type on the first search request.</summary>
        public bool InvalidBindingFirst { get; set; }

        /// <summary>Overrides per-turn search text instead of using the candidate claim.</summary>
        public string[]? Queries { get; set; }

        /// <summary>Sets the requested result limit in each normally bound search.</summary>
        public int SearchLimit { get; set; } = 10;

        /// <summary>Runs immediately before the script emits a search tool call.</summary>
        public Action? BeforeSearchReply { get; set; }

        /// <summary>Lets the test introduce drift before the script returns its final decision.</summary>
        public Func<Task>? BeforeFinal { get; set; }

        /// <summary>Routes the explanation-bearing request to regeneration and later requests to search or adjudication.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Fail) return new(HttpStatusCode.TooManyRequests);
            var raw = await request.Content!.ReadAsStringAsync(ct);
            Requests.Add(raw);
            var body = JsonNode.Parse(raw)!;
            var messages = body["messages"]!.AsArray();
            var input = JsonNode.Parse(messages[1]!["content"]!.GetValue<string>())!;
            var candidate = input["candidate"]!;
            JsonObject reply;
            if (input["explanation"] is not null)
            {
                Input = input;
                reply = new JsonObject
                {
                    ["inputId"] = input["inputId"]!.DeepClone(), ["candidateId"] = candidate["id"]!.DeepClone(),
                    ["fact"] = new JsonObject { ["claim"] = Claim, ["entityKey"] = candidate["entityKey"]!.DeepClone(),
                        ["entityType"] = candidate["entityType"]!.DeepClone(),
                        ["sourceQuote"] = SourceQuote is null ? candidate["sourceQuote"]!.DeepClone() : JsonValue.Create(SourceQuote),
                        ["sourceKind"] = SourceKind }
                };
            }
            else
            {
                var attempts = messages.Count(x => x!["role"]!.GetValue<string>() == "tool");
                if (attempts < SearchAttempts)
                {
                    BeforeSearchReply?.Invoke();
                    var query = attempts < InvalidQueries ? "" : Queries is null ? candidate["claim"]!.GetValue<string>() : Queries[attempts];
                    if (query.Length > 300) query = query[..300];
                    var arguments = InvalidBindingFirst && attempts == 0 ? "{\"query\":42}" : JsonSerializer.Serialize(new { query, limit = SearchLimit });
                    var call = new { id = $"search-{attempts}", type = "function", function = new {
                        name = "search_accepted_facts", arguments } };
                    var toolEnvelope = new { id = "offline", model = "gpt-4o-mini", created = 0,
                        choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new { role = "assistant", content = (string?)null, tool_calls = new[] { call } } } } };
                    return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(toolEnvelope), Encoding.UTF8, "application/json") };
                }
                if (BeforeFinal is not null) await BeforeFinal();
                reply = new JsonObject
                {
                    ["inputId"] = input["inputId"]!.DeepClone(), ["candidateId"] = candidate["id"]!.DeepClone(),
                    ["state"] = Resolve ? "Accepted" : "Conflict", ["reason"] = Resolve ? null : ConflictReason,
                    ["relatedIds"] = Resolve ? new JsonArray() : new JsonArray(PriorId.ToString("D")),
                    ["invalidations"] = Resolve ? new JsonArray(new JsonObject { ["factId"] = PriorId.ToString("D"), ["reason"] = "Superseded for 2020." }) : new JsonArray()
                };
                if (Attack == "foreign") reply["invalidations"] = new JsonArray(new JsonObject { ["factId"] = Guid.NewGuid().ToString("D"), ["reason"] = "Forged" });
            }
            var content = Attack == "malformed" ? "{" : reply.ToJsonString();
            var refusal = Attack == "refusal" ? "Refused" : null;
            var envelope = new { id = "offline", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content, refusal } } } };
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(envelope), Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Counts actual in-memory ranked search projections, excluding source, authorization, and revalidation reads.</summary>
    private sealed class SearchProjectionProbe : IDisposable
    {
        private static readonly ConcurrentDictionary<Guid, SearchProjectionProbe> Active = new();
        private static readonly ConcurrentDictionary<IDbContextOptions, SearchProjectionProbe> Options = new(ReferenceEqualityComparer.Instance);
        private readonly Guid id = Guid.NewGuid();
        private IDbContextOptions? options;
        private int rows, rewrites;

        /// <summary>Registers the probe under an ID that can be embedded in a query expression.</summary>
        public SearchProjectionProbe() => Active[id] = this;

        /// <summary>Counts matching rows actually materialized by the instrumented projection.</summary>
        public int Rows => Volatile.Read(ref rows);

        /// <summary>Counts projections that were instrumented during compilation.</summary>
        public int Rewrites => Volatile.Read(ref rewrites);

        /// <summary>Associates the probe with the exact context options used by the query.</summary>
        public void Attach(IDbContextOptions value)
        {
            options = value;
            Options[value] = this;
        }

        /// <summary>Records one projected row while returning the original claim unchanged.</summary>
        public static string Observe(Guid id, string claim)
        {
            if (Active.TryGetValue(id, out var probe)) Interlocked.Increment(ref probe.rows);
            return claim;
        }

        /// <summary>Instruments ranked hit queries only for contexts registered with a probe.</summary>
        public sealed class Interceptor : IQueryExpressionInterceptor
        {
            /// <summary>Selects the target query shape and delegates its projection rewrite.</summary>
            public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)
            {
                var shape = queryExpression.ToString();
                if (!shape.Contains(".Take(", StringComparison.Ordinal) || !shape.Contains(nameof(TimelineFactSearchHit), StringComparison.Ordinal)
                    || eventData.Context is null || !Options.TryGetValue(eventData.Context.GetService<IDbContextOptions>(), out var probe))
                    return queryExpression;
                return new ProjectionVisitor(probe).Visit(queryExpression)!;
            }
        }

        /// <summary>Wraps the hit's claim expression with a value-preserving row counter.</summary>
        /// <param name="owner">The probe associated with the compiling context.</param>
        private sealed class ProjectionVisitor(SearchProjectionProbe owner) : ExpressionVisitor
        {
            /// <summary>Rewrites construction of search hits while leaving other expressions unchanged.</summary>
            protected override Expression VisitNew(NewExpression node)
            {
                var visited = (NewExpression)base.VisitNew(node);
                if (visited.Type != typeof(TimelineFactSearchHit)) return visited;
                Interlocked.Increment(ref owner.rewrites);
                var args = visited.Arguments.ToArray();
                args[3] = Expression.Call(typeof(SearchProjectionProbe).GetMethod(nameof(Observe))!, Expression.Constant(owner.id), args[3]);
                return visited.Update(args);
            }
        }

        /// <summary>Removes the probe from both registries after the test.</summary>
        public void Dispose()
        {
            Active.TryRemove(id, out _);
            if (options is not null) Options.TryRemove(options, out _);
        }
    }

    /// <summary>Prevents previously compiled queries from bypassing an installed probe.</summary>
    public sealed class ProbeModelCacheKeyFactory : IModelCacheKeyFactory
    {
        /// <summary>Keys the EF model by context instance as well as type and design-time mode.</summary>
        public object Create(DbContext context, bool designTime) => (context.GetType(), context.ContextId.InstanceId, designTime);
    }

    // Share one explicitly owned test provider instead of growing EF's global provider cache per probe.
    private static readonly IServiceProvider ProbeProvider = new ServiceCollection()
        .AddEntityFrameworkInMemoryDatabase().AddSingleton<IModelCacheKeyFactory, ProbeModelCacheKeyFactory>()
        .AddSingleton<IInterceptor>(new SearchProjectionProbe.Interceptor()).BuildServiceProvider();

    /// <summary>Copies existing options onto the fixture's shared instrumented provider and registers the probe.</summary>
    private static DbContextOptions<ProjectTimelineDbContext> WithProbe(DbContextOptions<ProjectTimelineDbContext> options, SearchProjectionProbe probe)
    {
        var instrumented = new DbContextOptionsBuilder<ProjectTimelineDbContext>(options).UseInternalServiceProvider(ProbeProvider).Options;
        probe.Attach(instrumented);
        return instrumented;
    }

    /// <summary>Runs the real fact routes in-process with test authentication and a scripted native transport.</summary>
    private sealed class ApiHost : IAsyncDisposable
    {
        private readonly WebApplication app;
        private readonly HttpClient transport;

        /// <summary>Exposes the test server client with the fixture actor header installed.</summary>
        public HttpClient Client { get; }

        /// <summary>Configures authentication, body limits, the fact routes, and offline agent dependencies.</summary>
        public ApiHost(DbContextOptions<ProjectTimelineDbContext> options, Guid actor, ClarificationTransport handler,
            ICustomAgent? reviewAgent = null)
        {
            transport = new(handler);
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Test", _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddRouting();
            builder.Services.AddScoped(_ => new ProjectTimelineDbContext(options));
            builder.Services.AddSingleton(new TimelineFactProcessing(() => new(options), new PendingGenerationProvider()));
            builder.Services.AddScoped(sp => new TimelineFactApplication(sp.GetRequiredService<ProjectTimelineDbContext>(),
                () => reviewAgent ?? throw new InvalidOperationException("Unexpected legacy agent"), null,
                () => new CustomOpenAIClient("offline-test", transport)));
            app = builder.Build();
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseTimelineFactBodyBounds();
            app.MapTimelineFacts();
            app.StartAsync().GetAwaiter().GetResult();
            Client = app.GetTestClient();
            Client.DefaultRequestHeaders.Add("X-Test-Actor", actor.ToString());
        }

        /// <summary>Releases both HTTP clients before disposing the in-process host.</summary>
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            transport.Dispose();
            await app.DisposeAsync();
        }
    }

    /// <summary>Seeds the prior fact and the conflict that the clarification route will regenerate.</summary>
    private static async Task<(TimelineFactReviewFixture Fixture, TimelineFact Prior, TimelineFact Conflict)> PrepareAsync()
    {
        var f = await TimelineFactReviewFixture.CreateAsync();
        var prior = await f.AcceptAsync("Alice owns delivery.", "alice");
        await f.NewSourceAsync();
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var worker = new TimelineFactProcessing(() => new(options), new PendingGenerationProvider());
        var generation = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
        Assert.Equal("Completed", await worker.ProcessAsync(generation, "offline-clarification"));
        f.Db.ChangeTracker.Clear();
        var draft = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id);
        // Reconciliation owns a short-lived context, as in the application; the fixture context
        // remains available for later guarded entry creation after a separate clarification.
        await using (var reconciliationDb = new ProjectTimelineDbContext(options))
        {
            var service = new TimelineFactPersistedReconciliation(reconciliationDb, (candidate, history, ct) =>
                Task.FromResult(new TimelineFactReconciliationAgent.Judgment(
                    ReconciliationVerdict.Conflict("Original conflict.", [prior.Id]), default)));
            await service.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false);
        }
        f.Db.ChangeTracker.Clear();
        return (f, prior, await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id));
    }

    /// <summary>Posts the exact explanation to the selected fact's clarification route and reads its JSON result.</summary>
    private static async Task<JsonElement> ClarifyAsync(ApiHost host, TimelineFactReviewFixture f, TimelineFact fact, string explanation = Explanation)
    {
        using var response = await host.Client.PostAsync($"/api/entries/{f.Entry.Id}/fact-reconciliation/{fact.Id}/clarify",
            new StringContent(JsonSerializer.Serialize(new { explanation }), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
    }

    /// <summary>Checks that clarification keeps the candidate ID and invalidates the prior fact only for a resolved decision.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clarification_regenerates_same_id_and_only_resolved_result_invalidates(bool resolve)
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var handler = new ClarificationTransport { Resolve = resolve, PriorId = prior.Id };
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            var result = await ClarifyAsync(host, f, conflict);
            Assert.Equal(3, handler.Calls); // Regeneration, search request and judgment.
            Assert.Equal(Explanation, handler.Input!["explanation"]!.GetValue<string>());
            Assert.Equal(conflict.Id, result.GetProperty("factId").GetGuid());
            Assert.Equal(resolve ? "Accepted" : "Conflict", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("changed").GetBoolean());
            Assert.NotEqual(Guid.Empty, result.GetProperty("attemptId").GetGuid());
            Assert.NotEqual(Guid.Empty, result.GetProperty("revisionId").GetGuid());
            using var read = await host.Client.GetAsync($"/api/entries/{f.Entry.Id}/facts");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var view = JsonSerializer.Deserialize<JsonElement>(await read.Content.ReadAsStringAsync());
            var list = view.GetProperty(resolve ? "facts" : "pendingFacts");
            var revised = Assert.Single(list.EnumerateArray());
            Assert.Equal(conflict.Id, revised.GetProperty("id").GetGuid());
            Assert.Equal(RevisedClaim, revised.GetProperty("claim").GetString());
            Assert.Equal(conflict.SourceQuote, revised.GetProperty("sourceQuote").GetString());
            Assert.Equal(!resolve, (await f.Search.FetchAsync([prior.Id])).Any());
            Assert.Equal(resolve, (await f.Search.FetchAsync([conflict.Id])).Any());
        }
    }

    /// <summary>Checks that later historical context delivers the full authenticated explanation as evidence.</summary>
    [Fact]
    public async Task Clarified_generated_historical_context_delivers_full_authenticated_explanation()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            const string explanation = "  Alice coordinated delivery during 2020.\r\nOnly that period.  ";
            const string quote = "Alice coordinated delivery during 2020.";
            var generation = conflict.CreationReviewId!.Value;
            var source = f.Entry;
            var original = JsonSerializer.Serialize(await f.Db.ReadReconciliationEvidenceAsync(source, generation));
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var handler = new ClarificationTransport { Resolve = true, PriorId = prior.Id, SourceQuote = quote, SourceKind = "Clarification" };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            var result = await ClarifyAsync(host, f, conflict, explanation);
            Assert.Equal(conflict.Id, result.GetProperty("factId").GetGuid());
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            var attemptId = result.GetProperty("attemptId").GetGuid();
            var revisionId = result.GetProperty("revisionId").GetGuid();
            Assert.NotEqual(Guid.Empty, attemptId);
            Assert.NotEqual(Guid.Empty, revisionId);
            await f.NewSourceAsync();
            var tools = new TimelineFactReviewEvidence(f.Search, f.Db).CreateConversation();
            var context = Assert.Single(await tools.fetch_fact_contexts([conflict.Id]));
            Assert.Equal("Complete", context.Scope);
            Assert.Equal(conflict.Id, context.Fact.Id);
            var passages = context.Passages!.Where(x => x.Field == "Answer").OrderBy(x => x.Start).ToArray();
            Assert.NotEmpty(passages);
            Assert.Equal(explanation, string.Concat(passages.Select(x => x.Text)));
            var reference = Assert.Single(passages.Select(x => x.AnswerReference).Distinct());
            Assert.NotNull(reference);
            Assert.Equal($"clarification:fact:{conflict.Id:N}:generation:{generation:N}:addition:{conflict.Id:N}:revision:{revisionId:N}:attempt:{attemptId:N}", reference);
            Assert.Equal(conflict.EntryId, context.Fact.EntryId);
            Assert.Equal(conflict.SourceFingerprint, context.Fact.SourceFingerprint);
            Assert.Equal(59, tools.RemainingReads);
            await using var fresh = new ProjectTimelineDbContext(options);
            Assert.Equal(original, JsonSerializer.Serialize(await fresh.ReadReconciliationEvidenceAsync(source, generation)));

            // The later entry goes through real generation; the accepted revised fact stays historical.
            var worker = new TimelineFactProcessing(() => new(options), new PendingGenerationProvider());
            var laterGeneration = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
            Assert.Equal("Completed", await worker.ProcessAsync(laterGeneration, "offline-later"));
            f.Db.ChangeTracker.Clear();
            var before = await FullSnapshotAsync(options);
            var historical = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == conflict.Id);
            var replacement = new TimelineFactCandidate("Alice owns delivery.", "alice", "Person", "Alice owns delivery.");
            var fake = new FactReviewFakeAgent { Result = new() {
                Additions = [replacement], Invalidations = [new(conflict.Id, "Replacement", 0)],
                InvalidationAssessments = [TimelineFactContextReconciliationTests.Assessment(historical, replacement)] } };
            fake.Script = async () => {
                var tool = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "fetch_fact_contexts"));
                await tool.InvokeAsync(new AIFunctionArguments { ["ids"] = new[] { conflict.Id } });
            };
            var plan = await new TimelineFactReviewPlanner(f.Db, f.Scope, f.Actor.Id, false,
                new TimelineFactOptimizationAgent(fake)).PlanAsync();
            Assert.Equal(conflict.Id, Assert.Single(plan.Draft.Invalidations).FactId);

            await using var capture = new ProjectTimelineDbContext(options);
            var input = await TimelineFactGuidedReviewInput.CaptureAsync(capture, f.Scope, f.Actor.Id, false);
            using var store = new TimelineFactGuidedSessionStore(1, TimeSpan.FromHours(1));
            var handle = store.Register(input.Baseline);
            using var operation = store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
            var catalogue = store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!;
            var anchor = new TimelineFactGuidedAnchor(handle.Id, input.Baseline, input.Original.Facts);
            var state = TimelineFactGuidedEffectiveState.Empty(anchor);
            var hit = input.Original.Facts.Single(x => x.Id == conflict.Id);
            var delivery = new TimelineFactGuidedHistoricalSourceDelivery(input, store, handle, anchor);
            await using var deliveryDb = new ProjectTimelineDbContext(options);
            var page = (await delivery.PrepareReturnAsync(deliveryDb, f.Scope, f.Actor.Id, false, operation, catalogue,
                state, new TimelineFactGuidedReference.Historical(new(hit.Id)), hit, 0, 16)).Payload;
            Assert.Equal("CompletePrepared", page.Scope);
            var delivered = Assert.Single(page.Passages, x => x.ClarificationOrigin is not null);
            Assert.Equal(explanation, delivered.Text);
            Assert.Null(delivered.AnswerOrigin);
            Assert.Equal(attemptId, delivered.ClarificationOrigin!.AttemptId);
            Assert.Equal(revisionId, delivered.ClarificationOrigin.RevisionId);
            Assert.Equal(generation, delivered.ClarificationOrigin.GenerationId);
            Assert.Equal(conflict.Id, delivered.ClarificationOrigin.AdditionId);
            var args = JsonSerializer.SerializeToElement(new { factId = hit.Id, passageStart = 0, passageCount = 16 }, JsonSerializerOptions.Web);
            var retained = new[] { new TimelineFactGuidedRetainedTool("call", "read_historical_source", args,
                JsonSerializer.SerializeToElement(page, JsonSerializerOptions.Web)) };
            var target = new TimelineFactGuidedWireTarget("Historical", hit.Id, hit.SourceFingerprint, null, null);
            var guidedOrigin = new TimelineFactGuidedWireOrigin("Historical", null, null,
                delivered.Start + delivered.Text.IndexOf(quote, StringComparison.Ordinal), quote.Length, quote,
                new(page.ReturnId, delivered.Id));
            TimelineFactGuidedReviewAdmission.RequireHistoricalCoverage(hit, operation.Candidate, page.Passages, retained, 16);
            TimelineFactGuidedReviewAdmission.RequireHistoricalOriginData(target, hit, operation.Candidate, page.Passages, retained, [guidedOrigin]);
            foreach (var forged in new TimelineFactClarificationOrigin?[] {
                null, delivered.ClarificationOrigin with { FactId = Guid.NewGuid() },
                delivered.ClarificationOrigin with { GenerationId = Guid.NewGuid() },
                delivered.ClarificationOrigin with { AdditionId = Guid.NewGuid() },
                delivered.ClarificationOrigin with { RevisionId = Guid.NewGuid() },
                delivered.ClarificationOrigin with { AttemptId = Guid.NewGuid() } })
            {
                var bad = page with { Passages = page.Passages.Select(x => x.Id == delivered.Id ? x with { ClarificationOrigin = forged } : x).ToArray() };
                var altered = new[] { retained[0] with { Payload = JsonSerializer.SerializeToElement(bad, JsonSerializerOptions.Web) } };
                Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewAdmission.RequireHistoricalOriginData(
                    target, hit, operation.Candidate, page.Passages, altered, [guidedOrigin]));
            }
            Assert.Equal(before, await FullSnapshotAsync(options));
            Assert.Equal(original, JsonSerializer.Serialize(await fresh.ReadReconciliationEvidenceAsync(source, generation)));
        }
    }

    /// <summary>Checks that exhausted historical delivery returns the public budget result without mutating durable state.</summary>
    [Fact]
    public async Task Clarified_historical_exhausted_delivery_returns_public_budget_without_durable_changes()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            const string explanation = "  Alice coordinated delivery during 2020.\r\nOnly that period.  ";
            const string quote = "Alice coordinated delivery during 2020.";
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var handler = new ClarificationTransport { Resolve = true, PriorId = prior.Id, SourceQuote = quote, SourceKind = "Clarification" };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            await ClarifyAsync(host, f, conflict, explanation);
            await f.NewSourceAsync();
            await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
            f.Db.ChangeTracker.Clear();
            var before = await FullSnapshotAsync(options);
            var historical = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == conflict.Id);
            var replacement = new TimelineFactCandidate("Alice owns delivery.", "alice", "Person", "Alice owns delivery.");
            var fake = new FactReviewFakeAgent { Result = new() {
                Additions = [replacement], Invalidations = [new(conflict.Id, "Replacement", 0)],
                InvalidationAssessments = [TimelineFactContextReconciliationTests.Assessment(historical, replacement)] } };
            var markerSeen = false;
            fake.Script = async () =>
            {
                var tool = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "fetch_fact_contexts"));
                var error = await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(async () =>
                    await tool.InvokeAsync(new AIFunctionArguments { ["ids"] = new[] { conflict.Id } }));
                Assert.Equal("BudgetExceeded", error.Code); markerSeen = true;
            };
            var planner = new TimelineFactReviewPlanner(f.Db, f.Scope, f.Actor.Id, false,
                new TimelineFactOptimizationAgent(fake), new() { MaximumToolReplyBytes = 1 });
            var actor = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, f.Actor.Id.ToString())], "Test"));
            var response = await TimelineFactEndpoints.RespondAsync(actor, (_, _) => planner.PlanAsync());
            Assert.Equal(502, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
            var body = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(response).Value);
            Assert.Equal("BudgetExceeded", body.GetProperty("code").GetString());
            Assert.False(body.TryGetProperty("facts", out _)); Assert.False(body.TryGetProperty("status", out _));
            Assert.True(markerSeen);
            Assert.Equal(before, await FullSnapshotAsync(options));
        }
    }

    /// <summary>Checks historical wire overflow through the mapped HTTP route against a complete before-and-after snapshot.</summary>
    [Fact]
    public async Task Clarified_historical_overflow_fails_on_full_http_route_without_durable_changes()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            const string explanation = "  Alice coordinated delivery during 2020.\r\nOnly that period.  ";
            const string literal = "Alice coordinated delivery during 2020.";
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var transport = new ClarificationTransport { Resolve = true, PriorId = prior.Id, SourceQuote = literal, SourceKind = "Clarification" };
            await using (var host = new ApiHost(options, f.Actor.Id, transport))
                await ClarifyAsync(host, f, conflict, explanation);

            // Earlier accepted facts have large literal quotes but unrelated lexical terms, so the
            // ordinary seed does not pull them into its initial request. The model must ask for them.
            await f.NewSourceAsync();
            var quote = new string('x', 12000);
            f.Entry.Content += quote;
            await f.Db.SaveChangesAsync();
            var revision = await f.Db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync();
            var candidates = Enumerable.Range(0, 12).Select(i => new TimelineFactCandidate($"archive{i:D2}",
                $"archive{i:D2}", "Memo", quote)).ToArray();
            var service = new TimelineFactService(f.Db);
            var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, revision, new(candidates, [], []));
            await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false);
            var ids = await f.Db.TimelineFacts.AsNoTracking().Where(x => x.EntryId == f.Entry.Id).Select(x => x.Id).ToArrayAsync();
            Assert.Equal(12, ids.Length);
            await f.NewSourceAsync();
            await PendingGenerationProvider.GenerateAsync(f.Db, f.Entry, f.Actor.Id, f.Project.Id);
            f.Db.ChangeTracker.Clear();
            var before = await FullSnapshotAsync(options);
            var old = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == conflict.Id);
            var replacement = new TimelineFactCandidate("Alice owns delivery.", "alice", "Person", "Alice owns delivery.");
            var fake = new FactReviewFakeAgent { Result = new() {
                Additions = [replacement], Invalidations = [new(conflict.Id, "Replacement", 0)],
                InvalidationAssessments = [TimelineFactContextReconciliationTests.Assessment(old, replacement)] } };
            var markerSeen = false;
            fake.Script = async () =>
            {
                var tool = Assert.IsAssignableFrom<AIFunction>(fake.Tools.Single(x => x.Name == "fetch_fact_contexts"));
                var marker = JsonSerializer.SerializeToElement(await tool.InvokeAsync(new AIFunctionArguments { ["ids"] = ids }));
                Assert.Equal("BudgetExceeded", marker.GetProperty("Status").GetString());
                Assert.Single(marker.EnumerateObject()); markerSeen = true;
            };
            await using var api = new ApiHost(options, f.Actor.Id, new ClarificationTransport(), fake);
            using var response = await api.Client.PostAsync($"/api/entries/{f.Entry.Id}/fact-proposals",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.Equal("{\"code\":\"BudgetExceeded\",\"error\":\"Fact evidence budget exceeded; no facts were accepted.\"}",
                await response.Content.ReadAsStringAsync());
            Assert.True(markerSeen);
            Assert.Equal(before, await FullSnapshotAsync(options));
        }
    }

    /// <summary>Reads fresh durable state in a stable JSON projection for no-effects comparisons.</summary>
    private static async Task<string> FullSnapshotAsync(DbContextOptions<ProjectTimelineDbContext> options)
    {
        var existing = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options);
        await using var db = new ProjectTimelineDbContext(options);
        return JsonSerializer.Serialize(new
        {
            Existing = existing,
            Attempts = await db.Set<TimelineFactClarificationAttempt>().AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
            Revisions = await db.Set<TimelineFactClarificationRevision>().AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()
        });
    }

    /// <summary>Rejects a save when required accompanying clarification changes have been suppressed.</summary>
    [Theory]
    [InlineData("candidate", "Claim")]
    [InlineData("candidate", "Status")]
    [InlineData("target", "Valid")]
    [InlineData("target", "InvalidationClarificationRevisionId")]
    [InlineData("entry", "Status")]
    public async Task Clarification_save_rejects_suppressed_required_modifications(string part, string property)
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var before = await FullSnapshotAsync(options);
            await using var db = new ProjectTimelineDbContext(options);
            var revision = await db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync();
            var regenerated = new ClarificationRegeneration(RevisedClaim, conflict.EntityKey, conflict.EntityType,
                conflict.SourceQuote, conflict.SourceKind, "Accepted", null, [], [new(prior.Id, "Superseded for 2020.")]);
            await db.StageClarificationAsync(conflict.Id, f.Actor.Id, false, conflict.Version, revision, Explanation, regenerated, default);
            var entry = part == "entry" ? db.Entry((object)await db.TimelineEntries.SingleAsync(x => x.Id == f.Entry.Id))
                : db.Entry((object)await db.TimelineFacts.SingleAsync(x => x.Id == (part == "target" ? prior.Id : conflict.Id)));
            var modified = entry.Property(property);
            Assert.True(modified.IsModified);
            modified.OriginalValue = modified.CurrentValue;
            modified.IsModified = false;
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.SaveChangesAsync());
            Assert.Equal(before, await FullSnapshotAsync(options));
        }
    }

    /// <summary>Checks that a new clarification does not replay the previous explanation in native requests.</summary>
    [Fact]
    public async Task Successive_clarifications_do_not_replay_prior_explanation_in_provider_messages()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            const string later = "Only the later explanation applies now.";
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var handler = new ClarificationTransport { PriorId = prior.Id };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            var first = await ClarifyAsync(host, f, conflict);
            var boundary = handler.Requests.Count;
            var second = await ClarifyAsync(host, f, conflict, later);
            Assert.True(first.GetProperty("changed").GetBoolean());
            Assert.False(second.GetProperty("changed").GetBoolean());
            var secondRequests = handler.Requests.Skip(boundary).ToArray();
            Assert.Equal(3, secondRequests.Length);
            foreach (var request in secondRequests)
            {
                var messages = JsonNode.Parse(request)!["messages"]!.AsArray();
                foreach (var message in messages)
                {
                    var content = message!["content"]?.GetValue<string>();
                    if (content is null) continue;
                    if (content.StartsWith('{'))
                    {
                        var payload = JsonNode.Parse(content)!;
                        static IEnumerable<string> Strings(JsonNode? node) => node switch
                        {
                            JsonObject obj => obj.SelectMany(x => Strings(x.Value)),
                            JsonArray array => array.SelectMany(Strings),
                            JsonValue value when value.TryGetValue<string>(out var text) => [text],
                            _ => []
                        };
                        Assert.DoesNotContain(Strings(payload), text => text.Contains(Explanation, StringComparison.Ordinal));
                        Assert.Null(payload["priorExplanations"]);
                        Assert.Null(payload["effectiveAccepted"]);
                    }
                    else Assert.DoesNotContain(Explanation, content);
                }
            }
            Assert.Equal(later, handler.Input!["explanation"]!.GetValue<string>());
            await using var fresh = new ProjectTimelineDbContext(options);
            Assert.Equal(2, await fresh.Set<TimelineFactClarificationAttempt>().CountAsync(x => x.FactId == conflict.Id));
            Assert.Single(await fresh.Set<TimelineFactClarificationRevision>().Where(x => x.FactId == conflict.Id).ToArrayAsync());
        }
    }

    /// <summary>Checks that the regenerated candidate supplies the search input before the conflict is saved.</summary>
    [Fact]
    public async Task Regenerated_candidate_drives_real_scoped_search_before_conflict_is_saved()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var handler = new ClarificationTransport { PriorId = prior.Id };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            var result = await ClarifyAsync(host, f, conflict);
            Assert.Equal(conflict.Id, result.GetProperty("factId").GetGuid());
            Assert.Equal(prior.Id, Assert.Single(result.GetProperty("relatedIds").EnumerateArray()).GetGuid());
            var initial = JsonNode.Parse(handler.Requests[1])!;
            var input = JsonNode.Parse(initial["messages"]![1]!["content"]!.GetValue<string>())!;
            Assert.Equal(conflict.Id, Guid.Parse(input["candidate"]!["id"]!.GetValue<string>()));
            Assert.Equal(RevisedClaim, input["candidate"]!["claim"]!.GetValue<string>());
            Assert.Null(input["effectiveAccepted"]);
            var continuation = JsonNode.Parse(handler.Requests[2])!["messages"]!.AsArray();
            var assistant = Assert.Single(continuation, x => x!["role"]!.GetValue<string>() == "assistant" && x["tool_calls"] is not null)!;
            var call = Assert.Single(assistant["tool_calls"]!.AsArray())!;
            var arguments = JsonNode.Parse(call["function"]!["arguments"]!.GetValue<string>())!;
            Assert.Equal(RevisedClaim, arguments["query"]!.GetValue<string>());
            var tool = Assert.Single(continuation, x => x!["role"]!.GetValue<string>() == "tool")!;
            Assert.Contains(prior.Id.ToString("D"), tool["content"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("clarificationEvidence", tool["content"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Checks that a fifth native search yields the public budget marker and no durable effects.</summary>
    [Fact]
    public async Task Budget_fifth_native_search_returns_public_marker_and_preserves_every_durable_effect()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var before = await FullSnapshotAsync(options);
            using var probe = new SearchProjectionProbe();
            var handler = new ClarificationTransport { PriorId = prior.Id, SearchAttempts = 5, Resolve = true };
            await using var host = new ApiHost(WithProbe(options, probe), f.Actor.Id, handler);
            using var response = await host.Client.PostAsync($"/api/entries/{conflict.EntryId}/fact-reconciliation/{conflict.Id}/clarify",
                new StringContent(JsonSerializer.Serialize(new { explanation = Explanation }), Encoding.UTF8, "application/json"));
            Assert.False(response.IsSuccessStatusCode);
            var body = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            Assert.Equal("BudgetExceeded", body.GetProperty("code").GetString());
            Assert.False(body.TryGetProperty("facts", out _));
            Assert.False(body.TryGetProperty("status", out _));
            Assert.Equal(4, probe.Rows);
            Assert.Equal(before, await FullSnapshotAsync(options));
        }
    }

    /// <summary>Counts an invalid query toward the four attempts and keeps the fifth from returning tool evidence or writing.</summary>
    [Fact]
    public async Task Four_search_attempts_include_invalid_query_and_fifth_has_no_tool_result_or_write()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var before = await FullSnapshotAsync(options);
            var handler = new ClarificationTransport { PriorId = prior.Id, SearchAttempts = 5, InvalidQueries = 1 };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            using var response = await host.Client.PostAsync($"/api/entries/{f.Entry.Id}/fact-reconciliation/{conflict.Id}/clarify",
                new StringContent(JsonSerializer.Serialize(new { explanation = Explanation }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.Equal(6, handler.Calls); // One regeneration and five attempted model tool calls.
            var last = JsonNode.Parse(handler.Requests[^1])!["messages"]!.AsArray();
            Assert.Equal(4, last.Count(x => x!["role"]!.GetValue<string>() == "tool"));
            Assert.Contains(last, x => x!["role"]!.GetValue<string>() == "tool" && x["content"]!.GetValue<string>().Contains("InvalidQuery"));
            Assert.Equal(before, await FullSnapshotAsync(options));
        }
    }

    /// <summary>Counts actual projected database rows to distinguish rejected attempts from executed reads.</summary>
    [Theory]
    [InlineData("valid", 4)]
    [InlineData("invalid-query", 3)]
    [InlineData("invalid-binding", 0)]
    public async Task Search_attempt_limit_is_enforced_at_actual_data_projection(string scenario, int expectedRows)
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var before = await FullSnapshotAsync(options);
            using var probe = new SearchProjectionProbe();
            var readsBeforeEachAttempt = new List<int>();
            var handler = new ClarificationTransport { PriorId = prior.Id, SearchAttempts = 5,
                InvalidQueries = scenario == "invalid-query" ? 1 : 0, InvalidBindingFirst = scenario == "invalid-binding",
                BeforeSearchReply = () => readsBeforeEachAttempt.Add(probe.Rows) };
            await using var host = new ApiHost(WithProbe(options, probe), f.Actor.Id, handler);
            using var response = await host.Client.PostAsync($"/api/entries/{conflict.EntryId}/fact-reconciliation/{conflict.Id}/clarify",
                new StringContent(JsonSerializer.Serialize(new { explanation = Explanation }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            if (scenario == "invalid-binding")
            {
                Assert.Equal(2, handler.Calls);
                Assert.Equal(new[] { 0 }, readsBeforeEachAttempt);
            }
            else
            {
                Assert.Equal(6, handler.Calls);
                Assert.Equal(scenario == "valid" ? new[] { 0, 1, 2, 3, 4 } : new[] { 0, 0, 1, 2, 3 }, readsBeforeEachAttempt);
                Assert.True(probe.Rewrites > 0); // Ensure the query observer was actually installed.
            }
            Assert.Equal(expectedRows, probe.Rows); // Fifth attempted tool call did not project a fifth matching row.
            Assert.Equal(before, await FullSnapshotAsync(options));
        }
    }

    /// <summary>Seeds facts on both sides of the conflict entry for search-scope and ordering checks.</summary>
    private static async Task<(TimelineFactReviewFixture Fixture, TimelineFact Conflict, TimelineFact[] Earlier, TimelineFact Later)> PrepareSearchBoundaryAsync()
    {
        var f = await TimelineFactReviewFixture.CreateAsync();
        string[] groups = ["groupalpha", "groupbravo", "groupcharlie", "groupdelta"];
        var candidates = groups.SelectMany(group => Enumerable.Range(0, 11).Select(i =>
        {
            var claim = $"Alice owns delivery {group} item{i:D2}.";
            return new TimelineFactCandidate(claim, $"{group}-{i}", "Person", claim);
        })).ToArray();
        const string laterClaim = "Alice owns delivery groupalpha future.";
        f.Entry.Content = "Alice owns delivery.\n" + string.Join('\n', candidates.Select(x => x.SourceQuote)) + "\n" + laterClaim;
        await f.Db.SaveChangesAsync();
        var service = new TimelineFactService(f.Db);
        var revision = await f.Db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync();
        var proposal = await service.PrepareAsync(f.Scope, f.Actor.Id, false, revision, new(candidates, [], []));
        await service.AcceptAsync(f.Scope, proposal.Id, f.Actor.Id, false);
        var earlier = await f.Db.TimelineFacts.AsNoTracking().Where(x => x.EntryId == f.Entry.Id).ToArrayAsync();
        Assert.Equal(44, earlier.Length);
        await f.NewSourceAsync();
        var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
        var worker = new TimelineFactProcessing(() => new(options), new PendingGenerationProvider());
        var generation = await worker.RequestGenerationAsync(f.Scope, f.Actor.Id, false);
        Assert.Equal("Completed", await worker.ProcessAsync(generation, "offline-boundary"));
        f.Db.ChangeTracker.Clear();
        var draft = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == f.Entry.Id);
        var selected = earlier.Where(x => x.Claim.Contains(groups[0], StringComparison.Ordinal)).OrderBy(x => x.Id).First();
        await using (var reconciliationDb = new ProjectTimelineDbContext(options))
        {
            var reconcile = new TimelineFactPersistedReconciliation(reconciliationDb, (_, _, _) =>
                Task.FromResult(new TimelineFactReconciliationAgent.Judgment(ReconciliationVerdict.Conflict("Original conflict.", [selected.Id]), default)));
            await reconcile.ReconcileAsync(f.Scope, draft.Id, f.Actor.Id, false);
        }
        f.Db.ChangeTracker.Clear();
        var conflict = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == draft.Id);
        await f.NewSourceAsync();
        var later = await f.AcceptAsync(laterClaim, "future");
        f.Db.ChangeTracker.Clear();
        return (f, conflict, earlier, later);
    }

    /// <summary>Checks the ten-result query cap and the distinct-hit bound for overlapping and disjoint searches.</summary>
    [Theory]
    [InlineData(false, 40)]
    [InlineData(true, 20)]
    public async Task Native_search_emits_exact_ten_per_query_and_forty_distinct_bound(bool overlapping, int distinct)
    {
        var (f, conflict, earlier, later) = await PrepareSearchBoundaryAsync();
        await using (f)
        {
            string[] groups = overlapping ? ["groupalpha", "groupalpha", "groupbravo", "groupbravo"]
                : ["groupalpha", "groupbravo", "groupcharlie", "groupdelta"];
            var expected = groups.Select(group => earlier.Where(x => x.Claim.Contains(group, StringComparison.Ordinal))
                .OrderBy(x => x.Id).Take(10).Select(x => x.Id).ToArray()).ToArray();
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            using var probe = new SearchProjectionProbe();
            var handler = new ClarificationTransport { PriorId = expected[0][0], SearchAttempts = 4, SearchLimit = 50, Queries = groups };
            await using var host = new ApiHost(WithProbe(options, probe), f.Actor.Id, handler);
            using var response = await host.Client.PostAsync($"/api/entries/{conflict.EntryId}/fact-reconciliation/{conflict.Id}/clarify",
                new StringContent(JsonSerializer.Serialize(new { explanation = Explanation }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            Assert.Equal("Conflict", result.GetProperty("status").GetString());
            Assert.Equal(expected[0][0], Assert.Single(result.GetProperty("relatedIds").EnumerateArray()).GetGuid());
            var messages = JsonNode.Parse(handler.Requests[^1])!["messages"]!.AsArray();
            var tools = messages.Where(x => x!["role"]!.GetValue<string>() == "tool").ToArray();
            Assert.Equal(4, tools.Length);
            var actual = tools.Select(tool => JsonNode.Parse(tool!["content"]!.GetValue<string>())!["facts"]!.AsArray()
                .Select(x => Guid.Parse(x!["id"]!.GetValue<string>())).ToArray()).ToArray();
            for (var i = 0; i < groups.Length; i++)
            {
                Assert.Equal(11, earlier.Count(x => x.Claim.Contains(groups[i], StringComparison.Ordinal)));
                Assert.Equal(10, actual[i].Length);
                Assert.Equal(expected[i], actual[i]);
                Assert.DoesNotContain(later.Id, actual[i]);
            }
            Assert.Equal(distinct, actual.SelectMany(x => x).Distinct().Count());
            Assert.Equal(40, probe.Rows); // Four searches each really projected ten matching rows.
            Assert.True(probe.Rewrites > 0);
        }
    }

    /// <summary>Rejects all effects after any delivered fact or its source changes, even when the reply did not cite it.</summary>
    [Theory]
    [InlineData("fact")]
    [InlineData("source")]
    public async Task Changed_uncited_emitted_fact_or_its_source_rejects_every_effect(string change)
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var earlierEntry = new TimelineEntry { TimelineId = f.Timeline.Id, AuthorId = f.Actor.Id, EntryNumber = 1,
                Title = "Earlier", Content = "Alice owns delivery." };
            f.Db.Add(earlierEntry);
            await f.Db.SaveChangesAsync();
            var earlierScope = new TimelineFactScope(f.Project.Id, f.Timeline.Id, earlierEntry.Id);
            var service = new TimelineFactService(f.Db);
            var revision = await f.Db.Timelines.AsNoTracking().Where(x => x.Id == f.Timeline.Id).Select(x => x.FactRevision).SingleAsync();
            var proposal = await service.PrepareAsync(earlierScope, f.Actor.Id, false, revision,
                new([new("Alice owns delivery.", "alice", "Person", "Alice owns delivery.")], [], []));
            await service.AcceptAsync(earlierScope, proposal.Id, f.Actor.Id, false);
            var uncited = await f.Db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == earlierEntry.Id);
            Assert.NotEqual(prior.Id, uncited.Id);
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            string? afterTamper = null;
            var handler = new ClarificationTransport { PriorId = prior.Id };
            handler.BeforeFinal = async () =>
            {
                await using var raw = f.Unguarded();
                if (change == "fact") (await raw.Set<TimelineFact>().SingleAsync(x => x.Id == uncited.Id)).Version = Guid.NewGuid();
                else (await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == earlierEntry.Id)).Content += " changed";
                await raw.SaveChangesAsync();
                afterTamper = await FullSnapshotAsync(options);
            };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            using var response = await host.Client.PostAsync($"/api/entries/{conflict.EntryId}/fact-reconciliation/{conflict.Id}/clarify",
                new StringContent(JsonSerializer.Serialize(new { explanation = Explanation }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var messages = JsonNode.Parse(handler.Requests[^1])!["messages"]!.AsArray();
            var tool = Assert.Single(messages, x => x!["role"]!.GetValue<string>() == "tool")!;
            var returned = JsonNode.Parse(tool["content"]!.GetValue<string>())!["facts"]!.AsArray()
                .Select(x => Guid.Parse(x!["id"]!.GetValue<string>())).ToArray();
            Assert.Contains(prior.Id, returned);
            Assert.Contains(uncited.Id, returned);
            Assert.NotNull(afterTamper);
            Assert.Equal(afterTamper, await FullSnapshotAsync(options));
        }
    }

    /// <summary>Checks that an invalid native tool binding cannot authorize a clarification write.</summary>
    [Fact]
    public async Task Invalid_native_tool_binding_never_authorizes_a_write()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var before = await FullSnapshotAsync(options);
            var handler = new ClarificationTransport { PriorId = prior.Id, InvalidBindingFirst = true, SearchAttempts = 5 };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            using var response = await host.Client.PostAsync($"/api/entries/{f.Entry.Id}/fact-reconciliation/{conflict.Id}/clarify",
                new StringContent(JsonSerializer.Serialize(new { explanation = Explanation }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.InRange(handler.Calls, 2, 6);
            Assert.Equal(before, await FullSnapshotAsync(options));
        }
    }

    /// <summary>Requires the whole clarification to fail when a delivered hit or its source becomes stale.</summary>
    [Theory]
    [InlineData("target")]
    [InlineData("source")]
    public async Task Changed_emitted_hit_or_source_rejects_whole_clarification(string change)
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            string? afterTamper = null;
            var handler = new ClarificationTransport { PriorId = prior.Id, Resolve = true };
            handler.BeforeFinal = async () =>
            {
                await using var raw = f.Unguarded();
                if (change == "target") (await raw.Set<TimelineFact>().SingleAsync(x => x.Id == prior.Id)).Version = Guid.NewGuid();
                else (await raw.Set<TimelineEntry>().SingleAsync(x => x.Id == conflict.EntryId)).Content += " changed";
                await raw.SaveChangesAsync();
                afterTamper = await FullSnapshotAsync(options);
            };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            using var response = await host.Client.PostAsync($"/api/entries/{conflict.EntryId}/fact-reconciliation/{conflict.Id}/clarify",
                new StringContent(JsonSerializer.Serialize(new { explanation = Explanation }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.NotNull(afterTamper);
            Assert.Equal(afterTamper, await FullSnapshotAsync(options));
        }
    }

    /// <summary>Excludes later-entry facts from both search results and selection in an earlier entry's scope.</summary>
    [Fact]
    public async Task Later_entry_fact_is_not_returned_or_selectable_by_earlier_scope()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            await f.NewSourceAsync();
            var later = await f.AcceptAsync("Alice owns delivery.", "alice");
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var before = await FullSnapshotAsync(options);
            var handler = new ClarificationTransport { PriorId = later.Id, Resolve = true };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            using var response = await host.Client.PostAsync($"/api/entries/{conflict.EntryId}/fact-reconciliation/{conflict.Id}/clarify",
                new StringContent(JsonSerializer.Serialize(new { explanation = Explanation }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            var messages = JsonNode.Parse(handler.Requests[^1])!["messages"]!.AsArray();
            var tool = Assert.Single(messages, x => x!["role"]!.GetValue<string>() == "tool")!;
            var content = tool["content"]!.GetValue<string>();
            Assert.Contains(prior.Id.ToString("D"), content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(later.Id.ToString("D"), content, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(before, await FullSnapshotAsync(options));
        }
    }

    /// <summary>Checks that an unchanged quote retains the actual prior explanation literal.</summary>
    [Fact]
    public async Task Clarification_reuses_literal_prior_explanation_for_unchanged_quote()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            const string quote = "In 2020, Alice owned delivery.";
            const string later = "  The earlier explanation still applies.  ";
            var handler = new ClarificationTransport { PriorId = prior.Id, SourceQuote = quote, SourceKind = "Clarification" };
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            var first = await ClarifyAsync(host, f, conflict);
            var second = await ClarifyAsync(host, f, conflict, later);
            Assert.Equal(6, handler.Calls);
            Assert.Null(handler.Input!["priorExplanations"]); // The authenticated current quote replaces conversation replay.
            Assert.Equal(later, handler.Input!["explanation"]!.GetValue<string>());
            Assert.True(first.GetProperty("changed").GetBoolean());
            Assert.False(second.GetProperty("changed").GetBoolean());
            Assert.NotEqual(first.GetProperty("attemptId").GetGuid(), second.GetProperty("attemptId").GetGuid());
            Assert.Equal(first.GetProperty("revisionId").GetGuid(), second.GetProperty("revisionId").GetGuid());
            Assert.Equal(first.GetProperty("factVersion").GetGuid(), second.GetProperty("factVersion").GetGuid());
            Assert.Equal(first.GetProperty("timelineRevision").GetInt64(), second.GetProperty("timelineRevision").GetInt64());
            await using var fresh = new ProjectTimelineDbContext(options);
            var attempts = await fresh.Set<TimelineFactClarificationAttempt>().AsNoTracking().Where(x => x.FactId == conflict.Id).ToArrayAsync();
            Assert.Equal(2, attempts.Length);
            Assert.Contains(attempts, x => x.Explanation == Explanation && x.Changed);
            Assert.Contains(attempts, x => x.Explanation == later && !x.Changed);
            Assert.Single(await fresh.Set<TimelineFactClarificationRevision>().AsNoTracking().Where(x => x.FactId == conflict.Id).ToArrayAsync());
            Assert.Equal(quote, (await fresh.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == conflict.Id)).SourceQuote);
            Assert.True((await f.Search.FetchAsync([prior.Id])).Any());
        }
    }

    /// <summary>Checks that a later revision does not erase the historical explanation recorded by a no-op.</summary>
    [Fact]
    public async Task Original_version_noop_explanation_remains_evidence_after_a_later_revision()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            const string quote = "Alice coordinated delivery during 2020.";
            const string original = "  Clarification: Alice coordinated delivery during 2020.  ";
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var originalEvidence = JsonSerializer.Serialize(await f.Db.ReadReconciliationEvidenceAsync(f.Entry, conflict.CreationReviewId!.Value));
            var handler = new ClarificationTransport { PriorId = prior.Id, Claim = conflict.Claim, ConflictReason = conflict.ConflictReason! };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            var before = await f.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
            var first = await ClarifyAsync(host, f, conflict, original);
            Assert.False(first.GetProperty("changed").GetBoolean());
            Assert.Equal(JsonValueKind.Null, first.GetProperty("revisionId").ValueKind);
            Assert.Equal(conflict.Version, first.GetProperty("factVersion").GetGuid());
            Assert.Equal(before, first.GetProperty("timelineRevision").GetInt64());
            handler.Claim = RevisedClaim; handler.ConflictReason = "Time scope remains uncertain.";
            var second = await ClarifyAsync(host, f, conflict, "A separate change to the claim.");
            Assert.True(second.GetProperty("changed").GetBoolean());
            handler.SourceQuote = quote; handler.SourceKind = "Clarification";
            var third = await ClarifyAsync(host, f, conflict, "The previous evidence is still relevant: " + quote);
            Assert.True(third.GetProperty("changed").GetBoolean());
            Assert.Null(handler.Input!["priorExplanations"]); // The new explanation supplies the quote, not historical replay.
            Assert.Equal(9, handler.Calls);
            await using var fresh = new ProjectTimelineDbContext(options);
            Assert.Equal(3, await fresh.Set<TimelineFactClarificationAttempt>().CountAsync(x => x.FactId == conflict.Id));
            Assert.Equal(2, await fresh.Set<TimelineFactClarificationRevision>().CountAsync(x => x.FactId == conflict.Id));
            Assert.Equal(quote, (await fresh.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == conflict.Id)).SourceQuote);
            var originalSource = f.Entry;
            Assert.Equal(originalEvidence, JsonSerializer.Serialize(await fresh.ReadReconciliationEvidenceAsync(originalSource, conflict.CreationReviewId!.Value)));
            Assert.True((await f.Search.FetchAsync([prior.Id])).Any());

            const string finalExplanation = "  The same period resolves the conflict.\r\n  ";
            handler.Resolve = true;
            var fourth = await ClarifyAsync(host, f, conflict, finalExplanation);
            Assert.Equal("Accepted", fourth.GetProperty("status").GetString());
            await f.NewSourceAsync();
            var conversation = new TimelineFactReviewEvidence(f.Search, f.Db).CreateConversation();
            var context = Assert.Single(await conversation.fetch_fact_contexts([conflict.Id]));
            Assert.Equal("Complete", context.Scope);
            var answers = context.Passages!.Where(x => x.Field == "Answer").GroupBy(x => x.AnswerReference).ToArray();
            Assert.Equal(4, answers.Length);
            var expected = new[] {
                (Text: original, Result: first),
                (Text: "A separate change to the claim.", Result: second),
                (Text: "The previous evidence is still relevant: " + quote, Result: third),
                (Text: finalExplanation, Result: fourth)
            };
            foreach (var (text, response) in expected)
            {
                var attempt = response.GetProperty("attemptId").GetGuid();
                var revision = response.GetProperty("revisionId").ValueKind == JsonValueKind.Null
                    ? "none" : response.GetProperty("revisionId").GetGuid().ToString("N");
                var reference = $"clarification:fact:{conflict.Id:N}:generation:{conflict.CreationReviewId:N}:addition:{conflict.Id:N}:revision:{revision}:attempt:{attempt:N}";
                var group = Assert.Single(answers, x => x.Key == reference);
                Assert.Equal(text, string.Concat(group.OrderBy(x => x.Start).Select(x => x.Text)));
                Assert.All(group, x => Assert.Equal(reference, x.AnswerReference));
            }
            Assert.Equal(59, conversation.RemainingReads);
            Assert.Equal(originalEvidence, JsonSerializer.Serialize(await fresh.ReadReconciliationEvidenceAsync(originalSource, conflict.CreationReviewId!.Value)));
        }
    }

    /// <summary>Checks support for more than two hundred bounded no-op attempts on the original version.</summary>
    [Fact]
    public async Task Original_version_allows_more_than_two_hundred_bounded_noop_attempts()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var before = await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options);
            await using var db = new ProjectTimelineDbContext(options);
            var revision = await db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
            var same = new ClarificationRegeneration(conflict.Claim, conflict.EntityKey, conflict.EntityType,
                conflict.SourceQuote, conflict.SourceKind, "Conflict", conflict.ConflictReason, [prior.Id], []);
            for (var i = 0; i < 202; i++)
            {
                await db.StageClarificationAsync(conflict.Id, f.Actor.Id, false, conflict.Version, revision, $"Evidence {i}", same, default);
                await db.SaveChangesAsync();
            }
            Assert.Equal(202, await db.Set<TimelineFactClarificationAttempt>().AsNoTracking().CountAsync());
            Assert.Empty(await db.Set<TimelineFactClarificationRevision>().AsNoTracking().ToArrayAsync());
            Assert.Equal(before, await TimelineFactPersistedReconciliationTests.SerializationSnapshotAsync(options));
        }
    }

    /// <summary>Rejects editing or removing clarification audit evidence and its invalidation cause through public save.</summary>
    [Theory]
    [InlineData("attempt-edit")]
    [InlineData("attempt-delete")]
    [InlineData("attempt-forge")]
    [InlineData("revision-edit")]
    [InlineData("revision-delete")]
    [InlineData("revision-forge")]
    [InlineData("cause-forge")]
    public async Task Clarification_audit_and_cause_are_immutable_through_public_save(string attack)
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var handler = new ClarificationTransport { PriorId = prior.Id };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            var result = await ClarifyAsync(host, f, conflict);
            var before = await FullSnapshotAsync(options);
            await using var db = new ProjectTimelineDbContext(options);
            var attempt = await db.Set<TimelineFactClarificationAttempt>().SingleAsync();
            var revision = await db.Set<TimelineFactClarificationRevision>().SingleAsync();
            if (attack == "attempt-edit") attempt.Explanation = "forged";
            if (attack == "attempt-delete") db.Remove(attempt);
            if (attack == "attempt-forge") db.Add(new TimelineFactClarificationAttempt { FactId = conflict.Id, ActorId = f.Actor.Id, Explanation = "forged" });
            if (attack == "revision-edit") revision.Claim = "forged";
            if (attack == "revision-delete") db.Remove(revision);
            if (attack == "revision-forge") db.Add(new TimelineFactClarificationRevision { FactId = conflict.Id, Version = Guid.NewGuid() });
            if (attack == "cause-forge")
            {
                var target = await db.TimelineFacts.SingleAsync(x => x.Id == prior.Id);
                target.Valid = false; target.Status = "Invalidated"; target.InvalidatedAtUtc = DateTime.UtcNow;
                target.InvalidatedByFactId = conflict.Id; target.InvalidationClarificationRevisionId = result.GetProperty("revisionId").GetGuid();
            }
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => db.SaveChangesAsync());
            Assert.Equal(before, await FullSnapshotAsync(options));
            Assert.Equal(3, handler.Calls);
        }
    }

    /// <summary>Requires an invalid provider result to leave all stored effects unchanged.</summary>
    [Theory]
    [InlineData("malformed")]
    [InlineData("refusal")]
    [InlineData("foreign")]
    public async Task Clarification_invalid_provider_responses_leave_all_effects_unchanged(string attack)
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            var handler = new ClarificationTransport { PriorId = prior.Id, Resolve = true, Attack = attack };
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            var before = await FullSnapshotAsync(options);
            using var response = await host.Client.PostAsync($"/api/entries/{f.Entry.Id}/fact-reconciliation/{conflict.Id}/clarify",
                new StringContent(JsonSerializer.Serialize(new { explanation = Explanation }), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.Equal(attack == "foreign" ? 3 : 1, handler.Calls);
            Assert.Equal(before, await FullSnapshotAsync(options));
            Assert.True((await f.Search.FetchAsync([prior.Id])).Any());
        }
    }

    /// <summary>Audits an identical repeat without incrementing the revision or adding other durable effects.</summary>
    [Fact]
    public async Task Repeated_identical_clarification_is_audited_without_new_revision_or_effects()
    {
        var (f, prior, conflict) = await PrepareAsync();
        await using (f)
        {
            var handler = new ClarificationTransport { PriorId = prior.Id };
            var options = (DbContextOptions<ProjectTimelineDbContext>)f.Db.GetService<IDbContextOptions>();
            await using var host = new ApiHost(options, f.Actor.Id, handler);
            var first = await ClarifyAsync(host, f, conflict);
            var second = await ClarifyAsync(host, f, conflict);
            Assert.Equal(6, handler.Calls);
            Assert.NotEqual(first.GetProperty("attemptId").GetGuid(), second.GetProperty("attemptId").GetGuid());
            Assert.True(first.GetProperty("changed").GetBoolean());
            Assert.False(second.GetProperty("changed").GetBoolean());
            Assert.Equal(first.GetProperty("revisionId").GetGuid(), second.GetProperty("revisionId").GetGuid());
            Assert.Equal(first.GetProperty("factVersion").GetGuid(), second.GetProperty("factVersion").GetGuid());
            Assert.Equal(first.GetProperty("timelineRevision").GetInt64(), second.GetProperty("timelineRevision").GetInt64());
            Assert.True((await f.Search.FetchAsync([prior.Id])).Any());
        }
    }
}
