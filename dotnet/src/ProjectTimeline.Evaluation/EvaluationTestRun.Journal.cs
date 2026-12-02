using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProjectTimeline.Evaluation;

public sealed partial class EvaluationTestRun
{
    private const string JournalFormat = "evaluation-test-v2";
    private string JournalPath => Path.Combine(DirectoryPath, ".run-state");

    private sealed record JournalReplay(JsonObject Log, long Ordinal, string Hash);

    // Every transaction reads the manifest and the complete journal under the run's existing lock.
    private async Task<JournalReplay> ReplayJournalAsync(JsonObject manifest, CancellationToken ct)
    {
        var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(LogPath, ct)));
        var log = (JsonObject)manifest.DeepClone();
        var records = new SortedDictionary<long, (string Owner, string Path)>();
        EnsureOrdinaryPath(JournalPath);
        if (File.Exists(JournalPath)) throw new InvalidDataException("Invalid journal directory.");
        if (!Directory.Exists(JournalPath)) return new(log, 0, hash);
        foreach (var ownerPath in Directory.EnumerateFileSystemEntries(JournalPath))
        {
            EnsureOrdinaryPath(ownerPath);
            var owner = Path.GetFileName(ownerPath);
            if (!Directory.Exists(ownerPath) || !ValidJournalOwner(owner) ||
                scenarioNumber != null && owner != scenarioNumber.Value.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Invalid journal owner directory.");
            foreach (var path in Directory.EnumerateFileSystemEntries(ownerPath))
            {
                EnsureOrdinaryPath(path);
                var name = Path.GetFileName(path);
                // A uniquely named temporary belongs to the publisher, but is not a commit.
                if (File.Exists(path) && Regex.IsMatch(name, @"\A[0-9]{20}\.json\.[0-9a-f]{32}\.tmp\z")) continue;
                if (!File.Exists(path) || !Regex.IsMatch(name, @"\A[0-9]{20}\.json\z") ||
                    !long.TryParse(name.AsSpan(0, 20), NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) ||
                    ordinal <= 0 || !records.TryAdd(ordinal, (owner, path)))
                    throw new InvalidDataException("Invalid journal inventory.");
            }
        }
        long expected = 0;
        foreach (var item in records)
        {
            ct.ThrowIfCancellationRequested();
            if (item.Key != ++expected) throw new InvalidDataException("Journal sequence is incomplete.");
            JsonObject frame;
            try
            {
                var raw = await File.ReadAllTextAsync(item.Value.Path, Utf8, ct);
                frame = JsonNode.Parse(raw) as JsonObject ?? throw new InvalidDataException("Invalid journal frame.");
                if (raw != frame.ToJsonString()) throw new InvalidDataException("Invalid journal frame encoding.");
                if (frame.Count != 6 || frame["Ordinal"]?.GetValue<long>() != item.Key ||
                    frame["Owner"]?.GetValue<string>() != item.Value.Owner || frame["Previous"]?.GetValue<string>() != hash ||
                    frame["Changes"] is not JsonObject changes || frame["Removed"] is not JsonArray removed ||
                    frame["Hash"]?.GetValue<string>() is not string savedHash)
                    throw new InvalidDataException("Invalid journal frame.");
                var body = (JsonObject)frame.DeepClone();
                body.Remove("Hash");
                if (savedHash != HashJournalBody(body)) throw new InvalidDataException("Journal hash mismatch.");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var change in changes)
                {
                    ValidateJournalKey(change.Key, item.Value.Owner);
                    if (change.Key == "Pending" && (change.Value is not JsonObject pending || pending.Count != 5 ||
                        !pending.ContainsKey("File") || !pending.ContainsKey("Content") ||
                        !pending.ContainsKey("EvidenceKey") || !pending.ContainsKey("Evidence") ||
                        item.Value.Owner == "suite" || pending["Owner"]?.GetValue<int>().ToString(CultureInfo.InvariantCulture) != item.Value.Owner))
                        throw new InvalidDataException("Invalid pending journal owner.");
                    if (!seen.Add(change.Key)) throw new InvalidDataException("Duplicate journal key.");
                    log[change.Key] = change.Value?.DeepClone();
                }
                foreach (var entry in removed)
                {
                    var key = entry?.GetValue<string>() ?? throw new InvalidDataException("Invalid journal removal.");
                    ValidateJournalKey(key, item.Value.Owner);
                    if (!seen.Add(key) || !log.Remove(key)) throw new InvalidDataException("Invalid journal removal.");
                }
                hash = savedHash;
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException)
            {
                throw new InvalidDataException("Invalid journal frame.", ex);
            }
        }
        return new(log, expected, hash);
    }

    private async Task<JsonObject> JournalInventoryAsync(CancellationToken ct)
    {
        var inventory = new JsonObject();
        EnsureOrdinaryPath(JournalPath);
        if (!Directory.Exists(JournalPath)) return inventory;
        foreach (var directory in Directory.EnumerateDirectories(JournalPath).Order(StringComparer.Ordinal))
        {
            EnsureOrdinaryPath(directory);
            foreach (var path in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
            {
                EnsureOrdinaryPath(path);
                if (path.EndsWith(".tmp", StringComparison.Ordinal))
                    throw new InvalidDataException("Incomplete journal publication prevents cleanup.");
                inventory[Path.GetFileName(directory) + "/" + Path.GetFileName(path)] =
                    Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path, ct)));
            }
        }
        return inventory;
    }

    private static bool ValidJournalOwner(string owner) => owner == "suite" ||
        (int.TryParse(owner, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 &&
         number.ToString(CultureInfo.InvariantCulture) == owner);

    private void ValidateJournalKey(string key, string owner)
    {
        if (scenarioNumber != null && key is not ("HumanSha256" or "LlmSha256" or "Pending") &&
            !key.StartsWith("Case:", StringComparison.Ordinal) &&
            (scenarioPhaseKeys == null || !scenarioPhaseKeys.Contains(key, StringComparer.Ordinal)))
            throw new InvalidDataException("Journal section is not owned by this scenario.");
        if (MetadataKeys.Contains(key) && key is not ("HumanSha256" or "LlmSha256") || key == "Format")
            throw new InvalidDataException("Journal cannot change manifest metadata.");
        if (key.StartsWith("Scenario:", StringComparison.Ordinal) && key != "Scenario:" + owner ||
            key.StartsWith("Case:", StringComparison.Ordinal) &&
                !(owner != "suite" && (key == "Case:Human:" + owner || key == "Case:LLM:" + owner)))
            throw new InvalidDataException("Journal record has foreign ownership.");
    }

    private static string HashJournalBody(JsonObject body) =>
        Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(body.ToJsonString())));

    private async Task SaveLogAsync(JsonObject log, int? ownerNumber, CancellationToken ct)
    {
        if (log["Format"]?.GetValue<string>() != JournalFormat)
        {
            await AtomicWriteAsync(LogPath, log.ToJsonString(), ct);
            return;
        }
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(LogPath, Utf8, ct)) as JsonObject
            ?? throw new InvalidDataException("Invalid test-run log.");
        var prior = await ReplayJournalAsync(manifest, ct);
        var owner = (scenarioNumber ?? ownerNumber)?.ToString(CultureInfo.InvariantCulture) ?? "suite";
        var changes = new JsonObject();
        var removed = new JsonArray();
        foreach (var item in log)
            if (!prior.Log.TryGetPropertyValue(item.Key, out var old) || !JsonNode.DeepEquals(old, item.Value))
            {
                ValidateJournalKey(item.Key, owner);
                changes[item.Key] = item.Value?.DeepClone();
            }
        foreach (var item in prior.Log)
            if (!log.ContainsKey(item.Key))
            {
                ValidateJournalKey(item.Key, owner);
                removed.Add(item.Key);
            }
        if (changes.Count == 0 && removed.Count == 0) return;
        var ordinal = checked(prior.Ordinal + 1);
        var body = new JsonObject { ["Ordinal"] = ordinal, ["Owner"] = owner, ["Previous"] = prior.Hash,
            ["Changes"] = changes, ["Removed"] = removed };
        body["Hash"] = HashJournalBody(body);
        var directory = Path.Combine(JournalPath, owner);
        EnsureOrdinaryPath(directory);
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, ordinal.ToString("D20", CultureInfo.InvariantCulture) + ".json");
        EnsureOrdinaryPath(target);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = false;
        Exception? primaryFailure = null;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                created = true;
                await stream.WriteAsync(Utf8.GetBytes(body.ToJsonString()), ct);
                await stream.FlushAsync(ct);
                stream.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            EnsureOrdinaryPath(target);
            File.Move(temporary, target, overwrite: false);
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
            throw;
        }
        finally
        {
            if (created)
            {
                try
                {
                    EnsureOrdinaryPath(temporary);
                    if (File.Exists(temporary)) File.Delete(temporary);
                }
                catch (Exception cleanup) when (primaryFailure is not null && cleanup is IOException or UnauthorizedAccessException)
                {
                    primaryFailure.Data["CleanupNativeCode"] = cleanup.HResult & 0xffff;
                }
            }
        }
    }
}
