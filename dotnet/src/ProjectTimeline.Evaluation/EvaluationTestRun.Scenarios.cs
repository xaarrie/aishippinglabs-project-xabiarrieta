using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProjectTimeline.Evaluation;

public sealed partial class EvaluationTestRun
{
    private int? scenarioNumber;
    private string? scenarioGeneration;
    private string[]? scenarioPhaseKeys;
    private const string ScenarioFormat = "evaluation-scenario-v1";
    private static readonly string[] ScenarioFiles = ["human.jsonl", "llm.jsonl", "comparison.jsonl", "run.log.json", "comparison.jsonl.lock"];
    private static readonly string[] MetadataKeys = ["Format", "TestId", "Suite", "CreatedUtc", "Corpora", "HumanSha256", "LlmSha256"];

    private sealed record ScenarioOwner(string Format, string Generation, int Number, string TestId,
        string Suite, string CorpusHash, string[] PhaseKeys, Dictionary<string, string> BaseSections);

    private EvaluationTestRun(string directory, string suite, string csvPath, int number, string[] phaseKeys, string generation)
        : this(directory, suite)
    {
        CsvPath = csvPath;
        scenarioNumber = number;
        scenarioGeneration = generation;
        scenarioPhaseKeys = phaseKeys;
    }

    private static bool IsScenarioPhaseKey(string? key, int number) => !string.IsNullOrWhiteSpace(key) &&
        Regex.IsMatch(key, "(?:^|[-:])" + number.ToString(CultureInfo.InvariantCulture) + "(?:[-:]|$)", RegexOptions.CultureInvariant) &&
        !MetadataKeys.Contains(key) && key != "Pending" && !key.StartsWith("Case:", StringComparison.Ordinal) &&
        !key.StartsWith("Scenario:", StringComparison.Ordinal);

    private async Task ValidateScenarioHandleAsync(CancellationToken ct)
    {
        if (scenarioNumber == null) return;
        var root = Path.GetDirectoryName(DirectoryPath)!;
        var ownerPath = ScenarioOwnerPath(root);
        EnsureOrdinaryPath(ownerPath);
        if (!File.Exists(ownerPath) || File.Exists(Path.Combine(root, "closed")))
            throw new InvalidDataException("Scenario handle is no longer active.");
        var owner = JsonSerializer.Deserialize<ScenarioOwner>(await File.ReadAllTextAsync(ownerPath, Utf8, ct));
        if (owner?.Generation != scenarioGeneration || owner.Number != scenarioNumber)
            throw new InvalidDataException("Scenario handle belongs to an obsolete generation.");
    }

    private static string ScenarioOwnerPath(string root) => root + ".owner.json";

    private string ScenarioRoot(int number)
    {
        if (number <= 0 || scenarioNumber != null)
            throw new ArgumentException("A positive scenario number on an aggregate run is required.");
        var root = Path.Combine(DirectoryPath, ".scenarios", number.ToString(CultureInfo.InvariantCulture));
        EnsureOrdinaryPath(root);
        return root;
    }

    /// <summary>Opens independently persisted state and results for one frozen scenario.</summary>
    public async Task<EvaluationTestRun> OpenScenarioAsync(int number, IReadOnlyCollection<string> phaseKeys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(phaseKeys);
        var keys = phaseKeys.Order(StringComparer.Ordinal).ToArray();
        if (keys.Length == 0 || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length ||
            keys.Any(key => !IsScenarioPhaseKey(key, number) || MetadataKeys.Contains(key) || key == "Pending" ||
                key.StartsWith("Case:", StringComparison.Ordinal) || key.StartsWith("Scenario:", StringComparison.Ordinal)))
            throw new ArgumentException("Distinct non-reserved scenario phase keys are required.", nameof(phaseKeys));
        var root = ScenarioRoot(number);
        await using var held = await LockAsync(cancellationToken);
        var aggregate = await ValidateMetadataAsync(cancellationToken);
        if (!EvaluationScenarioCsv.ReadFile(CsvPath).Any(item => item.Number == number))
            throw new ArgumentException("Scenario number is absent from the frozen corpus.", nameof(number));
        var suite = aggregate["Suite"]!.GetValue<string>();
        if (Directory.Exists(root) || File.Exists(ScenarioOwnerPath(root)))
        {
            var owner = await ReadScenarioOwnerAsync(root, aggregate, number, cancellationToken);
            if (!owner.PhaseKeys.SequenceEqual(keys))
                throw new InvalidDataException("Scenario phase ownership changed.");
            if (await TryCleanupScenarioAsync(root, owner, aggregate, cancellationToken))
                return await CreateScenarioAsync(root, number, keys, aggregate, cancellationToken);
            var existing = new EvaluationTestRun(Path.Combine(root, suite), suite, CsvPath, number, keys, owner.Generation);
            await existing.ReadAsync(cancellationToken);
            return existing;
        }
        return await CreateScenarioAsync(root, number, keys, aggregate, cancellationToken);
    }

    private async Task<EvaluationTestRun> CreateScenarioAsync(string root, int number, string[] keys,
        JsonObject aggregate, CancellationToken ct)
    {
        var suite = aggregate["Suite"]!.GetValue<string>();
        var owner = new ScenarioOwner(ScenarioFormat, Guid.NewGuid().ToString("N"), number,
            aggregate["TestId"]!.GetValue<string>(), suite,
            Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(CsvPath, ct))), keys,
            keys.ToDictionary(key => key, key => SectionHash(aggregate[key]), StringComparer.Ordinal));
        Directory.CreateDirectory(Path.GetDirectoryName(root)!);
        var temporary = root + "." + owner.Generation + ".tmp";
        EnsureOrdinaryPath(temporary);
        Directory.CreateDirectory(Path.Combine(temporary, suite));
        try
        {
            var log = new JsonObject();
            foreach (var key in MetadataKeys.Concat(keys).Concat(new[] { CaseEvidenceKey(JudgeType.Human, number), CaseEvidenceKey(JudgeType.LLM, number) }))
                if (aggregate.TryGetPropertyValue(key, out var value)) log[key] = value?.DeepClone();
            foreach (var (path, role, hash) in new[] { (HumanPath, JudgeType.Human, "HumanSha256"), (LlmPath, JudgeType.LLM, "LlmSha256") })
            {
                var content = EvaluationJsonl.SerializeFile((await ReadRoleAsync(path, role, ct)).Entries.Where(entry => entry.Number == number));
                await File.WriteAllTextAsync(Path.Combine(temporary, suite, Path.GetFileName(path)), content, Utf8, ct);
                log[hash] = Snapshot(content).Version;
            }
            await File.WriteAllTextAsync(Path.Combine(temporary, suite, "comparison.jsonl"), "", Utf8, ct);
            await AtomicWriteAsync(Path.Combine(temporary, suite, "run.log.json"), log.ToJsonString(), ct);
            EnsureOrdinaryPath(ScenarioOwnerPath(root));
            if (File.Exists(ScenarioOwnerPath(root))) throw new InvalidDataException("Unresolved scenario ownership.");
            await AtomicWriteAsync(ScenarioOwnerPath(root), JsonSerializer.Serialize(owner), ct);
            await PublishDirectoryAsync(temporary, root, ct);
        }
        finally
        {
            // Only this invocation's never-published staging directory can be removed recursively.
            if (Directory.Exists(temporary)) Directory.Delete(temporary, true);
        }
        var verified = await ReadScenarioOwnerAsync(root, aggregate, number, ct);
        if (!verified.PhaseKeys.SequenceEqual(keys)) throw new InvalidDataException("Scenario ownership changed.");
        var run = new EvaluationTestRun(Path.Combine(root, suite), suite, CsvPath, number, keys, verified.Generation);
        await run.ReadAsync(ct);
        return run;
    }

    private async Task<ScenarioOwner> ReadScenarioOwnerAsync(string root, JsonObject aggregate, int number, CancellationToken ct)
    {
        var path = ScenarioOwnerPath(root);
        EnsureOrdinaryPath(path);
        var owner = JsonSerializer.Deserialize<ScenarioOwner>(await File.ReadAllTextAsync(path, Utf8, ct))
            ?? throw new InvalidDataException("Missing scenario ownership.");
        if (owner.Format != ScenarioFormat || owner.Number != number || !Guid.TryParseExact(owner.Generation, "N", out _) ||
            owner.TestId != aggregate["TestId"]!.GetValue<string>() || owner.Suite != aggregate["Suite"]!.GetValue<string>() ||
            owner.CorpusHash != Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(CsvPath, ct))) ||
            owner.PhaseKeys == null || owner.PhaseKeys.Length == 0 ||
            owner.PhaseKeys.Any(key => !IsScenarioPhaseKey(key, number)) ||
            owner.PhaseKeys.Distinct(StringComparer.Ordinal).Count() != owner.PhaseKeys.Length ||
            owner.BaseSections == null || owner.BaseSections.Count != owner.PhaseKeys.Length ||
            owner.PhaseKeys.Any(key => !owner.BaseSections.TryGetValue(key, out var hash) ||
                hash == null || !Regex.IsMatch(hash, "\\A[0-9A-F]{64}\\z", RegexOptions.CultureInvariant)))
            throw new InvalidDataException("Scenario ownership does not match the aggregate.");
        EnsureOrdinaryPath(Path.Combine(root, owner.Suite));
        return owner;
    }

    /// <summary>Consolidates scenario results and state before cleaning its owned workspace.</summary>
    public async Task ConsolidateScenarioAsync(int number, CancellationToken cancellationToken = default)
    {
        var root = ScenarioRoot(number);
        await using var held = await LockAsync(cancellationToken);
        var aggregate = await ValidateMetadataAsync(cancellationToken);
        if (!Directory.Exists(root) && !File.Exists(ScenarioOwnerPath(root))) return;
        var owner = await ReadScenarioOwnerAsync(root, aggregate, number, cancellationToken);
        if (await TryCleanupScenarioAsync(root, owner, aggregate, cancellationToken)) return;
        var scenario = new EvaluationTestRun(Path.Combine(root, owner.Suite), owner.Suite, CsvPath, number, owner.PhaseKeys, owner.Generation);
        await using var scenarioHeld = await scenario.LockAsync(cancellationToken);
        var state = await scenario.ValidateMetadataAsync(cancellationToken);
        var entries = (await scenario.ReadRoleAsyncForScenario(cancellationToken)).ToArray();
        var current = (await ReadRoleAsync(HumanPath, JudgeType.Human, cancellationToken)).Entries
            .Concat((await ReadRoleAsync(LlmPath, JudgeType.LLM, cancellationToken)).Entries).ToArray();
        foreach (var entry in entries)
        {
            var prior = current.SingleOrDefault(item => item.Number == number && item.JudgeType == entry.JudgeType);
            if (prior != null && !SameResult(prior, entry)) throw new EvaluationConcurrencyException("Conflicting scenario result.");
            var evidenceKey = CaseEvidenceKey(entry.JudgeType, number);
            if (aggregate[evidenceKey] != null && !JsonNode.DeepEquals(aggregate[evidenceKey], state[evidenceKey]))
                throw new EvaluationConcurrencyException("Conflicting scenario evidence.");
        }
        foreach (var key in owner.PhaseKeys)
            if (SectionHash(aggregate[key]) != owner.BaseSections[key] && !JsonNode.DeepEquals(aggregate[key], state[key]))
                throw new EvaluationConcurrencyException("Scenario phase changed during execution.");
        foreach (var entry in entries)
        {
            if (current.Any(item => item.Number == number && item.JudgeType == entry.JudgeType)) continue;
            var target = entry.JudgeType == JudgeType.Human ? HumanPath : LlmPath;
            var prior = await ReadRoleAsync(target, entry.JudgeType, cancellationToken);
            var key = CaseEvidenceKey(entry.JudgeType, number);
            await WriteEntriesAsync(target, prior.Entries.Append(entry), prior.Version, cancellationToken,
                state[key] == null ? null : key, state[key]?.DeepClone(), number);
        }
        aggregate = await ValidateMetadataAsync(cancellationToken);
        foreach (var key in owner.PhaseKeys)
            if (state.TryGetPropertyValue(key, out var value)) aggregate[key] = value?.DeepClone();
        var hashes = new JsonObject();
        foreach (var name in ScenarioFiles.Where(name => !name.EndsWith(".lock", StringComparison.Ordinal)))
            hashes[name] = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(scenario.DirectoryPath, name), cancellationToken)));
        aggregate["Scenario:" + number] = new JsonObject
        {
            ["Generation"] = owner.Generation,
            ["Results"] = EvaluationJsonl.SerializeFile(entries),
            ["Evidence"] = new JsonObject(entries.Select(entry => CaseEvidenceKey(entry.JudgeType, number))
                .Select(key => new KeyValuePair<string, JsonNode?>(key, state[key]?.DeepClone()))),
            ["Files"] = hashes,
            ["Journal"] = state["Format"]?.GetValue<string>() == JournalFormat
                ? await scenario.JournalInventoryAsync(cancellationToken) : null,
            ["OwnerHash"] = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(ScenarioOwnerPath(root), cancellationToken))),
            ["Phases"] = new JsonObject(owner.PhaseKeys.Select(key => new KeyValuePair<string, JsonNode?>(key, state[key]?.DeepClone())))
        };
        await SaveLogAsync(aggregate, number, cancellationToken);
        await ValidateMetadataAsync(cancellationToken);
        await RegenerateAsync(cancellationToken);
        if (aggregate["Scenario:" + number]?["Journal"] is JsonObject committedJournal)
        {
            var manifest = JsonNode.Parse(await File.ReadAllTextAsync(scenario.LogPath, Utf8, cancellationToken)) as JsonObject
                ?? throw new InvalidDataException("Invalid scenario manifest.");
            await scenario.ReplayJournalAsync(manifest, cancellationToken);
            if (!JsonNode.DeepEquals(committedJournal, await scenario.JournalInventoryAsync(cancellationToken)))
                throw new InvalidDataException("Scenario journal changed before closure.");
        }
        await AtomicWriteAsync(Path.Combine(root, "closed"), owner.Generation, cancellationToken);
        // The durable closed marker rejects old handles after the sidecar is released.
        await scenarioHeld.DisposeAsync();
        await TryCleanupScenarioAsync(root, owner, aggregate, cancellationToken);
    }

    private async Task<IReadOnlyList<EvaluationEntry>> ReadRoleAsyncForScenario(CancellationToken ct)
    {
        var entries = (await ReadRoleAsync(HumanPath, JudgeType.Human, ct)).Entries
            .Concat((await ReadRoleAsync(LlmPath, JudgeType.LLM, ct)).Entries).ToArray();
        if (entries.Any(entry => entry.Number != scenarioNumber)) throw new InvalidDataException("Foreign scenario result.");
        return entries;
    }

    private static string SectionHash(JsonNode? value) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(value?.ToJsonString() ?? "null")));

    private async Task<bool> TryCleanupScenarioAsync(string root, ScenarioOwner owner, JsonObject aggregate, CancellationToken ct)
    {
        if (aggregate["Scenario:" + owner.Number] is not JsonObject checkpoint || checkpoint["Generation"]?.GetValue<string>() != owner.Generation)
            return false;
        var expected = EvaluationJsonl.DeserializeFile(checkpoint["Results"]?.GetValue<string>()
            ?? throw new InvalidDataException("Missing consolidated results."));
        var actual = (await ReadRoleAsync(HumanPath, JudgeType.Human, ct)).Entries
            .Concat((await ReadRoleAsync(LlmPath, JudgeType.LLM, ct)).Entries).ToArray();
        if (expected.Any(entry => entry.Number != owner.Number || !actual.Any(item =>
                item.Number == entry.Number && item.JudgeType == entry.JudgeType && SameResult(item, entry))) ||
            checkpoint["Evidence"] is not JsonObject evidence || evidence.Any(item => !JsonNode.DeepEquals(item.Value, aggregate[item.Key])))
            throw new InvalidDataException("Consolidated scenario results or evidence changed.");
        var ownerPath = ScenarioOwnerPath(root);
        if (checkpoint["OwnerHash"]?.GetValue<string>() != Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(ownerPath, ct))))
            throw new InvalidDataException("Scenario ownership changed after consolidation.");
        if (checkpoint["Phases"] is not JsonObject phases || owner.PhaseKeys.Any(key => !JsonNode.DeepEquals(phases[key], aggregate[key])))
            throw new InvalidDataException("Consolidated scenario phase changed.");
        if (aggregate["Format"]?.GetValue<string>() == JournalFormat && checkpoint["Journal"] is not JsonObject)
            throw new InvalidDataException("Missing scenario journal inventory.");
        var directory = Path.Combine(root, owner.Suite);
        var closedPath = Path.Combine(root, "closed");
        EnsureOrdinaryPath(directory);
        EnsureOrdinaryPath(closedPath);
        var wasClosed = File.Exists(closedPath);
        if (wasClosed && await File.ReadAllTextAsync(closedPath, Utf8, ct) != owner.Generation)
            throw new InvalidDataException("Invalid scenario closure.");
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any(path => path != directory && path != closedPath))
            throw new InvalidDataException("Unknown files prevent scenario cleanup.");
        if (Directory.Exists(directory))
        {
            var child = new EvaluationTestRun(directory, owner.Suite, CsvPath, owner.Number, owner.PhaseKeys, owner.Generation);
            var journalPath = Path.Combine(directory, ".run-state");
            // Validate before acquiring a potentially missing sidecar, which would otherwise create a file on rejection.
            await child.ValidateCleanupFilesAsync(checkpoint, wasClosed, ct);
            await using var cleanupHeld = await EvaluationFileStore.AcquirePathLockAsync(Path.Combine(directory, "comparison.jsonl"), ct);
            await child.ValidateCleanupFilesAsync(checkpoint, wasClosed, ct);
            if (!wasClosed) await AtomicWriteAsync(closedPath, owner.Generation, ct);
            foreach (var name in ScenarioFiles.Where(name => !name.EndsWith(".lock", StringComparison.Ordinal)))
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(directory, name);
                EnsureOrdinaryPath(path);
                File.Delete(path);
            }
            if (checkpoint["Journal"] is JsonObject && Directory.Exists(journalPath))
            {
                foreach (var ownerDirectory in Directory.EnumerateDirectories(journalPath))
                {
                    foreach (var record in Directory.EnumerateFiles(ownerDirectory)) File.Delete(record);
                    Directory.Delete(ownerDirectory, false);
                }
                Directory.Delete(journalPath, false);
            }
            await cleanupHeld.DisposeAsync();
            File.Delete(Path.Combine(directory, "comparison.jsonl.lock"));
            Directory.Delete(directory, false);
        }
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any(path => path != closedPath))
            throw new InvalidDataException("Unknown files prevent scenario cleanup.");
        ct.ThrowIfCancellationRequested();
        if (File.Exists(closedPath)) File.Delete(closedPath);
        if (Directory.Exists(root)) Directory.Delete(root, false);
        File.Delete(ownerPath);
        return true;
    }

    private async Task ValidateCleanupFilesAsync(JsonObject checkpoint, bool wasClosed, CancellationToken ct)
    {
        if (checkpoint["Files"] is not JsonObject files || files.Count != ScenarioFiles.Length - 1 ||
            ScenarioFiles.Where(name => !name.EndsWith(".lock", StringComparison.Ordinal)).Any(name =>
                files[name]?.GetValue<string>() is not string hash || !Regex.IsMatch(hash, "\\A[0-9A-F]{64}\\z")))
            throw new InvalidDataException("Invalid scenario file inventory.");
        var journal = checkpoint["Journal"] as JsonObject;
        var allowed = ScenarioFiles.ToHashSet(StringComparer.Ordinal);
        if (journal != null) allowed.Add(".run-state");
        foreach (var path in Directory.EnumerateFileSystemEntries(DirectoryPath))
        {
            EnsureOrdinaryPath(path);
            var name = Path.GetFileName(path);
            if (!allowed.Contains(name) || (name == ".run-state" ? !Directory.Exists(path) : !File.Exists(path)))
                throw new InvalidDataException("Unknown files prevent scenario cleanup.");
        }
        foreach (var item in files)
        {
            var path = Path.Combine(DirectoryPath, item.Key);
            EnsureOrdinaryPath(path);
            if (!File.Exists(path))
            {
                if (!wasClosed) throw new InvalidDataException("Scenario changed after consolidation.");
            }
            else if (item.Value!.GetValue<string>() != Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path, ct))))
                throw new InvalidDataException("Scenario changed after consolidation.");
        }
        if (journal == null) return;
        var expectedOwner = scenarioNumber!.Value.ToString(CultureInfo.InvariantCulture);
        foreach (var item in journal)
        {
            var parts = item.Key.Split('/');
            if (parts.Length != 2 || parts[0] != expectedOwner || !Regex.IsMatch(parts[1], "\\A[0-9]{20}\\.json\\z") ||
                item.Value?.GetValue<string>() is not string hash || !Regex.IsMatch(hash, "\\A[0-9A-F]{64}\\z"))
                throw new InvalidDataException("Invalid scenario journal inventory.");
        }
        EnsureOrdinaryPath(JournalPath);
        if (File.Exists(JournalPath)) throw new InvalidDataException("Invalid scenario journal directory.");
        if (Directory.Exists(JournalPath))
        {
            foreach (var ownerPath in Directory.EnumerateFileSystemEntries(JournalPath))
            {
                EnsureOrdinaryPath(ownerPath);
                if (!Directory.Exists(ownerPath) || Path.GetFileName(ownerPath) != expectedOwner)
                    throw new InvalidDataException("Unknown scenario journal owner.");
                foreach (var path in Directory.EnumerateFileSystemEntries(ownerPath))
                {
                    EnsureOrdinaryPath(path);
                    var key = expectedOwner + "/" + Path.GetFileName(path);
                    if (!File.Exists(path) || !journal.TryGetPropertyValue(key, out var saved) ||
                        saved?.GetValue<string>() != Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path, ct))))
                        throw new InvalidDataException("Scenario journal changed after consolidation.");
                }
            }
        }
        if (!wasClosed)
        {
            var manifest = JsonNode.Parse(await File.ReadAllTextAsync(LogPath, Utf8, ct)) as JsonObject
                ?? throw new InvalidDataException("Invalid scenario manifest.");
            await ReplayJournalAsync(manifest, ct);
            if (!JsonNode.DeepEquals(journal, await JournalInventoryAsync(ct)))
                throw new InvalidDataException("Scenario journal changed after consolidation.");
        }
    }
}
