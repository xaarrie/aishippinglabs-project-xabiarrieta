using System.Runtime.ExceptionServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>A structured response with its final typed outcome already computed.</summary>
public sealed class StructuredAgentResult<T> where T : class
{
    private readonly T? result;
    private readonly ExceptionDispatchInfo? failure;

    /// <summary>Creates a response with an already extracted value.</summary>
    public StructuredAgentResult(AgentResponse response, T result)
    {
        Response = response;
        this.result = result;
    }

    private StructuredAgentResult(AgentResponse response, ExceptionDispatchInfo failure)
    {
        Response = response;
        this.failure = failure;
    }

    /// <summary>Represents a previously computed extraction failure without repeating extraction.</summary>
    public static StructuredAgentResult<T> FromException(AgentResponse response, Exception error) =>
        new(response, ExceptionDispatchInfo.Capture(error));

    /// <summary>The original response, including messages and metadata.</summary>
    public AgentResponse Response { get; }
    /// <summary>The extracted value, or the original extraction failure.</summary>
    public T Result
    {
        get
        {
            failure?.Throw();
            return result!;
        }
    }
    /// <summary>The original response messages.</summary>
    public IList<ChatMessage> Messages => Response.Messages;
    /// <summary>The original response text.</summary>
    public string Text => Response.Text;
}
