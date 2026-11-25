namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>Compatibility entry point using the application's existing execution and telemetry scopes.</summary>
public class LocalCustomAgent(ICustomAgentClient _provider)
    : ProjectTimeline.AgentFramework.LocalCustomAgent(_provider, BusinessLogicAgentRunPolicy.Instance);

internal sealed class BusinessLogicAgentRunPolicy : ProjectTimeline.AgentFramework.IAgentRunPolicy
{
    internal static readonly BusinessLogicAgentRunPolicy Instance = new();

    public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> run, CancellationToken cancellationToken,
        string? agentName, string? model, string runKind, bool applyExecutionBudget) =>
        AgentTelemetry.RunAsync(
            () => applyExecutionBudget ? AgentExecutionBudget.RunAsync(run, cancellationToken) : run(cancellationToken),
            agentName, model, harness: false, runKind: runKind);
}
