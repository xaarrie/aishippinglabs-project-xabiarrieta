using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.JudgeTestRunner;

// Synthetic-only search; no production database provider or connection string is used.
if (args.Length != 3 || args[2] is not ("check" or "run")) return 2;
var repo = Path.GetFullPath(args[0]);
var root = Path.GetFullPath(args[1]);
var live = args[2] == "run";
var started = DateTimeOffset.UtcNow;
var originalOut = Console.Out; var originalError = Console.Error;
using var suppressedOut = new StringWriter(); using var suppressedError = new StringWriter();
try
{
    Console.SetOut(suppressedOut); Console.SetError(suppressedError);
    await using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    var role = new UserRole { RoleName = "User" };
    var actor = new User { Email = "probe@example.test", DisplayName = "Synthetic", PasswordHash = "synthetic", UserRole = role, IDUserRole = role.Id };
    var project = new Project { Code = "P", Name = "Synthetic", OwnerId = actor.Id };
    var timeline = new Timeline { Code = "T", Name = "Synthetic", ProjectId = project.Id };
    const string claim = "Nora owns Atlas delivery.";
    var entry = new TimelineEntry { TimelineId = timeline.Id, AuthorId = actor.Id, EntryNumber = 1, Title = "Synthetic delivery", Content = claim };
    db.AddRange(role, actor, project, timeline, entry); await db.SaveChangesAsync();
    var scope = new TimelineFactScope(project.Id, timeline.Id, entry.Id);
    var revision = await db.Timelines.AsNoTracking().Where(x => x.Id == timeline.Id).Select(x => x.FactRevision).SingleAsync();
    var service = new TimelineFactService(db);
    var proposal = await service.PrepareAsync(scope, actor.Id, false, revision, new([new(claim, "nora", "Person", claim)], [], []));
    await service.AcceptAsync(scope, proposal.Id, actor.Id, false);
    var fact = await db.TimelineFacts.SingleAsync(x => x.CreationReviewId == proposal.Id);
    var limits = new TimelineFactResearchOptions(maxModelCalls: 2, maxToolCalls: 1, maxDistinctFacts: 1,
        maxHitsPerSearch: 1, maxTotalSerializedToolEvidenceChars: 4000, maxOutputTokens: 700, deadline: TimeSpan.FromSeconds(60));
    Func<string,string?> lookup = key => key switch { "DOTNET_ENVIRONMENT" => "Development", "Logfire__CaptureAgentContent" => "true", _ => null };
    Uri? endpoint = null;
    if (live)
    {
        var config = RunnerConfiguration.Load(Path.Combine(repo, "dotnet/src/ProjectTimeline.UI.WebApi/Properties/launchSettings.json"), Environment.GetEnvironmentVariable);
        var apiKey = config("OPENAI_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(config("Logfire__Token"))) throw new InvalidOperationException();
        if (!Uri.TryCreate(config("Logfire__Endpoint"), UriKind.Absolute, out endpoint) || endpoint.Scheme != "https"
            || endpoint.Host is not ("logfire-eu.pydantic.dev" or "logfire-us.pydantic.dev")) throw new InvalidOperationException();
        Environment.SetEnvironmentVariable("OPENAI_API_KEY", apiKey);
        lookup = key => key switch { "DOTNET_ENVIRONMENT" => "Development", "Logfire__CaptureAgentContent" => "true",
            "Logfire__ServiceName" => "ProjectTimeline.LiveTools." + Path.GetFileName(root), "ConnectionStrings__ProjectTimeline" => null, _ => config(key) };
    }
    using var telemetry = RunnerTelemetry.Start(lookup);
    await using var receipt = live ? new FileStream(Path.Combine(root, "invocation.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None) : null;
    if (live) { using var marker = new FileStream(Path.Combine(root, "attempt-started.txt"), FileMode.CreateNew, FileAccess.Write, FileShare.None); }
    var chat = live ? null : new ScriptedChat(fact.Id);
    string? traceId;
    int modelCalls; int toolCalls; bool answer;
    using (var session = AgentCostSession.Start())
    {
        traceId = Activity.Current?.TraceId.ToHexString();
        var agent = new SearchEntriesAgent(db, new(project.Id, timeline.Id), actor.Id, false,
            options: limits, chatClient: chat, telemetryOptions: telemetry.Policy);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var result = await agent.RunAsync("Who owns Atlas delivery? Search accepted facts for nora exactly once, then answer with the cited fact.", timeout.Token);
        modelCalls = result.Research?.ModelCalls ?? 0; toolCalls = result.Research?.ToolCalls ?? 0;
        answer = result.Content.Contains("Nora", StringComparison.OrdinalIgnoreCase);
    }
    var passed = modelCalls == 2 && toolCalls == 1 && answer;
    if (receipt is not null) await JsonSerializer.SerializeAsync(receipt, new { traceId, region = endpoint!.Host.Contains("-eu.") ? "eu" : "us", started,
        completed = DateTimeOffset.UtcNow, modelCalls, toolCalls, answer, passed, productionDatabaseUsed = false });
    Console.SetOut(originalOut); Console.SetError(originalError);
    Console.WriteLine($"Mode: {(live ? "live" : "offline")}; model turns: {modelCalls}; tools: {toolCalls}; answer verified: {answer}; trace: {traceId ?? "none"}");
    return passed ? 0 : 2;
}
catch (Exception)
{
    Console.SetOut(originalOut); Console.SetError(originalError);
    Console.WriteLine("Synthetic tool probe failed; private details suppressed. Never retry a live invocation."); return 2;
}
finally { Console.SetOut(originalOut); Console.SetError(originalError); }

sealed class ScriptedChat(Guid factId) : IChatClient
{
    private int calls;
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Increment(ref calls) == 1) return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("synthetic-search", "search_accepted_facts", new Dictionary<string, object?> { ["query"] = "nora" })]))
            { FinishReason = ChatFinishReason.ToolCalls, ModelId = "gpt-5.6-luna", Usage = new() { InputTokenCount = 100, OutputTokenCount = 20 } });
        if (calls != 2) throw new InvalidOperationException();
        var text = JsonSerializer.Serialize(new { decision = "Answer", content = "Nora owns Atlas delivery.", citedFactIds = new[] { factId }, citedContextEvidenceIds = Array.Empty<Guid>(), refusalReason = (string?)null });
        var raw = System.ClientModel.Primitives.ModelReaderWriter.Read<OpenAI.Chat.ChatCompletion>(BinaryData.FromString(JsonSerializer.Serialize(new {
            id = "offline", model = "gpt-5.6-luna", created = 0, choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = text } } } })));
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { RawRepresentation = raw, ModelId = "gpt-5.6-luna", Usage = new() { InputTokenCount = 100, OutputTokenCount = 20 } });
    }
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
