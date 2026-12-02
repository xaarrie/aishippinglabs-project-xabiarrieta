using Microsoft.Extensions.AI;
using System.Text.Json;

namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Per-run structured contract. Response admission runs before SDK result extraction.</summary>
public sealed class StructuredAgentRunOptions
{
    /// <summary>Chat options that carry the response contract to the agent.</summary>
    public required ChatOptions ChatOptions { get; init; }

    /// <summary>Settings used to deserialize the admitted response into the requested type.</summary>
    public required JsonSerializerOptions SerializerOptions { get; init; }

    /// <summary>Admission callback that rejects unacceptable responses before SDK result extraction.</summary>
    public required Action<ChatResponse> ValidateResponse { get; init; }

    /// <summary>Optionally returns a value already extracted during admission from the final aggregate.</summary>
    public Func<Microsoft.Agents.AI.AgentResponse, object>? ExtractAdmittedResult { get; init; }

    /// <summary>Creates the exception exposed when typed result extraction fails.</summary>
    public required Func<Exception> InvalidResult { get; init; }
}
