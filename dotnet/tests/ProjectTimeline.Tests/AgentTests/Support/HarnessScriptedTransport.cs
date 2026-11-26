using Microsoft.Extensions.AI;

namespace ProjectTimeline.Tests.AgentTests.Support;

/// <summary>Provides deterministic tool-call and final-response wire data, not model-quality evidence.</summary>
/// <param name="batches">Tool calls to emit in request order before returning the final response.</param>
internal sealed class HarnessScriptedTransport(IReadOnlyList<FunctionCallContent[]> batches) : IChatClient
{
    /// <summary>Gets the number of requests observed, including unexpected follow-ups.</summary>
    public int Requests { get; private set; }

    /// <summary>Gets the cloned options for each request.</summary>
    public List<ChatOptions> Options { get; } = [];

    /// <summary>Gets the captured transcript for each request.</summary>
    public List<IReadOnlyList<ChatMessage>> Messages { get; } = [];

    /// <summary>Defines the typed JSON returned after all scripted tool calls.</summary>
    internal const string WireResponse = """{"message":"Synthetic transport control only; not model quality evidence."}""";

    /// <summary>Records the request and advances the script, failing if asked for an extra turn.</summary>
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var index = Requests++;
        Options.Add(options?.Clone() ?? new ChatOptions());
        Messages.Add(messages.ToArray());
        if (index > batches.Count)
            throw new InvalidOperationException("Unexpected follow-up model request in scripted harness control.");
        var message = index < batches.Count
            ? new ChatMessage(ChatRole.Assistant, batches[index].Cast<AIContent>().ToList())
            : new ChatMessage(ChatRole.Assistant, WireResponse);
        return Task.FromResult(new ChatResponse(message) { ResponseId = $"wire-{index}" });
    }

    /// <summary>Rejects streaming because the script represents whole turns.</summary>
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>Provides no services beyond the chat transport.</summary>
    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    /// <summary>Does nothing because the scripted transport owns no external resources.</summary>
    public void Dispose() { }
}
