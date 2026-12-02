using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Models;

namespace ProjectTimeline.BusinessLogic.Agents.Framework
{
    /// <summary>Stores chat history by agent and conversation identifier.</summary>
    public interface IConversationStorage
    {
        /// <summary>Saves the supplied messages for the conversation.</summary>
        Task SaveConversationAsync(string agentName, string conversationId, List<ChatMessage> messages);

        /// <summary>Loads the stored messages for the conversation.</summary>
        Task<List<ChatMessage>> LoadConversationAsync(string agentName, string conversationId);
    }

    /// <summary>Resolves chat clients for requested models.</summary>
    public interface ICustomChatClient
    {
        /// <summary>Gets a chat client for the model.</summary>
        IChatClient GetChatClient(string model);
    }

    /// <summary>Creates SDK agents from a model, instructions, and tools.</summary>
    public interface ICustomAgentClient
    {
        /// <summary>Creates a standard SDK agent.</summary>
        AIAgent CreateAgent(string model, string agentName, string instructions, List<AITool> tools);

        /// <summary>Creates an SDK agent backed by the harness.</summary>
        AIAgent CreateHarnessAgent(string model, string agentName, string instructions, List<AITool> tools);
    }

    /// <summary>Common configuration and run surface for application agent wrappers.</summary>
    public interface ICustomAgent
    {
        /// <summary>Configures the underlying agent before its first run.</summary>
        void Init(string agentName, string model, string instructions, List<AITool> tools);

        /// <summary>Runs the agent and returns its untyped response.</summary>
        Task<AgentResponse> RunAsync(string message);

        /// <summary>Runs the agent and requests a response of type <typeparamref name="T"/>.</summary>
        Task<AgentResponse<T>> RunAsync<T>(string message) where T : class;

        /// <summary>Runs the agent with cancellation when the implementation supports it.</summary>
        Task<AgentResponse> RunAsync(string message, CancellationToken ct)
            => throw new NotSupportedException("Cancellable agent runs are not supported.");

        /// <summary>Requests a typed response with cancellation when the implementation supports it.</summary>
        Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class
            => throw new NotSupportedException("Cancellable typed agent runs are not supported.");

        /// <summary>
        /// Runs with an explicit structured contract. Older implementations remain compatible,
        /// but must opt in to support bounded structured runs.
        /// </summary>
        Task<AgentResponse<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
            => throw new NotSupportedException("Structured agent runs are not supported.");

        /// <summary>Runs with an explicit structured contract and returns the admitted untyped response. Implementations must opt in.</summary>
        Task<AgentResponse> RunAsync(string message, StructuredAgentRunOptions options, CancellationToken ct)
            => throw new NotSupportedException("Structured agent runs are not supported.");

        /// <summary>Reports tool-call information surfaced by the wrapper.</summary>
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled;
    }
}
