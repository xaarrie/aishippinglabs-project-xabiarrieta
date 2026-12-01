using System.Text.Json.Nodes;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks that verifier aliases change only IDs, never source provenance or span ordering.</summary>
internal static class TimelineFactWireReferenceAssertions
{
    public static IReadOnlyDictionary<string, string> Match(string canonicalJson, string wireJson)
    {
        var canonical = JsonNode.Parse(canonicalJson)!.AsArray();
        var wire = JsonNode.Parse(wireJson)!.AsArray();
        Assert.Equal(canonical.Count, wire.Count);
        var references = new Dictionary<string, string>(StringComparer.Ordinal);
        var canonicalIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < canonical.Count; index++)
        {
            var expected = canonical[index]!;
            var actual = wire[index]!;
            var id = actual["id"]!.GetValue<string>();
            var canonicalId = expected["id"]!.GetValue<string>();
            Assert.False(string.IsNullOrWhiteSpace(canonicalId));
            Assert.True(canonicalIds.Add(canonicalId), "Every canonical reference must be unique.");
            Assert.NotEqual(canonicalId, id);
            Assert.InRange(id.Length, 1, 39);
            Assert.True(references.TryAdd(id, canonicalId), "Every wire reference must be unique.");
            actual["id"] = canonicalId;
            Assert.True(JsonNode.DeepEquals(expected, actual), "Only the ID may differ; all provenance fields must match exactly.");
        }
        return references;
    }
}
