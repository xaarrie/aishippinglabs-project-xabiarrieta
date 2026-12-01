using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.SearchFactsJudge;

/// <summary>Evaluation adapter: prompt loading, provider ownership and legacy result mapping.</summary>
public sealed class SearchResponseJudge : IDisposable
{
    /// <summary>Model shared with the agent framework unless the caller chooses another.</summary>
    public const string DefaultModel = AgentModelPolicy.ChatModel;

    private readonly IChatClient client;
    private readonly string instructions;
    private readonly TimeSpan timeout;
    private readonly AgentTelemetryOptions telemetryOptions;
    private bool ownsClient;

    /// <summary>Model identifier passed to the judge.</summary>
    public string Model { get; }

    /// <summary>Configures a judge with a caller-owned chat client and loads the rubric.</summary>
    public SearchResponseJudge(
        IChatClient chatClient,
        string? promptPath = null,
        string model = DefaultModel,
        TimeSpan? timeout = null, AgentTelemetryOptions? telemetryOptions = null)
    {
        client = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
        this.telemetryOptions = telemetryOptions ?? new(false);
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

    /// <summary>Creates a judge that owns its OpenAI chat client.</summary>
    public static SearchResponseJudge CreateOpenAI(
        string apiKey,
        string? promptPath = null,
        string model = DefaultModel,
        TimeSpan? timeout = null,
        HttpClient? transport = null, AgentTelemetryOptions? telemetryOptions = null)
    {
        // Keep harness isolation; content remains off unless an explicit host policy enables it.
        var provider = new CustomOpenAIClient(apiKey, transport, isolateHarnessFacilities: true,
            telemetryOptions: telemetryOptions ?? new(false));
        var chat = provider.GetChatClient(model);
        try
        {
            return new(chat, promptPath, model, timeout, telemetryOptions) { ownsClient = true };
        }
        catch
        {
            // Construction failed before the adapter could take ownership.
            chat.Dispose();
            throw;
        }
    }

    /// <summary>Runs the typed search judge and maps its result to the legacy calibration format.</summary>
    public async Task<SearchResponseJudgment> JudgeAsync(SearchJudgeInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ct.ThrowIfCancellationRequested();

        // Pass only the closed request graph, not the full source row.
        var judge = new ProjectTimeline.Judges.SearchResponse.SearchResponseJudge(
            chat => new LocalCustomAgent(new CustomOpenAIClient(chat, isolateHarnessFacilities: true,
                telemetryOptions: telemetryOptions)), client, instructions, Model, timeout,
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

    /// <summary>Disposes the chat client only when this adapter created and owns it.</summary>
    public void Dispose()
    {
        if (ownsClient)
        {
            ownsClient = false;
            client.Dispose();
        }
    }
}
