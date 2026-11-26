using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationWeb;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises the comparison host's file browser, snapshots, and protected annotation routes.</summary>
public sealed class EvaluationComparisonWebTests
{
    /// <summary>Checks the protected embedded landing page and empty selection in a fresh host.</summary>
    [Fact]
    public async Task EmptyIsolatedHostHasProtectedEmbeddedPageAndNoSelectedFile()
    {
        await using var host = await Host.Start();
        var response = await host.Client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Human", html);
        Assert.Contains("LLM", html);
        Assert.Contains("/app.mjs", html);
        Assert.DoesNotContain(host.Root, html);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/app.mjs")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/state.mjs")).StatusCode);
        var inputModule = await host.Client.GetAsync("/input.mjs");
        Assert.Equal(HttpStatusCode.OK, inputModule.StatusCode);
        Assert.Equal("text/javascript", inputModule.Content.Headers.ContentType!.MediaType);
        Assert.Contains("no-store", inputModule.Headers.CacheControl!.ToString());
        Assert.Contains("default-src 'none'", inputModule.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", inputModule.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/styles.css")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("/Program.cs")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/snapshot")).StatusCode);
        Assert.Empty(Directory.GetFiles(host.Root));
        Assert.Equal(["ProjectTimeline.Evaluation"], typeof(ComparisonHost).Assembly.GetReferencedAssemblies()
            .Select(assembly => assembly.Name!).Where(name => name.StartsWith("ProjectTimeline.", StringComparison.Ordinal)));
    }

    /// <summary>Lists available JSONL files and navigable directories without exposing unrelated files.</summary>
    [Fact]
    public async Task SelectorListsOnlyExistingJsonlAndNavigableDirectories()
    {
        await using var host = await Host.Start();
        host.Seed();
        await File.WriteAllTextAsync(Path.Combine(host.Root, "not-data.txt"), "not exposed");
        var listing = await host.Json("/api/directory");
        Assert.Equal("", listing["path"]!.GetValue<string>());
        Assert.Null(listing["parent"]);
        Assert.Empty(listing["files"]!.AsArray());
        Assert.Equal("nested", listing["directories"]![0]!["path"]!.GetValue<string>());
        listing = await host.Json("/api/directory?path=nested");
        Assert.Equal("", listing["parent"]!.GetValue<string>());
        Assert.Equal("nested/synthetic.jsonl", listing["files"]![0]!["path"]!.GetValue<string>());
        var snapshot = await host.Snapshot();
        Assert.Equal(3, snapshot["entries"]!.AsArray().Count);
        Assert.Equal("20261102-12:30:15", snapshot["entries"]![0]!["date"]!.GetValue<string>());
        Assert.Equal("Human", snapshot["entries"]![0]!["judgeType"]!.GetValue<string>());
        Assert.Equal("<script>synthetic</script>", snapshot["entries"]![0]!["question"]!.GetValue<string>());
        Assert.Equal(JsonValueKind.Null, JsonSerializer.SerializeToElement(snapshot["entries"]![2]!["response"]).ValueKind);
    }

    /// <summary>Checks that snapshot JSON preserves native input values independently of response data and metadata.</summary>
    [Theory]
    [InlineData("\"line one\\n<script>not markup</script>\"")]
    [InlineData("{\"Rating\":\"source context\",\"Text\":\"not a wrapper\",\"nested\":[0,false]}")]
    [InlineData("[\"text\",{\"response\":[]}]")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("0")]
    [InlineData("false")]
    public async Task SnapshotExposesNativeInputWithoutChangingResponseOrMetadata(string json)
    {
        await using var host = await Host.Start();
        host.Seed();
        var source = JsonNode.Parse(File.ReadLines(host.FilePath).First())!.AsObject();
        source["Input"] = JsonNode.Parse(json);
        await File.WriteAllTextAsync(host.FilePath, source.ToJsonString() + "\n");
        var entry = (await host.Snapshot())["entries"]![0]!.AsObject();
        Assert.True(entry.ContainsKey("input"), "Snapshot must explicitly expose native input, including null.");
        Assert.True(JsonNode.DeepEquals(source["Input"], entry["input"]));
        Assert.True(JsonNode.DeepEquals(source["Response"], entry["response"]));
        Assert.Equal(source["Question"]!.GetValue<string>(), entry["question"]!.GetValue<string>());
        Assert.Equal(source["Explanation"]!.GetValue<string>(), entry["explanation"]!.GetValue<string>());
        await host.Session();
        var edit = host.Edit((await host.Snapshot())["version"]!.GetValue<string>());
        var saved = await host.Post(edit);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var acknowledgment = JsonNode.Parse(await saved.Content.ReadAsStringAsync())!;
        Assert.True(JsonNode.DeepEquals(source["Input"], acknowledgment["entries"]![0]!["input"]));
        var persisted = JsonNode.Parse(File.ReadLines(host.FilePath).First())!;
        Assert.True(JsonNode.DeepEquals(source["Input"], persisted["Input"]));
        Assert.True(JsonNode.DeepEquals(source["Response"], persisted["Response"]));
    }

    /// <summary>Checks that a legacy row exposes null input and that rating it does not add source context.</summary>
    [Fact]
    public async Task LegacySnapshotExposesNullInputAndAnnotationKeepsItAbsentInMeaning()
    {
        await using var host = await Host.Start();
        host.Seed();
        var source = JsonNode.Parse(File.ReadLines(host.FilePath).First())!.AsObject();
        source.Remove("Input");
        await File.WriteAllTextAsync(host.FilePath, source.ToJsonString() + "\n");
        await host.Session();
        var before = await host.Snapshot();
        Assert.True(before["entries"]![0]!.AsObject().ContainsKey("input"));
        Assert.Null(before["entries"]![0]!["input"]);
        var response = await host.Post(host.Edit(before["version"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null((await host.Snapshot())["entries"]![0]!["input"]);
        Assert.Equal(JsonValueKind.Null,
            EvaluationJsonl.DeserializeFile(await File.ReadAllTextAsync(host.FilePath))[0].Input!.Value.ValueKind);
    }

    /// <summary>Rejects paths outside the selection rules for both reads and annotation writes.</summary>
    [Theory]
    [InlineData("../outside.jsonl")]
    [InlineData("nested/../../outside.jsonl")]
    [InlineData("/absolute.jsonl")]
    [InlineData("C:/outside.jsonl")]
    [InlineData("nested\\synthetic.jsonl")]
    [InlineData("nested/./synthetic.jsonl")]
    [InlineData("nested/synthetic.jsonl:stream")]
    [InlineData("nested/not-data.txt")]
    public async Task InvalidFilePathsCannotReadOrMutate(string file)
    {
        await using var host = await Host.Start();
        host.Seed();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await host.Client.GetAsync("/api/snapshot?file=" + Uri.EscapeDataString(file))).StatusCode);
        await host.Session();
        var edit = host.Edit("unused");
        edit["file"] = file;
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Post(edit)).StatusCode);
    }

    /// <summary>Rejects absolute and parent-directory navigation through the directory endpoint.</summary>
    [Theory]
    [InlineData("../")]
    [InlineData("nested/..")]
    [InlineData("C:/")]
    public async Task DirectoryTraversalIsRejected(string path)
    {
        await using var host = await Host.Start();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await host.Client.GetAsync("/api/directory?path=" + Uri.EscapeDataString(path))).StatusCode);
    }

    /// <summary>Does not create missing data and surfaces malformed files as errors.</summary>
    [Fact]
    public async Task MissingFilesAreNotCreatedAndMalformedFilesAreVisibleErrors()
    {
        await using var host = await Host.Start();
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("/api/snapshot?file=missing.jsonl")).StatusCode);
        Assert.False(File.Exists(Path.Combine(host.Root, "missing.jsonl.lock")));
        await File.WriteAllTextAsync(Path.Combine(host.Root, "invalid.jsonl"), "not json");
        var response = await host.Client.GetAsync("/api/snapshot?file=invalid.jsonl");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("error", await response.Content.ReadAsStringAsync());
    }

    /// <summary>Checks role-specific edits on the original file and protects its response against stale writes.</summary>
    [Fact]
    public async Task TypedRoleEditsSaveOriginalPathAndRejectStaleVersionsWithoutChangingResponse()
    {
        await using var host = await Host.Start();
        host.Seed();
        await host.Session();
        var before = await host.Snapshot();
        var edit = host.Edit(before["version"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await host.Post(edit)).StatusCode);
        var saved = await host.Snapshot();
        Assert.NotEqual(before["version"]!.GetValue<string>(), saved["version"]!.GetValue<string>());
        Assert.Equal("Good", saved["entries"]![0]!["rating"]!.GetValue<string>());
        Assert.Equal("draft <img onerror=alert(1)>", saved["entries"]![0]!["explanation"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(before["entries"]![0]!["response"], saved["entries"]![0]!["response"]));
        Assert.True(before["entries"]![0]!.AsObject().ContainsKey("input"));
        Assert.True(JsonNode.DeepEquals(before["entries"]![0]!["input"], saved["entries"]![0]!["input"]));
        Assert.True(JsonNode.DeepEquals(before["entries"]![1], saved["entries"]![1]));
        Assert.Equal(HttpStatusCode.Conflict, (await host.Post(edit)).StatusCode);
        edit["version"] = saved["version"]!.GetValue<string>();
        edit["judgeType"] = "LLM";
        edit.Remove("rating");
        edit["correction"] = "Good";
        Assert.Equal(HttpStatusCode.OK, (await host.Post(edit)).StatusCode);
        var entries = EvaluationJsonl.DeserializeFile(await File.ReadAllTextAsync(host.FilePath));
        Assert.Equal(EvaluationRating.Bad, entries.Single(e => e.JudgeType == JudgeType.LLM).Rating);
        Assert.Equal(EvaluationRating.Good, entries.Single(e => e.JudgeType == JudgeType.LLM).Correction);
        Assert.Equal(EvaluationRating.Good, entries[0].Rating);
        Assert.Equal("source context", entries[0].Input!.Value.GetProperty("Rating").GetString());
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(host.FilePath)!, "*.jsonl"));
    }

    /// <summary>Checks that managed annotations persist across a rejected HTTP update and comparison rebuild.</summary>
    [Fact]
    public async Task ManagedRoleAnnotationsSurviveHttpConflictAndProjectionRebuild()
    {
        await using var host = await Host.Start();
        host.Seed();
        foreach (var csv in EvaluationTestRun.CorpusFiles.Values)
            await File.WriteAllTextAsync(Path.Combine(host.Root, csv), "Number,Question\n1,Question\n");
        var run = await EvaluationTestRun.OpenAsync(host.Root, "managed", "search");
        foreach (var entry in EvaluationJsonl.DeserializeFile(await File.ReadAllTextAsync(host.FilePath)).Where(e => e.Number == 1))
            await run.PublishCaseAsync(new EvaluationEntry(entry.Date, entry.Number, entry.Question, entry.Category,
                entry.ScenarioType, entry.JudgeType == JudgeType.Human ? null : entry.Rating, null, "",
                entry.JudgeType, entry.Response, entry.Input));
        await host.Session();
        const string url = "/api/snapshot?file=managed/search/comparison.jsonl";
        var before = await host.Json(url);
        var edit = host.Edit(before["version"]!.GetValue<string>());
        edit["file"] = "managed/search/comparison.jsonl";
        Assert.Equal(HttpStatusCode.OK, (await host.Post(edit)).StatusCode);
        var human = await File.ReadAllBytesAsync(run.HumanPath);
        var llm = await File.ReadAllBytesAsync(run.LlmPath);
        Assert.Equal(HttpStatusCode.Conflict, (await host.Post(edit)).StatusCode);
        Assert.Equal(human, await File.ReadAllBytesAsync(run.HumanPath));
        Assert.Equal(llm, await File.ReadAllBytesAsync(run.LlmPath));
        var saved = await host.Json(url);
        edit["version"] = saved["version"]!.GetValue<string>();
        edit["judgeType"] = "LLM";
        edit.Remove("rating");
        edit["correction"] = "Good";
        Assert.Equal(HttpStatusCode.OK, (await host.Post(edit)).StatusCode);
        var roles = EvaluationJsonl.DeserializeFile(await File.ReadAllTextAsync(run.HumanPath))
            .Concat(EvaluationJsonl.DeserializeFile(await File.ReadAllTextAsync(run.LlmPath))).ToArray();
        Assert.Equal(EvaluationRating.Good, roles.Single(e => e.JudgeType == JudgeType.Human).Rating);
        Assert.Equal(EvaluationRating.Good, roles.Single(e => e.JudgeType == JudgeType.LLM).Correction);
        Assert.Equal(EvaluationRating.Bad, roles.Single(e => e.JudgeType == JudgeType.LLM).Rating);
        var expected = await host.Json(url);
        File.Delete(run.ComparisonPath); // Only this disposable fixture's derived projection.
        await run.ReadAsync();
        var rebuilt = await host.Json(url);
        Assert.True(JsonNode.DeepEquals(expected, rebuilt));
        Assert.True(JsonNode.DeepEquals(before["entries"]![0]!["response"], rebuilt["entries"]![0]!["response"]));
        Assert.True(JsonNode.DeepEquals(before["entries"]![1]!["response"], rebuilt["entries"]![1]!["response"]));
    }

    /// <summary>Checks optimistic concurrency when another request or an external edit changes the file.</summary>
    [Fact]
    public async Task ExternalChangesAndConcurrentRequestsDoNotSilentlyOverwrite()
    {
        await using var host = await Host.Start();
        host.Seed();
        await host.Session();
        var snapshot = await host.Snapshot();
        var edit = host.Edit(snapshot["version"]!.GetValue<string>());
        await File.AppendAllTextAsync(host.FilePath, "\n");
        Assert.Equal(HttpStatusCode.Conflict, (await host.Post(edit)).StatusCode);
        Assert.EndsWith("\n\n", await File.ReadAllTextAsync(host.FilePath));
        snapshot = await host.Snapshot();
        edit["version"] = snapshot["version"]!.GetValue<string>();
        var responses = await Task.WhenAll(host.Post(edit), host.Post(edit));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
    }

    /// <summary>Requires local authority, the expected origin, and the matching antiforgery token and cookie to mutate.</summary>
    [Theory]
    [InlineData("missing-token", 400)]
    [InlineData("wrong-token", 400)]
    [InlineData("missing-cookie", 400)]
    [InlineData("missing-origin", 403)]
    [InlineData("foreign-origin", 403)]
    [InlineData("null-origin", 403)]
    [InlineData("foreign-host", 400)]
    [InlineData("wrong-port", 400)]
    [InlineData("cross-site", 403)]
    public async Task MutationRequiresExactLocalAuthorityOriginAndAntiforgery(string attack, int status)
    {
        await using var host = await Host.Start();
        host.Seed();
        await host.Session();
        var snapshot = await host.Snapshot();
        var original = await File.ReadAllTextAsync(host.FilePath);
        using var request = host.Request(host.Edit(snapshot["version"]!.GetValue<string>()));
        switch (attack)
        {
            case "missing-token": request.Headers.Remove("X-Evaluation-CSRF"); break;
            case "wrong-token": request.Headers.Remove("X-Evaluation-CSRF"); request.Headers.Add("X-Evaluation-CSRF", "invalid"); break;
            case "missing-cookie": request.Headers.Remove("Cookie"); break;
            case "missing-origin": request.Headers.Remove("Origin"); break;
            case "foreign-origin": request.Headers.Remove("Origin"); request.Headers.Add("Origin", "http://evil.invalid"); break;
            case "null-origin": request.Headers.Remove("Origin"); request.Headers.Add("Origin", "null"); break;
            case "foreign-host": request.Headers.Host = "evil.invalid:7733"; break;
            case "wrong-port": request.Headers.Host = "127.0.0.1:7734"; break;
            case "cross-site": request.Headers.Add("Sec-Fetch-Site", "cross-site"); break;
        }
        Assert.Equal(status, (int)(await host.Client.SendAsync(request)).StatusCode);
        Assert.Equal(original, await File.ReadAllTextAsync(host.FilePath));
    }

    /// <summary>Rejects malformed annotations and immutable fields without changing the selected file.</summary>
    [Theory]
    [InlineData("response", "forbidden")]
    [InlineData("input", "forbidden")]
    [InlineData("Input", "forbidden")]
    [InlineData("Response", "forbidden")]
    [InlineData("rating", "Excellent")]
    [InlineData("correction", "Good")]
    [InlineData("judgeType", "Robot")]
    [InlineData("explanation", null)]
    [InlineData("version", "")]
    public async Task InvalidAnnotationBodiesCannotChangeFile(string property, string? value)
    {
        await using var host = await Host.Start();
        host.Seed();
        await host.Session();
        var edit = host.Edit((await host.Snapshot())["version"]!.GetValue<string>());
        edit[property] = value;
        var original = await File.ReadAllTextAsync(host.FilePath);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Post(edit)).StatusCode);
        Assert.Equal(original, await File.ReadAllTextAsync(host.FilePath));
    }

    /// <summary>Checks that an LLM rating is immutable and that clearing its annotation writes null.</summary>
    [Fact]
    public async Task LlmOriginalRatingIsNotEditableAndEmptyAnnotationNormalizesToNull()
    {
        await using var host = await Host.Start();
        host.Seed();
        await host.Session();
        var edit = host.Edit((await host.Snapshot())["version"]!.GetValue<string>());
        edit["judgeType"] = "LLM";
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Post(edit)).StatusCode);
        edit.Remove("rating");
        edit["correction"] = "";
        Assert.Equal(HttpStatusCode.OK, (await host.Post(edit)).StatusCode);
        Assert.Null((await host.Snapshot())["entries"]![1]!["correction"]);
        edit["version"] = (await host.Snapshot())["version"]!.GetValue<string>();
        edit["number"] = 999;
        Assert.Equal(HttpStatusCode.NotFound, (await host.Post(edit)).StatusCode);
    }

    /// <summary>Checks that read-only endpoints also verify the incoming host and origin.</summary>
    [Fact]
    public async Task ReadEndpointsAlsoRejectForeignHostAndOrigin()
    {
        await using var host = await Host.Start();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/directory");
        request.Headers.Host = "evil.invalid:7733";
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.SendAsync(request)).StatusCode);
        using var foreign = new HttpRequestMessage(HttpMethod.Get, "/api/session");
        foreign.Headers.Add("Origin", "http://evil.invalid");
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.SendAsync(foreign)).StatusCode);
    }

    /// <summary>Checks that linked paths are rejected for files, directories, and write sidecars.</summary>
    [SymbolicLinkFact]
    public async Task ReparseFilesDirectoriesAndSidecarsAreRejected()
    {
        await using var host = await Host.Start();
        host.Seed();
        var outside = Path.Combine(AppContext.BaseDirectory, "evaluation-comparison-web-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        var target = Path.Combine(outside, "synthetic.jsonl");
        File.Copy(host.FilePath, target);
        Directory.CreateSymbolicLink(Path.Combine(host.Root, "linked-directory"), outside);
        File.CreateSymbolicLink(Path.Combine(host.Root, "linked.jsonl"), target);
        var listing = await host.Json("/api/directory");
        Assert.DoesNotContain(listing["directories"]!.AsArray(), item => item!["name"]!.GetValue<string>() == "linked-directory");
        Assert.Empty(listing["files"]!.AsArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/directory?path=linked-directory")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/snapshot?file=linked.jsonl")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/snapshot?file=linked-directory/synthetic.jsonl")).StatusCode);
        var lockTarget = Path.Combine(outside, "lock-target");
        await File.WriteAllTextAsync(lockTarget, "synthetic lock sentinel");
        File.CreateSymbolicLink(host.FilePath + ".lock", lockTarget);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/snapshot?file=nested/synthetic.jsonl")).StatusCode);
        await host.Session();
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Post(host.Edit("unused"))).StatusCode);
        Assert.Equal("synthetic lock sentinel", await File.ReadAllTextAsync(lockTarget));
        Assert.Throws<ArgumentException>(() => new RootedFiles(Path.Combine(host.Root, "linked-directory")));
    }

    /// <summary>Rejects a write sidecar that is a directory without modifying its contents.</summary>
    [Fact]
    public async Task DirectorySidecarsAreRejectedWithoutTouchingTheirContents()
    {
        await using var host = await Host.Start();
        host.Seed();
        Directory.CreateDirectory(host.FilePath + ".lock");
        var sentinel = Path.Combine(host.FilePath + ".lock", "sentinel.txt");
        await File.WriteAllTextAsync(sentinel, "synthetic");
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/snapshot?file=nested/synthetic.jsonl")).StatusCode);
        await host.Session();
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Post(host.Edit("unused"))).StatusCode);
        Assert.Equal("synthetic", await File.ReadAllTextAsync(sentinel));
    }

    /// <summary>Edits a copy of the example and checks that the source fixture remains unchanged.</summary>
    [Fact]
    public async Task SyntheticExampleLoadsAndEditsOnlyAnOutputDirectoryCopy()
    {
        await using var stream = typeof(EvaluationComparisonWebTests).Assembly.GetManifestResourceStream("EvaluationComparisonExample.jsonl")!;
        using var reader = new StreamReader(stream);
        var original = await reader.ReadToEndAsync();
        var entries = EvaluationJsonl.DeserializeFile(original);
        Assert.Equal(10, entries.Count);
        var metrics = EvaluationMetrics.Calculate(entries);
        Assert.Equal(4, metrics.PairCount);
        Assert.Equal(0.5, metrics.Accuracy);
        Assert.Equal(0.5, metrics.Precision);
        Assert.Equal(0.5, metrics.Recall);
        await using var host = await Host.Start();
        Directory.CreateDirectory(Path.GetDirectoryName(host.FilePath)!);
        await File.WriteAllTextAsync(host.FilePath, original);
        Assert.Equal(10, (await host.Snapshot())["entries"]!.AsArray().Count);
        await host.Session();
        Assert.Equal(HttpStatusCode.OK, (await host.Post(host.Edit((await host.Snapshot())["version"]!.GetValue<string>()))).StatusCode);
        Assert.NotEqual(original, await File.ReadAllTextAsync(host.FilePath));
    }

    /// <summary>Checks the peer address independently of a valid local Host header.</summary>
    [Fact]
    public async Task NonLoopbackConnectionsAreRejectedEvenWithValidHost()
    {
        await using var host = await Host.Start();
        var context = await host.SendRemote(IPAddress.Parse("203.0.113.10"));
        Assert.Equal(403, context.Response.StatusCode);
    }

    /// <summary>Checks that settings are deployed under the comparison application's own filename.</summary>
    [Fact]
    public void ApplicationSettingsAreDeployedUnderTheWebSpecificName()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ProjectTimeline.EvaluationWeb.appsettings.json");
        Assert.True(File.Exists(path), "Web-specific directory settings must reach the consuming application output.");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(Environment.GetEnvironmentVariable("PROJECT_TIMELINE_TEST_SETTINGS_DIRECTORY") ?? "C:/Data/formacion/aishippinglabs-project-xabiarrieta/Evaluations/JsonFiles",
            json.RootElement.GetProperty("Evaluation").GetProperty("JsonFilesDirectory").GetString());
    }

    /// <summary>Checks that the configured directory drives file browsing and autosave updates the selected original.</summary>
    [Fact]
    public async Task ConfiguredDirectoryFeedsTheExistingBrowserAndOriginalFileAutosave()
    {
        var applicationBase = Path.Combine(AppContext.BaseDirectory, "evaluation-comparison-web-tests", Guid.NewGuid().ToString("N"));
        var root = Path.Combine(applicationBase, "jsonl");
        Directory.CreateDirectory(root);
        const string settingsFile = "ProjectTimeline.EvaluationWeb.appsettings.json";
        await File.WriteAllTextAsync(Path.Combine(applicationBase, settingsFile),
            JsonSerializer.Serialize(new { Evaluation = new { JsonFilesDirectory = root } }));
        var settings = EvaluationDirectorySettings.Load(applicationBase, settingsFile);
        await using var host = await Host.Start(ComparisonOptions.Parse([], settings.JsonFilesDirectory));
        host.Seed();
        Assert.Equal(root, host.Root);
        Assert.Equal("nested", (await host.Json("/api/directory"))["directories"]![0]!["path"]!.GetValue<string>());
        await host.Session();
        var snapshot = await host.Snapshot();
        Assert.Equal(HttpStatusCode.OK, (await host.Post(host.Edit(snapshot["version"]!.GetValue<string>()))).StatusCode);
        Assert.Equal(EvaluationRating.Good,
            EvaluationJsonl.DeserializeFile(await File.ReadAllTextAsync(host.FilePath))[0].Rating);
        Assert.Single(Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories));
    }

    /// <summary>Checks that parsing an explicit root overrides settings without opening the directory.</summary>
    [Fact]
    public void CommandLineRootOverridesConfiguredDirectoryWithoutFilesystemAccess()
    {
        Assert.Equal(new ComparisonOptions("configured"), ComparisonOptions.Parse([], "configured"));
        Assert.Equal(new ComparisonOptions("configured", 7744), ComparisonOptions.Parse(["--port", "7744"], "configured"));
        Assert.Equal(new ComparisonOptions("explicit", 7744),
            ComparisonOptions.Parse(["--root", "explicit", "--port", "7744"], "configured"));
        Assert.Throws<ArgumentException>(() => ComparisonOptions.Parse(["--help"], "configured"));
        Assert.Throws<ArgumentException>(() => ComparisonOptions.Parse(["--root", "one", "--root", "two"], "configured"));
    }

    /// <summary>Requires a root from arguments or settings and pins the default local port.</summary>
    [Fact]
    public void CommandLineRequiresRootWhenUnconfiguredAndDefaultsToLoopbackPort7733()
    {
        Assert.Equal(7733, ComparisonOptions.Parse(["--root", AppContext.BaseDirectory]).Port);
        Assert.Equal(7744, ComparisonOptions.Parse(["--port", "7744", "--root", AppContext.BaseDirectory]).Port);
        Assert.Contains("Evaluation:JsonFilesDirectory", Assert.Throws<ArgumentException>(() => ComparisonOptions.Parse([])).Message);
        Assert.Throws<ArgumentException>(() => ComparisonOptions.Parse([], " "));
        Assert.Throws<ArgumentException>(() => ComparisonOptions.Parse(["--root", AppContext.BaseDirectory, "--port", "0"]));
        Assert.Throws<ArgumentException>(() => ComparisonOptions.Parse(["--root", AppContext.BaseDirectory, "--urls", "http://0.0.0.0"]));
    }

    /// <summary>Reports missing Windows link privilege as an explicit skipped test.</summary>
    public sealed class SymbolicLinkFactAttribute : FactAttribute
    {
        /// <summary>Probes link creation during discovery and skips only for the expected privilege error.</summary>
        public SymbolicLinkFactAttribute()
        {
            // xUnit 2 discovers skips before running the test. Never silently pass missing coverage.
            var probe = Path.Combine(AppContext.BaseDirectory, "evaluation-comparison-web-tests", "link-probe-" + Guid.NewGuid().ToString("N"));
            var target = Path.Combine(probe, "target");
            Directory.CreateDirectory(target);
            try { Directory.CreateSymbolicLink(Path.Combine(probe, "link"), target); }
            catch (IOException exception) when (OperatingSystem.IsWindows() && (exception.HResult & 0xffff) == 1314)
            {
                Skip = "Windows process lacks symbolic-link privilege; reparse fixture cannot be created.";
            }
        }
    }

    /// <summary>Owns an isolated comparison host and builds requests that use its real HTTP contracts.</summary>
    /// <param name="app">Started app running on TestServer.</param>
    /// <param name="client">Client with a valid local base address.</param>
    /// <param name="root">Root of the fixture's comparison browser.</param>
    private sealed class Host(WebApplication app, HttpClient client, string root) : IAsyncDisposable
    {
        /// <summary>Gets the client used to send requests to the in-process host.</summary>
        public HttpClient Client { get; } = client;

        /// <summary>Gets the browser's configured fixture root.</summary>
        public string Root { get; } = root;

        /// <summary>Gets the default nested JSONL path used by the seed and edit helpers.</summary>
        public string FilePath => Path.Combine(Root, "nested", "synthetic.jsonl");
        private string token = "";
        private string cookie = "";

        /// <summary>Starts the comparison pipeline with explicit options or an isolated default root.</summary>
        public static async Task<Host> Start(ComparisonOptions? options = null)
        {
            var root = options?.Root ?? Path.Combine(AppContext.BaseDirectory, "evaluation-comparison-web-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var app = ComparisonHost.Create(options ?? new(root), b => b.UseTestServer());
            await app.StartAsync();
            var client = app.GetTestClient();
            client.BaseAddress = new Uri("http://127.0.0.1:7733");
            return new Host(app, client, root);
        }

        /// <summary>Writes paired and unpaired rows with structured context and inert markup samples.</summary>
        public void Seed()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var date = new DateTimeOffset(2026, 11, 2, 12, 30, 15, TimeSpan.Zero);
            File.WriteAllText(FilePath, EvaluationJsonl.SerializeFile([
                EvaluationEntry.FromResponse(date, 1, "<script>synthetic</script>", "search", "happy", JudgeType.Human,
                    new { Items = new object?[] { 1, null, "<img src=x>", new { Text = "synthetic" } } }, EvaluationRating.Bad,
                    input: JsonSerializer.SerializeToElement(new { Rating = "source context", Items = new object[] { 0, false } })),
                EvaluationEntry.FromText(date, 1, "Question", "search", "happy", JudgeType.LLM, "synthetic text", EvaluationRating.Bad),
                EvaluationEntry.FromResponse<object?>(date, 2, "Missing LLM", "other", "negative", JudgeType.Human, null)
            ]));
        }

        /// <summary>Reads a successful response as a JSON node.</summary>
        public async Task<JsonNode> Json(string path)
        {
            var response = await Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        }

        /// <summary>Reads the snapshot of the default fixture file.</summary>
        public Task<JsonNode> Snapshot() => Json("/api/snapshot?file=nested/synthetic.jsonl");

        /// <summary>Obtains the token and cookie that will authorize fixture annotation requests.</summary>
        public async Task Session()
        {
            var response = await Client.GetAsync("/api/session");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            token = json["token"]!.GetValue<string>();
            cookie = response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        }

        /// <summary>Builds a baseline human rating edit bound to the supplied snapshot version.</summary>
        public JsonObject Edit(string version) => new()
        {
            ["file"] = "nested/synthetic.jsonl", ["version"] = version, ["number"] = 1,
            ["judgeType"] = "Human", ["rating"] = "Good", ["explanation"] = "draft <img onerror=alert(1)>"
        };

        /// <summary>Creates an annotation request with the local origin and current antiforgery state.</summary>
        public HttpRequestMessage Request(JsonObject edit)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/annotations") { Content = JsonContent.Create(edit) };
            request.Headers.Add("Origin", "http://127.0.0.1:7733");
            request.Headers.Add("X-Evaluation-CSRF", token);
            request.Headers.Add("Cookie", cookie);
            return request;
        }

        /// <summary>Sends an annotation and disposes the outgoing request on completion.</summary>
        public async Task<HttpResponseMessage> Post(JsonObject edit)
        {
            using var request = Request(edit);
            return await Client.SendAsync(request);
        }

        /// <summary>Sends a request with a controlled peer address and the otherwise accepted local authority.</summary>
        public Task<Microsoft.AspNetCore.Http.HttpContext> SendRemote(IPAddress remote) => app.GetTestServer().SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.Scheme = "http";
            context.Request.Host = new Microsoft.AspNetCore.Http.HostString("127.0.0.1", 7733);
            context.Request.Path = "/api/directory";
            context.Connection.RemoteIpAddress = remote;
        });

        /// <summary>Disposes the HTTP client and shuts down the isolated host.</summary>
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }
}
