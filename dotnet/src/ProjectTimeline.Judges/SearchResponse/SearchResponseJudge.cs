using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.Judges.SearchResponse;

/// <summary>Runs one isolated structured judgment over a typed, allowlisted evidence frame.</summary>
public sealed class SearchResponseJudge(Func<IChatClient, ICustomAgent> agentFactory, IChatClient client,
    string instructions, string model, TimeSpan timeout, Func<string, Exception> error)
{
    private static readonly JsonElement Schema = ProjectTimeline.AgentFramework.StrictResponseSchema.For<SearchResponseResult>();
    private static readonly JsonSerializerOptions InputJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new ProjectTimeline.Judges.Comparison.EvidenceWireConverterFactory() }
    };

    public async Task<SearchResponseResult> RunAsync(SearchResponseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (request.Answer is null)
            throw error("NoAnswer");
        var message = JsonSerializer.Serialize(request, InputJson);
        if (Encoding.UTF8.GetByteCount(message) > 768 * 1024)
            throw error("InputLimit");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(timeout);
        var agent = agentFactory(new AdmissionClient(client, Validate, error));
        try
        {
            agent.Init("searchResponseJudge", model, instructions, []);
            var response = await agent.RunAsync<SearchResponseResult>(message, Options(), lifetime.Token).WaitAsync(lifetime.Token);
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

    // Provider failures are sanitized below the SDK's tool invocation and tracing layers.
    private sealed class AdmissionClient(IChatClient inner, Action<ChatResponse> validate, Func<string, Exception> error)
        : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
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
