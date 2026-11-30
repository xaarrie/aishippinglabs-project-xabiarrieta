using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Google.Protobuf;
using Microsoft.Extensions.Configuration;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Resource.V1;
using OpenTelemetry.Proto.Trace.V1;
using ProjectTimeline.UI.WebApi;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Offline OTLP boundary tests; the inner sink never uses the network.</summary>
public sealed class LogfireDevelopmentOtlpTests
{
    private const string Secret = "SYNTHETIC_CANARY_123";
    private static readonly byte[] Unknown = [0xa0, 0x06, 0x01]; // field 100, varint 1

    [Fact]
    public async Task Preserves_tree_and_scrubs_every_level_without_losing_identity()
    {
        var span = new Span { Name = "span " + Secret, TraceState = "v=" + Secret, TraceId = ByteString.CopyFrom(Enumerable.Range(1, 16).Select(x => (byte)x).ToArray()), SpanId = ByteString.CopyFrom(Enumerable.Range(1, 8).Select(x => (byte)x).ToArray()), StartTimeUnixNano = 123, EndTimeUnixNano = 456, Status = new Status { Message = "status " + Secret } };
        span.Attributes.Add(new KeyValue { Key = "password", Value = new AnyValue { StringValue = Secret } });
        span.Attributes.Add(new KeyValue { Key = "json", Value = new AnyValue { StringValue = "{\"text\":\"ordinary\",\"password\":\"" + Secret + "\",\"nested\":\"{\\\"password\\\":\\\"" + Secret + "\\\"}\"}" } });
        span.Attributes.Add(new KeyValue { Key = Secret, Value = new AnyValue { BytesValue = ByteString.CopyFromUtf8("bytes " + Secret) } });
        var nested = new KeyValueList();
        nested.Values.Add(new KeyValue { Key = "inner", Value = new AnyValue { StringValue = "Bearer " + Secret } });
        var array = new ArrayValue(); array.Values.Add(new AnyValue { KvlistValue = nested });
        span.Attributes.Add(new KeyValue { Key = "nested", Value = new AnyValue { ArrayValue = array } });
        span.Events.Add(new Span.Types.Event { Name = "Authorization: Bearer NEVER_EXPORT_BEARER", TimeUnixNano = 333 });
        span.Links.Add(new Span.Types.Link { TraceId = span.TraceId, SpanId = span.SpanId, TraceState = "link=" + Secret });
        var resource = new ResourceSpans { Resource = new Resource(), SchemaUrl = "resource " + Secret };
        resource.Resource.Attributes.Add(new KeyValue { Key = "resource", Value = new AnyValue { StringValue = Secret } });
        var scope = new ScopeSpans { Scope = new InstrumentationScope { Name = "scope " + Secret }, SchemaUrl = "scope schema " + Secret };
        scope.Spans.Add(span); resource.ScopeSpans.Add(scope);
        var input = new ExportTraceServiceRequest(); input.ResourceSpans.Add(resource);
        var sink = new Sink(); using var client = Client(sink);
        using var response = await client.SendAsync(Request(input.ToByteArray()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bytes = Assert.Single(sink.Bodies);
        Assert.DoesNotContain(Secret, Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("NEVER_EXPORT_BEARER", Encoding.UTF8.GetString(bytes));
        var output = ExportTraceServiceRequest.Parser.ParseFrom(bytes);
        var actual = Assert.Single(Assert.Single(Assert.Single(output.ResourceSpans).ScopeSpans).Spans);
        Assert.Equal(span.TraceId, actual.TraceId); Assert.Equal(span.SpanId, actual.SpanId);
        Assert.Equal(123UL, actual.StartTimeUnixNano); Assert.Equal(456UL, actual.EndTimeUnixNano);
        Assert.Single(actual.Events); Assert.Single(actual.Links);
        Assert.Equal(span.Links[0].TraceId, actual.Links[0].TraceId);
        Assert.Contains("ordinary", actual.Attributes[1].Value.StringValue);
        Assert.Equal(4, actual.Attributes.Count);
        Assert.Single(actual.Attributes[3].Value.ArrayValue.Values);
        Assert.Single(actual.Attributes[3].Value.ArrayValue.Values[0].KvlistValue.Values);
    }

    [Fact]
    public void Synchronous_send_replaces_content_before_inner_handler()
    {
        var span = new Span { Name = "synthetic " + Secret };
        var scope = new ScopeSpans(); scope.Spans.Add(span);
        var resource = new ResourceSpans(); resource.ScopeSpans.Add(scope);
        var input = new ExportTraceServiceRequest(); input.ResourceSpans.Add(resource);
        var sink = new Sink(); using var client = Client(sink);
        using var request = Request(input.ToByteArray());
        using var response = client.Send(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(Secret, Encoding.UTF8.GetString(Assert.Single(sink.Bodies)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unknown_fields_are_rejected_before_send(bool nested)
    {
        var span = new Span { Name = "span" };
        if (nested) span.MergeFrom(Unknown);
        var scope = new ScopeSpans(); scope.Spans.Add(span);
        var resource = new ResourceSpans(); resource.ScopeSpans.Add(scope);
        var input = new ExportTraceServiceRequest(); input.ResourceSpans.Add(resource);
        var bytes = input.ToByteArray(); if (!nested) bytes = bytes.Concat(Unknown).ToArray();
        var sink = new Sink(); using var client = Client(sink);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(Request(bytes)));
        Assert.Empty(sink.Bodies);
    }

    [Theory]
    [InlineData("malformed")]
    [InlineData("encoding")]
    [InlineData("media")]
    [InlineData("opaque")]
    [InlineData("oversized")]
    public async Task Unsupported_input_is_rejected_before_send(string kind)
    {
        var span = new Span();
        if (kind == "opaque") span.Attributes.Add(new KeyValue { Key = "data", Value = new AnyValue { BytesValue = ByteString.CopyFrom([0xff]) } });
        var scope = new ScopeSpans(); scope.Spans.Add(span); var resource = new ResourceSpans(); resource.ScopeSpans.Add(scope);
        var input = new ExportTraceServiceRequest(); input.ResourceSpans.Add(resource);
        using var request = Request(kind == "malformed" ? [0xff] : kind == "oversized" ? new byte[8 * 1024 * 1024 + 1] : input.ToByteArray());
        if (kind == "encoding") request.Content!.Headers.ContentEncoding.Add("gzip");
        if (kind == "media") request.Content!.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var sink = new Sink(); using var client = Client(sink);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(request));
        Assert.Empty(sink.Bodies);
    }

    [Theory]
    [InlineData("Authorization: Basic dXNlcjpwYXNz", "dXNlcjpwYXNz")]
    [InlineData("password=\"alpha beta\"", "beta")]
    [InlineData("\"\\u0053YNTHETIC_CANARY_123\"", "YNTHETIC_CANARY_123")]
    public async Task Serialized_otlp_never_exposes_encoded_or_quoted_credentials(string value, string forbidden)
    {
        var sink = new Sink(); using var client = Client(sink);
        using var response = await client.SendAsync(Request(WithSpanName(value)));
        var body = Encoding.UTF8.GetString(Assert.Single(sink.Bodies));
        Assert.DoesNotContain(forbidden, body);
        Assert.DoesNotContain(Secret, body);
    }

    [Fact]
    public async Task Overdepth_structured_payload_is_rejected_without_exception_payload()
    {
        var value = new string('[', 40) + "\"\\u0053YNTHETIC_CANARY_123\"" + new string(']', 40);
        var sink = new Sink(); using var client = Client(sink);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(Request(WithSpanName(value))));
        Assert.Empty(sink.Bodies);
        Assert.DoesNotContain(Secret, error.ToString());
        Assert.DoesNotContain("YNTHETIC_CANARY_123", error.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Duplicate_json_keys_are_rejected_without_echo_or_inner_exception(bool synchronous)
    {
        var input = "{\"" + Secret + "\":1,\"" + Secret + "\":2}";
        var sink = new Sink(); using var client = Client(sink);
        using var request = Request(WithSpanName(input));
        var error = synchronous
            ? Assert.Throws<HttpRequestException>(() => client.Send(request))
            : await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(request));
        Assert.Null(error.InnerException); Assert.DoesNotContain(Secret, error.ToString()); Assert.Empty(sink.Bodies);
    }

    [Fact]
    public async Task Sanitized_output_over_limit_is_rejected_before_send()
    {
        var span = new Span { Name = "synthetic" };
        var text = string.Concat(Enumerable.Repeat("pwd=x ", 150_000));
        for (var i = 0; i < 9; i++) span.Attributes.Add(new KeyValue { Key = "payload" + i, Value = new AnyValue { StringValue = text } });
        var scope = new ScopeSpans(); scope.Spans.Add(span); var resource = new ResourceSpans(); resource.ScopeSpans.Add(scope);
        var input = new ExportTraceServiceRequest(); input.ResourceSpans.Add(resource);
        var body = input.ToByteArray(); Assert.True(body.Length < 8 * 1024 * 1024);
        var sink = new Sink(); using var client = Client(sink);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(Request(body)));
        Assert.Null(error.InnerException); Assert.Empty(sink.Bodies);
    }

    private static byte[] WithSpanName(string value)
    {
        var scope = new ScopeSpans(); scope.Spans.Add(new Span { Name = value });
        var resource = new ResourceSpans(); resource.ScopeSpans.Add(scope);
        var input = new ExportTraceServiceRequest(); input.ResourceSpans.Add(resource);
        return input.ToByteArray();
    }

    private static HttpClient Client(Sink sink) => new(new LogfireDevelopmentOtlpHandler(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ProjectTimeline"] = "Host=localhost;Password=" + Secret }).Build(), sink));
    private static HttpRequestMessage Request(byte[] body) { var request = new HttpRequestMessage(HttpMethod.Post, "https://example.invalid/v1/traces") { Content = new ByteArrayContent(body) }; request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf"); return request; }
    private sealed class Sink : HttpMessageHandler
    {
        internal List<byte[]> Bodies { get; } = [];
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => SendAsync(request, cancellationToken).GetAwaiter().GetResult();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) { Bodies.Add(await request.Content!.ReadAsByteArrayAsync(cancellationToken)); return new HttpResponseMessage(HttpStatusCode.OK); }
    }
}
