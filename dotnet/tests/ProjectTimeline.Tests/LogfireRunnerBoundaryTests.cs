using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Trace;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

[Collection(AgentTelemetryCollection.Name)]
public sealed class LogfireRunnerBoundaryTests
{
    [Fact]
    public async Task RunnerOnlyExportsActualFrameworkAndNativeSourcesBeneathRunner()
    {
        using var sink = new Sink(); using var host = Build(sink);
        await host.StartAsync();
        using var runner = new ActivitySource(LogfireTelemetry.RunnerSourceName);
        using var framework = new ActivitySource(AgentTelemetry.SourceName);
        using var native = new ActivitySource(AgentTelemetry.NativeSourceName);
        using (var run = runner.StartActivity("judge.run"))
        {
            Assert.NotNull(run);
            using var agent = framework.StartActivity("agent.run");
            Assert.NotNull(agent);
            using var tool = native.StartActivity("execute_tool");
            Assert.NotNull(tool);
            tool.SetTag("gen_ai.operation.name", "execute_tool");
        }
        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush(10000));
        var spans = sink.Spans();
        var root = Assert.Single(spans, s => s.Name == "judge.run");
        var child = Assert.Single(spans, s => s.Name == "agent.run");
        var toolSpan = Assert.Single(spans, s => s.Name == "execute_tool");
        Assert.Equal(root.TraceId, child.TraceId); Assert.Equal(root.SpanId, child.ParentSpanId);
        Assert.Equal(root.TraceId, toolSpan.TraceId); Assert.Equal(child.SpanId, toolSpan.ParentSpanId);
    }

    [Fact]
    public async Task RunnerBudgetEventsAdmitEveryDefinedKindWithItsOwnUnitAndRejectInvalidValues()
    {
        using var sink = new Sink(); using var host = Build(sink);
        await host.StartAsync();
        using var runner = new ActivitySource(LogfireTelemetry.RunnerSourceName);
        foreach (var kind in Enum.GetValues<TimelineFactBudgetKind>())
        {
            using var span = runner.StartActivity("judge.phase"); Assert.NotNull(span);
            var diagnostic = new TimelineFactBudgetDiagnostic(kind, null, 1, null);
            span.SetTag("judge.phase", "capture");
            span.AddEvent(Event(kind.ToString(), diagnostic.Unit));
        }
        foreach (var (kind, unit) in new[] { ("9999", "attempts"), ("unknown-private", "bytes"), ("RawToolCalls", "bytes") })
        {
            using var span = runner.StartActivity("judge.phase"); Assert.NotNull(span);
            span.AddEvent(Event(kind, unit));
        }
        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush(10000));
        var spans = sink.Spans();
        Assert.Equal(Enum.GetValues<TimelineFactBudgetKind>().Length, spans.Length);
        foreach (var kind in Enum.GetValues<TimelineFactBudgetKind>())
        {
            var actual = Assert.Single(spans, span => span.Events.Any(e => e.Attributes.Any(a => a.Key == "budget.kind" && a.Value.StringValue == kind.ToString())));
            var evt = Assert.Single(actual.Events);
            Assert.Equal(new TimelineFactBudgetDiagnostic(kind, null, null, null).Unit, evt.Attributes.Single(a => a.Key == "budget.unit").Value.StringValue);
            Assert.Equal(1, evt.Attributes.Single(a => a.Key == "budget.requested").Value.IntValue);
            Assert.Equal(OpenTelemetry.Proto.Common.V1.AnyValue.ValueOneofCase.None, evt.Attributes.Single(a => a.Key == "budget.consumed").Value.ValueCase);
            Assert.Equal(OpenTelemetry.Proto.Common.V1.AnyValue.ValueOneofCase.None, evt.Attributes.Single(a => a.Key == "budget.limit").Value.ValueCase);
        }
    }

    [Fact]
    public async Task OwnedTransportIsDisposedWithProviderAfterFlush()
    {
        var sink = new Sink();
        using (var host = Build(sink))
        {
            await host.StartAsync();
            using (var source = new ActivitySource(LogfireTelemetry.RunnerSourceName))
            using (var run = source.StartActivity("judge.run")) Assert.NotNull(run);
            Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush(10000));
            Assert.NotEmpty(sink.Spans());
        }
        Assert.True(sink.Disposed);
    }

    private static ActivityEvent Event(string kind, string unit) => new("budget.exceeded", tags: new ActivityTagsCollection
    {
        { "budget.kind", kind }, { "budget.unit", unit }, { "budget.consumed", null }, { "budget.requested", 1L }, { "budget.limit", null }
    });

    private static IHost Build(Sink sink)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Logfire:Endpoint"] = "https://logfire-eu.pydantic.dev/v1/traces",
            ["Logfire:Token"] = "synthetic_token",
            ["Logfire:CaptureAgentContent"] = "false"
        }).Build();
        return new HostBuilder().UseEnvironment(Environments.Development).ConfigureServices((context, services) =>
        {
            services.AddSingleton(new LogfireDevelopmentTransport(() => sink));
            services.AddLogfireTelemetry(config, context.HostingEnvironment, runnerOnly: true);
        }).Build();
    }

    private sealed class Sink : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> bodies = new();
        internal bool Disposed { get; private set; }
        protected override void Dispose(bool disposing) { if (disposing) Disposed = true; base.Dispose(disposing); }
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => SendAsync(request, cancellationToken).GetAwaiter().GetResult();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            bodies.Enqueue(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
        internal OpenTelemetry.Proto.Trace.V1.Span[] Spans() => bodies.SelectMany(body => ExportTraceServiceRequest.Parser.ParseFrom(body).ResourceSpans)
            .SelectMany(resource => resource.ScopeSpans).SelectMany(scope => scope.Spans).ToArray();
    }
}
