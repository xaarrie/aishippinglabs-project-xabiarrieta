using System.Text.Json;
using Microsoft.Agents.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.AgentFramework;

/// <summary>Extracts the final structured value exactly once.</summary>
public static class StructuredAgentExecution
{
    /// <summary>Uses the SDK's extraction semantics with a private immutable serializer snapshot.</summary>
    public static StructuredAgentResult<T> Extract<T>(AgentResponse response, StructuredAgentRunOptions options) where T : class
    {
        if (options.ExtractAdmittedResult is not null)
        {
            var admitted = options.ExtractAdmittedResult(response);
            return new StructuredAgentResult<T>(response, admitted as T ?? throw options.InvalidResult());
        }
        var serializer = new JsonSerializerOptions(options.SerializerOptions);
        serializer.MakeReadOnly(populateMissingResolver: true);
        try
        {
            var value = new AgentResponse<T>(response, serializer).Result ?? throw new JsonException();
            return new StructuredAgentResult<T>(response, value);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw options.InvalidResult();
        }
    }
}
