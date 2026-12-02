using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProjectTimeline.Evaluation;
using ProjectTimeline.FactsEvaluator;
using ProjectTimeline.SearchFactsJudge;

internal static class Recover
{
    static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    static string Repo([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../.."));
    const string SourceRelative = "Evaluations/all-agents-isolated-20261201-203511-f6b54c/all-agents";
    static string phase = "arguments";
    static string item = "-";

    static void Require(bool ok) { if (!ok) throw new InvalidDataException(); }
    static void Ordinary(string path)
    {
        for (string? p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p))
        {
            // GetAttributes detects dangling links as well as existing files and directories.
            try { Require((File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
    static Dictionary<string, string> Inventory(string root)
    {
        Ordinary(root);
        Require(Directory.Exists(root));
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        void Walk(string dir)
        {
            Ordinary(dir);
            foreach (var path in Directory.EnumerateFileSystemEntries(dir))
            {
                Ordinary(path);
                var attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.Directory) != 0) Walk(path);
                else
                {
                    var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
                    using var stream = File.OpenRead(path);
                    files.Add(rel, Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
                }
            }
        }
        Walk(root);
        return files;
    }
    static void CheckInventory(string root, Dictionary<string, string> expected)
    {
        var actual = Inventory(root);
        Require(actual.Count == expected.Count && expected.All(p => actual.TryGetValue(p.Key, out var h) && h == p.Value));
    }
    static Dictionary<string, string> ReadFiles(JsonElement files)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in files.EnumerateObject())
        {
            var rel = p.Name;
            Require(rel.Length > 0 && !rel.Contains('\\') && !Path.IsPathRooted(rel) &&
                rel.Split('/').All(part => part.Length > 0 && part != "." && part != ".." && !part.Contains(':')));
            var hash = p.Value.GetString();
            Require(hash != null && Regex.IsMatch(hash, "^[0-9a-f]{64}$", RegexOptions.CultureInvariant));
            result.Add(rel, hash!);
        }
        Require(result.Count > 0);
        return result;
    }
    static async Task ValidateCompleted(EvaluationTestRun run, IEnumerable<int> numbers, Dictionary<string, string> original)
    {
        var snapshot = await run.ReadAsync();
        foreach (var number in numbers)
        {
            phase = "resume-checkpoint"; item = "verification/" + number;
            var child = Path.Combine(run.DirectoryPath, ".scenarios", number.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Ordinary(child); Ordinary(child + ".owner.json");
            Require(!Path.Exists(child) && !Path.Exists(child + ".owner.json"));
            var inspected = await run.InspectScenarioAsync(number);
            var checkpoint = inspected.Log[$"Scenario:{number}"];
            Require(original.TryGetValue($"verification/.scenarios/{number}.owner.json", out var ownerHash) &&
                State(checkpoint, "OwnerHash") == ownerHash.ToUpperInvariant());
            var entries = EvaluationJsonl.DeserializeFile(State(checkpoint, "Results")!);
            Require(entries.Count == 2 && entries.All(e => e.Number == number) &&
                entries.Select(e => e.JudgeType).ToHashSet().SetEquals([JudgeType.Human, JudgeType.LLM]));
            foreach (var entry in entries)
                Require(EvaluationJsonl.Serialize(entry) == EvaluationJsonl.Serialize(snapshot.Entries.Single(e => e.Number == number && e.JudgeType == entry.JudgeType)));
            string[] keys = [$"fact-target-{number}", $"fact-judge-{number}"];
            var phases = checkpoint?["Phases"] as JsonObject;
            Require(phases != null && phases.Count == 2 && keys.All(k => phases.ContainsKey(k) && JsonNode.DeepEquals(phases[k], inspected.Log[k])) &&
                keys.All(k => State(phases[k], "State") == "Ready"));
            var evidence = checkpoint?["Evidence"] as JsonObject;
            Require(evidence != null && evidence.Count == 2 && entries.All(e => {
                var key = EvaluationTestRun.CaseEvidenceKey(e.JudgeType, number);
                return evidence.ContainsKey(key) && JsonNode.DeepEquals(evidence[key], inspected.Log[key]);
            }));
            var human = entries.Single(e => e.JudgeType == JudgeType.Human);
            var llm = entries.Single(e => e.JudgeType == JudgeType.LLM);
            var target = EvaluationJsonl.Deserialize(State(phases![keys[0]], "Entry")!);
            var judged = EvaluationJsonl.Deserialize(State(phases[keys[1]], "Entry")!);
            Require(target.JudgeType == JudgeType.Human && judged.JudgeType == JudgeType.LLM && Same(human, llm) &&
                Same(target, human) && Same(judged, llm) && llm.Rating.HasValue && judged.Rating == llm.Rating && phases[keys[0]]?["Report"] != null);
            ValidateFact(run, EvaluationScenarioCsv.ReadFile(run.CsvPath).Single(r => r.Number == number), human, phases[keys[0]]!["Report"]!, true);
        }
    }
    static bool Same(EvaluationEntry a, EvaluationEntry b) => a.Number == b.Number && a.Question == b.Question &&
        a.Category == b.Category && a.ScenarioType == b.ScenarioType &&
        a.Response.GetRawText() == b.Response.GetRawText() &&
        (a.Input?.GetRawText() ?? "null") == (b.Input?.GetRawText() ?? "null");
    static string? State(JsonNode? n, string key) => n?[key]?.GetValue<string>();
    static void ValidateFact(EvaluationTestRun run, EvaluationScenario row, EvaluationEntry human, JsonNode report, bool verification)
    {
        var prepared = new FactPreparedRow(row, FactScenarioJson.Parse(row, verification), null, null);
        FactRunReportJson.ValidateForJudge(FactRunReportJson.Parse(report.ToJsonString()),
            verification ? FactRunMode.JudgeValidate : FactRunMode.JudgeExtract,
            FactRunReportJson.HashBytes(File.ReadAllBytes(run.CsvPath)), [prepared], [human]);
    }
    static async Task PublishGaps(EvaluationTestRun run, string suite)
    {
        foreach (var number in suite == "extraction" ? new[] { 101, 104, 106 } : new[] { 17 })
        {
            item = suite + "/" + number; phase = "inspect-publication";
            var prior = await run.ReadAsync();
            var inspection = await run.InspectScenarioAsync(number);
            string[] keys = suite == "search" ? [$"search-target-{number}", $"search-Human-{number}-capture", $"search-LLM-{number}-capture", $"search-LLM-{number}-judge"] : [$"fact-target-{number}", $"fact-judge-{number}"];
            Require(suite == "extraction" && inspection.PhaseKeys == null ||
                inspection.PhaseKeys != null && inspection.PhaseKeys.ToHashSet(StringComparer.Ordinal).SetEquals(keys));
            var row = EvaluationScenarioCsv.ReadFile(run.CsvPath).Single(r => r.Number == number);
            EvaluationEntry entry;
            JsonNode? report = null;
            var existingHuman = inspection.Snapshot.Entries.SingleOrDefault(e => e.JudgeType == JudgeType.Human);
            if (suite == "extraction")
            {
                var target = inspection.Log[keys[0]];
                report = target?["Report"];
                Require(State(target, "State") == "Ready" && report != null);
                var human = EvaluationJsonl.Deserialize(State(target, "Entry")!);
                Require(human.JudgeType == JudgeType.Human && human.Number == number && human.Rating == null && human.Correction == null);
                ValidateFact(run, row, human, report!, false);
                if (existingHuman != null) Require(Same(human, existingHuman));
                var evidenceKey = EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, number);
                var localEvidence = inspection.Log[evidenceKey];
                var aggregateEvidence = await run.ReadLogSectionAsync<JsonElement?>(evidenceKey);
                if (localEvidence != null) Require(JsonNode.DeepEquals(localEvidence, report));
                if (aggregateEvidence is { ValueKind: not JsonValueKind.Null })
                    Require(JsonNode.DeepEquals(JsonNode.Parse(aggregateEvidence.Value.GetRawText()), report));
                if (number == 104)
                {
                    Require(existingHuman != null && localEvidence != null);
                    var judge = inspection.Log[keys[1]];
                    Require(State(judge, "State") == "Ready");
                    entry = EvaluationJsonl.Deserialize(State(judge, "Entry")!);
                    Require(entry.JudgeType == JudgeType.LLM && entry.Rating.HasValue && entry.Correction == null && Same(existingHuman!, entry));
                }
                else entry = human;
            }
            else
            {
                Require(existingHuman != null && existingHuman.Number == number && existingHuman.Question == row.Question && existingHuman.Category == row.Category && existingHuman.ScenarioType == row.ScenarioType);
                _ = SearchComparisonInput.FromHuman(existingHuman!);
                var target = inspection.Log[keys[0]];
                var judge = inspection.Log[keys[3]];
                Require(State(target, "Status") == "Completed" && target?["Response"]?.ToJsonString() == existingHuman!.Response.GetRawText() && State(judge, "Status") == "Completed");
                var rating = judge?["Rating"]?.GetValue<int>();
                var explanation = State(judge, "Explanation");
                Require(rating.HasValue && Enum.IsDefined((EvaluationRating)rating.Value) && !string.IsNullOrWhiteSpace(explanation) && explanation.Length <= 2000);
                entry = new EvaluationEntry(DateTimeOffset.UtcNow, number, existingHuman.Question, existingHuman.Category, existingHuman.ScenarioType,
                    (EvaluationRating)rating!.Value, null, explanation!, JudgeType.LLM, existingHuman.Response, existingHuman.Input);
            }
            var existing = inspection.Snapshot.Entries.SingleOrDefault(e => e.JudgeType == entry.JudgeType);
            if (existing != null) Require(Same(existing, entry) && (entry.JudgeType != JudgeType.LLM || existing.Rating == entry.Rating));
            phase = "publish";
            var targetRun = inspection.PhaseKeys == null ? run : await run.OpenScenarioAsync(number, inspection.PhaseKeys);
            if (existing == null)
            {
                if (entry.JudgeType == JudgeType.Human) await targetRun.PublishCaseWithEvidenceAsync(entry, report!);
                else await targetRun.PublishCaseAsync(entry);
            }
            phase = "consolidate-publication";
            if (inspection.PhaseKeys != null) await run.ConsolidateScenarioAsync(number);
            var after = await run.ReadAsync();
            foreach (var previous in prior.Entries)
                Require(EvaluationJsonl.Serialize(previous) == EvaluationJsonl.Serialize(after.Entries.Single(e => e.Number == previous.Number && e.JudgeType == previous.JudgeType)));
            var published = after.Entries.Single(e => e.Number == number && e.JudgeType == entry.JudgeType);
            Require(Same(entry, published) && (entry.JudgeType != JudgeType.LLM || entry.Rating == published.Rating));
            var childPath = Path.Combine(run.DirectoryPath, ".scenarios", number.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Ordinary(childPath); Ordinary(childPath + ".owner.json");
            Require(!Directory.Exists(childPath) && !File.Exists(childPath + ".owner.json"));
            Console.WriteLine(item);
        }
    }
    static async Task Main(string[] args)
    {
        Dictionary<string, string>? expected = null;
        string? source = null;
        bool failed = false;
        try
        {
            var resume = args.Length == 2 && args[0] == "--resume";
            Require(resume || args.Length == 1);
            var argument = resume ? args[1] : args[0];
            Require(Path.IsPathFullyQualified(argument));
            Require(!argument.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(p => p is "." or ".."));
            var repo = Repo();
            var parent = Path.GetFullPath(argument);
            var evaluations = Path.Combine(repo, "Evaluations");
            Require(string.Equals(Path.GetDirectoryName(parent), evaluations, PathComparison));
            Require(Regex.IsMatch(Path.GetFileName(parent), "^offline-recovery-[0-9a-f]{32}$", RegexOptions.CultureInvariant));
            source = Path.Combine(repo, SourceRelative.Replace('/', Path.DirectorySeparatorChar));
            var dest = Path.Combine(parent, "all-agents");
            Require(!string.Equals(parent, source, PathComparison) && !string.Equals(dest, source, PathComparison));
            Ordinary(parent); Ordinary(source); Ordinary(dest);
            phase = "manifest";
            Dictionary<string, string>? working = null;
            int[] completed = [];
            if (resume)
            {
                phase = "resume-manifest";
                var resumePath = Path.Combine(parent, "resume-manifest.json");
                Ordinary(resumePath);
                using var resumeManifest = JsonDocument.Parse(await File.ReadAllTextAsync(resumePath));
                var resumeRoot = resumeManifest.RootElement;
                working = ReadFiles(resumeRoot.GetProperty("workingFiles"));
                var completedMap = resumeRoot.GetProperty("completed");
                var suites = completedMap.EnumerateObject().ToArray();
                Require(suites.Length == 1 && suites[0].Name == "verification");
                completed = suites[0].Value.EnumerateArray().Select(v => v.GetInt32()).ToArray();
                Require(completed.Distinct().Count() == completed.Length);
            }
            phase = "manifest";
            var manifestPath = Path.Combine(parent, "recovery-manifest.json");
            Ordinary(manifestPath);
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
            var root = manifest.RootElement;
            Require(root.GetProperty("source").GetString() == SourceRelative);
            Require(root.GetProperty("destination").GetString() == "Evaluations/" + Path.GetFileName(parent) + "/all-agents");
            expected = ReadFiles(root.GetProperty("files"));
            phase = "snapshot";
            CheckInventory(source, expected);
            CheckInventory(dest, resume ? working! : expected);
            foreach (var (suite, csv) in EvaluationTestRun.CorpusFiles)
            {
                Require(File.Exists(Path.Combine(dest, csv)) && Directory.Exists(Path.Combine(dest, suite)));
                foreach (var name in new[] { "human.jsonl", "llm.jsonl", "comparison.jsonl", "run.log.json" })
                    Require(File.Exists(Path.Combine(dest, suite, name)));
            }
            var verification = Enumerable.Range(1, 16).Concat(Enumerable.Range(101, 8))
                .Concat(Enumerable.Range(151, 8)).Concat(Enumerable.Range(201, 13))
                .Concat(Enumerable.Range(301, 3)).Where(n => n != 6 && n != 15).ToArray();
            var plan = new Dictionary<string, int[]> {
                ["verification"] = verification, ["extraction"] = [105, 107, 306], ["search"] = [20, 35, 39, 41]
            };
            Require(completed.All(verification.Contains));
            foreach (var (suite, numbers) in plan)
            {
                phase = "open"; item = suite;
                var run = await EvaluationTestRun.OpenAsync(parent, "all-agents", suite);
                if (suite == "verification" && resume) await ValidateCompleted(run, completed, expected);
                if (suite == "search")
                {
                    phase = "search-scope";
                    var scope = await run.ReadLogSectionAsync<SearchManagedScope>("search-scope");
                    Require(scope != null && scope.ActorId != Guid.Empty && scope.TimelineId != Guid.Empty && scope.ProjectId != Guid.Empty);
                    await SearchManagedRunner.ValidateScopeAsync(run, scope, CancellationToken.None, JudgeType.LLM);
                }
                foreach (var number in numbers.Concat(suite == "verification" ? new[] { 6, 15 } : Array.Empty<int>()).Where(n => suite != "verification" || !completed.Contains(n)))
                {
                    item = suite + "/" + number; phase = "inspect";
                    var prior = await run.ReadAsync();
                    var inspected = await run.InspectScenarioAsync(number);
                    var row = EvaluationScenarioCsv.ReadFile(run.CsvPath).Single(r => r.Number == number);
                    string[] keys = suite == "search" ? [$"search-target-{number}", $"search-Human-{number}-capture", $"search-LLM-{number}-capture", $"search-LLM-{number}-judge"] : [$"fact-target-{number}", $"fact-judge-{number}"];
                    Require(inspected.PhaseKeys != null && inspected.PhaseKeys.ToHashSet(StringComparer.Ordinal).SetEquals(keys));
                    var entries = inspected.Snapshot.Entries;
                    bool noModel = suite == "verification" && (number == 6 || number == 15);
                    if (noModel)
                    {
                        Require(entries.Count == 0 && State(inspected.Log[keys[0]], "State") == "NoModel" && inspected.Log[keys[1]] == null);
                    }
                    else
                    {
                        Require(entries.Count == 2);
                        var human = entries.Single(e => e.JudgeType == JudgeType.Human);
                        var llm = entries.Single(e => e.JudgeType == JudgeType.LLM);
                        Require(human.Number == number && llm.Number == number && Same(human, llm) && llm.Rating.HasValue);
                        Require(human.Question == row.Question && human.Category == row.Category && human.ScenarioType == row.ScenarioType);
                        if (suite == "search") Require((human.Input?.GetRawText() ?? "null") == (row.Input?.GetRawText() ?? "null"));
                        if (suite == "search")
                        {
                            var target = inspected.Log[keys[0]];
                            var judge = inspected.Log[keys[3]];
                            Require(State(target, "Status") == "Completed" && State(judge, "Status") == "Completed");
                            Require(target?["Response"]?.ToJsonString() == human.Response.GetRawText());
                            Require(judge?["Rating"]?.GetValue<int>() == (int)llm.Rating!.Value && !string.IsNullOrWhiteSpace(State(judge, "Explanation")) && State(judge, "Explanation")!.Length <= 2000);
                        }
                        else
                        {
                            var target = inspected.Log[keys[0]];
                            var judge = inspected.Log[keys[1]];
                            Require(State(target, "State") == "Ready" && State(judge, "State") == "Ready" && target?["Report"] != null);
                            ValidateFact(run, row, human, target!["Report"]!, suite == "verification");
                            var h = EvaluationJsonl.Deserialize(State(target, "Entry")!);
                            var l = EvaluationJsonl.Deserialize(State(judge, "Entry")!);
                            Require(h.JudgeType == JudgeType.Human && l.JudgeType == JudgeType.LLM && Same(h, human) && Same(l, llm) && l.Rating == llm.Rating);
                        }
                    }
                    phase = "consolidate";
                    await run.ConsolidateScenarioAsync(number);
                    phase = "verify";
                    var aggregate = await run.ReadAsync();
                    foreach (var previous in prior.Entries)
                    {
                        var preserved = aggregate.Entries.Single(e => e.Number == previous.Number && e.JudgeType == previous.JudgeType);
                        Require(EvaluationJsonl.Serialize(previous) == EvaluationJsonl.Serialize(preserved));
                    }
                    if (noModel) Require(!aggregate.Entries.Any(e => e.Number == number));
                    foreach (var before in entries)
                    {
                        var after = aggregate.Entries.Single(e => e.Number == number && e.JudgeType == before.JudgeType);
                        Require(Same(before, after) && (before.JudgeType != JudgeType.LLM || before.Rating == after.Rating));
                    }
                    var child = Path.Combine(run.DirectoryPath, ".scenarios", number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    Ordinary(child); Ordinary(child + ".owner.json");
                    Require(!Directory.Exists(child) && !File.Exists(child + ".owner.json"));
                    Console.WriteLine(item);
                }
                if (suite is "extraction" or "search") await PublishGaps(run, suite);
            }
            phase = "complete"; item = "-";
        }
        catch (Exception ex)
        {
            failed = true;
            Console.Error.WriteLine(phase == "arguments" ? ex.GetType().Name : $"{phase} {item} {ex.GetType().Name}");
            // Emit only closed storage diagnostics, never exception messages or response payloads.
            if (ex.Data["Operation"] is string operation && operation is "AtomicReplace" or "WriteTemporary"
                && ex.Data["TargetFile"] is string target && target is "run.log.json" or "human.jsonl" or "llm.jsonl" or "comparison.jsonl"
                && ex.Data["NativeCode"] is int code)
                Console.Error.WriteLine($"storage {operation} {target} native={code}");
        }
        finally
        {
            if (source != null && expected != null)
            {
                try { CheckInventory(source, expected); }
                catch (Exception ex) { failed = true; Console.Error.WriteLine($"original - {ex.GetType().Name}"); }
            }
        }
        if (failed) Environment.ExitCode = 1;
        else Console.WriteLine("recovery complete; independent verification required");
    }
}
