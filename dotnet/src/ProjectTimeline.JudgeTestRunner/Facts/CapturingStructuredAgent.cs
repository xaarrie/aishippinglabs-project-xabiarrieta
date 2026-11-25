using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Transparent sequential-use decorator. Callback admission is not domain admission.</summary>
public sealed class CapturingStructuredAgent(ICustomAgent inner, FactAttemptCapture? capture = null) : ICustomAgent
{
    public const int MaxDiagnosticTextCharacters = 16 * 1024;
    public const int MaxAdmittedTextCharacters = 512 * 1024;
    private readonly FactAttemptCapture state = capture ?? new();
    public FactResponseCapture Capture => state.Snapshot;
    public event EventHandler<FunctionCallEventArgs>? FunctionCalled
    { add => inner.FunctionCalled += value; remove => inner.FunctionCalled -= value; }
    public void Init(string agentName, string model, string instructions, List<AITool> tools) => inner.Init(agentName, model, instructions, tools);
    public Task<AgentResponse> RunAsync(string message)
    {
        Reset();
        return inner.RunAsync(message);
    }
    public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class
    {
        Reset();
        return inner.RunAsync<T>(message);
    }
    public Task<AgentResponse> RunAsync(string message, CancellationToken ct)
    {
        Reset();
        return inner.RunAsync(message, ct);
    }
    public Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class
    {
        Reset();
        return inner.RunAsync<T>(message, ct);
    }
    public Task<AgentResponse<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
    {
        Reset();
        var wrapped = new StructuredAgentRunOptions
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
        // Do not inspect response.Result: LocalCustomAgent, not this decorator, owns typed parsing.
        return inner.RunAsync<T>(message, wrapped, ct);
    }

    private void Reset() => state.Snapshot = new(FactCaptureStage.NoResponse, 0, null, false);
    private void Set(FactCaptureStage stage, int count, string text, int limit)
    {
        var length = Math.Min(text.Length, limit);
        if (length < text.Length && length > 0 && char.IsHighSurrogate(text[length - 1]) && char.IsLowSurrogate(text[length])) length--;
        state.Snapshot = new(stage, count, text[..length], length != text.Length);
    }
}
