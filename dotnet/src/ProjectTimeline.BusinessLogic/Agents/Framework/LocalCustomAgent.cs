namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Compatibility entry point using the application's existing execution and telemetry scopes.</summary>
/// <param name="_provider">Factory for the underlying SDK agent.</param>
public class LocalCustomAgent(ICustomAgentClient _provider)
    : ProjectTimeline.AgentFramework.LocalCustomAgent(_provider, BusinessLogicAgentRunPolicy.Instance);

/// <summary>Adapts the framework's run hooks to this application's telemetry and execution budget.</summary>
internal sealed class BusinessLogicAgentRunPolicy : ProjectTimeline.AgentFramework.IAgentRunPolicy
{
    internal static readonly BusinessLogicAgentRunPolicy Instance = new();

    /// <summary>Traces the run and applies the ambient execution budget when requested.</summary>
    public Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> run,
        CancellationToken cancellationToken,
        string? agentName,
        string? model,
        string runKind,
        bool applyExecutionBudget) =>
        // Keep the execution budget inside the trace so limit failures are recorded as run outcomes.
        AgentTelemetry.RunAsync(
            () => applyExecutionBudget ? AgentExecutionBudget.RunAsync(run, cancellationToken) : run(cancellationToken),
            agentName, model, harness: false, runKind: runKind);
}
