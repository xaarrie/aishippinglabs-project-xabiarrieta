using System.Diagnostics;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Trace;
using ProjectTimeline.UI.WebApi;

namespace ProjectTimeline.JudgeTestRunner;

/// <summary>Owns the runner's optional trace provider for exactly one command.</summary>
internal sealed class RunnerTelemetry : IDisposable
{
    private static readonly ActivitySource Source = new(LogfireTelemetry.RunnerSourceName);
    private readonly IHost? host;
    private readonly TracerProvider? provider;

    internal AgentTelemetryOptions Policy { get; }

    private RunnerTelemetry(IHost? host, TracerProvider? provider, AgentTelemetryOptions policy)
    { this.host = host; this.provider = provider; Policy = policy; }

    internal static RunnerTelemetry Start(Func<string, string?> lookup, Func<HttpMessageHandler>? transport = null)
    {
        var environment = lookup("DOTNET_ENVIRONMENT") ?? Environments.Production;
        var captureSetting = lookup("Logfire__CaptureAgentContent");
        var capture = true;
        if (captureSetting is not null && !bool.TryParse(captureSetting, out capture))
            throw new InvalidOperationException("Invalid agent content capture setting.");
        var policy = new AgentTelemetryOptions(string.Equals(environment, Environments.Development, StringComparison.OrdinalIgnoreCase) && capture);
        var endpoint = lookup("Logfire__Endpoint");
        var token = lookup("Logfire__Token");
        if (string.IsNullOrWhiteSpace(endpoint) && string.IsNullOrWhiteSpace(token)) return new(null, null, policy);
        if (transport is not null && !string.Equals(environment, Environments.Development, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Synthetic transport requires Development.");
        var serviceName = lookup("Logfire__ServiceName") ?? "ProjectTimeline.JudgeTestRunner";
        var openAiKey = lookup("OPENAI_API_KEY");
        var connection = lookup("ConnectionStrings__ProjectTimeline");
        if (serviceName.Length is 0 or > 128 || serviceName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))
            || (!string.IsNullOrEmpty(token) && serviceName.Contains(token, StringComparison.Ordinal))
            || (!string.IsNullOrEmpty(openAiKey) && serviceName.Contains(openAiKey, StringComparison.Ordinal))
            || (!string.IsNullOrEmpty(connection) && serviceName.Contains(connection, StringComparison.Ordinal)))
            throw new InvalidOperationException("Invalid Logfire service name.");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Logfire:Endpoint"] = endpoint,
            ["Logfire:Token"] = token,
            ["Logfire:ServiceName"] = serviceName,
            ["Logfire:CaptureAgentContent"] = policy.CaptureAgentContent.ToString(),
            ["OPENAI_API_KEY"] = openAiKey,
            ["ConnectionStrings:ProjectTimeline"] = connection
        }).Build();
        LogfireDevelopmentStartup.Configure(environment);
        var host = new HostBuilder().UseEnvironment(environment)
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton(policy);
                if (transport is not null) services.AddSingleton(new LogfireDevelopmentTransport(transport));
                services.AddLogfireTelemetry(configuration, context.HostingEnvironment, runnerOnly: true);
            }).Build();
        try { return new(host, host.Services.GetRequiredService<TracerProvider>(), policy); }
        catch { host.Dispose(); throw; }
    }

    internal static Activity? Run()
    {
        var activity = Source.StartActivity("judge.run");
        activity?.SetTag("judge.run.id", Guid.NewGuid().ToString("N"));
        return activity;
    }
    internal static Activity? Suite(string suite)
    {
        var activity = Source.StartActivity("judge.suite");
        activity?.SetTag("judge.suite", suite);
        return activity;
    }
    internal static Activity? Case(int number)
    {
        var activity = Source.StartActivity("judge.case");
        activity?.SetTag("judge.case.number", number);
        return activity;
    }
    internal static Activity? Phase(string phase)
    {
        var activity = Source.StartActivity("judge.phase");
        activity?.SetTag("judge.phase", phase);
        return activity;
    }
    internal static void Summary(int published, int failures)
    {
        var activity = Activity.Current;
        if (activity?.Source.Name != LogfireTelemetry.RunnerSourceName || activity.OperationName != "judge.suite") return;
        activity.SetTag("judge.published", published);
        activity.SetTag("judge.failures", failures);
    }
    public void Dispose()
    {
        try { provider?.ForceFlush(5000); }
        catch { /* Telemetry must not change the command's result. */ }
        try { host?.Dispose(); }
        catch { /* Telemetry must not change the command's result. */ }
    }
}
