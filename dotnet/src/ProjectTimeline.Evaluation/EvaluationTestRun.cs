using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProjectTimeline.Evaluation;

/// <summary>A frozen corpus and independently published role sources. Comparison is a recoverable projection.</summary>
public sealed partial class EvaluationTestRun
{
    /// <summary>The format marker expected in the run log.</summary>
    private const string Format = "evaluation-test-v1";

    /// <summary>UTF-8 without a BOM, rejecting invalid bytes instead of replacing them.</summary>
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Gets the corpus CSV filename for each supported suite.</summary>
    public static IReadOnlyDictionary<string, string> CorpusFiles { get; } = new ReadOnlyDictionary<string, string>(
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["search"] = "search_facts_evaluation_scenarios.csv",
            ["extraction"] = "extraction_evaluation_scenarios.csv",
            ["verification"] = "fact_validation_evaluation_scenarios.csv",
            ["reconciliation"] = "reconciliation_judgment_scenarios.csv",
            ["isolated-reconciliation"] = "isolated_reconciliation_scenarios.csv",
            ["regeneration"] = "regeneration_scenarios.csv",
            ["guided-pair"] = "guided_pair_judgment_scenarios.csv"
        });

    private static readonly string[] RequiredSuites = ["search", "extraction", "verification"];

    /// <summary>Gets the directory for this suite within the test snapshot.</summary>
    public string DirectoryPath { get; }

    /// <summary>Gets the path to the frozen CSV for this suite.</summary>
    public string CsvPath { get; }

    /// <summary>Gets the path to the authoritative human entries.</summary>
    public string HumanPath => Path.Combine(DirectoryPath, "human.jsonl");

    /// <summary>Gets the path to the authoritative LLM entries.</summary>
    public string LlmPath => Path.Combine(DirectoryPath, "llm.jsonl");

    /// <summary>Gets the path to the derived comparison of both judges' entries.</summary>
    public string ComparisonPath => Path.Combine(DirectoryPath, "comparison.jsonl");

    /// <summary>Gets the path to the run metadata, evidence, and any pending publication.</summary>
    public string LogPath => Path.Combine(DirectoryPath, "run.log.json");

    /// <summary>Derives a suite's paths from its directory and corpus mapping.</summary>
    private EvaluationTestRun(string directory, string suite)
    {
        DirectoryPath = directory;
        CsvPath = Path.Combine(Path.GetDirectoryName(directory)!, CorpusFiles[suite]);
    }

    /// <summary>Opens or creates a frozen test snapshot and brings the selected suite's comparison up to date.</summary>
    public static async Task<EvaluationTestRun> OpenAsync(
        string root,
        string testId,
        string suite,
        CancellationToken cancellationToken = default)
    {
        ValidateId(testId);
        if (!CorpusFiles.ContainsKey(suite))
            throw new ArgumentException("Unknown evaluation suite.", nameof(suite));

        root = Path.GetFullPath(root);
        EnsureOrdinaryPath(root);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Evaluations directory does not exist.");

        cancellationToken.ThrowIfCancellationRequested();
        var test = Path.Combine(root, testId);
        EnsureOrdinaryPath(test);
        if (!Directory.Exists(test))
        {
            // Optional suites are included only when their source exists at initialization.
            var included = CorpusFiles.Where(item => RequiredSuites.Contains(item.Key) || File.Exists(Path.Combine(root, item.Value))).ToArray();
            if (!included.Any(item => item.Key == suite))
                throw new InvalidDataException("Selected suite is absent from the CSV snapshot.");
            // Publish the whole snapshot by directory rename; never expose a partially copied corpus.
            var temporary = Path.Combine(root, "." + testId + "." + Guid.NewGuid().ToString("N") + ".tmp");
            Directory.CreateDirectory(temporary);
            try
            {
                foreach (var name in included.Select(item => item.Value))
                {
                    var source = Path.Combine(root, name);
                    EnsureOrdinaryPath(source);
                    var bytes = await File.ReadAllBytesAsync(source, cancellationToken);
                    await File.WriteAllBytesAsync(Path.Combine(temporary, name), bytes, cancellationToken);
                }

                // Record hashes from the copied bytes that the test will actually use.
                var hashes = new Dictionary<string, string>();
                foreach (var name in included.Select(item => item.Value))
                    hashes[name] = Convert.ToHexString(SHA256.HashData(
                        await File.ReadAllBytesAsync(Path.Combine(temporary, name), cancellationToken)));

                foreach (var item in included)
                {
                    var initial = new EvaluationTestRun(Path.Combine(temporary, item.Key), item.Key);
                    Directory.CreateDirectory(initial.DirectoryPath);
                    foreach (var file in new[] { initial.HumanPath, initial.LlmPath, initial.ComparisonPath })
                        await File.WriteAllTextAsync(file, "", Utf8, cancellationToken);

                    var metadata = JsonSerializer.Serialize(new
                    {
                        Format = JournalFormat,
                        TestId = testId,
                        Suite = item.Key,
                        CreatedUtc = DateTimeOffset.UtcNow,
                        Corpora = hashes,
                        HumanSha256 = Snapshot("").Version,
                        LlmSha256 = Snapshot("").Version
                    });
                    await File.WriteAllTextAsync(initial.LogPath, metadata, Utf8, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                await PublishDirectoryAsync(temporary, test, cancellationToken);
            }
            finally
            {
                if (Directory.Exists(temporary))
                    Directory.Delete(temporary, recursive: true);
            }
        }

        EnsureOrdinaryPath(test);
        foreach (var name in RequiredSuites.Select(key => CorpusFiles[key]).Append(CorpusFiles[suite]).Distinct())
        {
            var frozen = Path.Combine(test, name);
            EnsureOrdinaryPath(frozen);
            if (!File.Exists(frozen))
                throw new InvalidDataException("Existing test has an incomplete CSV snapshot; it was not replaced.");
        }

        var directory = Path.Combine(test, suite);
        EnsureOrdinaryPath(directory);
        if (!Directory.Exists(directory))
            throw new InvalidDataException("Existing test has an incomplete suite; it was not replaced.");

        var run = new EvaluationTestRun(directory, suite);
        await using var held = await run.LockAsync(cancellationToken);
        // Verify the frozen corpus and recover pending source writes before rebuilding the comparison.
        await run.ValidateMetadataAsync(cancellationToken);
        await run.RegenerateAsync(cancellationToken);
        return run;
    }

    /// <summary>Rejects identifiers outside the test directory naming rules, including reserved device names.</summary>
    public static void ValidateId(string testId)
    {
        if (string.IsNullOrWhiteSpace(testId) ||
            !Regex.IsMatch(testId, "\\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\\z") ||
            Regex.IsMatch(testId, "\\A(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\\z", RegexOptions.IgnoreCase))
            throw new ArgumentException("Test identifier must be 1-64 letters, digits, hyphens or underscores and not a reserved device name.", nameof(testId));
    }

    /// <summary>Rejects a managed run file as a destination for legacy batch writes.</summary>
    public static void RejectLegacyDestination(string path)
    {
        if (ForFile(Path.GetFullPath(path)) != null)
            throw new ArgumentException("Managed test files require the test-ID workflow; legacy batch writes are not allowed.", nameof(path));
    }

    /// <summary>Recognizes managed data files by their name, suite directory, and nearby run markers.</summary>
    internal static EvaluationTestRun? ForFile(string path)
    {
        var name = OperatingSystem.IsWindows() ? Path.GetFileName(path).ToLowerInvariant() : Path.GetFileName(path);
        if (name is not ("human.jsonl" or "llm.jsonl" or "comparison.jsonl"))
            return null;

        var directory = Path.GetDirectoryName(path)!;
        var suite = Path.GetFileName(directory);
        if (OperatingSystem.IsWindows())
            suite = suite.ToLowerInvariant();
        if (!CorpusFiles.ContainsKey(suite))
            return null;

        var test = Path.GetDirectoryName(directory)!;
        // Missing/corrupt metadata must never enable a less restrictive legacy writer.
        if (!File.Exists(Path.Combine(directory, "run.log.json")) &&
            !CorpusFiles.Values.Any(csv => File.Exists(Path.Combine(test, csv))))
            return null;

        EnsureOrdinaryPath(directory);
        return new EvaluationTestRun(directory, suite);
    }

    /// <summary>Reads the current combined comparison after recovering any interrupted publication.</summary>
    public Task<EvaluationSnapshot> ReadAsync(CancellationToken cancellationToken = default) =>
        ReadFileAsync(ComparisonPath, cancellationToken);

    /// <summary>Recovers and refreshes the suite under its lock, then returns the selected data file.</summary>
    internal async Task<EvaluationSnapshot> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        path = CanonicalFile(path);
        await using var held = await LockAsync(cancellationToken);
        await ValidateMetadataAsync(cancellationToken);
        var combined = await RegenerateAsync(cancellationToken);
        return path == ComparisonPath ? combined : await ReadSnapshotAsync(path, cancellationToken);
    }

    /// <summary>Publishes a completed case; a matching replay returns the refreshed comparison without appending the case again.</summary>
    public Task<EvaluationSnapshot> PublishCaseAsync(EvaluationEntry entry, CancellationToken cancellationToken = default) =>
        PublishAsync(entry, null, cancellationToken);

    /// <summary>Publishes a new completed case with its evidence in the same recoverable update.</summary>
    public Task<EvaluationSnapshot> PublishCaseWithEvidenceAsync<T>(
        EvaluationEntry entry,
        T evidence,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        return PublishAsync(entry, JsonSerializer.SerializeToNode(evidence), cancellationToken);
    }

    /// <summary>Builds the reserved log key for a validated role and case number.</summary>
    public static string CaseEvidenceKey(JudgeType role, int number)
    {
        if (!Enum.IsDefined(role) || number <= 0)
            throw new ArgumentException("A valid case identity is required.");

        return $"Case:{role}:{number}";
    }

    /// <summary>Publishes a completed case to its role source and returns the refreshed comparison.</summary>
    private async Task<EvaluationSnapshot> PublishAsync(
        EvaluationEntry entry,
        JsonNode? evidence,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (scenarioNumber is { } number && entry.Number != number)
            throw new InvalidDataException("A scenario cannot publish another scenario's result.");
        if (entry.Correction != null || (entry.JudgeType == JudgeType.Human && entry.Rating != null))
            throw new ArgumentException("Publish responses without human annotations; use annotation edits for ratings/corrections.", nameof(entry));

        await using var held = await LockAsync(cancellationToken);
        await ValidateMetadataAsync(cancellationToken);
        var path = entry.JudgeType == JudgeType.Human ? HumanPath : LlmPath;
        var source = await ReadRoleAsync(path, entry.JudgeType, cancellationToken);
        var prior = source.Entries.SingleOrDefault(e => e.Number == entry.Number);
        if (prior != null)
        {
            if (!SameResult(prior, entry))
                throw new EvaluationConcurrencyException("Case already completed with a different result. Use a new test identifier.");

            return await RegenerateAsync(cancellationToken);
        }

        await WriteEntriesAsync(
            path,
            source.Entries.Append(entry),
            source.Version,
            cancellationToken,
            evidence == null ? null : CaseEvidenceKey(entry.JudgeType, entry.Number),
            evidence, entry.Number);

        // If interruption occurs here, the committed source remains authoritative and the next read repairs the projection.
        return await RegenerateAsync(cancellationToken);
    }

    /// <summary>Checks the selected file's version and applies the annotation to the authoritative role source.</summary>
    internal async Task<EvaluationSnapshot> EditAnnotationAsync(
        string selectedPath,
        EvaluationAnnotationEdit edit,
        string expectedVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(edit.Explanation);
        selectedPath = CanonicalFile(selectedPath);
        await using var held = await LockAsync(cancellationToken);
        await ValidateMetadataAsync(cancellationToken);

        // Repair the projection before checking a client's version of the selected file.
        await RegenerateAsync(cancellationToken);
        var selected = await ReadSnapshotAsync(selectedPath, cancellationToken);
        CheckVersion(expectedVersion, selected.Version);
        var role = edit switch
        {
            HumanRatingEdit human => ValidateRating(human.Rating, JudgeType.Human),
            LlmCorrectionEdit llm => ValidateRating(llm.Correction, JudgeType.LLM),
            _ => throw new ArgumentException("Unknown annotation edit.", nameof(edit))
        };
        if (selectedPath != ComparisonPath && selectedPath != (role == JudgeType.Human ? HumanPath : LlmPath))
            throw new ArgumentException("Annotation role does not match the selected file.", nameof(edit));

        var path = role == JudgeType.Human ? HumanPath : LlmPath;
        var source = await ReadRoleAsync(path, role, cancellationToken);
        var entries = source.Entries.ToArray();
        var index = Array.FindIndex(entries, e => e.Number == edit.Number);
        if (index < 0)
            throw new KeyNotFoundException($"No entry ({edit.Number}, {role}).");

        // A correction is a separate annotation, not a replacement for the original LLM rating.
        var original = entries[index];
        entries[index] = edit is HumanRatingEdit rating
            ? original.WithAnnotations(rating.Rating, null, rating.Explanation)
            : original.WithAnnotations(original.Rating, ((LlmCorrectionEdit)edit).Correction, edit.Explanation);
        await WriteEntriesAsync(path, entries, source.Version, cancellationToken, ownerNumber: edit.Number);
        var combined = await RegenerateAsync(cancellationToken);
        return selectedPath == ComparisonPath ? combined : await ReadSnapshotAsync(selectedPath, cancellationToken);
    }

    /// <summary>Writes a caller-owned log section without allowing changes to reserved metadata or case evidence keys.</summary>
    public async Task WriteLogSectionAsync<T>(string name, T value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name) ||
            (scenarioPhaseKeys != null && !scenarioPhaseKeys.Contains(name, StringComparer.Ordinal)) ||
            name.StartsWith("Scenario:", StringComparison.Ordinal) ||
            name.StartsWith("Case:", StringComparison.Ordinal) ||
            name is "Format" or "TestId" or "Suite" or "CreatedUtc" or "Corpora" or "HumanSha256" or "LlmSha256" or "Pending")
            throw new ArgumentException("A non-metadata log section name is required.", nameof(name));

        await using var held = await LockAsync(cancellationToken);
        var log = await ValidateMetadataAsync(cancellationToken);
        log[name] = JsonSerializer.SerializeToNode(value);
        await SaveLogAsync(log, scenarioNumber, cancellationToken);
    }

    /// <summary>Returns a detached logical log snapshot without recovering pending role writes.</summary>
    public async Task<JsonObject> ReadLogSnapshotAsync(CancellationToken cancellationToken = default)
    {
        await using var held = await LockAsync(cancellationToken);
        return await ValidateMetadataAsync(cancellationToken, recover: false);
    }

    /// <summary>Reads and deserializes a log section, returning the type's default value if absent or null.</summary>
    public async Task<T?> ReadLogSectionAsync<T>(string name, CancellationToken cancellationToken = default)
    {
        await using var held = await LockAsync(cancellationToken);
        var log = await ValidateMetadataAsync(cancellationToken);
        return log[name] is { } node ? node.Deserialize<T>() : default;
    }

    /// <summary>Validates the log format, suite, and frozen corpus hashes before recovering role sources.</summary>
    private async Task<JsonObject> ValidateMetadataAsync(CancellationToken ct, bool recover = true)
    {
        EnsureOrdinaryPath(CsvPath);
        EnsureOrdinaryPath(LogPath);
        var log = JsonNode.Parse(await File.ReadAllTextAsync(LogPath, Utf8, ct)) as JsonObject
            ?? throw new InvalidDataException("Invalid test-run log.");
        var suite = Path.GetFileName(DirectoryPath);
        if (OperatingSystem.IsWindows())
            suite = suite.ToLowerInvariant();
        var format = log["Format"]?.GetValue<string>();
        if (format is not (Format or JournalFormat) || log["Suite"]?.GetValue<string>() != suite)
            throw new InvalidDataException("Test-run metadata changed; no results were replaced.");
        if (format == JournalFormat)
            log = (await ReplayJournalAsync(log, ct)).Log;

        var corpora = log["Corpora"] as JsonObject ?? throw new InvalidDataException("Test-run metadata changed; no results were replaced.");
        foreach (var required in RequiredSuites.Select(key => CorpusFiles[key]).Append(CorpusFiles[suite]))
            if (!corpora.ContainsKey(required))
                throw new InvalidDataException("Test-run metadata changed; no results were replaced.");
        foreach (var name in CorpusFiles.Values)
        {
            var frozen = Path.Combine(Path.GetDirectoryName(CsvPath)!, name);
            EnsureOrdinaryPath(frozen);
            if (File.Exists(frozen) && !corpora.ContainsKey(name))
                throw new InvalidDataException("Test-run metadata changed; no results were replaced.");
        }
        foreach (var item in corpora)
        {
            if (!CorpusFiles.Values.Contains(item.Key))
                throw new InvalidDataException("Test-run metadata changed; no results were replaced.");
            var frozen = Path.Combine(Path.GetDirectoryName(CsvPath)!, item.Key);
            EnsureOrdinaryPath(frozen);
            if (!File.Exists(frozen) || item.Value?.GetValue<string>() != Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(frozen, ct))))
                throw new InvalidDataException("Frozen CSV changed; no results were replaced.");
        }

        await RecoverSourcesAsync(log, ct, recover);
        if (scenarioNumber != null)
            await ReadRoleAsyncForScenario(ct);
        return log;
    }

    /// <summary>Combines the role sources in case and judge order, rewriting the projection only if its bytes differ.</summary>
    private async Task<EvaluationSnapshot> RegenerateAsync(CancellationToken ct)
    {
        var human = await ReadRoleAsync(HumanPath, JudgeType.Human, ct);
        var llm = await ReadRoleAsync(LlmPath, JudgeType.LLM, ct);
        var entries = human.Entries.Concat(llm.Entries)
            .OrderBy(e => e.Number)
            .ThenBy(e => e.JudgeType)
            .ToArray();
        var content = EvaluationJsonl.SerializeFile(entries);

        byte[]? prior = null;
        EnsureOrdinaryPath(ComparisonPath);
        if (File.Exists(ComparisonPath))
            prior = await File.ReadAllBytesAsync(ComparisonPath, ct);
        if (prior == null || !prior.AsSpan().SequenceEqual(Utf8.GetBytes(content)))
            await AtomicWriteAsync(ComparisonPath, content, ct);

        return Snapshot(content);
    }

    /// <summary>Reads an authoritative role source and rejects missing files or entries belonging to another judge.</summary>
    private static async Task<EvaluationSnapshot> ReadRoleAsync(string path, JudgeType role, CancellationToken ct)
    {
        var snapshot = await ReadSnapshotAsync(path, ct);
        if (snapshot.Version == "missing")
            throw new InvalidDataException("Missing role source; refusing to discard previous results.");
        if (snapshot.Entries.Any(e => e.JudgeType != role))
            throw new InvalidDataException("Role source contains an entry for the other judge.");

        return snapshot;
    }

    /// <summary>Checks the managed paths and acquires the single sidecar lock shared by the suite's files.</summary>
    private async Task<FileStream> LockAsync(CancellationToken ct)
    {
        foreach (var path in new[] { DirectoryPath, HumanPath, LlmPath, ComparisonPath, LogPath, ComparisonPath + ".lock" })
            EnsureOrdinaryPath(path);

        await ValidateScenarioHandleAsync(ct);
        var held = await EvaluationFileStore.AcquirePathLockAsync(ComparisonPath, ct);
        try
        {
            await ValidateScenarioHandleAsync(ct);
            return held;
        }
        catch
        {
            await held.DisposeAsync();
            throw;
        }
    }

    /// <summary>Checks replay equality for the same case and role, excluding timestamps and later annotations.</summary>
    private static bool SameResult(EvaluationEntry a, EvaluationEntry b) =>
        a.Question == b.Question &&
        a.Category == b.Category &&
        a.ScenarioType == b.ScenarioType &&
        a.Response.GetRawText() == b.Response.GetRawText() &&
        (a.Input?.GetRawText() ?? "null") == (b.Input?.GetRawText() ?? "null") &&
        (a.JudgeType == JudgeType.Human || a.Rating == b.Rating);

    /// <summary>Checks the rating or correction before returning the annotation's target role.</summary>
    private static JudgeType ValidateRating(EvaluationRating? rating, JudgeType role)
    {
        EvaluationEntry.ValidateRating(rating, nameof(rating));
        return role;
    }

    /// <summary>Rejects a missing or stale version before a managed edit.</summary>
    private static void CheckVersion(string expected, string actual)
    {
        if (string.IsNullOrWhiteSpace(expected) || expected != actual)
            throw new EvaluationConcurrencyException("Evaluation file changed. Reload before saving.");
    }

    /// <summary>Builds a snapshot from JSONL text, hashing its UTF-8 bytes or marking absent text as missing.</summary>
    private static EvaluationSnapshot Snapshot(string? text) => text == null
        ? new("missing", [])
        : new(Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(text))), EvaluationJsonl.DeserializeFile(text));

    /// <summary>Reads a file's entries and versions them by the exact bytes on disk.</summary>
    private static async Task<EvaluationSnapshot> ReadSnapshotAsync(string path, CancellationToken ct)
    {
        EnsureOrdinaryPath(path);
        try
        {
            var bytes = await File.ReadAllBytesAsync(path, ct);
            return new(Convert.ToHexString(SHA256.HashData(bytes)), EvaluationJsonl.DeserializeFile(Utf8.GetString(bytes)));
        }
        catch (FileNotFoundException)
        {
            return new("missing", []);
        }
    }

    /// <summary>Reads UTF-8 text after checking the path, returning null for a missing file.</summary>
    private static async Task<string?> ReadTextAsync(string path, CancellationToken ct)
    {
        EnsureOrdinaryPath(path);
        try
        {
            return await File.ReadAllTextAsync(path, Utf8, ct);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Maps a recognized data filename to its path in this suite, ignoring any directory supplied by the caller.</summary>
    private string CanonicalFile(string path) => Path.GetFileName(path).ToLowerInvariant() switch
    {
        "human.jsonl" => HumanPath,
        "llm.jsonl" => LlmPath,
        "comparison.jsonl" => ComparisonPath,
        _ => throw new ArgumentException("Not a test-run data file.", nameof(path))
    };

    /// <summary>Records a version-checked role update and optional evidence as pending, then applies it via recovery.</summary>
    private async Task WriteEntriesAsync(
        string path,
        IEnumerable<EvaluationEntry> entries,
        string expected,
        CancellationToken ct,
        string? evidenceKey = null,
        JsonNode? evidence = null,
        int? ownerNumber = null)
    {
        var text = EvaluationJsonl.SerializeFile(entries.OrderBy(e => e.Number));
        var log = await ValidateMetadataAsync(ct);
        CheckVersion(expected, (await ReadSnapshotAsync(path, ct)).Version);
        if (evidenceKey != null && log.ContainsKey(evidenceKey))
            throw new EvaluationConcurrencyException("Case evidence already exists; use a new test identifier.");

        log["Pending"] = new JsonObject
        {
            ["File"] = Path.GetFileName(path),
            ["Content"] = text,
            ["EvidenceKey"] = evidenceKey,
            ["Evidence"] = evidence
        };
        if (log["Format"]?.GetValue<string>() == JournalFormat)
            ((JsonObject)log["Pending"]!)["Owner"] = scenarioNumber ?? ownerNumber
                ?? throw new InvalidDataException("A pending publication requires an owner.");
        await SaveLogAsync(log, ownerNumber, ct);
        await RecoverSourcesAsync(log, ct);
    }

    /// <summary>Verifies the authoritative sources and completes a valid pending update, if present.</summary>
    private async Task RecoverSourcesAsync(JsonObject log, CancellationToken ct, bool apply = true)
    {
        var pending = log["Pending"] as JsonObject;
        var pendingFile = pending?["File"]?.GetValue<string>();
        var pendingText = pending?["Content"]?.GetValue<string>();
        var owner = pending?["Owner"]?.GetValue<int>();
        if (pending != null && log["Format"]?.GetValue<string>() == JournalFormat &&
            (owner is null or <= 0 || scenarioNumber != null && owner != scenarioNumber))
            throw new InvalidDataException("Invalid pending publication owner.");
        if (pending != null && (pendingFile is not ("human.jsonl" or "llm.jsonl") || pendingText == null))
            throw new InvalidDataException("Invalid pending publication.");

        var human = await ReadRoleAsync(HumanPath, JudgeType.Human, ct);
        var llm = await ReadRoleAsync(LlmPath, JudgeType.LLM, ct);
        foreach (var (path, snapshot, key, role) in new[]
        {
            (HumanPath, human, "HumanSha256", JudgeType.Human),
            (LlmPath, llm, "LlmSha256", JudgeType.LLM)
        })
        {
            var expected = log[key]?.GetValue<string>() ?? throw new InvalidDataException("Missing source integrity evidence.");
            var replacement = pendingFile == Path.GetFileName(path) ? Snapshot(pendingText) : null;
            if (replacement != null && replacement.Entries.Any(e => e.JudgeType != role))
                throw new InvalidDataException("Invalid pending publication role.");
            // The role may already contain the pending bytes if the prior writer stopped before updating the log.
            if (snapshot.Version != expected && snapshot.Version != replacement?.Version)
                throw new InvalidDataException("Role source changed outside the managed writer; no results were replaced.");
        }

        if (pending == null)
            return;

        var evidenceKey = pending?["EvidenceKey"]?.GetValue<string>();
        if (evidenceKey != null)
        {
            var role = pendingFile == "human.jsonl" ? JudgeType.Human : JudgeType.LLM;
            var entries = Snapshot(pendingText).Entries;
            if (!entries.Any(e => CaseEvidenceKey(role, e.Number) == evidenceKey) ||
                pending?["Evidence"] == null || log.ContainsKey(evidenceKey))
                throw new InvalidDataException("Invalid or conflicting case evidence publication.");
            log[evidenceKey] = pending["Evidence"]!.DeepClone();
        }

        if (!apply) return;

        // Keep the on-disk intent until the role file has been published and the log can record the new hash.
        var target = pendingFile == "human.jsonl" ? HumanPath : LlmPath;
        await AtomicWriteAsync(target, pendingText!, ct);
        log[pendingFile == "human.jsonl" ? "HumanSha256" : "LlmSha256"] = Snapshot(pendingText).Version;
        log.Remove("Pending");
        await SaveLogAsync(log, owner, ct);
    }

    /// <summary>Flushes UTF-8 content to a same-directory temporary file before replacing the target by rename.</summary>
    private static async Task AtomicWriteAsync(string path, string content, CancellationToken ct)
    {
        EnsureOrdinaryPath(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var operation = "CreateTemporary";
        Exception? primaryFailure = null;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                operation = "WriteTemporary";
                await stream.WriteAsync(Utf8.GetBytes(content), ct);
                operation = "FlushTemporary";
                await stream.FlushAsync(ct);
                stream.Flush(true);
            }

            // Check cancellation and the target path again before making the new bytes visible.
            ct.ThrowIfCancellationRequested();
            EnsureOrdinaryPath(path);
            operation = "AtomicReplace";
            File.Move(temporary, path, overwrite: File.Exists(path));
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
            if (exception is IOException or UnauthorizedAccessException)
            {
                exception.Data["Operation"] = operation;
                exception.Data["TargetFile"] = Path.GetFileName(path);
                exception.Data["NativeCode"] = exception.HResult & 0xffff;
            }
            throw;
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception cleanup) when (primaryFailure is not null && cleanup is IOException or UnauthorizedAccessException)
            {
                primaryFailure.Data["CleanupNativeCode"] = cleanup.HResult & 0xffff;
            }
        }
    }

    /// <summary>Publishes a prepared snapshot by rename without replacing an existing target directory.</summary>
    private static async Task PublishDirectoryAsync(string source, string target, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Directory.Move(source, target);
                return;
            }
            catch (IOException) when (Directory.Exists(target))
            {
                // Another publisher won; the caller validates the existing snapshot.
                return;
            }
            catch (IOException exception) when (OperatingSystem.IsWindows() && attempt < 3 &&
                (exception.HResult & 0xffff) is 5 or 32 or 33)
            {
                // Windows scanners can briefly hold freshly written children without delete sharing.
                // Retry only this owned-directory rename; never overwrite or recopy a published snapshot.
                await Task.Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)), ct);
            }
        }
    }

    /// <summary>Identifies a fatal path guard without changing the legacy IOException contract.</summary>
    public static bool IsPathGuardFailure(Exception exception) => exception.Data["EvaluationPathGuard"] is true;

    /// <summary>Rejects existing reparse points along the path, including in ancestor directories.</summary>
    private static void EnsureOrdinaryPath(string path)
    {
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                var error = new IOException("Evaluation test paths cannot traverse symbolic links or reparse points.");
                error.Data["EvaluationPathGuard"] = true;
                throw error;
            }
        }
    }
}
