using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.JudgeTestRunner;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises explicit command capture policy without exports, providers or private configuration.</summary>
[Collection(AgentTelemetryCollection.Name)]
public sealed class JudgeContentPolicyTests
{
    [Theory]
    [InlineData("Development", null, true)]
    [InlineData("Development", "true", true)]
    [InlineData("Development", "false", false)]
    [InlineData("development", null, true)]
    [InlineData("Production", null, false)]
    [InlineData("Production", "true", false)]
    [InlineData("Staging", "true", false)]
    [InlineData(null, "true", false)]
    public async Task Command_supplies_frozen_Development_only_policy_even_without_export(string? environment, string? capture, bool expected)
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        AgentTelemetryOptions? observed = null;
        var calls = 0;
        Task<int> Dispatch(string[] args, TextWriter stdout, TextWriter stderr, Func<string, string?> lookup,
            AgentTelemetryOptions policy, CancellationToken ct)
        {
            calls++; observed = policy;
            return Task.FromResult(0);
        }
        var exit = await JudgeTestRunnerCommand.RunConfiguredAsync(["extraction", "--test-id", "policy"], output, error,
            Dispatch, Dispatch, Dispatch, key => key switch
            { "DOTNET_ENVIRONMENT" => environment, "Logfire__CaptureAgentContent" => capture, _ => null });
        Assert.Equal(0, exit); Assert.Equal(1, calls);
        Assert.Equal(expected, observed!.CaptureAgentContent);
        environment = "Production"; capture = "false";
        Assert.Equal(expected, observed.CaptureAgentContent);
        Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
    }

    [Fact]
    public async Task Malformed_capture_setting_fails_before_dispatch_without_echoing_value()
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var calls = 0;
        Task<int> Dispatch(string[] args, TextWriter stdout, TextWriter stderr, Func<string, string?> lookup,
            AgentTelemetryOptions policy, CancellationToken ct) { calls++; return Task.FromResult(0); }
        var exit = await JudgeTestRunnerCommand.RunConfiguredAsync(["extraction", "--test-id", "policy"], output, error,
            Dispatch, Dispatch, Dispatch, key => key switch
            { "DOTNET_ENVIRONMENT" => "Development", "Logfire__CaptureAgentContent" => "INVALID_CAPTURE_SENTINEL", _ => null });
        Assert.Equal(2, exit); Assert.Equal(0, calls); Assert.Equal("", output.ToString());
        Assert.Equal("Suite execution failed; inspect suite output. No exception details are logged." + Environment.NewLine, error.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Search_session_keeps_the_explicit_policy_without_opening_a_database(bool? capture)
    {
        var policy = capture is null ? null : new AgentTelemetryOptions(capture.Value);
        var backend = new ProjectTimeline.SearchFactsEvaluator.ProductionBackend(
            "Host=localhost;Database=synthetic;Username=synthetic", "offline", policy);
        static AgentTelemetryOptions Stored(object instance) => Assert.Single(instance.GetType()
            .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Where(field => field.FieldType == typeof(AgentTelemetryOptions))
            .Select(field => (AgentTelemetryOptions)field.GetValue(instance)!));
        var stored = Stored(backend);
        Assert.Equal(capture ?? false, stored.CaptureAgentContent);
        if (policy is not null) Assert.Same(policy, stored);
        await using var session = backend.CreateSession(new(null, null, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), true, false));
        Assert.Same(stored, Stored(session));
    }

    [Theory]
    [InlineData("{\"Logfire\":{\"CaptureAgentContent\":false},\"profiles\":{\"test\":{\"environmentVariables\":{\"OPENAI_API_KEY\":\"offline\",\"Logfire__CaptureAgentContent\":\"true\"}}}}")]
    [InlineData("{\"Logfire\":{\"CaptureAgentContent\":false}}")]
    [InlineData("{\"Logfire\":{\"CaptureAgentContent\":\"false\"}}")]
    [InlineData("{\"profiles\":{\"test\":{\"environmentVariables\":{\"OPENAI_API_KEY\":\"offline\",\"Logfire__CaptureAgentContent\":\"false\"}}}}")]
    public void Synthetic_configuration_preserves_capture_opt_out_and_environment_precedence(string json)
    {
        var directory = Directory.CreateTempSubdirectory("judge-content-policy-");
        try
        {
            var path = Path.Combine(directory.FullName, "configuration.json");
            File.WriteAllText(path, json);
            Assert.Equal("false", RunnerConfiguration.Load(path, _ => null)("Logfire__CaptureAgentContent"));
            Assert.Equal("true", RunnerConfiguration.Load(path, key => key == "Logfire__CaptureAgentContent" ? "true" : null)("Logfire__CaptureAgentContent"));
        }
        finally { directory.Delete(recursive: true); }
    }
}
