using System.Diagnostics;
using ProjectTimeline.SearchFactsJudge;
using ProjectTimeline.SearchFactsEvaluator;
using Npgsql;
using System.Text.Json;
using ProjectTimeline.JudgeTestRunner;

// One-off validation launcher: only the application loads private configuration.
// Never persist or print credentials or captured console streams.
if (args.Length != 4 || args[2] is not ("check" or "run"))
{ Console.WriteLine("Expected repository, evaluation root and explicit check|run mode; no invocation."); return 2; }
var repository = Path.GetFullPath(args[0]);
var root = Path.GetFullPath(args[1]);
const string runId = "all-agents";
var suite = args[3];
if (!new[] { "extraction", "validation", "search", "reconciliation", "isolated-reconciliation", "regeneration", "guided-pair" }.Contains(suite)) return 2;
if (File.Exists(Path.Combine(root, ($"invocation-{suite}.json"))) || File.Exists(Path.Combine(root, ($"attempt-started-{suite}.txt"))))
{ Console.WriteLine("Fresh-root reservation failed; no invocation."); return 2; }
var started = DateTimeOffset.UtcNow;
var service = "ProjectTimeline.JudgeTestRunner.all-agents";
try
{
    using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(repository, "dotnet/src/ProjectTimeline.UI.WebApi/appsettings.json")),
        new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
    if (config.RootElement.TryGetProperty("Logfire", out var logfire))
        foreach (var name in new[] { "Endpoint", "Token" })
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Logfire__" + name))
                && logfire.TryGetProperty(name, out var value) && !string.IsNullOrWhiteSpace(value.GetString()))
                Environment.SetEnvironmentVariable("Logfire__" + name, value.GetString());
    // Reuse the runner's configuration parser as a linked source in this temporary launcher.
    var profile = RunnerConfiguration.Load(Path.Combine(repository, "dotnet/src/ProjectTimeline.UI.WebApi/Properties/launchSettings.json"), Environment.GetEnvironmentVariable);
    if (string.IsNullOrWhiteSpace(profile("OPENAI_API_KEY")))
    { Console.WriteLine("Model credential unavailable; no invocation."); return 2; }
    foreach (var name in new[] { "Logfire__Endpoint", "Logfire__Token" })
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)) && !string.IsNullOrWhiteSpace(profile(name)))
            Environment.SetEnvironmentVariable(name, profile(name));
    var endpoint = Environment.GetEnvironmentVariable("Logfire__Endpoint");
    if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "https"
        || uri.Host is not ("logfire-eu.pydantic.dev" or "logfire-us.pydantic.dev")
        || uri.AbsolutePath != "/v1/traces" || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Logfire__Token")))
    {
        Console.WriteLine("Write configuration unavailable or invalid; no model invocation.");
        Console.WriteLine($"Endpoint present: {!string.IsNullOrWhiteSpace(endpoint)}; approved HTTPS host: {uri?.Scheme == "https" && uri.Host is "logfire-eu.pydantic.dev" or "logfire-us.pydantic.dev"}; trace path: {uri?.AbsolutePath == "/v1/traces"}; write token present: {!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Logfire__Token"))}");
        return 2;
    }
    Environment.SetEnvironmentVariable("Logfire__ServiceName", service);
    Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Logfire__CaptureAgentContent")))
        Environment.SetEnvironmentVariable("Logfire__CaptureAgentContent", "true");

    using var historical = JsonDocument.Parse(File.ReadAllText(Path.Combine(repository, "Evaluations/all-judges-20261130-134624/search/run.log.json")));
    var saved = historical.RootElement.GetProperty("search-scope");
    var actor = saved.GetProperty("ActorId").GetGuid();
    var timeline = saved.GetProperty("TimelineId").GetGuid();
    var project = saved.GetProperty("ProjectId").GetGuid();
    if (actor == Guid.Empty || timeline == Guid.Empty || project == Guid.Empty) throw new InvalidOperationException();
    var connection = profile("ConnectionStrings__ProjectTimeline");
    if (string.IsNullOrWhiteSpace(connection) && config.RootElement.TryGetProperty("ConnectionStrings", out var connections)
        && connections.TryGetProperty("ProjectTimeline", out var configured)) connection = configured.GetString();
    var parsed = new NpgsqlConnectionStringBuilder(connection);
    if (string.IsNullOrWhiteSpace(parsed.Host) || string.IsNullOrWhiteSpace(parsed.Database) || string.IsNullOrWhiteSpace(parsed.Username))
        throw new InvalidOperationException();
    using (var preflightTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        await new ProductionBackend(connection!, null).InspectAsync(new EvaluatorCommand(null, null, actor, timeline, project, true, false), preflightTimeout.Token);
    Environment.SetEnvironmentVariable("ConnectionStrings__ProjectTimeline", connection);
    Console.WriteLine("Historical scope present; current authorization/read-only database preflight passed.");

    if (args[2] == "check") { Console.WriteLine("Configuration and read-only database preflight passed; no model invocation."); return 0; }
    await using var evidenceFile = new FileStream(Path.Combine(root, ($"invocation-{suite}.json")), FileMode.CreateNew, FileAccess.Write, FileShare.None);
    using (var marker = new FileStream(Path.Combine(root, ($"attempt-started-{suite}.txt")), FileMode.CreateNew, FileAccess.Write, FileShare.None))
    using (var writer = new StreamWriter(marker)) writer.Write(started.ToString("O"));
    string? traceId = null;
    SearchExecutionFailureDiagnostic? failureDiagnostic = null;
    using var listener = new ActivityListener
    {
        ShouldListenTo = source => source.Name == "ProjectTimeline.Judges.Runner",
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        ActivityStopped = activity => SearchExecutionFailureDiagnostic.Observe(activity,
            diagnostic => failureDiagnostic ??= diagnostic),
        ActivityStarted = activity => { if (activity.OperationName == "judge.run") traceId = activity.TraceId.ToHexString(); }
    };
    ActivitySource.AddActivityListener(listener);
    var originalOut = Console.Out; var originalError = Console.Error;
    using var capturedOut = new StringWriter(); using var capturedError = new StringWriter();
    int exit;
    try
    {
        Console.SetOut(capturedOut); Console.SetError(capturedError);
        var command = new List<string> { suite, "--test-id", runId, "--evaluations-root", root,
            "--config-file", Path.Combine(repository, "dotnet/src/ProjectTimeline.UI.WebApi/Properties/launchSettings.json") };
        if (suite == "search") command.AddRange(["--actor-id", actor.ToString(), "--timeline-id", timeline.ToString(), "--expected-project-id", project.ToString()]);
        exit = await JudgeTestRunnerCommand.Main(command.ToArray());
    }
    finally { Console.SetOut(originalOut); Console.SetError(originalError); }
    var evidence = new { runId, suite, service, traceId, region = uri.Host == "logfire-eu.pydantic.dev" ? "eu" : "us", started, completed = DateTimeOffset.UtcNow, exit, failureDiagnostic };
    await JsonSerializer.SerializeAsync(evidenceFile, evidence, new JsonSerializerOptions { WriteIndented = true });
    await evidenceFile.FlushAsync();
    Console.WriteLine("Runner exit: " + exit); Console.WriteLine("Trace ID: " + (traceId ?? "unavailable"));
    return exit;
}
catch (Exception) { Console.WriteLine("Validation launcher failed; no exception details disclosed. Do not retry automatically."); return 2; }
