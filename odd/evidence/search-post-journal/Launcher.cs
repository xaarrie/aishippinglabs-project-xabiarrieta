using System.Diagnostics;
using System.Reflection;
using ProjectTimeline.Evaluation;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using ProjectTimeline.JudgeTestRunner;
using ProjectTimeline.SearchFactsEvaluator;
using ProjectTimeline.SearchFactsJudge;

// Only the application reads private configuration. Never echo captured output or scope IDs.
if (args is ["help"])
{
    Console.WriteLine("Usage: Launcher <repository> run <absolute-new-parent>");
    return 0;
}
if (args.Length != 3 || args[1] != "run" || !Path.IsPathFullyQualified(args[0]) || !Path.IsPathFullyQualified(args[2]))
{
    Console.WriteLine("Invalid arguments; no invocation.");
    return 2;
}
const string testId = "search-post-journal";
var repository = Path.GetFullPath(args[0]);
var root = Path.GetFullPath(args[2]);
var phase = "guard";
var started = DateTimeOffset.UtcNow;
var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
var originalOut = Console.Out; var originalError = Console.Error;
try
{
    var compiledRoot = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().Single(x => x.Key == "RepositoryRoot").Value;
    if (compiledRoot is null || !string.Equals(Path.TrimEndingDirectorySeparator(repository), Path.TrimEndingDirectorySeparator(Path.GetFullPath(compiledRoot)), pathComparison))
        throw new InvalidOperationException();
    Ordinary(repository);
    Ordinary(root);
    var evaluations = Path.Combine(repository, "Evaluations");
    if (!string.Equals(Path.GetDirectoryName(root), evaluations, pathComparison) ||
        !Regex.IsMatch(Path.GetFileName(root), "\\Asearch-post-journal-[0-9a-f]{32}\\z") || !Directory.Exists(root))
        throw new InvalidOperationException();
    var marker = Path.Combine(root, "attempt-started.txt");
    var invocation = Path.Combine(root, "invocation.json");
    if (File.Exists(marker) || File.Exists(invocation) || Directory.Exists(Path.Combine(root, testId)))
        throw new InvalidOperationException();
    var manifestPath = Path.Combine(root, "preparation.json");
    Ordinary(manifestPath);
    using var manifest = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
    var prep = manifest.RootElement;
    if (!string.Equals(Path.GetFullPath(prep.GetProperty("root").GetString()!), root, pathComparison) ||
        !string.Equals(Path.GetFullPath(prep.GetProperty("repository").GetString()!), repository, pathComparison) ||
        prep.GetProperty("testId").GetString() != testId ||
        !prep.GetProperty("scenarioIds").EnumerateArray().Select(x => x.GetInt32()).SequenceEqual(Enumerable.Range(1, 50)))
        throw new InvalidOperationException();
    var history = Path.Combine(evaluations, "all-agents-isolated-20261201-203511-f6b54c", "all-agents", "search", "run.log.json");
    CheckHash(history, prep.GetProperty("historicalSha256").GetString());
    using var historical = JsonDocument.Parse(File.ReadAllBytes(history));
    if (historical.RootElement.GetProperty("Format").GetString() != "evaluation-test-v1") throw new InvalidOperationException();
    var scope = historical.RootElement.GetProperty("search-scope");
    var actor = scope.GetProperty("ActorId").GetGuid();
    var timeline = scope.GetProperty("TimelineId").GetGuid();
    var project = scope.GetProperty("ProjectId").GetGuid();
    if (actor == Guid.Empty || timeline == Guid.Empty || project == Guid.Empty) throw new InvalidOperationException();
    foreach (var name in new[] { "search_facts_evaluation_scenarios.csv", "extraction_evaluation_scenarios.csv", "fact_validation_evaluation_scenarios.csv" })
    {
        var entry = prep.GetProperty("corpora").GetProperty(name);
        CheckHash(Path.Combine(repository, "evals", name), entry.GetProperty("source").GetString());
        CheckHash(Path.Combine(root, name), entry.GetProperty("frozen").GetString());
    }
    var scenarios = EvaluationScenarioCsv.ReadFile(Path.Combine(root, "search_facts_evaluation_scenarios.csv"));
    var sourceScenarios = EvaluationScenarioCsv.ReadFile(Path.Combine(repository, "evals", "search_facts_evaluation_scenarios.csv"));
    if (scenarios.Count != 50 || !scenarios.Select(s => s.Number).Order().SequenceEqual(Enumerable.Range(1, 50)) ||
        JsonSerializer.Serialize(scenarios) != JsonSerializer.Serialize(sourceScenarios))
        throw new InvalidOperationException();
    var runtime = prep.GetProperty("runtime");
    var actualDlls = Directory.GetFiles(AppContext.BaseDirectory, "*.dll").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
    var expectedDlls = runtime.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal).ToArray();
    if (!actualDlls.SequenceEqual(expectedDlls)) throw new InvalidOperationException();
    foreach (var dll in runtime.EnumerateObject()) CheckHash(Path.Combine(AppContext.BaseDirectory, dll.Name), dll.Value.GetString());
    // The marker is the permanent no-retry boundary, including failed configuration/preflight.
    using (var reserved = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    using (var writer = new StreamWriter(reserved)) writer.Write(started.ToString("O"));
    phase = "configuration";
    Console.SetOut(TextWriter.Null); Console.SetError(TextWriter.Null);
    using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(repository, "dotnet/src/ProjectTimeline.UI.WebApi/appsettings.json")),
        new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
    if (config.RootElement.TryGetProperty("Logfire", out var logfire))
        foreach (var name in new[] { "Endpoint", "Token" })
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Logfire__" + name)) &&
                logfire.TryGetProperty(name, out var value) && !string.IsNullOrWhiteSpace(value.GetString()))
                Environment.SetEnvironmentVariable("Logfire__" + name, value.GetString());
    var configPath = Path.Combine(repository, "dotnet/src/ProjectTimeline.UI.WebApi/Properties/launchSettings.json");
    var profile = RunnerConfiguration.Load(configPath, Environment.GetEnvironmentVariable);
    foreach (var name in new[] { "Logfire__Endpoint", "Logfire__Token" })
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)) && !string.IsNullOrWhiteSpace(profile(name)))
            Environment.SetEnvironmentVariable(name, profile(name));
    if (!Uri.TryCreate(Environment.GetEnvironmentVariable("Logfire__Endpoint"), UriKind.Absolute, out var uri) ||
        uri.Scheme != "https" || uri.Host is not ("logfire-eu.pydantic.dev" or "logfire-us.pydantic.dev") ||
        uri.AbsolutePath != "/v1/traces" || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Logfire__Token")))
        throw new InvalidOperationException();
    const string service = "ProjectTimeline.JudgeTestRunner.search-post-journal";
    Environment.SetEnvironmentVariable("Logfire__ServiceName", service);
    Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
    Environment.SetEnvironmentVariable("Logfire__CaptureAgentContent", "true");
    var connection = profile("ConnectionStrings__ProjectTimeline");
    if (string.IsNullOrWhiteSpace(connection) && config.RootElement.TryGetProperty("ConnectionStrings", out var connections) &&
        connections.TryGetProperty("ProjectTimeline", out var configured)) connection = configured.GetString();
    var parsed = new NpgsqlConnectionStringBuilder(connection);
    if (string.IsNullOrWhiteSpace(parsed.Host) || string.IsNullOrWhiteSpace(parsed.Database) || string.IsNullOrWhiteSpace(parsed.Username)) throw new InvalidOperationException();
    phase = "preflight";
    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        await new ProductionBackend(connection!, null).InspectAsync(new EvaluatorCommand(null, null, actor, timeline, project, true, false), timeout.Token);
    Environment.SetEnvironmentVariable("ConnectionStrings__ProjectTimeline", connection);
    phase = "dispatch";
    string? traceId = null;
    SearchExecutionFailureDiagnostic? failureDiagnostic = null;
    using var listener = new ActivityListener
    {
        ShouldListenTo = source => source.Name == "ProjectTimeline.Judges.Runner",
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        ActivityStopped = activity => SearchExecutionFailureDiagnostic.Observe(activity, diagnostic => failureDiagnostic ??= diagnostic),
        ActivityStarted = activity => { if (activity.OperationName == "judge.run") traceId = activity.TraceId.ToHexString(); }
    };
    ActivitySource.AddActivityListener(listener);
    int exit = await JudgeTestRunnerCommand.Main(["search", "--test-id", testId, "--evaluations-root", root,
        "--actor-id", actor.ToString(), "--timeline-id", timeline.ToString(), "--expected-project-id", project.ToString(), "--config-file", configPath]);
    await using var evidence = new FileStream(invocation, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    await JsonSerializer.SerializeAsync(evidence, new { testId, service, traceId, started, completed = DateTimeOffset.UtcNow, exit, failureDiagnostic });
    Console.SetOut(originalOut); Console.SetError(originalError);
    Console.WriteLine($"Runner exit: {exit}; trace: {traceId ?? "unavailable"}");
    return exit;
}
catch (Exception ex)
{
    Console.SetOut(originalOut); Console.SetError(originalError);
    if (phase != "guard")
    {
        try
        {
            await using var evidence = new FileStream(Path.Combine(root, "invocation.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await JsonSerializer.SerializeAsync(evidence, new { testId, started, completed = DateTimeOffset.UtcNow, exit = 2, phase, exceptionType = ex.GetType().Name });
        }
        catch (Exception) { /* The immutable marker still prevents another attempt. */ }
    }
    Console.WriteLine($"Launcher failed during {phase} ({ex.GetType().Name}); no automatic retry.");
    return 2;
}

static void Ordinary(string path)
{
    for (var item = new DirectoryInfo(Path.GetFullPath(path)); item is not null; item = item.Parent)
        if ((File.Exists(item.FullName) || Directory.Exists(item.FullName)) && (File.GetAttributes(item.FullName) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException();
}
static void CheckHash(string path, string? expected)
{
    Ordinary(path);
    using var file = File.OpenRead(path);
    if (!string.Equals(Convert.ToHexString(SHA256.HashData(file)), expected, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException();
}
