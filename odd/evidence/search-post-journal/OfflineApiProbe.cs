using System.Reflection;
using System.Security.Cryptography;
using ProjectTimeline.Evaluation;
using ProjectTimeline.JudgeTestRunner;
using ProjectTimeline.SearchFactsJudge;

// Synthetic-only API probe, not the preparation or paid launcher.
if (args is not ["--synthetic-api-probe"])
{
    Console.Error.WriteLine("Synthetic probe only: --synthetic-api-probe");
    return 2;
}

var root = Path.Combine(Path.GetTempPath(), "search-post-journal-probe-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    foreach (var name in new[] { "search", "extraction", "verification" })
        await File.WriteAllTextAsync(Path.Combine(root, EvaluationTestRun.CorpusFiles[name]),
            "Number,Question,Category,Type\n1,Synthetic question,Synthetic,Synthetic\n");
    var created = await EvaluationTestRun.OpenAsync(root, "synthetic", "search");
    var child = await created.OpenScenarioAsync(1, ["search-target-1"]);
    await child.WriteLogSectionAsync("search-target-1", new { Status = "Started" });
    // OpenAsync and the child initialization above create their lock sidecars before the baseline.
    var before = Inventory(root);
    var dispatchCalls = 0;
    var argsForSearch = new[] { "search", "--test-id", "synthetic", "--evaluations-root", root,
        "--actor-id", Guid.NewGuid().ToString(), "--timeline-id", Guid.NewGuid().ToString(),
        "--expected-project-id", Guid.NewGuid().ToString() };
    using var output = new StringWriter();
    using var error = new StringWriter();
    var dispatched = await JudgeTestRunnerCommand.RunConfiguredAsync(argsForSearch, output, error,
        (_, _, _, _, _) => throw new InvalidOperationException("Unexpected fact dispatch."),
        (args, _, _, _, _) =>
        {
            dispatchCalls++;
            if (SearchManagedCommand.Parse(args, null).Role != JudgeType.LLM)
                throw new InvalidOperationException("Default role is not LLM.");
            return Task.FromResult(0);
        },
        (_, _, _, _, _) => throw new InvalidOperationException("Unexpected additional dispatch."),
        environment: _ => null);
    if (dispatched != 0 || dispatchCalls != 1 || output.ToString() != "" || error.ToString() != "")
        throw new InvalidOperationException("Unexpected public dispatcher behavior.");
    var method = typeof(EvaluationTestRun).GetMethod("ForFile", BindingFlags.NonPublic | BindingFlags.Static,
        binder: null, types: [typeof(string)], modifiers: null);
    if (method is null || method.ReturnType != typeof(EvaluationTestRun) || method.IsGenericMethod || !method.IsAssembly)
        throw new InvalidOperationException("Expected internal factory signature unavailable.");
    var run = method.Invoke(null, [created.HumanPath]) as EvaluationTestRun
        ?? throw new InvalidOperationException("Factory did not recognize the synthetic run.");
    var log = await run.ReadLogSnapshotAsync();
    var inspection = await run.InspectScenarioAsync(1);
    if (log["Format"]?.GetValue<string>() != "evaluation-test-v2" ||
        inspection.Log["search-target-1"]?["Status"]?.GetValue<string>() != "Started" ||
        inspection.PhaseKeys is null || inspection.Snapshot.Entries.Count != 0)
        throw new InvalidOperationException("Unexpected synthetic logical snapshot.");
    var after = Inventory(root);
    if (before.Count != after.Count || before.Any(item => !after.TryGetValue(item.Key, out var hash) || hash != item.Value))
        throw new InvalidOperationException("Synthetic snapshot changed files.");
    if (OperatingSystem.IsWindows())
    {
        var pendingRoot = Path.Combine(root, "pending-fixture");
        Directory.CreateDirectory(pendingRoot);
        foreach (var name in new[] { "search", "extraction", "verification" })
            await File.WriteAllTextAsync(Path.Combine(pendingRoot, EvaluationTestRun.CorpusFiles[name]),
                "Number,Question,Category,Type\n1,Synthetic question,Synthetic,Synthetic\n");
        var pendingRun = await EvaluationTestRun.OpenAsync(pendingRoot, "synthetic", "search");
        var entry = EvaluationEntry.FromText(DateTimeOffset.UnixEpoch, 1, "Synthetic question", "Synthetic", "Synthetic", JudgeType.Human, "synthetic answer");
        var failed = false;
        using (var held = new FileStream(pendingRun.HumanPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            try { await pendingRun.PublishCaseWithEvidenceAsync(entry, new { Proof = "synthetic" }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
        }
        if (!failed) throw new InvalidOperationException("Synthetic pending publication was not created.");
        var pendingBefore = Inventory(pendingRoot);
        var pendingHandle = method.Invoke(null, [pendingRun.HumanPath]) as EvaluationTestRun
            ?? throw new InvalidOperationException("Pending run was not recognized.");
        var pending = await pendingHandle.ReadLogSnapshotAsync();
        var effective = await pendingHandle.InspectScenarioAsync(1);
        if (pending["Pending"] is null || effective.Snapshot.Entries.Count != 1)
            throw new InvalidOperationException("Pending publication was not visible in the logical snapshot.");
        var pendingAfter = Inventory(pendingRoot);
        if (pendingBefore.Count != pendingAfter.Count || pendingBefore.Any(item => !pendingAfter.TryGetValue(item.Key, out var hash) || hash != item.Value))
            throw new InvalidOperationException("Pending publication was recovered or files changed.");
        Console.WriteLine($"PASS: pending publication inspected without recovery ({pendingBefore.Count} unchanged files).");
    }
    else
        Console.WriteLine("SKIP: pending-publication sharing probe requires Windows.");
    Console.WriteLine($"PASS: unified dispatch defaults to LLM; internal factory signature, v2 snapshot, retained child, unchanged files ({before.Count}).");
    return 0;
}
finally
{
    Directory.Delete(root, recursive: true);
}

static Dictionary<string, string> Inventory(string root) =>
    Directory.GetFiles(root, "*", SearchOption.AllDirectories)
        .ToDictionary(path => Path.GetRelativePath(root, path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), StringComparer.Ordinal);
