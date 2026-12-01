using System.Text.Json;
using Microsoft.Extensions.AI;
using System.ClientModel;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Individual production calls only; injected clients, factories and HTTP transports remain caller-owned.</summary>
public sealed class FactEvaluationAgents
{
    private readonly ICustomChatClient client;
    private readonly Func<ICustomAgent>? agentFactory;
    private readonly AgentTelemetryOptions telemetryOptions;

    /// <summary>Gets the model selected by the production extraction agent.</summary>
    public string Model { get; }

    /// <summary>Configures the production model and optional caller-owned agent factory.</summary>
    public FactEvaluationAgents(
        ICustomChatClient client,
        string model = ProjectTimeline.BusinessLogic.Agents.Framework.AgentModelPolicy.ChatModel,
        Func<ICustomAgent>? agentFactory = null, AgentTelemetryOptions? telemetryOptions = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        this.client = client;
        this.agentFactory = agentFactory;
        this.telemetryOptions = telemetryOptions ?? new(false);
        Model = new TimelineFactExtractionAgent(client, model).Model;
    }

    /// <summary>Creates an isolated OpenAI-backed instance; content capture is off unless explicitly supplied.</summary>
    public static FactEvaluationAgents CreateOpenAI(
        string apiKey,
        string model = ProjectTimeline.BusinessLogic.Agents.Framework.AgentModelPolicy.ChatModel,
        HttpClient? transport = null, AgentTelemetryOptions? telemetryOptions = null)
        => new(new CustomOpenAIClient(apiKey, transport, isolateHarnessFacilities: true,
            telemetryOptions: telemetryOptions ?? new(false)), model, telemetryOptions: telemetryOptions);

    /// <summary>Runs production extraction once against the materialized source.</summary>
    public Task<FactAgentAttempt<TimelineFactExtractionOutcome>> ExtractAsync(MaterializedFactScenario scenario,
        FactAttemptCapture? capture = null, CancellationToken ct = default) => RunAsync(
            (factory, token) => new TimelineFactExtractionAgent(client, Model, factory).ExtractOutcomeAsync(scenario.Source, token), capture, ct);

    /// <summary>Runs production verification once against the source and seeded candidates.</summary>
    public Task<FactAgentAttempt<TimelineFactVerificationOutcome>> VerifyAsync(MaterializedFactScenario scenario,
        FactAttemptCapture? capture = null, CancellationToken ct = default) => RunAsync(
            (factory, token) => new TimelineFactSemanticVerifierAgent(client, Model, factory)
                .VerifyOutcomeAsync(scenario.Source, scenario.Candidates, token), capture, ct);

    /// <summary>Runs the production operation with capture and translates sanitized provider failures.</summary>
    private async Task<FactAgentAttempt<TOutcome>> RunAsync<TOutcome>(
        Func<Func<ICustomAgent>, CancellationToken, Task<TOutcome>> run,
        FactAttemptCapture? capture,
        CancellationToken ct) where TOutcome : class
    {
        var state = capture ?? new FactAttemptCapture();
        state.Snapshot = new(FactCaptureStage.NoResponse, 0, null, false);
        ct.ThrowIfCancellationRequested();

        // Give production a factory that attaches this invocation's capture state.
        ICustomAgent CreateAgent()
        {
            // Sanitize below native SDK tracing as well as above the public attempt boundary.
            // Content=false alone does not suppress native exception messages/events.
            var inner = agentFactory is not null ? agentFactory() : new LocalCustomAgent(
                new CustomOpenAIClient(new SanitizedChatClient(client.GetChatClient(Model)), isolateHarnessFacilities: true,
                    telemetryOptions: telemetryOptions));
            return new CapturingStructuredAgent(inner, state);
        }

        try
        {
            var outcome = await run(CreateAgent, ct);
            ct.ThrowIfCancellationRequested();
            return FactAgentAttempts.Complete(outcome, state.Snapshot, null);
        }
        catch (TimelineFactProviderException error)
        {
            ct.ThrowIfCancellationRequested();
            return FactAgentAttempts.Complete<TOutcome>(null, state.Snapshot, new(error));
        }
        // Caller cancellation intentionally propagates natively. The supplied state remains readable.
    }

    /// <summary>Replaces provider exception details with the fact runner's closed failure codes.</summary>
    /// <param name="inner">The chat client making the provider request.</param>
    private sealed class SanitizedChatClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        /// <summary>Forwards the request while distinguishing cancellation from provider timeouts.</summary>
        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                return await base.GetResponseAsync(messages, options, cancellationToken);
            }
            catch (TimelineFactProviderException)
            {
                throw;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw new TimelineFactProviderException("Timeout");
            }
            catch (ClientResultException error)
            {
                throw new TimelineFactProviderException(error.Status == 429 ? "RateLimited" : "Unavailable");
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
            }
            catch (Exception)
            {
                throw new TimelineFactProviderException("Unavailable");
            }
        }
    }
}
