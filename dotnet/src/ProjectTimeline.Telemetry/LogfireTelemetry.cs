using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Opt-in, host-owned export of minimal HTTP roots and safe framework run spans.</summary>
public static class LogfireTelemetry
{
    /// <summary>Activity source for managed judge runner spans.</summary>
    public const string RunnerSourceName = "ProjectTimeline.Judges.Runner";
    /// <summary>Registers the shared capture policy and enables OTLP tracing only with valid Logfire settings.</summary>
    public static IServiceCollection AddLogfireTelemetry(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment? environment = null)
        => AddLogfireTelemetry(services, configuration, environment, runnerOnly: false);

    /// <summary>Registers tracing with optional runner-only source selection.</summary>
    public static IServiceCollection AddLogfireTelemetry(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment? environment, bool runnerOnly)
    {
        var endpointSetting = configuration["Logfire:Endpoint"];
        var token = configuration["Logfire:Token"];
        var hasEndpoint = !string.IsNullOrWhiteSpace(endpointSetting);
        var hasToken = !string.IsNullOrWhiteSpace(token);
        if (!hasEndpoint && !hasToken)
            return services.AddAgentTelemetryOptions(configuration);
        if (!hasEndpoint || !hasToken)
            throw new InvalidOperationException("Configure both Logfire:Endpoint and Logfire:Token to enable agent tracing.");

        // Validate before registering anything, and never include supplied values in errors.
        if (!Uri.TryCreate(endpointSetting, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeHttps
            || endpoint.Host is not ("logfire-eu.pydantic.dev" or "logfire-us.pydantic.dev")
            || !endpoint.IsDefaultPort
            || endpoint.AbsolutePath != "/v1/traces"
            || endpoint.UserInfo.Length != 0
            || endpoint.Query.Length != 0
            || endpoint.Fragment.Length != 0)
            throw new InvalidOperationException("Logfire:Endpoint must be an EU or US Logfire HTTPS endpoint ending in /v1/traces, without credentials, query or fragment.");

        // OTLP headers use comma-separated key=value syntax. Accept a raw write token only.
        if (token!.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')))
            throw new InvalidOperationException("Logfire:Token must be a write token containing only ASCII letters, digits, underscores, hyphens or dots; do not add Bearer.");

        services.AddAgentTelemetryOptions(configuration);
        var serviceName = configuration["Logfire:ServiceName"];
        if (string.IsNullOrWhiteSpace(serviceName))
            serviceName = "ProjectTimeline.WebApi";

        var development = environment?.IsDevelopment() == true
            ? new LogfireDevelopmentContentSanitizer(configuration) : null;
        if (development is not null)
            services.TryAddSingleton<LogfireDevelopmentClientOwner>();

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                if (development is not null)
                    tracing.SetSampler(new AlwaysOnSampler());
                tracing.AddSource(RunnerSourceName, AgentTelemetry.SourceName, AgentTelemetry.NativeSourceName);
                if (!runnerOnly)
                    tracing.AddAspNetCoreInstrumentation(options =>
                        {
                            options.RecordException = development is not null;
                            options.EnableAspNetCoreSignalRSupport = false;
                            options.EnableRazorComponentsSupport = false;
                            if (development is null) options.EnrichWithHttpRequest = LogfireHttpPrivacyProcessor.CaptureMethod;
                        });
                tracing.AddProcessor(new LogfireRunnerPrivacyProcessor());
                if (development is not null)
                {
                    tracing.AddProcessor(sp =>
                    {
                        var options = new OtlpExporterOptions
                        {
                            Endpoint = endpoint,
                            Protocol = OtlpExportProtocol.HttpProtobuf,
                            Headers = $"Authorization={token}",
                            HttpClientFactory = () => sp.GetRequiredService<LogfireDevelopmentClientOwner>().Create(() =>
                                new LogfireDevelopmentOtlpHandler(configuration,
                                    sp.GetService<LogfireDevelopmentTransport>()?.CreateHandler() ?? new HttpClientHandler(),
                                    sp.GetService<ILogger<LogfireDevelopmentOtlpHandler>>()))
                        };
                        return new BatchActivityExportProcessor(new OtlpTraceExporter(options));
                    });
                }
                else
                {
                    tracing.AddProcessor(new LogfireHttpPrivacyProcessor())
                        .AddProcessor(sp => new LogfireAgentPrivacyProcessor(sp.GetRequiredService<AgentTelemetryOptions>()))
                        .AddOtlpExporter(options =>
                        {
                            options.Endpoint = endpoint;
                            options.Protocol = OtlpExportProtocol.HttpProtobuf;
                            options.Headers = $"Authorization={token}";
                        });
                }
            });
        return services;
    }

    /// <summary>Registers one shared capture-policy snapshot without enabling an exporter or listener.</summary>
    internal static IServiceCollection AddAgentTelemetryOptions(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Preserve the first registration so agent factories and the export boundary share the same policy.
        services.TryAddSingleton(new AgentTelemetryOptions(configuration.GetValue("Logfire:CaptureAgentContent", true)));
        return services;
    }
}
