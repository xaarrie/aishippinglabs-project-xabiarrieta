using System.Text;
using System.Text.Json;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Trace.V1;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Fail-closed Development-only OTLP HTTP boundary; not a general secret detector.</summary>
public sealed class LogfireDevelopmentOtlpHandler : DelegatingHandler
{
    private const int MaxBodyBytes = 8 * 1024 * 1024;
    private readonly LogfireDevelopmentContentSanitizer policy;
    private readonly ILogger<LogfireDevelopmentOtlpHandler>? logger;

    /// <summary>Wraps the selected inner transport. The caller owns this handler through its HttpClient.</summary>
    public LogfireDevelopmentOtlpHandler(IConfiguration configuration, HttpMessageHandler innerHandler, ILogger<LogfireDevelopmentOtlpHandler>? logger = null) : base(innerHandler)
    {
        policy = new LogfireDevelopmentContentSanitizer(configuration);
        this.logger = logger;
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Prepare(request, cancellationToken).GetAwaiter().GetResult();
        return base.Send(request, cancellationToken);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Prepare(request, cancellationToken).ConfigureAwait(false);
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task Prepare(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var content = request.Content;
        if (policy.InvalidConnectionString || content is null || request.Method != HttpMethod.Post
            || !string.Equals(content.Headers.ContentType?.MediaType, "application/x-protobuf", StringComparison.OrdinalIgnoreCase)
            || content.Headers.ContentEncoding.Count != 0 || content.Headers.ContentLength > MaxBodyBytes)
        {
            logger?.LogError("Development OTLP request rejected by the privacy boundary.");
            throw new HttpRequestException("Unsupported OTLP request.");
        }
        try
        {
            await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > MaxBodyBytes) throw new InvalidDataException("OTLP body exceeds the safety limit.");
                buffer.Write(chunk, 0, count);
            }
            var body = buffer.ToArray();
            var parsed = ExportTraceServiceRequest.Parser.ParseFrom(body);
            var knownOnly = ExportTraceServiceRequest.Parser.WithDiscardUnknownFields(true).ParseFrom(body);
            if (!parsed.Equals(knownOnly)) throw new InvalidDataException("Unknown OTLP fields are not supported.");
            try { new LogfireDevelopmentOtlpSanitizer(policy).Walk(parsed); }
            catch (ArgumentException) { throw new InvalidDataException("Invalid OTLP structured content."); }
            var sanitized = parsed.ToByteArray();
            if (sanitized.Length > MaxBodyBytes) throw new InvalidDataException("Sanitized OTLP body exceeds the safety limit.");
            var replacement = new ByteArrayContent(sanitized);
            foreach (var header in content.Headers)
                if (!header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
            request.Content = replacement;
            content.Dispose();
        }
        catch (Exception error) when (error is InvalidDataException or InvalidProtocolBufferException or DecoderFallbackException or JsonException)
        {
            logger?.LogError("Development OTLP request rejected by the privacy boundary.");
            throw new HttpRequestException("OTLP sanitization failed; request was not sent.");
        }
    }
}
