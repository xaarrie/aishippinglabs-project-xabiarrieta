using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Exporter;
using OpenTelemetry.Trace;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.UI.WebApi;
using Xunit;
using static ProjectTimeline.Tests.LogfireTelemetryTests;

namespace ProjectTimeline.Tests;

/// <summary>Exercises Development trace fidelity at the offline serialized exporter boundary.</summary>
[Collection(AgentTelemetryCollection.Name)]
public sealed class LogfireDevelopmentTraceTests
{
    private static ProcessStartInfo ChildTest(string filter, [CallerFilePath] string source = "")
    {
        var project = Path.Combine(Path.GetDirectoryName(source)!, "ProjectTimeline.Tests.csproj");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[] { "test", project, "--no-build", "--no-restore", "--filter", filter, "--results-directory", Path.GetTempPath() }) start.ArgumentList.Add(arg);
        var artifacts = typeof(LogfireDevelopmentTraceTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "TestArtifactsPath")?.Value;
        if (!string.IsNullOrEmpty(artifacts)) { start.ArgumentList.Add("--artifacts-path"); start.ArgumentList.Add(artifacts); }
        return start;
    }

    [Fact]
    public async Task Development_http_route_and_event_are_exported_offline()
    {
        using var handler = new CaptureHandler();
        using var host = await new HostBuilder().UseEnvironment(Environments.Development)
            .ConfigureWebHost(web => web.UseTestServer().ConfigureServices((context, services) =>
            {
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Logfire:Endpoint"] = "https://logfire-eu.pydantic.dev/v1/traces",
                    ["Logfire:Token"] = "pylf_v1_dummy_offline_only"
                }).Build();
                services.AddRouting(); services.AddSingleton(new LogfireDevelopmentTransport(() => handler));
                services.AddLogfireTelemetry(config, context.HostingEnvironment);
            }).Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints => endpoints.MapGet("/synthetic/{id}", async context =>
                {
                    Activity.Current!.AddEvent(new ActivityEvent("synthetic-http-event"));
                    await context.Response.WriteAsync("ok");
                }));
            })).StartAsync();
        using var client = host.GetTestClient();
        using var response = await client.GetAsync("/synthetic/42");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush(10000));
        var spans = handler.Requests.SelectMany(request => Messages(request.Body, 1))
            .SelectMany(resource => Messages(resource, 2)).SelectMany(scope => Messages(scope, 2)).ToArray();
        var span = Assert.Single(spans);
        Assert.Contains("synthetic", Text(span, 5));
        Assert.Contains(Messages(span, 11), e => Text(e, 2) == "synthetic-http-event");
        Assert.Contains(Messages(span, 9), tag => Text(tag, 1) == "http.response.status_code");
        Assert.Contains(Messages(span, 9), tag => Text(tag, 1) == "http.route");
    }

    [Fact]
    public async Task Production_startup_does_not_change_limit_environment()
    {
        if (Environment.GetEnvironmentVariable("LOGFIRE_PRODUCTION_CHILD") == "1")
        {
            LogfireDevelopmentStartup.Configure(Environments.Production);
            Assert.Equal("7", Environment.GetEnvironmentVariable("OTEL_SPAN_ATTRIBUTE_COUNT_LIMIT"));
            return;
        }
        var start = ChildTest("FullyQualifiedName~Production_startup_does_not_change_limit_environment");
        start.Environment["LOGFIRE_PRODUCTION_CHILD"] = "1";
        start.Environment["OTEL_SPAN_ATTRIBUTE_COUNT_LIMIT"] = "7";
        using var child = Process.Start(start)!;
        var stdout = child.StandardOutput.ReadToEndAsync(); var stderr = child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync();
        Assert.True(child.ExitCode == 0, $"Child exit {child.ExitCode}\n{await stdout}\n{await stderr}");
    }

    [Fact]
    public async Task Development_startup_returns_only_after_all_limits_are_configured()
    {
        if (Environment.GetEnvironmentVariable("LOGFIRE_STARTUP_CONCURRENT_CHILD") != "1")
        {
            var start = ChildTest("FullyQualifiedName~Development_startup_returns_only_after_all_limits_are_configured");
            start.Environment["LOGFIRE_STARTUP_CONCURRENT_CHILD"] = "1";
            using var child = Process.Start(start)!;
            var stdout = child.StandardOutput.ReadToEndAsync(); var stderr = child.StandardError.ReadToEndAsync();
            await child.WaitForExitAsync();
            Assert.True(child.ExitCode == 0, $"Child exit {child.ExitCode}\n{await stdout}\n{await stderr}");
            return;
        }
        string[] keys = ["OTEL_ATTRIBUTE_COUNT_LIMIT", "OTEL_SPAN_ATTRIBUTE_COUNT_LIMIT", "OTEL_SPAN_EVENT_COUNT_LIMIT", "OTEL_SPAN_LINK_COUNT_LIMIT", "OTEL_EVENT_ATTRIBUTE_COUNT_LIMIT", "OTEL_LINK_ATTRIBUTE_COUNT_LIMIT", "OTEL_ATTRIBUTE_VALUE_LENGTH_LIMIT", "OTEL_SPAN_ATTRIBUTE_VALUE_LENGTH_LIMIT"];
        foreach (var key in keys) Environment.SetEnvironmentVariable(key, "3");
        using var ready = new CountdownEvent(64); using var go = new ManualResetEventSlim();
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var threads = Enumerable.Range(0, 64).Select(_ => new Thread(() =>
        {
            ready.Signal(); go.Wait();
            LogfireDevelopmentStartup.Configure(Environments.Development);
            foreach (var key in keys)
                if (Environment.GetEnvironmentVariable(key) != int.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture)) failures.Enqueue(key);
        })).ToArray();
        foreach (var thread in threads) thread.Start();
        ready.Wait(); go.Set();
        foreach (var thread in threads) thread.Join();
        Assert.Empty(failures);
    }

    [Fact]
    public async Task Development_exports_original_events_links_attributes_and_identity()
    {
        if (Environment.GetEnvironmentVariable("LOGFIRE_SYNTHETIC_CHILD") != "1")
        {
            var start = ChildTest("FullyQualifiedName~Development_exports_original_events_links_attributes_and_identity");
            start.Environment["LOGFIRE_SYNTHETIC_CHILD"] = "1";
            start.Environment["OTEL_SPAN_ATTRIBUTE_COUNT_LIMIT"] = "3";
            using var child = Process.Start(start)!;
            var stdout = child.StandardOutput.ReadToEndAsync();
            var stderr = child.StandardError.ReadToEndAsync();
            await child.WaitForExitAsync();
            Assert.True(child.ExitCode == 0, $"Child exit {child.ExitCode}\n{await stdout}\n{await stderr}");
            return;
        }
        LogfireDevelopmentStartup.Configure(Environments.Development);
        using var handler = new CaptureHandler();
        using var bypass = new CaptureHandler();
        using var host = new HostBuilder().UseEnvironment(Environments.Development).ConfigureServices((context, services) =>
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Logfire:Endpoint"] = "https://logfire-eu.pydantic.dev/v1/traces",
                ["Logfire:Token"] = "pylf_v1_dummy_offline_only"
            }).Build();
            services.AddLogfireTelemetry(config, context.HostingEnvironment);
            services.AddSingleton(new LogfireDevelopmentTransport(() => handler));
            services.PostConfigureAll<OtlpExporterOptions>(options => options.HttpClientFactory = () => new HttpClient(bypass, false));
        }).Build();
        await host.StartAsync();
        using var source = new ActivitySource(AgentTelemetry.NativeSourceName);
        ActivityTraceId traceId;
        ActivitySpanId spanId;
        var linked = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded);
        var parent = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded, isRemote: true);
        var links = Enumerable.Range(0, 150).Select(_ => new ActivityLink(linked)).ToArray();
        using (var activity = source.StartActivity("synthetic name", ActivityKind.Internal, parent, links: links))
        {
            Assert.NotNull(activity);
            traceId = activity.TraceId;
            spanId = activity.SpanId;
            for (var i = 0; i < 149; i++) activity.SetTag("synthetic." + i, i);
            activity.SetTag("synthetic.content", new string('x', 2048));
            for (var i = 0; i < 150; i++) activity.AddEvent(new ActivityEvent("synthetic event"));
        }
        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush(10000));
        var spans = handler.Requests.SelectMany(request => Messages(request.Body, 1))
            .SelectMany(resource => Messages(resource, 2)).SelectMany(scope => Messages(scope, 2)).ToArray();
        var span = Assert.Single(spans);
        Assert.Equal("synthetic name", Text(span, 5));
        Assert.Equal(Convert.FromHexString(traceId.ToHexString()), Assert.Single(Messages(span, 1)));
        Assert.Equal(Convert.FromHexString(spanId.ToHexString()), Assert.Single(Messages(span, 2)));
        Assert.Equal(Convert.FromHexString(parent.SpanId.ToHexString()), Assert.Single(Messages(span, 4)));
        Assert.Equal(150, Messages(span, 9).Count);
        Assert.Equal(150, Messages(span, 11).Count);
        Assert.Equal(150, Messages(span, 13).Count);
        Assert.Contains(Messages(span, 9), tag => Text(tag, 1) == "synthetic.content" && Text(Assert.Single(Messages(tag, 2)), 1).Length == 2048);
        Assert.Empty(bypass.Requests);
    }
}
