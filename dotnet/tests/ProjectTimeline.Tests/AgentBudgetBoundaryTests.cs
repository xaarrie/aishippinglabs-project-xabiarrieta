using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks the separation between the shared agent runtime and its business-layer policy.</summary>
public sealed class AgentBudgetBoundaryTests
{
    /// <summary>Pins the legacy constructor's named argument for existing callers.</summary>
    [Fact]
    public void Compatibility_constructor_preserves_named_provider_argument()
    {
        var agent = new LocalCustomAgent(_provider: null!);

        Assert.IsAssignableFrom<ICustomAgent>(agent);
    }

    /// <summary>Verifies that the business agent inherits the neutral runtime without a reverse assembly dependency.</summary>
    [Fact]
    public void Business_logic_agent_reuses_the_neutral_runtime()
    {
        var runtime = typeof(ICustomAgent).Assembly.GetType("ProjectTimeline.AgentFramework.LocalCustomAgent");
        Assert.NotNull(runtime);
        Assert.True(runtime.IsAssignableFrom(typeof(LocalCustomAgent)));
        Assert.DoesNotContain(runtime.Assembly.GetReferencedAssemblies(), reference => reference.Name == "ProjectTimeline.BusinessLogic");
    }

    /// <summary>Verifies that the injected policy sees uninitialized, text, and typed run attempts.</summary>
    [Fact]
    public async Task Neutral_runtime_uses_the_supplied_policy_for_text_and_typed_runs()
    {
        var chat = new NativeAgentIntegrationTests.Chat(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "{\"Value\":\"ok\"}")));
        var policy = new RecordingPolicy();
        var agent = new ProjectTimeline.AgentFramework.LocalCustomAgent(new CustomOpenAIClient(chat, true), policy);
        var uninitialized = await Assert.ThrowsAsync<Exception>(() => agent.RunAsync("input"));
        Assert.Equal("agent cannot be null", uninitialized.Message);

        // Compare the initialized overloads against the pre-initialization policy call.
        agent.Init("neutral-test", "offline", "Return a result.", []);
        var text = await agent.RunAsync("input");
        var typed = await agent.RunAsync<AgentResearchExecutionTests.Result>("input");
        Assert.Contains("ok", text.Text);
        Assert.Equal("ok", typed.Result.Value);
        Assert.Equal(new[] { ("text", true), ("text", true), ("typed", true) }, policy.Runs);
        Assert.All(policy.Names, item => Assert.Equal(("neutral-test", "offline"), item));
    }

    /// <summary>Records policy inputs while invoking the supplied run without additional restrictions.</summary>
    private sealed class RecordingPolicy : ProjectTimeline.AgentFramework.IAgentRunPolicy
    {
        /// <summary>Gets the run kind and budget flag for each attempt.</summary>
        internal List<(string, bool)> Runs { get; } = [];

        /// <summary>Gets the name and model for attempts with a named agent.</summary>
        internal List<(string?, string?)> Names { get; } = [];

        /// <summary>Captures the policy inputs before forwarding the original cancellation token.</summary>
        public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> run, CancellationToken cancellationToken,
            string? agentName, string? model, string runKind, bool applyExecutionBudget)
        {
            Runs.Add((runKind, applyExecutionBudget));
            if (agentName is not null)
                Names.Add((agentName, model));

            return run(cancellationToken);
        }
    }

    /// <summary>Checks that portable contracts live in the framework rather than the judge or business assemblies.</summary>
    [Fact]
    public void Generic_agent_contracts_are_in_a_neutral_assembly()
    {
        var assembly = typeof(ICustomAgent).Assembly;
        Assert.Equal("ProjectTimeline.AgentFramework", assembly.GetName().Name);
        Assert.Same(assembly, typeof(ICustomAgentClient).Assembly);
        Assert.Same(assembly, typeof(StructuredAgentRunOptions).Assembly);
        Assert.Same(assembly, typeof(FunctionCall).Assembly);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => reference.Name == "ProjectTimeline.BusinessLogic");
        Assert.NotSame(assembly, typeof(JudgeAgent).Assembly);
    }
}
