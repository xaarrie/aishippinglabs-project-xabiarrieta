using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using System.Text.Json;

namespace ProjectTimeline.AgentFramework;

/// <summary>
/// Defines the host-owned execution policy. Implementations preserve the host's ambient state around agent runs.
/// </summary>
public interface IAgentRunPolicy
{
    /// <summary>
    /// Runs the callback under the host's policy, with run metadata and a flag indicating
    /// whether to apply the host's execution budget.
    /// </summary>
    Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> run,
        CancellationToken cancellationToken,
        string? agentName,
        string? model,
        string runKind,
        bool applyExecutionBudget);
}

/// <summary>
/// Creates an agent through the supplied provider and delegates run policy to the host.
/// </summary>
public class LocalCustomAgent : ICustomAgent
{
    private readonly ICustomAgentClient provider;
    private readonly IAgentRunPolicy policy;
    private AIAgent? agent;
    private string? agentName;
    private string? model;

    /// <summary>Stores the provider and host policy for initialization and subsequent runs.</summary>
    public LocalCustomAgent(ICustomAgentClient provider, IAgentRunPolicy policy)
    {
        this.provider = provider;
        this.policy = policy;
    }

    /// <summary>Reports tool calls and tool results found in completed run response messages.</summary>
    public event EventHandler<FunctionCallEventArgs>? FunctionCalled;

    /// <summary>Creates the agent and retains its name and model for the run policy.</summary>
    public void Init(string agentName, string model, string instructions, List<AITool> tools)
    {
        agent = provider.CreateAgent(model, agentName, instructions, tools);
        this.agentName = agentName;
        this.model = model;
    }

    /// <summary>Runs the agent for a text response without a caller-provided cancellation token.</summary>
    public Task<AgentResponse> RunAsync(string message) =>
        RunAsync(message, CancellationToken.None);

    /// <summary>Runs the agent for a text response and requests the host's execution budget.</summary>
    public Task<AgentResponse> RunAsync(string message, CancellationToken ct) =>
        policy.RunAsync(
            async token =>
            {
                if (agent == null)
                    throw new Exception("agent cannot be null");

                // Use the policy's token, which need not be the original caller token.
                token.ThrowIfCancellationRequested();
                var response = await agent.RunAsync(message, cancellationToken: token);
                token.ThrowIfCancellationRequested();

                AnalyzeContent(response.Messages);
                return response;
            },
            ct,
            agentName,
            model,
            "text",
            applyExecutionBudget: true);

    /// <summary>Runs the SDK's typed path without a caller-provided cancellation token.</summary>
    public Task<AgentResponse<T>> RunAsync<T>(string message)
        where T : class =>
        RunAsync<T>(message, CancellationToken.None);

    /// <summary>
    /// Calls the SDK's typed run directly, without the per-run validation and serializer
    /// options used by the structured overload. Requests the host's execution budget.
    /// </summary>
    public Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct)
        where T : class =>
        policy.RunAsync(
            async token =>
            {
                if (agent == null)
                    throw new Exception("agent cannot be null");

                token.ThrowIfCancellationRequested();
                var response = await agent.RunAsync<T>(message, cancellationToken: token);
                token.ThrowIfCancellationRequested();

                AnalyzeContent(response.Messages);
                return response;
            },
            ct,
            agentName,
            model,
            "typed",
            applyExecutionBudget: true);

    /// <summary>
    /// Runs with the caller's chat options and response validator, then extracts a non-null
    /// typed result with the supplied serializer settings. Uses the host policy without
    /// requesting its execution budget.
    /// </summary>
    public Task<AgentResponse<T>> RunAsync<T>(
        string message,
        StructuredAgentRunOptions options,
        CancellationToken ct)
        where T : class =>
        policy.RunAsync(
            async token =>
            {
                if (agent == null)
                    throw new Exception("agent cannot be null");

                token.ThrowIfCancellationRequested();

                // Wrap the chat client so validation runs before the response reaches typed extraction.
                var runOptions = new ChatClientAgentRunOptions(options.ChatOptions)
                {
                    ChatClientFactory = inner => new StructuredResponseClient(inner, options.ValidateResponse)
                };
                var response = await agent.RunAsync(message, options: runOptions, cancellationToken: token);
                token.ThrowIfCancellationRequested();

                // Freeze a copy so the caller's serializer settings remain untouched.
                var serializer = new JsonSerializerOptions(options.SerializerOptions);
                serializer.MakeReadOnly(populateMissingResolver: true);
                var typed = new AgentResponse<T>(response, serializer);

                // Read Result now so null and the listed extraction errors use the caller's error factory.
                try
                {
                    _ = typed.Result ?? throw new JsonException();
                }
                catch (Exception ex) when (ex is JsonException
                    or InvalidOperationException
                    or ArgumentException)
                {
                    throw options.InvalidResult();
                }

                token.ThrowIfCancellationRequested();
                AnalyzeContent(response.Messages);
                return typed;
            },
            ct,
            agentName,
            model,
            "structured",
            applyExecutionBudget: false);

    /// <summary>Runs the explicit structured contract without a second typed extraction.</summary>
    public Task<AgentResponse> RunAsync(string message, StructuredAgentRunOptions options, CancellationToken ct) =>
        policy.RunAsync(async token =>
        {
            if (agent == null) throw new Exception("agent cannot be null");
            token.ThrowIfCancellationRequested();
            string? admittedText = null;
            var runOptions = new ChatClientAgentRunOptions(options.ChatOptions)
            {
                ChatClientFactory = inner => new StructuredResponseClient(inner, response =>
                {
                    options.ValidateResponse(response);
                    admittedText = response.Text;
                })
            };
            var response = await agent.RunAsync(message, options: runOptions, cancellationToken: token);
            token.ThrowIfCancellationRequested();
            if (admittedText is null || response.Text != admittedText) throw options.InvalidResult();
            AnalyzeContent(response.Messages);
            return response;
        }, ct, agentName, model, "structured", applyExecutionBudget: false);

    /// <summary>Applies the per-run validator in the non-streaming chat response path.</summary>
    private sealed class StructuredResponseClient(IChatClient inner, Action<ChatResponse> validate)
        : DelegatingChatClient(inner)
    {
        /// <summary>Gets a response, checks cancellation, and validates it before returning it.</summary>
        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            validate(response);
            return response;
        }
    }

    /// <summary>Publishes tool call and result events from the supplied messages in encounter order.</summary>
    protected void AnalyzeContent(IList<ChatMessage> messages)
    {
        foreach (var item in messages)
            foreach (var content in item.Contents)
            {
                if (content is FunctionCallContent call && FunctionCalled != null)
                {
                    var args = new List<FunctionArg>();
                    if (call.Arguments != null)
                        foreach (var argument in call.Arguments)
                            args.Add(new FunctionArg
                            {
                                Name = argument.Key,
                                Value = argument.Value
                            });

                    // Report the request separately from its outcome; the call ID lets listeners correlate them.
                    FunctionCalled(this, new FunctionCallEventArgs
                    {
                        Function = new FunctionCall
                        {
                            ID = call.CallId,
                            Name = call.Name,
                            Executed = false,
                            Args = args
                        }
                    });
                }
                else if (content is FunctionResultContent result && FunctionCalled != null)
                {
                    FunctionCalled(this, new FunctionCallEventArgs
                    {
                        Function = new FunctionCall
                        {
                            ID = result.CallId,
                            Executed = true,
                            Result = result.Result,
                            Exception = result.Exception
                        }
                    });
                }
            }
    }
}
