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
    public string Model { get; }

    public FactEvaluationAgents(ICustomChatClient client, string model = ProjectTimeline.BusinessLogic.Agents.Framework.AgentModelPolicy.ChatModel, Func<ICustomAgent>? agentFactory = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        this.client = client;
        this.agentFactory = agentFactory;
        Model = new TimelineFactExtractionAgent(client, model).Model;
    }

    public static FactEvaluationAgents CreateOpenAI(string apiKey, string model = ProjectTimeline.BusinessLogic.Agents.Framework.AgentModelPolicy.ChatModel, HttpClient? transport = null)
        => new(new CustomOpenAIClient(apiKey, transport, isolateHarnessFacilities: true,
            telemetryOptions: new AgentTelemetryOptions(false)), model);

    public Task<FactAgentAttempt<TimelineFactExtractionOutcome>> ExtractAsync(MaterializedFactScenario scenario,
        FactAttemptCapture? capture = null, CancellationToken ct = default) => RunAsync(
            (factory, token) => new TimelineFactExtractionAgent(client, Model, factory).ExtractOutcomeAsync(scenario.Source, token), capture, ct);

    public Task<FactAgentAttempt<TimelineFactVerificationOutcome>> VerifyAsync(MaterializedFactScenario scenario,
        FactAttemptCapture? capture = null, CancellationToken ct = default) => RunAsync(
            (factory, token) => new TimelineFactSemanticVerifierAgent(client, Model, factory)
                .VerifyOutcomeAsync(scenario.Source, scenario.Candidates, token), capture, ct);

    private async Task<FactAgentAttempt<TOutcome>> RunAsync<TOutcome>(
        Func<Func<ICustomAgent>, CancellationToken, Task<TOutcome>> run, FactAttemptCapture? capture, CancellationToken ct) where TOutcome : class
    {
        var state = capture ?? new FactAttemptCapture();
        state.Snapshot = new(FactCaptureStage.NoResponse, 0, null, false);
        ct.ThrowIfCancellationRequested();
        ICustomAgent CreateAgent()
        {
            // Sanitize below native SDK tracing as well as above the public attempt boundary.
            // Content=false alone does not suppress native exception messages/events.
            var inner = agentFactory is not null ? agentFactory() : new LocalCustomAgent(
                new CustomOpenAIClient(new SanitizedChatClient(client.GetChatClient(Model)), isolateHarnessFacilities: true,
                    telemetryOptions: new AgentTelemetryOptions(false)));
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

    private sealed class SanitizedChatClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            try { return await base.GetResponseAsync(messages, options, cancellationToken); }
            catch (TimelineFactProviderException) { throw; }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            { throw new OperationCanceledException(cancellationToken); }
            catch (OperationCanceledException) { throw new TimelineFactProviderException("Timeout"); }
            catch (ClientResultException error)
            { throw new TimelineFactProviderException(error.Status == 429 ? "RateLimited" : "Unavailable"); }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            { throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope"); }
            catch (Exception) { throw new TimelineFactProviderException("Unavailable"); }
        }
    }
}
