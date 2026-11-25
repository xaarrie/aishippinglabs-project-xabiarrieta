using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using System.Text.Json;

namespace ProjectTimeline.AgentFramework;

/// <summary>Host-owned execution policy. Implementations preserve the host's ambient state.</summary>
public interface IAgentRunPolicy
{
    Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> run, CancellationToken cancellationToken,
        string? agentName, string? model, string runKind, bool applyExecutionBudget);
}

/// <summary>Generic agent runtime; provider and execution policy are supplied by the host.</summary>
public class LocalCustomAgent : ICustomAgent
{
    private readonly ICustomAgentClient provider;
    private readonly IAgentRunPolicy policy;
    private AIAgent? agent;
    private string? agentName;
    private string? model;

    public LocalCustomAgent(ICustomAgentClient provider, IAgentRunPolicy policy)
    {
        this.provider = provider;
        this.policy = policy;
    }

    public event EventHandler<FunctionCallEventArgs>? FunctionCalled;

    public void Init(string agentName, string model, string instructions, List<AITool> tools)
    {
        agent = provider.CreateAgent(model, agentName, instructions, tools);
        this.agentName = agentName;
        this.model = model;
    }

    public Task<AgentResponse> RunAsync(string message) => RunAsync(message, CancellationToken.None);

    public Task<AgentResponse> RunAsync(string message, CancellationToken ct) => policy.RunAsync(async token =>
    {
        if (agent == null)
            throw new Exception("agent cannot be null");
        token.ThrowIfCancellationRequested();
        var response = await agent.RunAsync(message, cancellationToken: token);
        token.ThrowIfCancellationRequested();
        AnalyzeContent(response.Messages);
        return response;
    }, ct, agentName, model, "text", applyExecutionBudget: true);

    public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => RunAsync<T>(message, CancellationToken.None);

    public Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class => policy.RunAsync(async token =>
    {
        if (agent == null)
            throw new Exception("agent cannot be null");
        token.ThrowIfCancellationRequested();
        var response = await agent.RunAsync<T>(message, cancellationToken: token);
        token.ThrowIfCancellationRequested();
        AnalyzeContent(response.Messages);
        return response;
    }, ct, agentName, model, "typed", applyExecutionBudget: true);

    public Task<AgentResponse<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class =>
        policy.RunAsync(async token =>
        {
            if (agent == null)
                throw new Exception("agent cannot be null");
            token.ThrowIfCancellationRequested();
            var runOptions = new ChatClientAgentRunOptions(options.ChatOptions)
            {
                ChatClientFactory = inner => new StructuredResponseClient(inner, options.ValidateResponse)
            };
            var response = await agent.RunAsync(message, options: runOptions, cancellationToken: token);
            token.ThrowIfCancellationRequested();
            var serializer = new JsonSerializerOptions(options.SerializerOptions);
            serializer.MakeReadOnly(populateMissingResolver: true);
            var typed = new AgentResponse<T>(response, serializer);
            try
            {
                _ = typed.Result ?? throw new JsonException();
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            {
                throw options.InvalidResult();
            }
            token.ThrowIfCancellationRequested();
            AnalyzeContent(response.Messages);
            return typed;
        }, ct, agentName, model, "structured", applyExecutionBudget: false);

    private sealed class StructuredResponseClient(IChatClient inner, Action<ChatResponse> validate) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            validate(response);
            return response;
        }
    }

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
                        args.Add(new FunctionArg { Name = argument.Key, Value = argument.Value });
                FunctionCalled(this, new FunctionCallEventArgs { Function = new FunctionCall
                { ID = call.CallId, Name = call.Name, Executed = false, Args = args } });
            }
            else if (content is FunctionResultContent result && FunctionCalled != null)
            {
                FunctionCalled(this, new FunctionCallEventArgs { Function = new FunctionCall
                { ID = result.CallId, Executed = true, Result = result.Result, Exception = result.Exception } });
            }
        }
    }
}
