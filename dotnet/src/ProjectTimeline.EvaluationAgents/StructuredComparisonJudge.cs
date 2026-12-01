using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Evaluation;
using ProjectTimeline.Judges.Comparison;

namespace ProjectTimeline.EvaluationAgents;

/// <summary>Evaluation-facing adapter; persisted JSON is projected into closed judge cases.</summary>
public sealed class StructuredComparisonJudge : IDisposable
{
    /// <summary>The chat model selected by the shared agent policy when no model is supplied.</summary>
    public const string DefaultModel = AgentModelPolicy.ChatModel;

    private readonly IChatClient client;
    private readonly string instructions;
    private readonly TimeSpan timeout;
    private readonly AgentTelemetryOptions telemetryOptions;
    private bool ownsClient;

    /// <summary>Gets the model identifier used by the comparison judge.</summary>
    public string Model { get; }

    /// <summary>Configures the judge with a caller-owned client, instructions, model, and timeout.</summary>
    public StructuredComparisonJudge(
        IChatClient client,
        string instructions,
        string model = DefaultModel,
        TimeSpan? timeout = null, AgentTelemetryOptions? telemetryOptions = null)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.telemetryOptions = telemetryOptions ?? new(false);
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        this.instructions = instructions;
        Model = model;
        this.timeout = timeout ?? TimeSpan.FromSeconds(60);
        if (this.timeout <= TimeSpan.Zero || this.timeout > TimeSpan.FromMinutes(10))
            throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    /// <summary>Creates a judge that owns and disposes the OpenAI chat client it obtains.</summary>
    public static StructuredComparisonJudge CreateOpenAI(
        string apiKey,
        string instructions,
        string model = DefaultModel,
        TimeSpan? timeout = null,
        HttpClient? transport = null, AgentTelemetryOptions? telemetryOptions = null)
    {
        // Isolate harness facilities; content remains off unless an explicit host policy enables it.
        var provider = new CustomOpenAIClient(
            apiKey,
            transport,
            isolateHarnessFacilities: true,
            telemetryOptions: telemetryOptions ?? new(false));
        var chat = provider.GetChatClient(model);
        try
        {
            return new(chat, instructions, model, timeout, telemetryOptions) { ownsClient = true };
        }
        catch
        {
            // Construction failed before the adapter could take ownership.
            chat.Dispose();
            throw;
        }
    }

    /// <summary>Checks the shape and size of persisted input before projecting it into a typed judge request.</summary>
    public Task<ComparisonJudgment> JudgeAsync(JsonElement projectedTrustedInput, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (projectedTrustedInput.ValueKind != JsonValueKind.Object)
            throw new ComparisonJudgeException("InvalidInput");
        if (Encoding.UTF8.GetByteCount(projectedTrustedInput.GetRawText()) > 768 * 1024)
            throw new ComparisonJudgeException("InputLimit");

        // Translate persisted data before handing it to the judge's typed entry point.
        return JudgeTypedAsync(Project(projectedTrustedInput), ct);
    }

    /// <summary>Runs the shared comparison judge and translates its result and failures for evaluation callers.</summary>
    public async Task<ComparisonJudgment> JudgeTypedAsync(ComparisonRequest request, CancellationToken ct = default)
    {
        var judge = new ComparisonJudge(
            chat => new LocalCustomAgent(new CustomOpenAIClient(
                chat,
                isolateHarnessFacilities: true,
                telemetryOptions: telemetryOptions)),
            client,
            instructions,
            Model,
            timeout,
            code => new ComparisonJudgeException(code));
        try
        {
            // Let the shared judge own the request and response contract; map only the finished result here.
            var result = await judge.RunAsync(request, ct);
            return new(
                result.Rating == ComparisonRating.Good ? EvaluationRating.Good : EvaluationRating.Bad,
                result.Explanation);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ComparisonJudgeException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new ComparisonJudgeException("ProviderFailure");
        }
    }

    /// <summary>Projects persisted JSON to a search, extraction, or validation comparison request.</summary>
    public static ComparisonRequest Project(JsonElement input)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            AllowDuplicateProperties = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            Converters = { new EvidenceWireConverterFactory() }
        };
        try
        {
            ComparisonRequest? result;
            // Route by the persisted envelope before deserializing against the selected request shape.
            if (input.TryGetProperty("AdditionalSuite", out var suite))
            {
                result = suite.GetString() switch
                {
                    "reconciliation" => input.Deserialize<ReconciliationComparisonRequest>(options),
                    "isolated-reconciliation" => input.Deserialize<IsolatedComparisonRequest>(options),
                    "regeneration" => input.Deserialize<RegenerationComparisonRequest>(options),
                    "guided-pair" => input.Deserialize<GuidedPairComparisonRequest>(options),
                    _ => throw new JsonException()
                };
                if (result is null || !ComparisonJudge.IsValidAdditional(result)) throw new JsonException();
            }
            else if (input.TryGetProperty("OriginalResponse", out var response))
            {
                if (response.ValueKind != JsonValueKind.Object)
                    throw new JsonException();
                result = response.TryGetProperty("claims", out _)
                    ? input.Deserialize<ExtractionComparisonRequest>(options)
                    : input.Deserialize<ValidationComparisonRequest>(options);
            }
            else
                result = input.Deserialize<SearchComparisonRequest>(options);

            if (result is SearchComparisonRequest search &&
                (string.IsNullOrWhiteSpace(search.Question) ||
                 search.Response is null ||
                 string.IsNullOrWhiteSpace(search.Response.Content)))
                throw new JsonException();

            return result ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new ComparisonJudgeException("InvalidInput");
        }
        catch (InvalidOperationException)
        {
            throw new ComparisonJudgeException("InvalidInput");
        }
    }

    /// <summary>Disposes the chat client only if this judge owns it.</summary>
    public void Dispose()
    {
        if (ownsClient)
        {
            ownsClient = false;
            client.Dispose();
        }
    }
}
