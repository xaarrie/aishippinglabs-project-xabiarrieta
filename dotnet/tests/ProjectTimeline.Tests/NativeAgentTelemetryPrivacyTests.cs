using System.Diagnostics;
using System.Text;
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

/// <summary>Checks native activity sanitization at the actual OTLP export boundary.</summary>
[Collection(AgentTelemetryCollection.Name)]
public sealed class NativeAgentTelemetryPrivacyTests
{
    /// <summary>Pins the source name independently of the application constant.</summary>
    private const string NativeSource = "ProjectTimeline.Agents.Native";

    /// <summary>Marks synthetic activity data that must not survive export.</summary>
    private const string Secret = "PRIVATE_NATIVE_PAYLOAD_SENTINEL";

    /// <summary>Checks the listener is limited to the exact source, rather than subscribing by vendor or prefix.</summary>
    [Fact]
    public async Task Host_subscribes_to_exact_native_source_only_when_configured()
    {
        using var fixture = await Fixture.Start();
        using var native = new ActivitySource(NativeSource);
        using var unrelated = new ActivitySource("Microsoft.Agents.AI");
        using var nearMatch = new ActivitySource(NativeSource + "." + Secret);
        Assert.Equal(NativeSource, AgentTelemetry.NativeSourceName);
        Assert.True(native.HasListeners());
        Assert.False(unrelated.HasListeners());
        Assert.False(nearMatch.HasListeners());
        Assert.Null(fixture.Host.Services.GetService<OpenTelemetry.Metrics.MeterProvider>());
        Assert.Empty(fixture.Host.Services.GetServices<Microsoft.Extensions.Logging.ILoggerProvider>()
            .OfType<OpenTelemetry.Logs.OpenTelemetryLoggerProvider>());
    }

    /// <summary>Checks that wire sanitization preserves IDs, error state, and numeric usage while rewriting unsafe labels.</summary>
    [Theory]
    [InlineData("invoke_agent")]
    [InlineData("chat")]
    [InlineData("execute_tool")]
    [InlineData(Secret)]
    public async Task Final_wire_has_fixed_names_safe_labels_numeric_usage_and_original_context(string operation)
    {
        using var fixture = await Fixture.Start();
        using var wrapper = new ActivitySource(AgentTelemetry.SourceName);
        using var native = new ActivitySource(NativeSource);
        ActivityTraceId trace;
        ActivitySpanId parentId;
        ActivitySpanId nativeId;
        using (var session = AgentCostSession.Start(sessionId: Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")))
        using (var parent = wrapper.StartActivity("agent.run"))
        {
            Assert.NotNull(parent);
            parent.SetTag("agent.run.outcome", "success");
            trace = parent.TraceId;
            parentId = parent.SpanId;
            using var span = native.StartActivity(Secret, ActivityKind.Client,
                parentContext: parent.Context, tags: new ActivityTagsCollection
                {
                    ["gen_ai.operation.name"] = operation,
                    ["gen_ai.agent.name"] = "timelineFactExtraction",
                    ["gen_ai.request.model"] = "gpt-4o-mini",
                    ["gen_ai.response.model"] = Secret,
                    ["gen_ai.provider.name"] = Secret,
                    ["gen_ai.tool.name"] = Secret,
                    ["gen_ai.usage.input_tokens"] = 123L,
                    ["gen_ai.usage.output_tokens"] = 7,
                    [Secret] = Secret
                });
            Assert.NotNull(span);
            nativeId = span.SpanId;
            span.DisplayName = Secret;
            // Mutations after OnStart must still be removed before exporter enqueue.
            span.SetTag("gen_ai.input.messages", Secret);
            span.SetTag("gen_ai.output.messages", Secret);
            span.SetTag("gen_ai.system_instructions", Secret);
            span.SetTag("gen_ai.tool.call.arguments", Secret);
            span.SetTag("gen_ai.tool.call.result", Secret);
            span.SetTag("error.type", Secret);
            span.SetStatus(ActivityStatusCode.Error, Secret);
            span.TraceStateString = "vendor=" + Secret;
        }

        var spans = fixture.Flush();

        // Compare decoded IDs and typed values rather than relying only on an absence-of-text check.
        Assert.Equal(3, spans.Length);
        var child = Assert.Single(spans, span => Text(span, 5) == (operation == Secret ? "other" : operation));
        Assert.Equal(Convert.FromHexString(trace.ToHexString()), Assert.Single(Messages(child, 1)));
        Assert.Equal(Convert.FromHexString(nativeId.ToHexString()), Assert.Single(Messages(child, 2)));
        Assert.Equal(Convert.FromHexString(parentId.ToHexString()), Assert.Single(Messages(child, 4)));
        Assert.Empty(Messages(child, 3));
        Assert.Empty(Messages(child, 11));
        Assert.Empty(Messages(child, 13));
        var status = Assert.Single(Messages(child, 15));
        Assert.Empty(Messages(status, 2));
        Assert.Equal(new byte[] { 24, 2 }, status); // Error enum retained, description removed.
        Assert.Equal(new Dictionary<string, object>
        {
            ["gen_ai.operation.name"] = operation == Secret ? "other" : operation,
            ["gen_ai.agent.name"] = "timelineFactExtraction",
            ["gen_ai.request.model"] = "gpt-4o-mini",
            ["gen_ai.response.model"] = "other",
            ["gen_ai.provider.name"] = "other",
            ["gen_ai.usage.input_tokens"] = 123L,
            ["gen_ai.usage.output_tokens"] = 7L
        }.OrderBy(pair => pair.Key), Tags(child).OrderBy(pair => pair.Key));
        var run = Assert.Single(spans, span => Text(span, 5) == "agent.run");
        Assert.Equal("success", Tags(run)["agent.run.outcome"]);
        var summary = Assert.Single(spans, span => Text(span, 5) == "agent.session");
        Assert.Equal("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", Tags(summary)["agent.session.id"]);
        Assert.Equal(0L, Tags(summary)["agent.session.call_count"]);
        Assert.Equal(Assert.Single(Messages(summary, 2)), Assert.Single(Messages(run, 4)));
        fixture.AssertWireSafe();
    }

    /// <summary>Requires suppression of contaminated child spans even when content capture is enabled, without losing the wrapper span.</summary>
    [Theory]
    [InlineData("exception", false)]
    [InlineData("event-name", false)]
    [InlineData("event-attribute", false)]
    [InlineData("empty-event", false)]
    [InlineData("link-context", false)]
    [InlineData("link-attribute", false)]
    [InlineData("empty-link", false)]
    [InlineData("exception", true)]
    [InlineData("event-name", true)]
    [InlineData("event-attribute", true)]
    [InlineData("empty-event", true)]
    [InlineData("link-context", true)]
    [InlineData("link-attribute", true)]
    [InlineData("empty-link", true)]
    public async Task Any_native_event_or_link_fails_closed_without_dropping_safe_parent(string contamination, bool capture)
    {
        using var fixture = await Fixture.Start(capture: capture);
        using var wrapper = new ActivitySource(AgentTelemetry.SourceName);
        using var native = new ActivitySource(NativeSource);
        ActivitySpanId droppedId;
        using (var parent = wrapper.StartActivity("agent.run"))
        {
            Assert.NotNull(parent);
            using var span = native.StartActivity(Secret);
            Assert.NotNull(span);
            droppedId = span.SpanId;
            span.SetTag("gen_ai.operation.name", "invoke_agent");
            span.SetStatus(ActivityStatusCode.Error, Secret);
            switch (contamination)
            {
                case "exception":
                    span.AddEvent(new ActivityEvent("exception", tags: new ActivityTagsCollection
                    {
                        ["exception.type"] = Secret, ["exception.message"] = Secret, ["exception.stacktrace"] = Secret
                    }));
                    break;
                case "event-name":
                    span.AddEvent(new ActivityEvent(Secret));
                    break;
                case "event-attribute":
                    span.AddEvent(new ActivityEvent("safe", tags: new ActivityTagsCollection { [Secret] = Secret }));
                    break;
                case "empty-event":
                    span.AddEvent(new ActivityEvent("safe"));
                    break;
                case "link-context":
                    span.AddLink(new ActivityLink(new ActivityContext(ActivityTraceId.CreateRandom(),
                        ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded, "vendor=" + Secret)));
                    break;
                case "link-attribute":
                    span.AddLink(new ActivityLink(default, new ActivityTagsCollection { [Secret] = Secret }));
                    break;
                default:
                    span.AddLink(new ActivityLink(default));
                    break;
            }
        }
        var parentSpan = Assert.Single(fixture.Flush());
        Assert.Equal("agent.run", Text(parentSpan, 5));
        Assert.NotEqual(Convert.FromHexString(droppedId.ToHexString()), Assert.Single(Messages(parentSpan, 2)));
        fixture.AssertWireSafe();
    }

    /// <summary>Checks inherited trace state is removed before a wrapper child can copy it while retaining parentage.</summary>
    [Fact]
    public async Task Start_clears_inherited_tracestate_before_wrapper_descendants()
    {
        using var fixture = await Fixture.Start();
        using var native = new ActivitySource(NativeSource);
        using var wrapper = new ActivitySource(AgentTelemetry.SourceName);
        var incoming = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(),
            ActivityTraceFlags.Recorded, "vendor=" + Secret, isRemote: true);
        using (var span = native.StartActivity(Secret, ActivityKind.Internal, incoming))
        {
            Assert.NotNull(span);
            Assert.Null(span.TraceStateString);
            using var child = wrapper.StartActivity("agent.run");
            Assert.NotNull(child);
            Assert.Null(child.TraceStateString);
            Assert.Equal(span.SpanId, child.ParentSpanId);
        }
        Assert.Equal(2, fixture.Flush().Length);
        fixture.AssertWireSafe();
    }

    /// <summary>Checks unsafe tag types are never stringified and valid integral boundaries remain exportable.</summary>
    [Fact]
    public async Task Untrusted_objects_and_invalid_counts_are_omitted_without_string_conversion()
    {
        using var fixture = await Fixture.Start();
        using var native = new ActivitySource(NativeSource);
        object[] invalid = [-1L, -1, "123" + Secret, new ExplosiveValue(), double.NaN,
            double.PositiveInfinity, 1.5d, 1m, true, new[] { Secret }, ulong.MaxValue];
        foreach (var value in invalid)
        {
            using var span = native.StartActivity(Secret);
            Assert.NotNull(span);
            span.SetTag("gen_ai.operation.name", value);
            span.SetTag("gen_ai.request.model", value);
            span.SetTag("gen_ai.agent.name", value);
            span.SetTag("gen_ai.provider.name", value);
            span.SetTag("gen_ai.usage.input_tokens", value);
            span.SetTag("error.type", value);
        }
        using (var span = native.StartActivity(Secret))
        {
            Assert.NotNull(span);
            span.SetTag("gen_ai.operation.name", "chat");
            span.SetTag("gen_ai.provider.name", "openai");
            span.SetTag("gen_ai.usage.input_tokens", 0L);
            span.SetTag("gen_ai.usage.output_tokens", long.MaxValue);
        }
        var spans = fixture.Flush();
        Assert.Equal(invalid.Length + 1, spans.Length);
        foreach (var span in spans.Where(span => Text(span, 5) == "other"))
        {
            Assert.Equal(new Dictionary<string, object>
            {
                ["gen_ai.operation.name"] = "other", ["gen_ai.request.model"] = "other",
                ["gen_ai.agent.name"] = "other", ["gen_ai.provider.name"] = "other"
            }.OrderBy(pair => pair.Key), Tags(span).OrderBy(pair => pair.Key));
        }
        var valid = Tags(Assert.Single(spans, span => Text(span, 5) == "chat"));
        Assert.Equal("openai", valid["gen_ai.provider.name"]);
        Assert.Equal(0L, valid["gen_ai.usage.input_tokens"]);
        Assert.Equal(long.MaxValue, valid["gen_ai.usage.output_tokens"]);
        fixture.AssertWireSafe();
    }

    /// <summary>Checks that recognized version metadata is exportable but a private version suppresses only the native span.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.24.0")]
    [InlineData("1.24.0.0")]
    [InlineData(Secret)]
    public async Task Immutable_scope_metadata_is_allowlisted_or_span_is_dropped(string? version)
    {
        using var fixture = await Fixture.Start();
        using var wrapper = new ActivitySource(AgentTelemetry.SourceName);
        using var native = new ActivitySource(NativeSource, version);
        using (var parent = wrapper.StartActivity("agent.run"))
        using (var span = native.StartActivity(Secret))
        {
            Assert.NotNull(parent);
            Assert.NotNull(span);
            span.SetTag("gen_ai.operation.name", "chat");
        }
        var spans = fixture.Flush();
        Assert.Contains(spans, span => Text(span, 5) == "agent.run");
        Assert.Equal(version == Secret ? 1 : 2, spans.Length);
        fixture.AssertWireSafe();
    }

    /// <summary>Requires a source with private immutable tags to be suppressed in both capture modes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Immutable_scope_tags_fail_closed_without_leaking_through_exporter_scope(bool capture)
    {
        using var fixture = await Fixture.Start(capture: capture);
        using var wrapper = new ActivitySource(AgentTelemetry.SourceName);
        using var native = new ActivitySource(NativeSource, version: "1.24.0",
            tags: new[] { new KeyValuePair<string, object?>(Secret, Secret) });
        using (var parent = wrapper.StartActivity("agent.run"))
        using (var span = native.StartActivity(Secret))
        {
            Assert.NotNull(parent);
            Assert.NotNull(span);
            span.SetTag("gen_ai.operation.name", "chat");
        }
        Assert.Equal("agent.run", Text(Assert.Single(fixture.Flush()), 5));
        fixture.AssertWireSafe();
    }

    /// <summary>Requires native export to respect an unsampled remote parent rather than create a recorded child.</summary>
    [Fact]
    public async Task Unsampled_incoming_parent_stays_unrecorded()
    {
        using var fixture = await Fixture.Start();
        using var native = new ActivitySource(NativeSource);
        using var span = native.StartActivity(Secret, ActivityKind.Internal,
            new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(),
                ActivityTraceFlags.None, isRemote: true));
        Assert.True(span is null || !span.Recorded);
        span?.Stop();
        Assert.Empty(fixture.Flush());
        Assert.Empty(fixture.Transport.Requests);
    }

    /// <summary>Checks native instrumentation is inactive without enabled exporter settings.</summary>
    [Fact]
    public async Task Absent_configuration_does_not_register_native_listener_or_provider()
    {
        using var fixture = await Fixture.Start(enabled: false);
        using var native = new ActivitySource(NativeSource);
        Assert.False(native.HasListeners());
        Assert.Null(native.StartActivity(Secret));
        Assert.Null(fixture.Host.Services.GetService<TracerProvider>());
        Assert.Empty(fixture.Transport.Requests);
    }

    /// <summary>Checks opt-in content capture still rejects objects instead of invoking their string conversion.</summary>
    [Fact]
    public async Task Content_mode_rejects_nonstring_content_without_invoking_untrusted_conversion()
    {
        using var fixture = await Fixture.Start(capture: true);
        using var native = new ActivitySource(NativeSource);
        using (var span = native.StartActivity(Secret))
        {
            Assert.NotNull(span);
            span.SetTag("gen_ai.operation.name", "chat");
            foreach (var key in new[] { "gen_ai.input.messages", "gen_ai.output.messages", "gen_ai.system_instructions",
                "gen_ai.tool.definitions", "gen_ai.tool.call.arguments", "gen_ai.tool.call.result", "gen_ai.response.id" })
                span.SetTag(key, new ExplosiveValue());
        }
        Assert.Equal(new Dictionary<string, object> { ["gen_ai.operation.name"] = "chat" }, Tags(Assert.Single(fixture.Flush())));
        fixture.AssertWireSafe();
    }

    /// <summary>Requires structured synthetic content to retain useful data while suppressing credentials.</summary>
    [Fact]
    public async Task Development_structured_content_is_scrubbed_before_export()
    {
        using var fixture = await Fixture.Start(capture: true, development: true);
        using var native = new ActivitySource(NativeSource);
        using (var span = native.StartActivity("chat"))
        {
            Assert.NotNull(span);
            span.SetTag("gen_ai.operation.name", "chat");
            span.SetTag("gen_ai.input.messages", "{\"message\":\"synthetic hello\",\"nested\":{\"api_key\":\"PRIVATE_NATIVE_PAYLOAD_SENTINEL\",\"text\":\"Bearer PRIVATE_NATIVE_PAYLOAD_SENTINEL\",\"value\":\"pylf_v1_dummy_offline_only\",\"connection\":\"Host=localhost;Password=PRIVATE_NATIVE_PAYLOAD_SENTINEL\"}}");
            span.SetTag("gen_ai.output.messages", "non-json PRIVATE_NATIVE_PAYLOAD_SENTINEL");
        }
        var tags = Tags(Assert.Single(fixture.Flush()));
        var content = Assert.IsType<string>(tags["gen_ai.input.messages"]);
        Assert.Contains("synthetic hello", content);
        Assert.DoesNotContain("pylf_v1_dummy_offline_only", content);
        Assert.DoesNotContain("PRIVATE_NATIVE_PAYLOAD_SENTINEL", content);
        Assert.Contains("non-json", Assert.IsType<string>(tags["gen_ai.output.messages"]));
        fixture.AssertWireSafe();
    }

    /// <summary>Requires Development to sample children of an unsampled remote parent.</summary>
    [Fact]
    public async Task Development_samples_unsampled_remote_parent()
    {
        using var fixture = await Fixture.Start(development: true);
        using var native = new ActivitySource(NativeSource);
        var parent = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.None, isRemote: true);
        using (var span = native.StartActivity("chat", ActivityKind.Internal, parent))
        {
            Assert.NotNull(span);
            Assert.True(span.Recorded);
            span.SetTag("gen_ai.operation.name", "chat");
        }
        var exported = Assert.Single(fixture.Flush());
        Assert.Equal(Convert.FromHexString(parent.TraceId.ToHexString()), Assert.Single(Messages(exported, 1)));
        Assert.Equal(Convert.FromHexString(parent.SpanId.ToHexString()), Assert.Single(Messages(exported, 4)));
    }

    /// <summary>Rejects secrets hidden inside JSON encoded as a JSON string.</summary>
    [Fact]
    public async Task Development_json_encoded_nested_content_does_not_export_credentials()
    {
        using var fixture = await Fixture.Start(capture: true, development: true);
        using var native = new ActivitySource(NativeSource);
        using (var span = native.StartActivity("chat"))
        {
            Assert.NotNull(span);
            span.SetTag("gen_ai.input.messages", "{\"text\":\"{\\\"password\\\":\\\"PRIVATE_NATIVE_PAYLOAD_SENTINEL\\\"}\"}");
        }
        Assert.Single(fixture.Flush());
        fixture.AssertWireSafe();
    }

    /// <summary>Requires configured connection string components to be removed from ordinary JSON text and keys.</summary>
    [Fact]
    public async Task Development_connection_string_component_does_not_export_in_text_or_property_names()
    {
        using var fixture = await Fixture.Start(capture: true, development: true, connection: "Host=localhost;Username=synthetic;Password=" + Secret);
        using var native = new ActivitySource(NativeSource);
        using (var span = native.StartActivity("chat"))
        {
            Assert.NotNull(span);
            span.SetTag("gen_ai.input.messages", "{\"text\":\"synthetic " + Secret + "\",\"" + Secret + "\":\"value\"}");
        }
        Assert.Single(fixture.Flush());
        fixture.AssertWireSafe();
    }

    /// <summary>Requires resource service name not to contain a configured credential.</summary>
    [Fact]
    public async Task Development_resource_service_name_does_not_export_configured_secret()
    {
        using var fixture = await Fixture.Start(capture: true, development: true, connection: "Host=localhost;Password=" + Secret, serviceName: "web-" + Secret);
        using var native = new ActivitySource(NativeSource);
        using (var span = native.StartActivity("chat")) Assert.NotNull(span);
        Assert.Single(fixture.Flush());
        fixture.AssertWireSafe();
    }

    /// <summary>Malformed configured connection strings disable Development content admission.</summary>
    [Fact]
    public async Task Development_malformed_connection_string_disables_content_and_resource_name()
    {
        using var fixture = await Fixture.Start(capture: true, development: true, connection: "Password=\"" + Secret, serviceName: "web-" + Secret);
        using var native = new ActivitySource(NativeSource);
        using (var span = native.StartActivity("chat"))
        {
            Assert.NotNull(span);
            span.SetTag("gen_ai.input.messages", "{\"text\":\"" + Secret + "\"}");
        }
        Assert.Empty(fixture.Flush());
        Assert.Empty(fixture.Transport.Requests);
    }

    /// <summary>Production continues exporting the existing opt-in native string content unchanged.</summary>
    [Fact]
    public async Task Production_content_policy_is_unchanged()
    {
        using var fixture = await Fixture.Start(capture: true);
        using var native = new ActivitySource(NativeSource);
        using (var span = native.StartActivity("chat"))
        {
            Assert.NotNull(span);
            span.SetTag("gen_ai.input.messages", "synthetic free text");
        }
        Assert.Equal("synthetic free text", Tags(Assert.Single(fixture.Flush()))["gen_ai.input.messages"]);
    }

    /// <summary>Retains synthetic content that the old Development subset omitted.</summary>
    [Fact]
    public async Task Development_retains_synthetic_content()
    {
        using var fixture = await Fixture.Start(capture: true, development: true);
        using var native = new ActivitySource(NativeSource);
        var expected = new[] { "\"scalar\"", "{broken", "[\"" + new string('x', 32768) + "\"]", new string('[', 13) + "0" + new string(']', 13) };
        foreach (var content in expected)
        {
            using var span = native.StartActivity("chat");
            Assert.NotNull(span);
            span.SetTag("gen_ai.input.messages", content);
        }
        var spans = fixture.Flush();
        Assert.Equal(4, spans.Length);
        Assert.Equal(expected, spans.Select(span => Assert.IsType<string>(Tags(span)["gen_ai.input.messages"])));
    }

    /// <summary>Development exports events and links while sanitizing configured credentials.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Development_retains_spans_with_immutable_metadata(bool addEvent)
    {
        using var fixture = await Fixture.Start(capture: true, development: true);
        using var native = new ActivitySource(NativeSource);
        using var wrapper = new ActivitySource(AgentTelemetry.SourceName);
        using (var parent = wrapper.StartActivity("agent.run"))
        using (var span = native.StartActivity("chat"))
        {
            Assert.NotNull(parent);
            Assert.NotNull(span);
            if (addEvent) span.AddEvent(new ActivityEvent(Secret));
            else span.AddLink(new ActivityLink(default, new ActivityTagsCollection { ["payload"] = Secret }));
        }
        var spans = fixture.Flush();
        Assert.Equal(2, spans.Length);
        var child = Assert.Single(spans, item => Text(item, 5) == "chat");
        Assert.Single(Messages(child, addEvent ? 11 : 13));
        fixture.AssertWireSafe();
    }

    /// <summary>Reads the exported tags while preserving OTLP value types for assertions.</summary>
    private static Dictionary<string, object> Tags(byte[] span) => Messages(span, 9).ToDictionary(
        tag => Text(tag, 1), tag => AnyValue(Assert.Single(Messages(tag, 2))));

    /// <summary>Acts as a canary for unintended calls into tag value objects.</summary>
    private sealed class ExplosiveValue
    {
        /// <summary>Fails immediately if sanitization tries to stringify the untrusted value.</summary>
        public override string ToString() => throw new InvalidOperationException("Untrusted ToString must never run.");
    }

    /// <summary>Owns an offline host and a capture transport that records final exporter bytes.</summary>
    /// <param name="host">Started host containing the real telemetry registration.</param>
    /// <param name="transport">In-memory sink for exporter requests.</param>
    private sealed class Fixture(IHost host, CaptureHandler transport) : IDisposable
    {
        /// <summary>Gets the host whose service provider controls telemetry lifetime.</summary>
        public IHost Host { get; } = host;

        /// <summary>Gets the sink holding the serialized outbound posts.</summary>
        public CaptureHandler Transport { get; } = transport;

        /// <summary>Starts the host with optional tracing and agent-content settings and no network fallback.</summary>
        public static async Task<Fixture> Start(bool enabled = true, bool capture = false, bool development = false, string? connection = null, string? serviceName = null)
        {
            var transport = new CaptureHandler();
            var host = new HostBuilder().UseEnvironment(development ? Environments.Development : Environments.Production).ConfigureServices((context, services) =>
            {
                services.AddLogfireTelemetry(new ConfigurationBuilder().AddInMemoryCollection(enabled
                    ? new Dictionary<string, string?>
                    {
                        ["Logfire:Endpoint"] = "https://logfire-eu.pydantic.dev/v1/traces",
                        ["Logfire:Token"] = "pylf_v1_dummy_offline_only",
                        ["Logfire:CaptureAgentContent"] = capture.ToString(),
                        ["Authentication:SigningKey"] = development ? Secret : null,
                        ["ConnectionStrings:ProjectTimeline"] = connection,
                        ["Logfire:ServiceName"] = serviceName
                    } : []).Build(), context.HostingEnvironment);
                // Development always wraps the selected test transport; Production uses exporter options.
                if (development) services.AddSingleton(new LogfireDevelopmentTransport(() => transport));
                else services.PostConfigureAll<OtlpExporterOptions>(options => options.HttpClientFactory =
                    () => new HttpClient(transport, disposeHandler: false));
            }).Build();
            await host.StartAsync();
            return new Fixture(host, transport);
        }

        /// <summary>Flushes pending posts and flattens their resource and scope wrappers to spans.</summary>
        public byte[][] Flush()
        {
            Assert.True(Host.Services.GetRequiredService<TracerProvider>().ForceFlush(10_000));
            return Transport.Requests.SelectMany(request => Messages(request.Body, 1))
                .SelectMany(resource => Messages(resource, 2)).SelectMany(scope => Messages(scope, 2)).ToArray();
        }

        /// <summary>Verifies authorized protobuf posts contain no private sentinel in the serialized body.</summary>
        public void AssertWireSafe()
        {
            Assert.NotEmpty(Transport.Requests);
            foreach (var request in Transport.Requests)
            {
                Assert.True(request.RawAuthorizationIsCorrect);
                Assert.Equal("application/x-protobuf", request.ContentType);
                Assert.DoesNotContain(Secret, Encoding.UTF8.GetString(request.Body));
            }
        }

        /// <summary>Releases the exporter host and the borrowed test transport.</summary>
        public void Dispose()
        {
            Host.Dispose();
            Transport.Dispose();
        }
    }
}
