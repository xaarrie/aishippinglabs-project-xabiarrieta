using System.Text.Json;
using System.Text.Json.Serialization;
using ProjectTimeline.Judges.GuidedPair;
using ProjectTimeline.Judges.IsolatedReconciliation;
using ProjectTimeline.Judges.Reconciliation;

namespace ProjectTimeline.JudgeTestRunner.Additional;

/// <summary>Maps the authored data frame to the corresponding production judge request.</summary>
internal static class AdditionalScenarioMapper
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true
    };

    /// <summary>Reads a suite's request without assigning authority to its synthetic identifiers.</summary>
    public static object Map(string suite, JsonElement input)
    {
        try
        {
            return suite switch
            {
                "reconciliation" => input.Deserialize<ReconciliationRequest>(Options) ?? throw new JsonException(),
                "isolated-reconciliation" => input.GetProperty("request").Deserialize<IsolatedRequest>(Options) ?? throw new JsonException(),
                "regeneration" => input.GetProperty("request").Deserialize<RegenerationRequest>(Options) ?? throw new JsonException(),
                "guided-pair" => input.Deserialize<GuidedPairRequest>(Options) ?? throw new JsonException(),
                _ => throw new ArgumentException("Unknown additional suite.", nameof(suite))
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new FormatException("Invalid additional scenario input.", ex);
        }
    }
}
