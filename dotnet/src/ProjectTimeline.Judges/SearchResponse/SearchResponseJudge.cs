using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.Judges.SearchResponse;

/// <summary>Runs one isolated structured judgment over a typed, allowlisted evidence frame.</summary>
/// <param name="agentFactory">Creates an agent around the admission-wrapped chat client.</param>
/// <param name="client">The underlying chat client.</param>
/// <param name="instructions">The search-answer rubric passed to the agent.</param>
/// <param name="model">The chat model selected by the caller.</param>
/// <param name="timeout">The time budget for the judge call after input preparation.</param>
/// <param name="error">Translates stable judge failure codes into exceptions.</param>
public sealed class SearchResponseJudge(
    Func<IChatClient, ICustomAgent> agentFactory,
    IChatClient client,
    string instructions,
    string model,
    TimeSpan timeout,
    Func<string, Exception> error)
{
    /// <summary>The strict provider schema for a search response judgment.</summary>
    private static readonly JsonElement Schema = ProjectTimeline.AgentFramework.StrictResponseSchema.For<SearchResponseResult>();

    /// <summary>Input serialization settings that preserve observed evidence fields while omitting unobserved null defaults.</summary>
    private static readonly JsonSerializerOptions InputJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new ProjectTimeline.Judges.Comparison.EvidenceWireConverterFactory() }
    };

    /// <summary>Judges a captured answer and its evidence within the input and time limits.</summary>
    public async Task<SearchResponseResult> RunAsync(SearchResponseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (request.Answer is null)
            throw error("NoAnswer");

        // Measure the final serialized evidence, not the original answer text alone.
        var message = JsonSerializer.Serialize(request, InputJson);
        if (Encoding.UTF8.GetByteCount(message) > 768 * 1024)
            throw error("InputLimit");

        // Keep caller cancellation distinguishable from the judge's time limit.
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(timeout);
        var agent = agentFactory(new AdmissionClient(client, Validate, error));
        try
        {
            agent.Init("searchResponseJudge", model, instructions, []);
            var response = await agent.RunAsync<SearchResponseResult>(message, Options(), lifetime.Token)
                .WaitAsync(lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            return response.Result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException("Judge call cancelled.", ct);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            throw error("Timeout");
        }
    }

    /// <summary>Configures the provider schema and the strict local response parser.</summary>
    private StructuredAgentRunOptions Options() => new()
    {
        ChatOptions = new ChatOptions
        {
            MaxOutputTokens = 700,
            Temperature = 0,
            ResponseFormat = Microsoft.Extensions.AI.ChatResponseFormat.ForJsonSchema(Schema, "search_response_judgment"),
            RawRepresentationFactory = _ => new ChatCompletionOptions
            {
                ResponseFormat = OpenAI.Chat.ChatResponseFormat.CreateJsonSchemaFormat("search_response_judgment",
                    BinaryData.FromString(Schema.GetRawText()), jsonSchemaIsStrict: true)
            }
        },
        SerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            MaxDepth = 4,
            RespectNullableAnnotations = true,
            AllowDuplicateProperties = false,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        },
        ValidateResponse = Validate,
        InvalidResult = () => error("ResponseSchema")
    };

    /// <summary>Requires a completed text-only assistant turn with a bounded, exact judgment object.</summary>
    private void Validate(ChatResponse response)
    {
        if (response.RawRepresentation is ChatCompletion raw)
        {
            if (raw.Refusal is not null || raw.FinishReason == OpenAI.Chat.ChatFinishReason.ContentFilter)
                throw error("ResponseRefused");
            if (raw.FinishReason == OpenAI.Chat.ChatFinishReason.Length)
                throw error("ResponseTruncated");
            if (raw.FinishReason != OpenAI.Chat.ChatFinishReason.Stop)
                throw error("ResponseEnvelope");
        }
        if (response.FinishReason == Microsoft.Extensions.AI.ChatFinishReason.ContentFilter)
            throw error("ResponseRefused");
        if (response.FinishReason == Microsoft.Extensions.AI.ChatFinishReason.Length)
            throw error("ResponseTruncated");
        if (response.FinishReason != Microsoft.Extensions.AI.ChatFinishReason.Stop || response.Messages.Count != 1
            || response.Messages[0].Role != ChatRole.Assistant || response.Messages[0].Contents.Any(c => c is not TextContent))
            throw error("ResponseEnvelope");

        var text = response.Text;
        if (text is null || Encoding.UTF8.GetByteCount(text) > 16 * 1024)
            throw error("ResponseLimit");

        try
        {
            // Check exact wire fields before the agent can return a typed judgment.
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2
                || !root.TryGetProperty("reasoning", out var reasoning) || reasoning.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("label", out var label) || label.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(reasoning.GetString()) || reasoning.GetString()!.Length > 2000
                || label.GetString() is not ("good" or "bad"))
                throw error("ResponseSchema");
        }
        catch (JsonException)
        {
            throw error("ResponseSchema");
        }
    }

    /// <summary>Sanitizes provider failures below the SDK's tool invocation and tracing layers.</summary>
    /// <param name="inner">The chat client that calls the provider.</param>
    /// <param name="validate">Checks the provider response before it can reach the agent.</param>
    /// <param name="error">Creates sanitized failures from stable codes.</param>
    private sealed class AdmissionClient(IChatClient inner, Action<ChatResponse> validate, Func<string, Exception> error)
        : DelegatingChatClient(inner)
    {
        /// <summary>Translates provider failures and admits the response before returning it.</summary>
        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            ChatResponse response;
            try
            {
                response = await base.GetResponseAsync(messages, options, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("Judge call cancelled.", cancellationToken);
            }
            catch (Exception)
            {
                throw error("ProviderFailure");
            }

            cancellationToken.ThrowIfCancellationRequested();
            validate(response);
            return response;
        }
    }
}
