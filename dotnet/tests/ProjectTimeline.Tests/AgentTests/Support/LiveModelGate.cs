using Xunit;

namespace ProjectTimeline.Tests.AgentTests.Support;

/// <summary>
/// Keeps live suites and transport controls from overlapping other collections, including
/// the legacy test that temporarily clears the process credential setting.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class IsolatedAgentCollection
{
    /// <summary>Identifies the shared nonparallel xUnit collection.</summary>
    public const string Name = "Isolated optimizer evaluations";
}

/// <summary>Separates exact live-test opt-in from the later check that credentials are configured.</summary>
internal static class LiveModelGate
{
    /// <summary>Names the environment setting that controls paid live tests.</summary>
    public const string Variable = "PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS";

    /// <summary>Explains how to opt in and configure credentials without exposing any configuration value.</summary>
    public const string DisabledReason = "Live model disabled: set PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS=1 and preconfigure OPENAI_API_KEY in the environment or dedicated test User Secrets.";

    /// <summary>Returns no skip reason only for an exact value of <c>1</c>.</summary>
    public static string? SkipReason(string? gate) => gate == "1" ? null : DisabledReason;

    /// <summary>Requires a configured source without taking a key value, keeping deterministic tests credential-free.</summary>
    public static void RequireCredentials(bool configured)
    {
        if (!configured)
            throw new InvalidOperationException("Live optimizer evaluations require a preconfigured OPENAI_API_KEY in the environment or dedicated test User Secrets. No model was invoked.");
    }
}

/// <summary>Marks a single live test case without loading credentials during discovery.</summary>
public sealed class LiveModelFactAttribute : FactAttribute
{
    /// <summary>Sets the discovery skip reason from the opt-in flag alone.</summary>
    public LiveModelFactAttribute() => Skip = LiveModelGate.SkipReason(Environment.GetEnvironmentVariable(LiveModelGate.Variable));
}

/// <summary>Marks parameterized live test cases without loading credentials during discovery.</summary>
public sealed class LiveModelTheoryAttribute : TheoryAttribute
{
    /// <summary>Sets the discovery skip reason from the opt-in flag alone.</summary>
    public LiveModelTheoryAttribute() => Skip = LiveModelGate.SkipReason(Environment.GetEnvironmentVariable(LiveModelGate.Variable));
}
