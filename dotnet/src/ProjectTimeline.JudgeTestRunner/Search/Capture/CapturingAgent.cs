using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;

namespace ProjectTimeline.SearchFactsEvaluator;

/// <summary>Decorates an agent to retain returned messages and safe failure diagnostics.</summary>
/// <param name="inner">Agent that performs the actual work.</param>
public sealed class CapturingAgent(ICustomAgent inner) : ICustomAgent
{
    /// <summary>Messages accumulated from responses returned by this agent.</summary>
    public IReadOnlyList<CapturedMessage> Messages { get; private set; } = [];

    /// <summary>Safe diagnostic of the latest initialization or run failure, if any.</summary>
    public AgentFailureDiagnostic? FailureDiagnostic { get; private set; }

    /// <summary>Forwards function-call subscriptions to the inner agent.</summary>
    public event EventHandler<FunctionCallEventArgs>? FunctionCalled
    {
        add => inner.FunctionCalled += value;
        remove => inner.FunctionCalled -= value;
    }

    /// <summary>Initializes the inner agent and retains a safe diagnostic if it fails.</summary>
    public void Init(string agentName, string model, string instructions, List<AITool> tools)
    {
        FailureDiagnostic = null;
        try
        {
            inner.Init(agentName, model, instructions, tools);
        }
        catch (Exception error)
        {
            FailureDiagnostic = AgentFailureDiagnostic.FromException(error);
            throw;
        }
    }

    /// <summary>Runs and captures an untyped response without caller cancellation.</summary>
    public Task<AgentResponse> RunAsync(string message) => RunAsync(message, CancellationToken.None);

    /// <summary>Runs and captures a typed response without caller cancellation.</summary>
    public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => RunAsync<T>(message, CancellationToken.None);

    /// <summary>Runs the inner agent and captures the messages it returns.</summary>
    public async Task<AgentResponse> RunAsync(string message, CancellationToken ct)
    {
        var response = await ObserveAsync(() => inner.RunAsync(message, ct));
        Capture(response.Messages);
        return response;
    }

    /// <summary>Captures the messages from a typed response without reading its result.</summary>
    public async Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class
    {
        var response = await ObserveAsync(() => inner.RunAsync<T>(message, ct));
        // Do not read Result: invalid structured synthesis must not erase already returned evidence.
        Capture(response.Messages);
        return response;
    }

    /// <summary>Captures messages returned by a typed run with explicit structured options.</summary>
    public async Task<AgentResponse<T>> RunAsync<T>(
        string message,
        StructuredAgentRunOptions options,
        CancellationToken ct) where T : class
    {
        var response = await ObserveAsync(() => inner.RunAsync<T>(message, options, ct));
        // The inner structured validator may reject before a response reaches this decorator.
        // Capture returned messages before touching any lazy Result; retain prior stage messages.
        Capture(response.Messages);
        return response;
    }

    /// <summary>Projects a failure for reporting before rethrowing the original exception.</summary>
    private async Task<T> ObserveAsync<T>(Func<Task<T>> operation)
    {
        FailureDiagnostic = null;
        try
        {
            return await operation();
        }
        catch (Exception error)
        {
            FailureDiagnostic = AgentFailureDiagnostic.FromException(error);
            throw;
        }
    }

    /// <summary>Appends projected text, tool calls, and tool results from a returned response.</summary>
    private void Capture(IList<ChatMessage> messages) =>
        Messages = Messages.Concat(messages.Select(message => new CapturedMessage(
            message.Role.Value,
            message.Contents.Select(content => content switch
            {
                TextContent text => new CapturedContent("text", Text: text.Text),
                FunctionCallContent call => new CapturedContent("functionCall", CallId: call.CallId, Name: call.Name,
                    Payload: JsonSerializer.SerializeToElement(call.Arguments?.ToDictionary(x => x.Key, x => SafeValue(x.Value)))),
                // Failed tool results retain the call identity, not the exception or result payload.
                FunctionResultContent result => new CapturedContent("functionResult", CallId: result.CallId,
                    Payload: result.Exception is null ? JsonSerializer.SerializeToElement(SafeValue(result.Result)) : null,
                    Failed: result.Exception is not null),
                _ => new CapturedContent("unsupported")
            }).ToArray()))).ToArray();

    /// <summary>Copies JSON-like values, not SDK raw representations, headers, or exceptions.</summary>
    private static object? SafeValue(object? value) => value switch
    {
        JsonElement json => json.Clone(),
        null or string or bool or byte or short or int or long or float or double or decimal or Guid => value,
        Array array => array.Cast<object?>().Select(SafeValue).ToArray(),
        _ => null
    };
}
