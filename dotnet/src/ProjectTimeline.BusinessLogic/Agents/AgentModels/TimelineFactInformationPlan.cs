using System.Text.Json.Serialization;

namespace ProjectTimeline.BusinessLogic.Agents.AgentModels;

/// <summary>Only a query plan or a fixed application refusal; never model-authored public prose.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TimelineFactInformationPlan
{
    /// <summary>The model's choice between planning searches and requesting a fixed refusal.</summary>
    public required string Decision { get; init; }

    /// <summary>Proposed search expressions for the operation.</summary>
    public required string[] Queries { get; init; }

    /// <summary>The refusal code, when the decision is to refuse.</summary>
    public required string? RefusalReason { get; init; }
}
