using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Captures structured response callbacks without treating admission as domain success.</summary>
/// <param name="inner">The agent that executes the requests.</param>
/// <param name="capture">Optional caller-owned state for observing the latest sequential attempt.</param>
public sealed class CapturingStructuredAgent(ICustomAgent inner, FactAttemptCapture? capture = null) : ICustomAgent
{
    /// <summary>Maximum UTF-16 length of captured text before admission or after rejection.</summary>
    public const int MaxDiagnosticTextCharacters = 16 * 1024;

    /// <summary>Maximum UTF-16 length of callback-admitted text retained for inspection.</summary>
    public const int MaxAdmittedTextCharacters = 512 * 1024;

    private readonly FactAttemptCapture state = capture ?? new();

    /// <summary>Gets the latest capture snapshot for this sequential agent.</summary>
    public FactResponseCapture Capture => state.Snapshot;

    /// <summary>Forwards function-call subscriptions to the wrapped agent.</summary>
    public event EventHandler<FunctionCallEventArgs>? FunctionCalled
    {
        add => inner.FunctionCalled += value;
        remove => inner.FunctionCalled -= value;
    }

    /// <summary>Forwards initialization to the wrapped agent.</summary>
    public void Init(string agentName, string model, string instructions, List<AITool> tools) =>
        inner.Init(agentName, model, instructions, tools);

    /// <summary>Clears prior capture and forwards a text request.</summary>
    public Task<AgentResponse> RunAsync(string message)
    {
        Reset();
        return inner.RunAsync(message);
    }

    /// <summary>Clears prior capture and forwards a typed request.</summary>
    public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class
    {
        Reset();
        return inner.RunAsync<T>(message);
    }

    /// <summary>Clears prior capture and forwards a cancellable text request.</summary>
    public Task<AgentResponse> RunAsync(string message, CancellationToken ct)
    {
        Reset();
        return inner.RunAsync(message, ct);
    }

    /// <summary>Clears prior capture and forwards a cancellable typed request.</summary>
    public Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class
    {
        Reset();
        return inner.RunAsync<T>(message, ct);
    }

    /// <summary>Wraps the validator to record each callback without changing its input.</summary>
    public Task<AgentResponse<T>> RunAsync<T>(
        string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
    {
        Reset();
        return inner.RunAsync<T>(message, Wrap(options), ct);
    }

    /// <summary>Captures and forwards a raw structured request without changing its response.</summary>
    public Task<AgentResponse> RunAsync(string message, StructuredAgentRunOptions options, CancellationToken ct)
    {
        Reset();
        return inner.RunAsync(message, Wrap(options), ct);
    }

    /// <summary>Wraps admission once for either structured execution boundary.</summary>
    private StructuredAgentRunOptions Wrap(StructuredAgentRunOptions options)
    {
        return new StructuredAgentRunOptions
        {
            ChatOptions = options.ChatOptions,
            SerializerOptions = options.SerializerOptions,
            InvalidResult = options.InvalidResult,
            ValidateResponse = response =>
            {
                var text = response.Text;
                var count = Capture.CallbackCount + 1;
                // Reset on EVERY callback, including one following a successful callback.
                Set(FactCaptureStage.Captured, count, text, MaxDiagnosticTextCharacters);
                var admitted = false;
                try
                {
                    options.ValidateResponse(response); // Original response, never a clipped copy.
                    admitted = true;
                }
                finally
                {
                    Set(admitted ? FactCaptureStage.CallbackAdmitted : FactCaptureStage.CallbackRejected,
                        count, text, admitted ? MaxAdmittedTextCharacters : MaxDiagnosticTextCharacters);
                }
            }
        };
    }

    /// <summary>Clears the response and callback count before a new request.</summary>
    private void Reset() => state.Snapshot = new(FactCaptureStage.NoResponse, 0, null, false);

    /// <summary>Stores the latest callback state with bounded response text.</summary>
    private void Set(FactCaptureStage stage, int count, string text, int limit)
    {
        var length = Math.Min(text.Length, limit);
        // Back up if the clipping point falls between a UTF-16 surrogate pair.
        if (length < text.Length && length > 0 && char.IsHighSurrogate(text[length - 1]) && char.IsLowSurrogate(text[length]))
            length--;

        state.Snapshot = new(stage, count, text[..length], length != text.Length);
    }
}
