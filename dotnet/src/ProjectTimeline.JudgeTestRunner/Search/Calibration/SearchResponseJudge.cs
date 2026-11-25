using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.SearchFactsJudge;

/// <summary>Evaluation adapter: prompt loading, provider ownership and legacy result mapping.</summary>
public sealed class SearchResponseJudge : IDisposable
{
    public const string DefaultModel = AgentModelPolicy.ChatModel;
    private readonly IChatClient client;
    private readonly string instructions;
    private readonly TimeSpan timeout;
    private bool ownsClient;
    public string Model { get; }

    public SearchResponseJudge(IChatClient chatClient, string? promptPath = null, string model = DefaultModel, TimeSpan? timeout = null)
    {
        client = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentException("A model is required.", nameof(model));
        Model = model;
        this.timeout = timeout ?? TimeSpan.FromSeconds(60);
        if (this.timeout <= TimeSpan.Zero || this.timeout > TimeSpan.FromMinutes(10))
            throw new ArgumentOutOfRangeException(nameof(timeout), "Use a finite timeout of at most ten minutes.");
        instructions = File.ReadAllText(promptPath ?? Path.Combine(AppContext.BaseDirectory, "Prompts", "SearchResponseJudge.md"));
        if (string.IsNullOrWhiteSpace(instructions))
            throw new ArgumentException("The judge prompt must not be blank.", nameof(promptPath));
    }

    public static SearchResponseJudge CreateOpenAI(string apiKey, string? promptPath = null, string model = DefaultModel,
        TimeSpan? timeout = null, HttpClient? transport = null)
    {
        var provider = new CustomOpenAIClient(apiKey, transport, isolateHarnessFacilities: true,
            telemetryOptions: new(CaptureAgentContent: false));
        var chat = provider.GetChatClient(model);
        try
        {
            return new(chat, promptPath, model, timeout) { ownsClient = true };
        }
        catch
        {
            // Construction failed before the adapter could take ownership.
            chat.Dispose();
            throw;
        }
    }

    public async Task<SearchResponseJudgment> JudgeAsync(SearchJudgeInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ct.ThrowIfCancellationRequested();
        var judge = new ProjectTimeline.Judges.SearchResponse.SearchResponseJudge(
            chat => new LocalCustomAgent(new CustomOpenAIClient(chat, isolateHarnessFacilities: true,
                telemetryOptions: new(CaptureAgentContent: false))), client, instructions, Model, timeout,
            code => new SearchJudgeException(code));
        try
        {
            var result = await judge.RunAsync(input.Request, ct);
            return new(result.Reasoning, result.Label);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SearchJudgeException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new SearchJudgeException("ProviderFailure");
        }
    }

    public void Dispose()
    {
        if (ownsClient)
        {
            ownsClient = false;
            client.Dispose();
        }
    }
}
