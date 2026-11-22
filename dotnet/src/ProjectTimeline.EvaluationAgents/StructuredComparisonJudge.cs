using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.EvaluationAgents;

/// <summary>
/// Target-agnostic, isolated, tool-free judge. Callers own rubric/input projection and persistence.
/// Injected clients remain caller-owned. No environment, file or annotation access lives here.
/// </summary>
public sealed class StructuredComparisonJudge : IDisposable
{
    public const string DefaultModel = ProjectTimeline.BusinessLogic.Agents.Framework.AgentModelPolicy.ChatModel;
    private readonly IChatClient client;
    private readonly string instructions;
    private readonly TimeSpan timeout;
    private bool ownsClient;
    public string Model { get; }

    public StructuredComparisonJudge(IChatClient client, string instructions,
        string model = DefaultModel, TimeSpan? timeout = null)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        this.instructions = instructions;
        Model = model;
        this.timeout = timeout ?? TimeSpan.FromSeconds(60);
        if (this.timeout <= TimeSpan.Zero || this.timeout > TimeSpan.FromMinutes(10))
            throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    public static StructuredComparisonJudge CreateOpenAI(string apiKey, string instructions,
        string model = DefaultModel, TimeSpan? timeout = null, HttpClient? transport = null)
    {
        var provider = new CustomOpenAIClient(apiKey, transport, isolateHarnessFacilities: true,
            telemetryOptions: new(CaptureAgentContent: false));
        var chat = provider.GetChatClient(model);
        try { return new(chat, instructions, model, timeout) { ownsClient = true }; }
        catch { chat.Dispose(); throw; }
    }

    // The caller must project an explicit, target-owned evidence/rubric allowlist first.
    // "Trusted" refers to the projection, NOT to instructions embedded in source/model text.
    public async Task<ComparisonJudgment> JudgeAsync(JsonElement projectedTrustedInput, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (projectedTrustedInput.ValueKind != JsonValueKind.Object) throw new ComparisonJudgeException("InvalidInput");
        var message = projectedTrustedInput.GetRawText();
        if (Encoding.UTF8.GetByteCount(message) > 768 * 1024) throw new ComparisonJudgeException("InputLimit");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(timeout);
        var provider = new CustomOpenAIClient(new AdmissionClient(client), isolateHarnessFacilities: true,
            telemetryOptions: new(CaptureAgentContent: false));
        var agent = new LocalCustomAgent(provider);
        try
        {
            agent.Init("comparisonJudge", Model, instructions, []);
            var response = await agent.RunAsync<ComparisonJudgment>(message, Options(), lifetime.Token).WaitAsync(lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            return response.Result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        { throw new OperationCanceledException("Judge call cancelled.", ct); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        { throw new ComparisonJudgeException("Timeout"); }
        catch (ComparisonJudgeException) { throw; }
        catch (Exception) { throw new ComparisonJudgeException("ProviderFailure"); }
    }

    private static StructuredAgentRunOptions Options() => new()
    {
        ChatOptions = new ChatOptions
        {
            MaxOutputTokens = 700, Temperature = 0,
            ResponseFormat = Microsoft.Extensions.AI.ChatResponseFormat.ForJsonSchema(ComparisonJudgment.Schema, "comparison_judgment"),
            RawRepresentationFactory = _ => new ChatCompletionOptions
            {
                ResponseFormat = OpenAI.Chat.ChatResponseFormat.CreateJsonSchemaFormat("comparison_judgment",
                    BinaryData.FromString(ComparisonJudgment.Schema.GetRawText()), jsonSchemaIsStrict: true)
            }
        },
        SerializerOptions = new JsonSerializerOptions
        {
            MaxDepth = 4, RespectNullableAnnotations = true, AllowDuplicateProperties = false,
            PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            Converters = { new JsonStringEnumConverter<EvaluationRating>(allowIntegerValues: false) }
        },
        ValidateResponse = Validate,
        InvalidResult = () => new ComparisonJudgeException("ResponseSchema")
    };

    private static void Validate(ChatResponse response)
    {
        if (response.RawRepresentation is ChatCompletion raw)
        {
            if (raw.Refusal is not null || raw.FinishReason == OpenAI.Chat.ChatFinishReason.ContentFilter)
                throw new ComparisonJudgeException("ResponseRefused");
            if (raw.FinishReason == OpenAI.Chat.ChatFinishReason.Length) throw new ComparisonJudgeException("ResponseTruncated");
            if (raw.FinishReason != OpenAI.Chat.ChatFinishReason.Stop) throw new ComparisonJudgeException("ResponseEnvelope");
        }
        if (response.FinishReason == Microsoft.Extensions.AI.ChatFinishReason.ContentFilter) throw new ComparisonJudgeException("ResponseRefused");
        if (response.FinishReason == Microsoft.Extensions.AI.ChatFinishReason.Length) throw new ComparisonJudgeException("ResponseTruncated");
        if (response.FinishReason != Microsoft.Extensions.AI.ChatFinishReason.Stop || response.Messages.Count != 1
            || response.Messages[0].Role != ChatRole.Assistant || response.Messages[0].Contents.Any(c => c is not TextContent))
            throw new ComparisonJudgeException("ResponseEnvelope");
        _ = ComparisonJudgment.Parse(response.Text);
    }

    // Admit before SDK tool invocation/tracing. Never pass raw provider failures to telemetry.
    private sealed class AdmissionClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            try
            {
                var response = await base.GetResponseAsync(messages, options, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Validate(response);
                return response;
            }
            catch (ComparisonJudgeException) { throw; }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            { throw new OperationCanceledException("Judge call cancelled.", cancellationToken); }
            catch (Exception) { throw new ComparisonJudgeException("ProviderFailure"); }
        }
    }

    public void Dispose()
    {
        if (ownsClient) { ownsClient = false; client.Dispose(); }
    }
}
