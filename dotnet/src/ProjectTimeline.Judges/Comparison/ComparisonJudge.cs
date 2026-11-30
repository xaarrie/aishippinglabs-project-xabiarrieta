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
/// <param name="agentFactory">Creates an agent around the admission-wrapped chat client.</param>
/// <param name="client">The underlying chat client.</param>
/// <param name="instructions">The comparison rubric passed to the agent.</param>
/// <param name="model">The chat model selected by the caller.</param>
/// <param name="timeout">The time budget for the judge call after input preparation.</param>
/// <param name="error">Translates stable judge failure codes into exceptions.</param>
public sealed class ComparisonJudge(
    Func<IChatClient, ICustomAgent> agentFactory,
    IChatClient client,
    string instructions,
    string model,
    TimeSpan timeout,
    Func<string, Exception> error)
{
    /// <summary>Serializes an allowed comparison case, enforces its byte and time limits, and returns an admitted rating.</summary>
    public async Task<ComparisonResponse> RunAsync(ComparisonRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (request is not (SearchComparisonRequest or ExtractionComparisonRequest or ValidationComparisonRequest)
            && !IsValidAdditional(request))
            throw error("InvalidInput");

        // Serialize the concrete case so the base request type cannot hide case-specific fields.
        var message = JsonSerializer.Serialize(request, request.GetType(), new JsonSerializerOptions
        {
            // Keep Unicode as UTF-8 so the final byte limit measures the actual transmitted text.
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = request is SearchComparisonRequest
                ? JsonIgnoreCondition.WhenWritingNull
                : JsonIgnoreCondition.Never,
            Converters = { new EvidenceWireConverterFactory() }
        });
        if (Encoding.UTF8.GetByteCount(message) > 768 * 1024)
            throw error("InputLimit");

        // The linked token covers both caller cancellation and the judge's own time budget.
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(timeout);
        var agent = agentFactory(new AdmissionClient(client, Validate, error));
        try
        {
            agent.Init("comparisonJudge", model, instructions, []);
            var response = await agent.RunAsync<ComparisonResponse>(message, Options(), lifetime.Token)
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

    /// <summary>Checks that additional cases bind authored evidence, runtime evidence, and admitted responses.</summary>
    public static bool IsValidAdditional(ComparisonRequest request)
    {
        static bool Text(string? value) => !string.IsNullOrWhiteSpace(value);
        static bool Decision(AdditionalDecision? answer, HashSet<Guid> known, bool clarification)
        {
            if (answer is null || answer.RelatedIds is null || answer.RelatedIds.Distinct().Count() != answer.RelatedIds.Count ||
                answer.RelatedIds.Any(id => !known.Contains(id))) return false;
            var invalidations = answer.Invalidations ?? [];
            if (invalidations.Any(i => i is null || !known.Contains(i.FactId) || !Text(i.Reason)) ||
                invalidations.Select(i => i.FactId).Distinct().Count() != invalidations.Count) return false;
            return answer.State switch
            {
                "Accepted" => answer.Reason is null && answer.RelatedIds.Count == 0 && (clarification || invalidations.Count == 0),
                "Conflict" => Text(answer.Reason) && invalidations.Count == 0,
                _ => false
            };
        }
        try
        {
            switch (request)
            {
                case ReconciliationComparisonRequest x:
                    return x.AdditionalSuite == "reconciliation" && Text(x.Question) && x.Expected is not null &&
                        x.Authored is not null && x.Runtime is not null && x.Authored.Candidate is not null &&
                        x.Authored.Candidate.Id != Guid.Empty && x.Authored.Candidate == x.Runtime.Candidate &&
                        Text(x.Authored.InputId) && Text(x.Runtime.InputId) && x.Authored.EffectiveAccepted is not null &&
                        x.Runtime.EffectiveAccepted is not null && x.Authored.EffectiveAccepted.SequenceEqual(x.Runtime.EffectiveAccepted) &&
                        x.Runtime.EffectiveAccepted.All(f => f is not null && f.Id != Guid.Empty && f.Id != x.Runtime.Candidate.Id) &&
                        x.Runtime.EffectiveAccepted.Select(f => f.Id).Distinct().Count() == x.Runtime.EffectiveAccepted.Count &&
                        x.Binding is null && (x.EmittedFacts is null || x.EmittedFacts.Count == 0) &&
                        Decision(x.Response, x.Runtime.EffectiveAccepted.Select(f => f.Id).ToHashSet(), false);
                case IsolatedComparisonRequest x:
                    return x.AdditionalSuite == "isolated-reconciliation" && Text(x.Question) && x.Expected is not null &&
                        x.Authored is not null && x.Runtime is not null && x.Authored.Candidate is not null &&
                        x.Authored.Candidate.Id != Guid.Empty && x.Authored.Candidate == x.Runtime.Candidate &&
                        x.Authored.Clarification == x.Runtime.Clarification && Text(x.Authored.InputId) && Text(x.Runtime.InputId) &&
                        x.Binding is null && x.EmittedFacts is not null &&
                        x.EmittedFacts.All(f => f is not null && f.Id != Guid.Empty && Text(f.Claim)) &&
                        x.EmittedFacts.Select(f => f.Id).Distinct().Count() == x.EmittedFacts.Count &&
                        Decision(x.Response, x.EmittedFacts.Select(f => f.Id).ToHashSet(), x.Runtime.Clarification);
                case RegenerationComparisonRequest x:
                    return x.AdditionalSuite == "regeneration" && Text(x.Question) && x.Expected is not null &&
                        x.Authored is not null && x.Runtime is not null && x.Authored.Candidate is not null &&
                        x.Authored.Candidate.Id != Guid.Empty && x.Authored.Candidate == x.Runtime.Candidate &&
                        (x.Expected.CandidateId is null || x.Expected.CandidateId == x.Authored.Candidate.Id) &&
                        (x.ProposedResponse is null || (x.ProposedResponse.Fact is not null &&
                            x.ProposedResponse.InputId == x.Authored.InputId &&
                            Guid.TryParse(x.ProposedResponse.CandidateId, out var proposedId) && proposedId == x.Authored.Candidate.Id)) &&
                        (x.Expected.Admitted is null || x.ProposedResponse is not null) &&
                        Text(x.Authored.InputId) && Text(x.Runtime.InputId) && x.Authored.Source is not null &&
                        x.Authored.Source == x.Runtime.Source && x.Authored.Explanation == x.Runtime.Explanation &&
                        x.Binding is null && (x.EmittedFacts is null || x.EmittedFacts.Count == 0) && x.Response is not null &&
                        Text(x.Response.Claim) && Text(x.Response.SourceQuote) && Text(x.Response.EntityKey) && Text(x.Response.EntityType) &&
                        (x.Response.SourceKind == "Entry" &&
                            ((x.Runtime.Source.Title?.Contains(x.Response.SourceQuote, StringComparison.Ordinal) ?? false) ||
                             (x.Runtime.Source.Content?.Contains(x.Response.SourceQuote, StringComparison.Ordinal) ?? false)) ||
                         x.Response.SourceKind == "Clarification" &&
                            ((x.Runtime.Explanation?.Contains(x.Response.SourceQuote, StringComparison.Ordinal) ?? false) ||
                             x.Runtime.Candidate.SourceKind == "Clarification" &&
                             (x.Runtime.Candidate.SourceQuote?.Contains(x.Response.SourceQuote, StringComparison.Ordinal) ?? false)));
                case GuidedPairComparisonRequest x:
                    return x.AdditionalSuite == "guided-pair" && Text(x.Question) && x.Expected is not null && x.Response is not null &&
                        x.Response.State is "Compatible" or "Conflict" or "Unresolved" && Text(x.Response.Rationale) &&
                        x.Authored is not null && x.Runtime is not null && Text(x.Authored.InputId) && Text(x.Runtime.InputId) &&
                        x.Authored.Pair?.Left is not null && x.Authored.Pair.Right is not null && x.Runtime.Pair?.Left is not null &&
                        x.Runtime.Pair.Right is not null && x.Authored.Pair.SourceView is not null && x.Runtime.Pair.SourceView is not null &&
                        x.Authored.Pair.SourceView.AnchorId != Guid.Empty && x.Authored.Pair.SourceView.ViewId != Guid.Empty && x.Authored.Pair.SourceView.Version >= 0 &&
                        x.Runtime.Pair.SourceView.AnchorId != Guid.Empty && x.Runtime.Pair.SourceView.ViewId != Guid.Empty && x.Runtime.Pair.SourceView.Version >= 0 &&
                        x.Authored.Left is not null && x.Authored.Right is not null && x.Authored.Left == x.Runtime.Left && x.Authored.Right == x.Runtime.Right &&
                        x.Binding is not null && x.Binding.AuthoredLeftId != Guid.Empty && x.Binding.AuthoredRightId != Guid.Empty &&
                        x.Binding.RuntimeLeftId != Guid.Empty && x.Binding.RuntimeRightId != Guid.Empty &&
                        x.Binding.AuthoredLeftId != x.Binding.AuthoredRightId && x.Binding.RuntimeLeftId != x.Binding.RuntimeRightId &&
                        x.Binding.AuthoredLeftId == x.Authored.Pair.Left.Value && x.Binding.AuthoredRightId == x.Authored.Pair.Right.Value &&
                        x.Binding.RuntimeLeftId == x.Runtime.Pair.Left.Value && x.Binding.RuntimeRightId == x.Runtime.Pair.Right.Value &&
                        x.Authored.Pair.Left.SessionId != Guid.Empty && x.Authored.Pair.Left.SessionId == x.Authored.Pair.Right.SessionId &&
                        x.Runtime.Pair.Left.SessionId != Guid.Empty && x.Runtime.Pair.Left.SessionId == x.Runtime.Pair.Right.SessionId &&
                        (x.EmittedFacts is null || x.EmittedFacts.Count == 0);
                default: return false;
            }
        }
        catch (Exception ex) when (ex is NullReferenceException or ArgumentException) { return false; }
    }

    /// <summary>Configures the strict provider schema and the local structured response parser.</summary>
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

    /// <summary>Rejects unsafe or incomplete provider envelopes before validating the response body.</summary>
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

        // Inspect the body independently of the agent's later typed deserialization.
        _ = ComparisonResponseContract.Parse(response.Text, error);
    }

    /// <summary>Performs admission below the SDK's tool layer and native tracing, before they see provider errors.</summary>
    /// <param name="inner">The chat client that calls the provider.</param>
    /// <param name="validate">Checks the provider response before it can reach the agent.</param>
    /// <param name="error">Creates sanitized failures from stable codes.</param>
    private sealed class AdmissionClient(IChatClient inner, Action<ChatResponse> validate, Func<string, Exception> error)
        : DelegatingChatClient(inner)
    {
        /// <summary>Translates provider failures and returns only a response that passes admission.</summary>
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
