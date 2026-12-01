using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ProjectTimeline.Evaluation;

/// <summary>A detached view of effective scenario results and durable phases; edits do not affect storage.</summary>
public sealed record EvaluationScenarioInspection(EvaluationSnapshot Snapshot, JsonObject Log, IReadOnlyList<string>? PhaseKeys = null)
{
    /// <summary>Reads a captured log section without changing persisted state.</summary>
    public T? ReadLogSection<T>(string name) => Log[name] is { } node ? node.Deserialize<T>() : default;
}

public sealed partial class EvaluationTestRun
{
    /// <summary>Inspects existing scenario or aggregate evidence without publishing, cleaning or creating a workspace.</summary>
    public async Task<EvaluationScenarioInspection> InspectScenarioAsync(int number, CancellationToken cancellationToken = default)
    {
        var root = ScenarioRoot(number);
        await using var held = await LockAsync(cancellationToken);
        var aggregate = await ValidateMetadataAsync(cancellationToken, recover: false);
        if (!EvaluationScenarioCsv.ReadFile(CsvPath).Any(item => item.Number == number))
            throw new ArgumentException("Scenario number is absent from the frozen corpus.", nameof(number));
        var aggregateSnapshot = await EffectiveScenarioSnapshotAsync(aggregate, number, cancellationToken);
        if (!Directory.Exists(root) && !File.Exists(ScenarioOwnerPath(root)))
            return new(aggregateSnapshot, aggregate);
        var owner = await ReadScenarioOwnerAsync(root, aggregate, number, cancellationToken);
        if (aggregate["Scenario:" + number] is JsonObject checkpoint && checkpoint["Generation"]?.GetValue<string>() == owner.Generation)
        {
            if (checkpoint["OwnerHash"]?.GetValue<string>() != Convert.ToHexString(SHA256.HashData(
                    await File.ReadAllBytesAsync(ScenarioOwnerPath(root), cancellationToken))))
                throw new InvalidDataException("Scenario ownership changed after consolidation.");
            foreach (var name in ScenarioFiles.Where(name => !name.EndsWith(".lock", StringComparison.Ordinal)))
            {
                var path = Path.Combine(root, owner.Suite, name);
                EnsureOrdinaryPath(path);
                if (File.Exists(path) && checkpoint["Files"]?[name]?.GetValue<string>() !=
                    Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path, cancellationToken))))
                    throw new InvalidDataException("Scenario changed after consolidation.");
            }
            var expected = EvaluationJsonl.DeserializeFile(checkpoint["Results"]?.GetValue<string>()
                ?? throw new InvalidDataException("Missing consolidated results."));
            if (expected.Any(entry => entry.Number != number || !aggregateSnapshot.Entries.Any(item =>
                    item.JudgeType == entry.JudgeType && SameResult(item, entry))) ||
                checkpoint["Phases"] is not JsonObject phases || owner.PhaseKeys.Any(key => !JsonNode.DeepEquals(phases[key], aggregate[key])) ||
                checkpoint["Evidence"] is not JsonObject evidence || evidence.Any(item => !JsonNode.DeepEquals(item.Value, aggregate[item.Key])))
                throw new InvalidDataException("Consolidated scenario state changed.");
            return new(aggregateSnapshot, aggregate, Array.AsReadOnly(owner.PhaseKeys.ToArray()));
        }
        var directory = Path.Combine(root, owner.Suite);
        var closed = Path.Combine(root, "closed");
        EnsureOrdinaryPath(closed);
        EnsureOrdinaryPath(directory);
        if (File.Exists(closed) || !Directory.Exists(directory))
            throw new InvalidDataException("Unconsolidated scenario state is missing or closed.");
        var child = new EvaluationTestRun(directory, owner.Suite, CsvPath, number, owner.PhaseKeys, owner.Generation);
        // A valid active workspace already owns this sidecar; inspection never initializes missing state.
        if (!File.Exists(child.ComparisonPath + ".lock"))
            throw new InvalidDataException("Scenario lock is missing.");
        await using var childHeld = await child.LockAsync(cancellationToken);
        var local = await child.ValidateMetadataAsync(cancellationToken, recover: false);
        foreach (var key in owner.PhaseKeys)
            if (SectionHash(aggregate[key]) != owner.BaseSections[key] && !JsonNode.DeepEquals(aggregate[key], local[key]))
                throw new EvaluationConcurrencyException("Scenario phase changed during execution.");
        return new(await child.EffectiveScenarioSnapshotAsync(local, number, cancellationToken), local,
            Array.AsReadOnly(owner.PhaseKeys.ToArray()));
    }

    private async Task<EvaluationSnapshot> EffectiveScenarioSnapshotAsync(JsonObject log, int number, CancellationToken ct)
    {
        var entries = new List<EvaluationEntry>();
        foreach (var (path, role) in new[] { (HumanPath, JudgeType.Human), (LlmPath, JudgeType.LLM) })
        {
            var source = log["Pending"] is JsonObject pending && pending["File"]?.GetValue<string>() == Path.GetFileName(path)
                ? Snapshot(pending["Content"]!.GetValue<string>())
                : await ReadRoleAsync(path, role, ct);
            if (scenarioNumber != null && source.Entries.Any(entry => entry.Number != number))
                throw new InvalidDataException("Foreign scenario result.");
            entries.AddRange(source.Entries.Where(entry => entry.Number == number));
        }
        return Snapshot(EvaluationJsonl.SerializeFile(entries.OrderBy(entry => entry.JudgeType)));
    }
}
