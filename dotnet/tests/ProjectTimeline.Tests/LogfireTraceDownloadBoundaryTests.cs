using System.Net;
using System.Text.Json;
using ProjectTimeline.LogfireTraceDownloader;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class LogfireTraceDownloadBoundaryTests
{
    private const string Id = "11111111111111111111111111111111";
    private const string Secret = "synthetic-read-canary";
    private const string Failure = "Trace download failed; check arguments, configuration, access and output location.\n";
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "trace-download-" + Guid.NewGuid());
        public string FilePath => Path.Combine(Root, "trace.json");
        public StringWriter Output { get; } = new();
        public StringWriter Error { get; } = new();
        public Fixture() => Directory.CreateDirectory(Root);
        public Task<int> Run(Handler handler, string[]? args = null, Func<string,string?>? env = null, CancellationToken ct = default) =>
            TraceDownloadCommand.RunAsync(args ?? ["--trace-id", Id, "--output", FilePath], Output, Error,
                env ?? (key => key == "LOGFIRE_READ_TOKEN" ? Secret : null), handler, ct);
        public void AssertUnwritten() { Assert.False(File.Exists(FilePath)); Assert.Empty(Directory.GetFiles(Root, "*.tmp")); Assert.Equal("", Output.ToString()); }
        public void Dispose() => Directory.Delete(Root, true);
    }
    private sealed class Handler(string body, HttpStatusCode status = HttpStatusCode.OK, Action? before = null) : HttpMessageHandler
    {
        public int Calls;
        public string? Authorization;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Authorization = request.Headers.Authorization?.ToString(); before?.Invoke();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
    private static string Body(object? attributes = null) => JsonSerializer.Serialize(new { schema = new {}, data = new[] { new { trace_id = Id, span_name = "judge.run", attributes } } });

    [Theory]
    [InlineData("bad")]
    [InlineData("00000000000000000000000000000000")]
    [InlineData("11111111111111111111111111111111' OR 1=1")]
    public async Task Invalid_identifiers_never_contact_server(string id)
    {
        using var f = new Fixture(); using var h = new Handler(Body());
        Assert.Equal(2, await f.Run(h, ["--trace-id", id, "--output", f.FilePath]));
        Assert.Equal(0, h.Calls); f.AssertUnwritten(); Assert.Equal(Failure, f.Error.ToString().Replace("\r\n", "\n"));
    }
    [Theory]
    [InlineData(401)] [InlineData(403)] [InlineData(429)] [InlineData(302)]
    public async Task Remote_failure_does_not_retry_or_print_body(int status)
    {
        using var f = new Fixture(); using var h = new Handler(Secret, (HttpStatusCode)status);
        Assert.Equal(2, await f.Run(h)); Assert.Equal(1, h.Calls); f.AssertUnwritten();
        Assert.Equal($"Logfire query failed (HTTP {status}).\n", f.Error.ToString().Replace("\r\n", "\n"));
    }
    [Theory]
    [InlineData("{\"data\":[]}", 3)]
    [InlineData("{\"data\":[{\"trace_id\":\"other\"}]}", 2)]
    [InlineData("invalid synthetic-read-canary", 2)]
    [InlineData("{\"data\":{}}", 2)]
    public async Task Empty_or_invalid_response_leaves_no_output(string body, int expected)
    {
        using var f = new Fixture(); using var h = new Handler(body);
        Assert.Equal(expected, await f.Run(h)); Assert.Equal(1, h.Calls); f.AssertUnwritten();
        Assert.DoesNotContain(Secret, f.Error.ToString());
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Existing_output_is_preserved_including_creation_race(bool race)
    {
        using var f = new Fixture(); if (!race) File.WriteAllText(f.FilePath, "original");
        using var h = new Handler(Body(), before: race ? () => File.WriteAllText(f.FilePath, "original") : null);
        Assert.Equal(2, await f.Run(h)); Assert.Equal(race ? 1 : 0, h.Calls);
        Assert.Equal("original", File.ReadAllText(f.FilePath)); Assert.Empty(Directory.GetFiles(f.Root, "*.tmp")); Assert.Equal("", f.Output.ToString());
    }
    [Theory]
    [InlineData("Authorization: Basic dXNlcjpwYXNz", "dXNlcjpwYXNz")]
    [InlineData("password=\"alpha beta\"", "alpha beta")]
    [InlineData("synthetic-read-canary", "synthetic-read-canary")]
    [InlineData("{\"password\":\"alpha beta\"}", "alpha beta")]
    [InlineData("\"\\u0073ynthetic-read-canary\"", "synthetic-read-canary")]
    public async Task Recognized_credentials_are_removed_without_losing_trace(string value, string forbidden)
    {
        using var f = new Fixture(); using var h = new Handler(Body(new { content = value, token = "other-secret", safe = 7 }));
        Assert.Equal(0, await f.Run(h)); var saved = File.ReadAllText(f.FilePath);
        Assert.DoesNotContain(forbidden, saved); Assert.DoesNotContain("other-secret", saved);
        Assert.Contains(Id, saved); Assert.Contains("judge.run", saved); Assert.Contains("[REDACTED]", saved);
        Assert.Equal("", f.Error.ToString()); Assert.Equal("Downloaded 1 records.\n", f.Output.ToString().Replace("\r\n", "\n"));
    }
    [Fact]
    public async Task Record_ceiling_is_not_reported_as_complete()
    {
        using var f = new Fixture(); using var h = new Handler(JsonSerializer.Serialize(new { data = Enumerable.Repeat(new { trace_id = Id }, 10000) }));
        Assert.Equal(2, await f.Run(h)); f.AssertUnwritten(); Assert.Equal(1, h.Calls);
        Assert.Contains("no incomplete file", f.Error.ToString());
    }
    [Fact]
    public async Task Cancellation_before_request_does_not_write_or_query()
    {
        using var f = new Fixture(); using var h = new Handler(Body()); using var ct = new CancellationTokenSource(); ct.Cancel();
        Assert.Equal(130, await f.Run(h, ct: ct.Token)); Assert.Equal(0, h.Calls); f.AssertUnwritten();
        Assert.Equal("Download cancelled.\n", f.Error.ToString().Replace("\r\n", "\n"));
    }
    [Theory]
    [InlineData("{\"Logfire\":{\"ReadToken\":\"configured-read\"}}", 0)]
    [InlineData("{\"profiles\":{\"one\":{\"environmentVariables\":{\"LOGFIRE_READ_TOKEN\":\"configured-read\"}}}}", 0)]
    [InlineData("{\"profiles\":{\"one\":{\"environmentVariables\":{\"Logfire__ReadToken\":\"configured-read\"}}}}", 0)]
    [InlineData("{\"profiles\":{\"one\":{\"environmentVariables\":{\"LOGFIRE_READ_TOKEN\":\"configured-read\"}},\"two\":{\"environmentVariables\":{\"LOGFIRE_READ_TOKEN\":\"configured-read\"}}}}", 2)]
    [InlineData("{\"Logfire\":{\"Token\":\"write-only\"}}", 2)]
    public async Task Explicit_configuration_accepts_only_unambiguous_read_tokens(string config, int expected)
    {
        using var f = new Fixture(); using var h = new Handler(Body());
        var configPath = Path.Combine(f.Root, "settings.json"); File.WriteAllText(configPath, config);
        Assert.Equal(expected, await f.Run(h, ["--trace-id", Id, "--output", f.FilePath, "--config-file", configPath], _ => null));
        Assert.Equal(expected == 0 ? 1 : 0, h.Calls);
        if (expected == 0) { Assert.Equal("Bearer configured-read", h.Authorization); Assert.True(File.Exists(f.FilePath)); Assert.Equal("", f.Error.ToString()); }
        else f.AssertUnwritten();
        Assert.DoesNotContain("configured-read", f.Output.ToString()+f.Error.ToString());
    }
    [Fact]
    public async Task Environment_precedes_configuration_without_opening_it()
    {
        using var f = new Fixture(); using var h = new Handler(Body());
        Assert.Equal(0, await f.Run(h, ["--trace-id", Id, "--output", f.FilePath, "--config-file", Path.Combine(f.Root, "absent.json")]));
        Assert.Equal("Bearer "+Secret, h.Authorization); Assert.Equal(1, h.Calls); Assert.Equal("", f.Error.ToString());
    }
    [Fact]
    public async Task Cancellation_during_request_leaves_no_partial_file()
    {
        using var f = new Fixture(); using var cancellation = new CancellationTokenSource();
        using var h = new Handler(Body(), before: cancellation.Cancel);
        Assert.Equal(130, await f.Run(h, ct: cancellation.Token)); Assert.Equal(1, h.Calls); f.AssertUnwritten();
    }
    [Fact]
    public async Task Oversized_response_leaves_no_file()
    {
        using var f = new Fixture(); using var h = new Handler(new string('x', 16 * 1024 * 1024 + 1));
        Assert.Equal(2, await f.Run(h)); Assert.Equal(1, h.Calls); f.AssertUnwritten();
        Assert.Equal(Failure, f.Error.ToString().Replace("\r\n", "\n"));
    }
    [Fact]
    public async Task Excessive_embedded_depth_is_rejected_without_falling_open()
    {
        using var f = new Fixture(); using var h = new Handler(Body(new { content = new string('[', 70) + "\"\\u0073ynthetic-read-canary\"" + new string(']', 70) }));
        Assert.Equal(2, await f.Run(h)); f.AssertUnwritten(); Assert.DoesNotContain(Secret, f.Error.ToString());
    }
    [Fact]
    public async Task Invalid_read_token_header_is_a_safe_failure()
    {
        using var f = new Fixture(); using var h = new Handler(Body());
        Assert.Equal(2, await f.Run(h, env: _ => "synthetic-read-canary\r\nInjected: value"));
        Assert.Equal(0, h.Calls); f.AssertUnwritten(); Assert.DoesNotContain(Secret, f.Error.ToString());
    }
    [Fact]
    public async Task Write_token_is_never_used_as_read_auth()
    {
        using var f = new Fixture(); using var h = new Handler(Body());
        Assert.Equal(2, await f.Run(h, env: key => key == "Logfire__Token" ? Secret : null));
        Assert.Equal(0, h.Calls); f.AssertUnwritten(); Assert.DoesNotContain(Secret, f.Error.ToString());
    }
}
