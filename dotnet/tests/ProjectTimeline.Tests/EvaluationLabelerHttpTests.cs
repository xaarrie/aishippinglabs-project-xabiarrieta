using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using ProjectTimeline.EvaluationLabeler;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises rendered labels, protected writes, downloads, and startup readiness for the labeler.</summary>
public sealed class EvaluationLabelerHttpTests
{
    /// <summary>Checks that Razor renders complete encoded question and answer text without assigning a label.</summary>
    [Fact]
    public async Task RazorShowsExactLongQuestionAndAnswerAsEncodedTextWithoutAutomaticLabels()
    {
        var f = new LabelerFixture();
        var question = "\n<script>alert('question')</script> & \"quoted\" 日本語";
        var answer = "\n<img src=x onerror=alert(1)>\n" + new string('x', 45001) + "END-OF-FULL-ANSWER";
        f.WriteRows(LabelerFixture.Row(1, question, answer));
        await using var host = await LabelerHttpHost.Start(f);
        var response = await host.Client.GetAsync("/");
        var html = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(question, TextInPre(html, "question"));
        Assert.Equal(answer, TextInPre(html, "response"));
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<script>alert", html);
        Assert.Contains("Recorded outcome: Returned", html);
        Assert.Contains("Research status: Partial", html);
        Assert.Contains("0 / 1 labeled", html);
        Assert.Contains("Complete response JSON", html);
        Assert.Contains("Complete raw record JSON", html);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.False(File.Exists(f.Labels));
    }

    /// <summary>Checks encoded scenario-type display and the fallback when the optional per-record field is unusable.</summary>
    [Theory]
    [InlineData("[{\"header\":\"type\",\"value\":\"happy_path\"}]", "happy_path")]
    [InlineData("[null,42,{}, {\"header\":\"other\",\"value\":\"ignored\"},{\"header\":\"TYPE\",\"value\":\"  Exact Value  \"}]", "  Exact Value  ")]
    [InlineData("[{\"header\":\"type\",\"value\":\"<img src=x onerror=alert(1)> & \\\"quoted\\\"\"}]", "<img src=x onerror=alert(1)> & \"quoted\"")]
    [InlineData(null, "Not available")]
    [InlineData("null", "Not available")]
    [InlineData("{}", "Not available")]
    [InlineData("\"invalid\"", "Not available")]
    [InlineData("[]", "Not available")]
    [InlineData("[null,42,\"type\",{}]", "Not available")]
    [InlineData("[{\"header\":null,\"value\":\"ignored\"}]", "Not available")]
    [InlineData("[{\"header\":42,\"value\":\"ignored\"}]", "Not available")]
    [InlineData("[{\"header\":\"other\",\"value\":\"ignored\"}]", "Not available")]
    [InlineData("[{\"header\":\"type\"}]", "Not available")]
    [InlineData("[{\"header\":\"type\",\"value\":null}]", "Not available")]
    [InlineData("[{\"header\":\"type\",\"value\":42}]", "Not available")]
    [InlineData("[{\"header\":\"type\",\"value\":{}}]", "Not available")]
    [InlineData("[{\"header\":\"type\",\"value\":\"\"}]", "Not available")]
    [InlineData("[{\"header\":\"type\",\"value\":\" \\t\"}]", "Not available")]
    public async Task ScenarioTypeIsVisibleEncodedAndOptionalPerRecord(string? fields, string expected)
    {
        var f = new LabelerFixture();
        var row = JsonNode.Parse(LabelerFixture.Row(1))!;
        row["scenario"]!["type"] = "not-the-field-type";
        if (fields is not null) row["scenario"]!["fields"] = JsonNode.Parse(fields);
        f.WriteRows(row.ToJsonString(), LabelerFixture.Row(2));
        await using var host = await LabelerHttpHost.Start(f);
        var html = await host.Page("/?record=0");
        const string marker = "<span id=\"scenario-type\">";
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, "Scenario type must be visible in its metadata span.");
        var end = html.IndexOf("</span>", start, StringComparison.Ordinal);
        var encoded = html[(start + marker.Length)..end];
        Assert.Equal(expected, WebUtility.HtmlDecode(encoded));
        Assert.DoesNotContain("<", encoded);
        Assert.Contains("Scenario type:", html[..start]);
        Assert.True(end < html.IndexOf("<h2 id=\"question-title\">", StringComparison.Ordinal));
        Assert.Contains(marker + "Not available</span>", await host.Page("/?record=1"));
        Assert.Contains(marker + encoded + "</span>", await host.Page("/?record=0"));
        Assert.Contains("0 / 2 labeled", html);
        Assert.False(File.Exists(f.Labels));
    }

    /// <summary>Shows that a null legacy response does not fabricate an answer or hide saved failures and messages.</summary>
    [Fact]
    public async Task LegacyNullResponseShowsNoInventedAnswerAndKeepsSavedFailureAndMessages()
    {
        var f = new LabelerFixture();
        f.WriteRows(LabelerFixture.Row(1, content: null));
        await using var host = await LabelerHttpHost.Start(f);
        var html = await host.Page();
        Assert.Contains("No final answer was saved", html);
        Assert.Contains("LegacyFailure", html);
        Assert.Contains("Saved trace", html);
        Assert.DoesNotContain("id=\"response\"", html);
        Assert.Contains("0 / 1 labeled", html);
    }

    /// <summary>Checks that each Bad, category, and Good action persists without automatic navigation.</summary>
    [Fact]
    public async Task OneClickBadThenCategoryThenGoodPersistImmediatelyAndResumeWithoutAdvance()
    {
        var f = new LabelerFixture();
        await using (var host = await LabelerHttpHost.Start(f))
        {
            await host.Page();
            var bad = await host.Post("Bad", "uncategorized", 0);
            Assert.Equal(HttpStatusCode.OK, bad.StatusCode);
            using var result = JsonDocument.Parse(await bad.Content.ReadAsStringAsync());
            Assert.Equal(1, result.RootElement.GetProperty("pending").GetInt32());
            Assert.Equal(0, result.RootElement.GetProperty("record").GetInt32());
            Assert.Contains("uncategorized", File.ReadAllText(f.Labels));
            Assert.Contains("data-record=\"1\"", await host.Page()); // first unlabeled on a fresh load
            var same = await host.Page("/?record=0");
            Assert.Contains("Bad — uncategorized", WebUtility.HtmlDecode(same));
            Assert.Equal(HttpStatusCode.OK, (await host.Post("Bad", "hallucination", 1)).StatusCode);
            Assert.Contains("hallucination", File.ReadAllText(f.Labels));
            Assert.Equal(HttpStatusCode.OK, (await host.Post("Good", "", 2)).StatusCode);
            Assert.DoesNotContain("hallucination", File.ReadAllText(f.Labels));
            Assert.Equal(HttpStatusCode.Conflict, (await host.Post("Bad", "other", 2)).StatusCode);
            Assert.Contains("Good", File.ReadAllText(f.Labels));
        }
        await using var restart = await LabelerHttpHost.Start(f);
        Assert.Contains("1 / 2 labeled", await restart.Page());
        Assert.Contains("data-record=\"1\"", await restart.Page());
        Assert.Contains("Loaded saved label", await restart.Page("/?record=0"));
    }

    /// <summary>Resumes at a record still awaiting its Bad category even when every record has a label.</summary>
    [Fact]
    public async Task AllLabeledResumesAtPendingCategory()
    {
        var f = new LabelerFixture();
        using (var store = new LabelStore(f.Load(), f.Labels))
        {
            store.Save(0, "Good", "", 0);
            store.Save(1, "Bad", "uncategorized", 0);
        }
        await using var host = await LabelerHttpHost.Start(f);
        var html = await host.Page();
        Assert.Contains("data-record=\"1\"", html);
        Assert.Contains("2 / 2 labeled", html);
        Assert.Contains("1 Bad needs category", html);
    }

    /// <summary>Checks that invalid origin, antiforgery, path, and record inputs cannot write annotations.</summary>
    [Theory]
    [InlineData("missing-token", 400)]
    [InlineData("wrong-token", 400)]
    [InlineData("missing-cookie", 400)]
    [InlineData("foreign-origin", 403)]
    [InlineData("missing-origin", 403)]
    [InlineData("foreign-host", 400)]
    [InlineData("wrong-port", 400)]
    [InlineData("extra-path", 400)]
    [InlineData("extra-question", 400)]
    [InlineData("duplicate-record", 400)]
    [InlineData("unknown-label", 400)]
    [InlineData("invalid-category", 400)]
    [InlineData("good-with-category", 400)]
    [InlineData("outside-selection", 400)]
    public async Task WriteAttacksCannotAnnotateOrChoosePaths(string attack, int expected)
    {
        var f = new LabelerFixture();
        var input = File.ReadAllBytes(f.Input);
        await using var host = await LabelerHttpHost.Start(f);
        await host.Page();
        var fields = host.Fields("Bad", "uncategorized", 0);
        switch (attack)
        {
            case "missing-token": fields.RemoveAll(x => x.Key == "__RequestVerificationToken"); break;
            case "wrong-token": fields.RemoveAll(x => x.Key == "__RequestVerificationToken"); fields.Add(new("__RequestVerificationToken", "wrong")); break;
            case "extra-path": fields.Add(new("path", "../../human.csv")); break;
            case "extra-question": fields.Add(new("question", "Injected")); break;
            case "duplicate-record": fields.Add(new("record", "1")); break;
            case "unknown-label": fields.RemoveAll(x => x.Key == "label"); fields.Add(new("label", "Returned")); break;
            case "invalid-category": fields.RemoveAll(x => x.Key == "category"); fields.Add(new("category", "other,hallucination")); break;
            case "good-with-category": fields.RemoveAll(x => x.Key == "label"); fields.Add(new("label", "Good")); break;
            case "outside-selection": fields.RemoveAll(x => x.Key == "record"); fields.Add(new("record", "-1")); break;
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, "/?handler=Label") { Content = new FormUrlEncodedContent(fields) };
        if (attack != "missing-cookie") request.Headers.Add("Cookie", host.Cookie);
        if (attack != "missing-origin") request.Headers.Add("Origin", attack == "foreign-origin" ? "http://evil.test" : LabelerHttpHost.Origin);
        if (attack == "foreign-host") request.Headers.Host = "evil.test:5198";
        if (attack == "wrong-port") request.Headers.Host = "localhost:1234";
        var response = await host.Client.SendAsync(request);
        Assert.Equal(expected, (int)response.StatusCode);
        Assert.False(File.Exists(f.Labels));
        Assert.Equal(input, File.ReadAllBytes(f.Input));
    }

    /// <summary>Rejects query inputs that attempt to select other files or out-of-range records.</summary>
    [Theory]
    [InlineData("/?path=../../secret")]
    [InlineData("/?record=1000")]
    [InlineData("/?record=0&record=1")]
    [InlineData("/?handler=Download&path=anything")]
    public async Task GetCannotSelectArbitraryFiles(string path)
    {
        await using var host = await LabelerHttpHost.Start(new LabelerFixture());
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync(path)).StatusCode);
    }

    /// <summary>Checks that embedded script and stylesheet content do not depend on the process working directory.</summary>
    [Theory]
    [InlineData("/labeler.js", "text/javascript", "__RequestVerificationToken")]
    [InlineData("/labeler.css", "text/css", "pre-wrap")]
    public async Task EmbeddedSelfAssetsWorkOutsideProjectWorkingDirectory(string path, string media, string marker)
    {
        await using var host = await LabelerHttpHost.Start(new LabelerFixture());
        var response = await host.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(media, response.Content.Headers.ContentType!.MediaType);
        Assert.Contains(marker, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Starts the built executable from the repository root and checks its page and embedded assets.</summary>
    [Fact]
    public async Task BuiltDllServesRazorAndEmbeddedAssetsFromRepositoryRoot()
    {
        var f = new LabelerFixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "dotnet", "ProjectTimeline.sln"))) root = root.Parent;
        Assert.NotNull(root);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root.FullName, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        // Use the executable assembly, not WebApi startup or dotnet run/project content discovery.
        foreach (var arg in new[] { typeof(LabelerApp).Assembly.Location, "--input", f.Input, "--labels", f.Labels, "--port", port.ToString() })
            start.ArgumentList.Add(arg);
        start.Environment["ASPNETCORE_URLS"] = "http://192.0.2.1:1"; // Must be ignored, not bound.
        using var processExited = new CancellationTokenSource();
        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.Exited += (_, _) => processExited.Cancel();
        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
                { BaseAddress = new Uri($"http://localhost:{port}"), Timeout = TimeSpan.FromSeconds(2) };
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            HttpResponseMessage page;
            try { page = await WaitForReadinessAsync(client, deadline.Token, processExited.Token); }
            catch (InvalidOperationException error) when (processExited.IsCancellationRequested)
            {
                throw new InvalidOperationException("Labeler exited: " + await stderr, error);
            }
            using (page)
            {
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                var html = await page.Content.ReadAsStringAsync();
                Assert.Equal("Same question", TextInPre(html, "question"));
                Assert.Equal("Full answer", TextInPre(html, "response"));
                Assert.Contains("__RequestVerificationToken", html);
            }
            Assert.Contains("__RequestVerificationToken", await client.GetStringAsync("/labeler.js"));
            Assert.Contains("pre-wrap", await client.GetStringAsync("/labeler.css"));
            Assert.False(File.Exists(f.Labels));
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true); // Only the process this test owns.
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await Task.WhenAll(stdout, stderr);
        }
    }

    /// <summary>Checks that download returns committed CSV and refuses a file changed externally.</summary>
    [Fact]
    public async Task DownloadReturnsOnlyConfirmedCsvAndRejectsExternalChanges()
    {
        var f = new LabelerFixture();
        await using var host = await LabelerHttpHost.Start(f);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("/?handler=Download")).StatusCode);
        Assert.False(File.Exists(f.Labels));
        Assert.Contains("id=\"download\"", await host.Page());
        Assert.Equal(HttpStatusCode.OK, (await host.Post("Bad", "uncategorized", 0)).StatusCode);
        var download = await host.Client.GetAsync("/?handler=Download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("text/csv", download.Content.Headers.ContentType!.MediaType);
        Assert.Contains("evaluation-labels.csv", download.Content.Headers.ContentDisposition!.ToString());
        Assert.Equal(File.ReadAllBytes(f.Labels), await download.Content.ReadAsByteArrayAsync());
        File.AppendAllText(f.Labels, "External edit");
        var bytes = File.ReadAllBytes(f.Labels);
        Assert.Equal(HttpStatusCode.Conflict, (await host.Client.GetAsync("/?handler=Download")).StatusCode);
        Assert.Equal(bytes, File.ReadAllBytes(f.Labels));
    }

    /// <summary>Checks that a friendly conflict leaves externally edited CSV untouched.</summary>
    [Fact]
    public async Task ExternalCsvChangeReturnsFriendlyConflictWithoutClobber()
    {
        var f = new LabelerFixture();
        await using var host = await LabelerHttpHost.Start(f);
        await host.Page();
        Assert.Equal(HttpStatusCode.OK, (await host.Post("Good", "", 0)).StatusCode);
        File.AppendAllText(f.Labels, "External edit");
        var bytes = File.ReadAllBytes(f.Labels);
        var response = await host.Post("Bad", "other", 1);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Reload before editing", await response.Content.ReadAsStringAsync());
        Assert.Equal(bytes, File.ReadAllBytes(f.Labels));
    }

    /// <summary>Retries a per-probe timeout while the overall startup deadline remains active.</summary>
    [Fact]
    public async Task ReadinessRetriesOwnRequestTimeoutBeforeReady()
    {
        using var probe = new ReadinessProbe((attempt, _) => attempt == 1
            ? Task.FromException<HttpResponseMessage>(new TaskCanceledException("Request timed out.", new TimeoutException()))
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using var client = new HttpClient(probe) { BaseAddress = new Uri("http://localhost") };
        var pauses = 0;
        using var response = await WaitForReadinessAsync(client, CancellationToken.None,
            retryDelay: _ => { pauses++; return Task.CompletedTask; });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, probe.Attempts);
        Assert.Equal(1, pauses);
    }

    /// <summary>Retries a local connection refusal while waiting for startup readiness.</summary>
    [Fact]
    public async Task ReadinessRetriesConnectionRefusalBeforeReady()
    {
        using var probe = new ReadinessProbe((attempt, _) => attempt == 1
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ConnectionError,
                "Connection refused.", new SocketException((int)SocketError.ConnectionRefused)))
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using var client = new HttpClient(probe) { BaseAddress = new Uri("http://localhost") };
        var pauses = 0;
        using var response = await WaitForReadinessAsync(client, CancellationToken.None,
            retryDelay: _ => { pauses++; return Task.CompletedTask; });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, probe.Attempts);
        Assert.Equal(1, pauses);
    }

    /// <summary>Checks that overall cancellation halts readiness probing whether it occurs before or between requests.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ReadinessPropagatesDeadlineOrExternalCancellationWithoutFurtherAttempts(bool external, bool beforeProbe)
    {
        using var deadline = new CancellationTokenSource();
        using var cancellation = new CancellationTokenSource();
        var stop = external ? cancellation : deadline;
        if (beforeProbe) stop.Cancel();
        using var probe = new ReadinessProbe((_, _) => Task.FromException<HttpResponseMessage>(
            new TaskCanceledException("Request timed out.", new TimeoutException())));
        using var client = new HttpClient(probe) { BaseAddress = new Uri("http://localhost") };
        var pauses = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForReadinessAsync(client, deadline.Token,
            cancellationToken: cancellation.Token, retryDelay: token =>
            {
                if (++pauses == 3) stop.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }));
        Assert.True(stop.IsCancellationRequested);
        Assert.Equal(beforeProbe ? 0 : 3, probe.Attempts);
        Assert.Equal(beforeProbe ? 0 : 3, pauses);
    }

    /// <summary>Does not retry a probe if the overall deadline or external cancellation occurs in flight.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadinessDoesNotRetryTimeoutWhenDeadlineOrExternalCancellationFiresDuringProbe(bool external)
    {
        using var deadline = new CancellationTokenSource();
        using var cancellation = new CancellationTokenSource();
        using var probe = new ReadinessProbe((_, token) =>
        {
            (external ? cancellation : deadline).Cancel();
            Assert.True(token.IsCancellationRequested);
            return Task.FromException<HttpResponseMessage>(new TaskCanceledException("Request timed out.", new TimeoutException()));
        });
        using var client = new HttpClient(probe) { BaseAddress = new Uri("http://localhost") };
        var pauses = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForReadinessAsync(client, deadline.Token,
            cancellationToken: cancellation.Token, retryDelay: _ => { pauses++; return Task.CompletedTask; }));
        Assert.Equal(1, probe.Attempts);
        Assert.Equal(0, pauses);
    }

    /// <summary>Rejects readiness when the process exits before a probe, in flight, after a response, or during retry delay.</summary>
    [Theory]
    [InlineData("before-probe")]
    [InlineData("during-probe")]
    [InlineData("after-response")]
    [InlineData("retry-delay")]
    public async Task ReadinessFailsOnProcessExitWithoutSendingOrAcceptingAnotherProbe(string when)
    {
        using var exited = new CancellationTokenSource();
        if (when == "before-probe") exited.Cancel();
        using var content = new DisposalTrackingContent();
        using var ready = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        using var probe = new ReadinessProbe((_, token) =>
        {
            if (when == "during-probe")
            {
                exited.Cancel();
                return Task.FromCanceled<HttpResponseMessage>(token);
            }
            if (when == "after-response")
            {
                exited.Cancel();
                return Task.FromResult(ready);
            }
            return Task.FromException<HttpResponseMessage>(new TaskCanceledException("Request timed out.", new TimeoutException()));
        });
        using var client = new HttpClient(probe) { BaseAddress = new Uri("http://localhost") };
        var pauses = 0;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => WaitForReadinessAsync(client,
            CancellationToken.None, exited.Token, retryDelay: token =>
            {
                pauses++;
                exited.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }));
        Assert.Contains("Labeler exited", error.Message);
        Assert.Equal(when == "before-probe" ? 0 : 1, probe.Attempts);
        Assert.Equal(when == "retry-delay" ? 1 : 0, pauses);
        if (when == "after-response") Assert.True(content.Disposed);
    }

    /// <summary>Preserves overall cancellation classification even if the process has also exited.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadinessDoesNotReclassifyOverallCancellationAsProcessExit(bool external)
    {
        using var deadline = new CancellationTokenSource();
        using var cancellation = new CancellationTokenSource();
        using var exited = new CancellationTokenSource();
        using var probe = new ReadinessProbe((_, token) =>
        {
            exited.Cancel();
            (external ? cancellation : deadline).Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        });
        using var client = new HttpClient(probe) { BaseAddress = new Uri("http://localhost") };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForReadinessAsync(client,
            deadline.Token, exited.Token, cancellation.Token));
        Assert.Equal(1, probe.Attempts);
    }

    /// <summary>Does not retry unexpected cancellation or a transport error other than connection refusal.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadinessDoesNotRetryUnrelatedCancellationOrConnectionErrors(bool canceled)
    {
        Exception failure = canceled ? new TaskCanceledException("Not an HTTP request timeout.")
            : new HttpRequestException(HttpRequestError.ConnectionError, "Connection reset.",
                new SocketException((int)SocketError.ConnectionReset));
        using var probe = new ReadinessProbe((_, _) => Task.FromException<HttpResponseMessage>(failure));
        using var client = new HttpClient(probe) { BaseAddress = new Uri("http://localhost") };
        var pauses = 0;
        var error = await Record.ExceptionAsync(() => WaitForReadinessAsync(client, CancellationToken.None,
            retryDelay: _ => { pauses++; return Task.CompletedTask; }));
        Assert.Same(failure, error);
        Assert.Equal(1, probe.Attempts);
        Assert.Equal(0, pauses);
    }

    /// <summary>Rejects an HTTP error without retrying and releases the failed response.</summary>
    [Fact]
    public async Task ReadinessDoesNotRetryHttpErrorsAndDisposesFailedResponse()
    {
        using var content = new DisposalTrackingContent();
        using var unavailable = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = content };
        using var probe = new ReadinessProbe((_, _) => Task.FromResult(unavailable));
        using var client = new HttpClient(probe) { BaseAddress = new Uri("http://localhost") };
        var pauses = 0;
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => WaitForReadinessAsync(client,
            CancellationToken.None, retryDelay: _ => { pauses++; return Task.CompletedTask; }));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.True(content.Disposed);
        Assert.Equal(1, probe.Attempts);
        Assert.Equal(0, pauses);
    }

    /// <summary>Polls the child process endpoint, retrying startup-only failures within the overall deadline.</summary>
    private static async Task<HttpResponseMessage> WaitForReadinessAsync(HttpClient client,
        CancellationToken deadline, CancellationToken processExited = default,
        CancellationToken cancellationToken = default, Func<CancellationToken, Task>? retryDelay = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline, processExited, cancellationToken);
        try
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                stop.Token.ThrowIfCancellationRequested();
                try
                {
                    var response = await client.GetAsync("/", stop.Token);
                    try
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        response.EnsureSuccessStatusCode();
                        return response;
                    }
                    catch
                    {
                        response.Dispose();
                        throw;
                    }
                }
                catch (HttpRequestException error) when (!stop.IsCancellationRequested
                    && error.HttpRequestError == HttpRequestError.ConnectionError
                    && error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
                {
                    // Only local startup refusal is retryable, not HTTP errors or other transport failures.
                }
                catch (TaskCanceledException error) when (!stop.IsCancellationRequested && error.InnerException is TimeoutException)
                {
                    // HttpClient's own per-attempt timeout must not consume or replace the total deadline.
                }
                stop.Token.ThrowIfCancellationRequested();
                await (retryDelay?.Invoke(stop.Token) ?? Task.Delay(100, stop.Token));
            }
            throw new TimeoutException("Labeler did not become ready.");
        }
        catch (OperationCanceledException) when (processExited.IsCancellationRequested
            && !deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("Labeler exited before HTTP readiness.");
        }
    }

    /// <summary>Scripts readiness requests without starting a process or opening a socket.</summary>
    /// <param name="send">Callback receiving the attempt number and the probe cancellation token.</param>
    private sealed class ReadinessProbe(Func<int, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        /// <summary>Gets the number of attempted probes.</summary>
        public int Attempts { get; private set; }

        /// <summary>Advances the attempt count and runs the script for this probe.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(++Attempts, cancellationToken);
    }

    /// <summary>Makes disposal of the response content observable.</summary>
    private sealed class DisposalTrackingContent() : StringContent("Ready")
    {
        /// <summary>Gets whether the content disposal path ran.</summary>
        public bool Disposed { get; private set; }

        /// <summary>Records disposal before delegating to the base content.</summary>
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>Extracts and decodes the content of the named preformatted HTML element.</summary>
    private static string TextInPre(string html, string id)
    {
        var start = html.IndexOf("<pre id=\"" + id + "\"", StringComparison.Ordinal);
        var span = html.IndexOf("<span>", start, StringComparison.Ordinal) + "<span>".Length;
        return WebUtility.HtmlDecode(html[span..html.IndexOf("</span>", span, StringComparison.Ordinal)]);
    }
}

/// <summary>Owns the in-process labeler and builds HTTP requests against its real form contract.</summary>
/// <param name="app">Started labeler app running on the test server.</param>
/// <param name="client">Client connected to the in-process app.</param>
internal sealed class LabelerHttpHost(WebApplication app, HttpClient client) : IAsyncDisposable
{
    /// <summary>Expected local origin used by fixture navigation and form submissions.</summary>
    public const string Origin = "http://localhost:5198";

    /// <summary>Gets the client used for the labeler routes.</summary>
    public HttpClient Client { get; } = client;

    /// <summary>Gets the antiforgery request token extracted from the latest page.</summary>
    public string Token { get; private set; } = "";

    /// <summary>Gets the antiforgery cookie retained from page navigation.</summary>
    public string Cookie { get; private set; } = "";

    /// <summary>Starts the real labeler pipeline over the fixture's synthetic files.</summary>
    public static async Task<LabelerHttpHost> Start(LabelerFixture fixture)
    {
        var app = LabelerApp.Create(new(fixture.Input, fixture.Labels), b => b.WebHost.UseTestServer());
        await app.StartAsync();
        var client = app.GetTestClient();
        client.BaseAddress = new Uri(Origin);
        return new(app, client);
    }
    /// <summary>Reads the requested page and captures its antiforgery state for later submissions.</summary>
    public async Task<string> Page(string path = "/")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (Cookie.Length > 0) request.Headers.Add("Cookie", Cookie);
        var response = await Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        if (response.Headers.TryGetValues("Set-Cookie", out var values)) Cookie = values.First().Split(';')[0];
        var html = await response.Content.ReadAsStringAsync();
        var name = html.IndexOf("name=\"__RequestVerificationToken\"", StringComparison.Ordinal);
        var start = html.IndexOf("value=\"", name, StringComparison.Ordinal) + "value=\"".Length;
        Token = WebUtility.HtmlDecode(html[start..html.IndexOf('"', start)]);
        return html;
    }
    /// <summary>Builds the fields expected by a label save form, including its revision and request token.</summary>
    public List<KeyValuePair<string, string>> Fields(string label, string category, long revision)
        => [new("record", "0"), new("label", label), new("category", category),
            new("expectedRevision", revision.ToString(System.Globalization.CultureInfo.InvariantCulture)), new("__RequestVerificationToken", Token)];

    /// <summary>Submits a label with the fixture's current cookie and local origin.</summary>
    public async Task<HttpResponseMessage> Post(string label, string category, long revision)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/?handler=Label") { Content = new FormUrlEncodedContent(Fields(label, category, revision)) };
        request.Headers.Add("Cookie", Cookie);
        request.Headers.Add("Origin", Origin);
        return await Client.SendAsync(request);
    }
    /// <summary>Disposes the HTTP client and shuts down the test host.</summary>
    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await app.DisposeAsync();
    }
}
