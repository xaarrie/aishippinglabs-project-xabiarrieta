using System.Net;
using ProjectTimeline.LogfireTraceDownloader;
using Xunit;

namespace ProjectTimeline.Tests;

public class LogfireTraceDownloadTests
{
    private const string Trace = "11111111111111111111111111111111";
    [Fact]
    public async Task Help_is_offline_and_describes_trace_and_output()
    {
        var output = new StringWriter(); var error = new StringWriter();
        var code = await TraceDownloadCommand.RunAsync(["--help"], output, error, _ => null);
        Assert.Equal(0, code); Assert.Contains("--trace-id", output.ToString());
        Assert.Contains("--output", output.ToString()); Assert.Equal("", error.ToString());
    }

    [Fact]
    public async Task Download_uses_read_auth_and_writes_complete_trace_without_credentials()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid()+".json");
        var output = new StringWriter(); var error = new StringWriter();
        using var sink = new Sink();
        try
        {
            var code = await TraceDownloadCommand.RunAsync(["--trace-id", Trace, "--output", path], output, error,
                k => k == "LOGFIRE_READ_TOKEN" ? "synthetic-read-canary" : null, sink);
            Assert.Equal(0, code); Assert.Equal(1, sink.Calls);
            Assert.Equal("Bearer synthetic-read-canary", sink.Authorization);
            Assert.Contains(Trace, sink.Query); Assert.Equal("https://logfire-eu.pydantic.dev/v2/query", sink.Url);
            var saved = await File.ReadAllTextAsync(path);
            Assert.Contains(Trace, saved); Assert.Contains("judge.run", saved);
            Assert.DoesNotContain("synthetic-read-canary", saved + output + error);
            Assert.Equal("", error.ToString());
        }
        finally { File.Delete(path); }
    }

    private sealed class Sink : HttpMessageHandler
    {
        public int Calls; public string? Authorization, Query, Url;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Authorization = request.Headers.Authorization?.ToString(); Url = request.RequestUri?.ToString();
            Query = await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"schema\":{},\"data\":[{\"trace_id\":\""+Trace+"\",\"span_name\":\"judge.run\"}]}") };
        }
    }
}
