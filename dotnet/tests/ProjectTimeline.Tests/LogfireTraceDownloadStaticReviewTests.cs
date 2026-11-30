using System.Net;
using System.Text.Json;
using ProjectTimeline.LogfireTraceDownloader;
using Xunit;

namespace ProjectTimeline.Tests;

public class LogfireTraceDownloadStaticReviewTests
{
    private const string Id = "11111111111111111111111111111111";
    [Theory]
    [InlineData("message", "[INFO] normal event", false)]
    [InlineData("message", "{user} connected", false)]
    [InlineData("message", "\"hello\" received", false)]
    [InlineData("message", "[INFO] [worker-1] connected", false)]
    [InlineData("message", "[INFO] wrote C:\\temp\\file.txt", false)]
    [InlineData("http.request.header.authorization", "Bearer fake-api-credential", true)]
    [InlineData("db.pwd", "fake-password", true)]
    [InlineData("message", "Authorization: \"Bearer fake-api-credential\"", true)]
    [InlineData("message", "Bearer fake-api-credential", true)]
    [InlineData("message", "{\"db.pwd\":\"fake-password\"}", true)]
    [InlineData("message", "[\"Bearer fake-api-credential\"]", true)]
    [InlineData("message", "{\"ok\":true} {\"password\":\"fake-password\"}", true)]
    [InlineData("message", "{\"pwd\":\"fake-first\"} {\"password\":\"fake-password\"}", true)]
    [InlineData("message", "INFO {\"password\":\"fake-password\"}", true)]
    [InlineData("message", "INFO {\\\"password\\\":\\\"fake-password\\\"}", true)]
    [InlineData("message", "{\"ok\":true} {\\\"password\\\":\\\"fake-password\\\"}", true)]
    [InlineData("message", "INFO {\\\"\\u0070assword\\\":\\\"fake-password\\\"}", true)]
    [InlineData("pwd", "fake-password", true)]
    [InlineData("passwd", "fake-password", true)]
    [InlineData("message", "Authorization: fake-api-credential", true)]
    [InlineData("message", "{\"pwd\":\"fake-password\"}", true)]
    public async Task Preserve_messages_and_remove_recognized_credentials(string key, string value, bool sensitive)
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "trace.json"); var output = new StringWriter(); var error = new StringWriter();
        var row = new Dictionary<string, string> { ["trace_id"] = Id, [key] = value };
        using var handler = new Reply(JsonSerializer.Serialize(new { schema = new {}, data = new[] { row } }));
        try
        {
            Assert.Equal(0, await TraceDownloadCommand.RunAsync(["--trace-id", Id, "--output", path], output, error,
                k => k == "LOGFIRE_READ_TOKEN" ? "fake-read-token" : null, handler));
            Assert.Equal(1, handler.Calls); Assert.Equal("", error.ToString());
            var saved = await File.ReadAllTextAsync(path);
            if (sensitive) { Assert.DoesNotContain("fake-password", saved); Assert.DoesNotContain("fake-api-credential", saved); }
            else { using var json = JsonDocument.Parse(saved); Assert.Equal(value, json.RootElement.GetProperty("records")[0].GetProperty(key).GetString()); }
        }
        finally { Directory.Delete(dir, true); }
    }
    private sealed class Reply(string body) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
