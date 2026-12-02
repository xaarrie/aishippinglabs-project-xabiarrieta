using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProjectTimeline.Evaluation;

// Offline, read-only exporter. Never print entries, payloads, scope identifiers or exception messages.
try
{
    if (args.Length != 1 || !Path.IsPathFullyQualified(args[0])) throw new InvalidOperationException();
    var root = Path.GetFullPath(args[0]);
    var repo = Path.GetFullPath(Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().Single(x => x.Key == "RepositoryRoot").Value!);
    var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    if (!string.Equals(Path.GetDirectoryName(root), Path.Combine(repo, "Evaluations"), comparison) ||
        !Regex.IsMatch(Path.GetFileName(root), "\\Asearch-post-journal-[0-9a-f]{32}\\z")) throw new InvalidOperationException();
    Ordinary(root);
    var before = Inventory(root);
    using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "preparation.json")));
    var prep = document.RootElement;
    if (!string.Equals(Path.GetFullPath(prep.GetProperty("root").GetString()!), root, comparison) ||
        !string.Equals(Path.GetFullPath(prep.GetProperty("repository").GetString()!), Path.TrimEndingDirectorySeparator(repo), comparison) ||
        prep.GetProperty("testId").GetString() != "search-post-journal" ||
        !prep.GetProperty("scenarioIds").EnumerateArray().Select(x => x.GetInt32()).SequenceEqual(Enumerable.Range(1, 50))) throw new InvalidDataException();
    var historical = Path.Combine(repo, "Evaluations", "all-agents-isolated-20261201-203511-f6b54c", "all-agents", "search", "run.log.json");
    CheckHash(historical, prep.GetProperty("historicalSha256").GetString());
    foreach (var name in new[] { "search_facts_evaluation_scenarios.csv", "extraction_evaluation_scenarios.csv", "fact_validation_evaluation_scenarios.csv" })
    {
        var entry = prep.GetProperty("corpora").GetProperty(name);
        CheckHash(Path.Combine(repo, "evals", name), entry.GetProperty("source").GetString());
        CheckHash(Path.Combine(root, name), entry.GetProperty("frozen").GetString());
        CheckHash(Path.Combine(root, "search-post-journal", name), entry.GetProperty("frozen").GetString());
    }
    var launcherDir = Path.Combine(repo, "dotnet/.verification-artifacts/search-post-journal/build/bin/Launcher/debug");
    var runtime = prep.GetProperty("runtime");
    if (!Directory.GetFiles(launcherDir, "*.dll").Select(Path.GetFileName).Order(StringComparer.Ordinal).SequenceEqual(runtime.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal))) throw new InvalidDataException();
    foreach (var dll in runtime.EnumerateObject()) CheckHash(Path.Combine(launcherDir, dll.Name), dll.Value.GetString());
    var scenarios = EvaluationScenarioCsv.ReadFile(Path.Combine(root, "search_facts_evaluation_scenarios.csv"));
    var source = EvaluationScenarioCsv.ReadFile(Path.Combine(repo, "evals", "search_facts_evaluation_scenarios.csv"));
    if (scenarios.Count != 50 || !scenarios.Select(x => x.Number).Order().SequenceEqual(Enumerable.Range(1, 50)) || JsonSerializer.Serialize(source) != JsonSerializer.Serialize(scenarios)) throw new InvalidDataException();
    var suite = Path.Combine(root, "search-post-journal", "search");
    var humanPath = Path.Combine(suite, "human.jsonl");
    if (!File.Exists(Path.Combine(suite, "comparison.jsonl.lock"))) throw new InvalidDataException();
    var factory = typeof(EvaluationTestRun).GetMethod("ForFile", BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(string)], null);
    if (factory is null || factory.ReturnType != typeof(EvaluationTestRun) || !factory.IsAssembly || factory.IsGenericMethod) throw new InvalidDataException();
    var run = factory.Invoke(null, [humanPath]) as EvaluationTestRun ?? throw new InvalidDataException();
    var aggregate = (await run.ReadLogSnapshotAsync());
    if (aggregate["Format"]?.GetValue<string>() != "evaluation-test-v2") throw new InvalidDataException();
    var human = EvaluationJsonl.DeserializeFile(File.ReadAllText(humanPath));
    var llm = EvaluationJsonl.DeserializeFile(File.ReadAllText(Path.Combine(suite, "llm.jsonl")));
    if (human.Any(x => x.JudgeType != JudgeType.Human || x.Rating != null || x.Number > 50) ||
        llm.Any(x => x.JudgeType != JudgeType.LLM || x.Rating is not (EvaluationRating.Good or EvaluationRating.Bad) || x.Number > 50)) throw new InvalidDataException();
    foreach (var h in human)
    {
        var l = llm.SingleOrDefault(x => x.Number == h.Number);
        if (l != null && (h.Question != l.Question || h.Category != l.Category || h.ScenarioType != l.ScenarioType ||
            h.Input?.GetRawText() != l.Input?.GetRawText() || h.Response.GetRawText() != l.Response.GetRawText())) throw new InvalidDataException();
    }
    var cases = new List<object>();
    var retained = new List<int>();
    var checkpoints = new List<int>();
    var missingHuman = new List<int>(); var missingLlm = new List<int>();
    var pending = aggregate["Pending"] != null;
    var effectiveGood = 0; var effectiveBad = 0;
    foreach (var number in Enumerable.Range(1, 50))
    {
        var child = Path.Combine(suite, ".scenarios", number.ToString());
        if (Directory.Exists(child) || File.Exists(child + ".owner.json")) retained.Add(number);
        if (aggregate["Scenario:" + number] != null) checkpoints.Add(number);
        var inspection = await run.InspectScenarioAsync(number);
        pending |= inspection.Log["Pending"] != null;
        var effective = inspection.Snapshot.Entries;
        var h = effective.SingleOrDefault(x => x.JudgeType == JudgeType.Human);
        var l = effective.SingleOrDefault(x => x.JudgeType == JudgeType.LLM);
        if (h is null) missingHuman.Add(number);
        if (l is null) missingLlm.Add(number);
        if (l?.Rating == EvaluationRating.Good) effectiveGood++;
        if (l?.Rating == EvaluationRating.Bad) effectiveBad++;
        if (h != null && h.Rating != null || l != null && l.Rating is not (EvaluationRating.Good or EvaluationRating.Bad)) throw new InvalidDataException();
        if (h != null && l != null && (h.Question != l.Question || h.Category != l.Category || h.ScenarioType != l.ScenarioType ||
            h.Input?.GetRawText() != l.Input?.GetRawText() || h.Response.GetRawText() != l.Response.GetRawText())) throw new InvalidDataException();
        var phases = new List<object>();
        foreach (var key in new[] { $"search-target-{number}", $"search-Human-{number}-capture", $"search-LLM-{number}-capture", $"search-LLM-{number}-judge" })
        {
            var phase = inspection.Log[key];
            if (phase is null) continue;
            var state = phase["Status"]?.GetValue<string>();
            if (state is not ("Started" or "Completed" or "Failed")) state = "Other";
            var failure = phase["FailureCode"]?.GetValue<string>();
            if (failure is not ("CaptureFailed" or "JudgeFailed")) failure = failure is null ? null : "Other";
            phases.Add(new { key, state, failure });
        }
        cases.Add(new { number, phases });
    }
    var manifestPath = Path.Combine(suite, "run.log.json");
    var manifestHash = Hash(manifestPath);
    var journalPath = Path.Combine(suite, ".run-state");
    var frames = Directory.Exists(journalPath) ? Directory.GetFiles(journalPath, "*.json", SearchOption.AllDirectories) : [];
    // ReadLogSnapshotAsync validates the entire chain from the current manifest hash.
    var after = Inventory(root);
    if (before.Count != after.Count || before.Any(x => !after.TryGetValue(x.Key, out var value) || x.Value != value)) throw new InvalidDataException();
    Console.WriteLine(JsonSerializer.Serialize(new { complete = human.Count == 50 && llm.Count == 50 && missingHuman.Count == 0 && missingLlm.Count == 0 && !pending,
        aggregateHuman = human.Count, aggregateLlm = llm.Count, aggregateGood = llm.Count(x => x.Rating == EvaluationRating.Good),
        aggregateBad = llm.Count(x => x.Rating == EvaluationRating.Bad), effectiveGood, effectiveBad, missingHuman, missingLlm, retained, checkpoints,
        pending, manifestFormat = "evaluation-test-v2", manifestHash, journalCount = frames.Length, cases }));
    return 0;
}
catch (Exception)
{
    Console.Error.WriteLine("Verification failed; no diagnostic payload disclosed.");
    return 1;
}

static void Ordinary(string path)
{
    for (var item = new DirectoryInfo(Path.GetFullPath(path)); item != null; item = item.Parent)
        if ((File.Exists(item.FullName) || Directory.Exists(item.FullName)) && (File.GetAttributes(item.FullName) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
}
static string Hash(string path)
{
    Ordinary(path);
    using var file = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(file));
}
static void CheckHash(string path, string? expected)
{
    if (!string.Equals(Hash(path), expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
}
static Dictionary<string, string> Inventory(string root)
{
    var result = new Dictionary<string, string>(StringComparer.Ordinal);
    var pending = new Stack<string>(); pending.Push(root);
    while (pending.TryPop(out var dir))
    {
        Ordinary(dir);
        foreach (var path in Directory.EnumerateFileSystemEntries(dir))
        {
            Ordinary(path);
            if (Directory.Exists(path)) pending.Push(path);
            else result.Add(Path.GetRelativePath(root, path), Hash(path));
        }
    }
    return result;
}
