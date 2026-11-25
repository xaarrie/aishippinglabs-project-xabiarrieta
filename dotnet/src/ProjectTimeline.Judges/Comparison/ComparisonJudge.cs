using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.Judges.Comparison;

/// <summary>A closed comparison case supplied by an evaluation adapter.</summary>
public abstract record ComparisonRequest : EvidenceWireShape;

/// <summary>Runs one isolated, tool-free comparison against already projected evidence.</summary>
public sealed class ComparisonJudge(
    Func<IChatClient, ICustomAgent> agentFactory,
    IChatClient client,
    string instructions,
    string model,
    TimeSpan timeout,
    Func<string, Exception> error)
{
    public async Task<ComparisonResponse> RunAsync(ComparisonRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (request is not (SearchComparisonRequest or ExtractionComparisonRequest or ValidationComparisonRequest))
            throw error("InvalidInput");
        var message = JsonSerializer.Serialize(request, request.GetType(), new JsonSerializerOptions
        {
            // Keep Unicode as UTF-8 so the final byte limit measures the actual transmitted text.
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = request is SearchComparisonRequest
                ? JsonIgnoreCondition.WhenWritingNull : JsonIgnoreCondition.Never,
            Converters = { new EvidenceWireConverterFactory() }
        });
        if (Encoding.UTF8.GetByteCount(message) > 768 * 1024)
            throw error("InputLimit");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(timeout);
        var agent = agentFactory(new AdmissionClient(client, Validate, error));
        try
        {
            agent.Init("comparisonJudge", model, instructions, []);
            var response = await agent.RunAsync<ComparisonResponse>(message, Options(), lifetime.Token).WaitAsync(lifetime.Token);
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
            ResponseFormat = Microsoft.Extensions.AI.ChatResponseFormat.ForJsonSchema(ComparisonResponseContract.Schema, "comparison_judgment"),
            RawRepresentationFactory = _ => new ChatCompletionOptions
            {
                ResponseFormat = OpenAI.Chat.ChatResponseFormat.CreateJsonSchemaFormat("comparison_judgment",
                    BinaryData.FromString(ComparisonResponseContract.Schema.GetRawText()), jsonSchemaIsStrict: true)
            }
        },
        SerializerOptions = new JsonSerializerOptions
        {
            MaxDepth = 4,
            RespectNullableAnnotations = true,
            AllowDuplicateProperties = false,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            Converters = { new JsonStringEnumConverter<ComparisonRating>(allowIntegerValues: false) }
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
        _ = ComparisonResponseContract.Parse(response.Text, error);
    }

    // Admission happens before the SDK's tool layer and native tracing can see provider errors.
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
