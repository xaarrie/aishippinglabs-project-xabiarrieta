using System.Diagnostics;
using ProjectTimeline.JudgeTestRunner;
using Xunit;

namespace ProjectTimeline.Tests;

[Collection(AgentTelemetryCollection.Name)]
public sealed class JudgeTelemetryTests
{
    [Fact]
    public async Task DispatchIsCorrelatedUnderRunAndSuiteWithoutPrivateIdentifiers()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "ProjectTimeline.Judges.Runner",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        Task<int> Execute(string[] _, TextWriter __, TextWriter ___, Func<string, string?> ____, CancellationToken _____)
        {
            var suite = Activity.Current;
            Assert.NotNull(suite);
            Assert.Equal("judge.suite", suite.OperationName);
            Assert.Equal("judge.run", suite.Parent?.OperationName);
            Assert.DoesNotContain(suite.Tags, tag => tag.Value?.Contains("private-test-id") == true);
            return Task.FromResult(7);
        }
        var output = new StringWriter(); var error = new StringWriter();
        var result = await JudgeTestRunnerCommand.RunConfiguredAsync(["extraction", "--test-id", "private-test-id"], output, error,
            Execute, Execute, Execute, _ => null);
        Assert.Equal(7, result); Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
    }

    [Theory]
    [InlineData("success", 0)]
    [InlineData("failure", 2)]
    [InlineData("cancel", 130)]
    public async Task OptInFlushesSafeSpansWithoutExportingCredentials(string mode, int expected)
    {
        const string token = "synthetic_write_token";
        const string readKey = "synthetic_read_key";
        const string apiKey = "synthetic_openai_key";
        var sink = new Sink();
        using var cancellation = new CancellationTokenSource();
        string? Lookup(string name) => name switch
        {
            "Logfire__Endpoint" => "https://logfire-eu.pydantic.dev/v1/traces",
            "Logfire__Token" => token,
            "OPENAI_API_KEY" => apiKey,
            "DOTNET_ENVIRONMENT" => "Development",
            "Logfire__ReadKey" => throw new InvalidOperationException("Read key must not be read."),
            _ => null
        };
        Task<int> Execute(string[] _, TextWriter __, TextWriter ___, Func<string, string?> ____, CancellationToken ct)
        {
            using var scenario = RunnerTelemetry.Case(1);
            using var phase = RunnerTelemetry.Phase("capture");
            Activity.Current?.SetTag("private.marker", apiKey);
            if (mode == "cancel") { cancellation.Cancel(); ct.ThrowIfCancellationRequested(); }
            if (mode == "failure") throw new InvalidOperationException("private-path-" + readKey);
            return Task.FromResult(0);
        }
        var output = new StringWriter(); var error = new StringWriter();
        var code = await JudgeTestRunnerCommand.RunConfiguredAsync(["extraction", "--test-id", "private-test-id"], output, error,
            Execute, Execute, Execute, Lookup, cancellation.Token, () => sink);
        Assert.Equal(expected, code);
        Assert.Equal("", output.ToString());
        Assert.Equal(mode == "failure" ? "Suite execution failed; inspect suite output. No exception details are logged." + Environment.NewLine : "", error.ToString());
        var requests = sink.Requests.ToArray(); Assert.NotEmpty(requests);
        foreach (var request in requests)
        {
            Assert.Equal(token, request.Authorization);
            var data = System.Text.Encoding.UTF8.GetString(request.Body);
            Assert.DoesNotContain(token, data); Assert.DoesNotContain(readKey, data); Assert.DoesNotContain(apiKey, data);
            Assert.DoesNotContain("private-test-id", data); Assert.DoesNotContain("private.marker", data);
        }
        var spans = requests.SelectMany(request => OpenTelemetry.Proto.Collector.Trace.V1.ExportTraceServiceRequest.Parser.ParseFrom(request.Body).ResourceSpans)
            .SelectMany(resource => resource.ScopeSpans).SelectMany(scope => scope.Spans).ToArray();
        var root = Assert.Single(spans, span => span.Name == "judge.run");
        var suite = Assert.Single(spans, span => span.Name == "judge.suite");
        var scenario = Assert.Single(spans, span => span.Name == "judge.case");
        var phaseSpan = Assert.Single(spans, span => span.Name == "judge.phase");
        Assert.Equal(root.TraceId, suite.TraceId); Assert.Equal(root.SpanId, suite.ParentSpanId);
        Assert.Equal(suite.SpanId, scenario.ParentSpanId); Assert.Equal(scenario.SpanId, phaseSpan.ParentSpanId);
    }

    [Fact]
    public async Task SearchManagedRunnerCorrelatesActualCaptureAndJudge()
    {
        var dir = Path.Combine(Path.GetTempPath(), "judge-telemetry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var suite in new[] { "search", "extraction", "verification" })
                await File.WriteAllTextAsync(Path.Combine(dir, ProjectTimeline.Evaluation.EvaluationTestRun.CorpusFiles[suite]), "Number,Question,Category,Type\n1,Who owns this?,search,normal\n");
            var sink = new Sink();
            Task<int> Other(string[] _, TextWriter __, TextWriter ___, Func<string, string?> ____, CancellationToken _____) => throw new InvalidOperationException();
            async Task<int> Search(string[] _, TextWriter __, TextWriter ___, Func<string, string?> ____, CancellationToken ct)
            {
                var run = await ProjectTimeline.Evaluation.EvaluationTestRun.OpenAsync(dir, "case-test", "search", ct);
                var result = await ProjectTimeline.SearchFactsJudge.SearchManagedRunner.RunAsync(run, ProjectTimeline.Evaluation.JudgeType.LLM,
                    (scenario, token) =>
                    {
                        Assert.Equal("capture", Activity.Current?.GetTagItem("judge.phase"));
                        return Task.FromResult(new ProjectTimeline.BusinessLogic.Agents.AgentModels.TimelineFactInformationResponse("synthetic answer", [], [], new(1, 0, 0, 1, false, [])));
                    },
                    (input, token) =>
                    {
                        Assert.Equal("judge", Activity.Current?.GetTagItem("judge.phase"));
                        return Task.FromResult(new ProjectTimeline.EvaluationAgents.ComparisonJudgment(ProjectTimeline.Evaluation.EvaluationRating.Good, "synthetic"));
                    }, ct);
                return result.ExitCode;
            }
            string? Lookup(string name) => name switch { "Logfire__Endpoint" => "https://logfire-eu.pydantic.dev/v1/traces", "Logfire__Token" => "synthetic_token", "DOTNET_ENVIRONMENT" => "Development", _ => null };
            string[] args = ["search", "--test-id", "case-test", "--actor-id", "11111111-1111-1111-1111-111111111111", "--timeline-id", "22222222-2222-2222-2222-222222222222", "--expected-project-id", "33333333-3333-3333-3333-333333333333"];
            Assert.Equal(0, await JudgeTestRunnerCommand.RunConfiguredAsync(args, new StringWriter(), new StringWriter(), Other, Search, Other, Lookup, telemetryTransport: () => sink));
            var spans = sink.Requests.SelectMany(request => OpenTelemetry.Proto.Collector.Trace.V1.ExportTraceServiceRequest.Parser.ParseFrom(request.Body).ResourceSpans)
                .SelectMany(resource => resource.ScopeSpans).SelectMany(scope => scope.Spans).ToArray();
            var scenario = Assert.Single(spans, span => span.Name == "judge.case");
            var phases = spans.Where(span => span.Name == "judge.phase").ToArray();
            Assert.Equal(2, phases.Length); Assert.All(phases, phase => Assert.Equal(scenario.SpanId, phase.ParentSpanId));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("fact", "success", 0, false)]
    [InlineData("fact", "success", 0, true)]
    [InlineData("fact", "failure", 2, false)]
    [InlineData("fact", "cancel", 130, false)]
    [InlineData("additional", "success", 0, false)]
    [InlineData("additional", "failure", 2, false)]
    [InlineData("additional", "cancel", 130, false)]
    public async Task ManagedRunnersCorrelateActualCaptureAndJudgeAndFlush(string kind, string mode, int expectedExit, bool capture)
    {
        const string privateContent = "SYNTHETIC_PRIVATE_CONTENT";
        var dir = Path.Combine(Path.GetTempPath(), "judge-managed-telemetry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var cancellation = new CancellationTokenSource();
        try
        {
            static string Cell(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
            var factInput = System.Text.Json.JsonSerializer.Serialize(new { source = new { title = "Title", content = "Content " + privateContent }, candidates = Array.Empty<object>() });
            var factExpected = System.Text.Json.JsonSerializer.Serialize(new { version = 1, requiredAnchors = new[] { "Content" }, forbiddenAnchors = Array.Empty<string>(), preservedSemantics = Array.Empty<string>(), questions = Array.Empty<object>(), candidates = Array.Empty<object>(), disposition = (string?)null, allowAdditionalGroundedClaims = true });
            var additionalInput = "{\"inputId\":\"one\",\"candidate\":{\"id\":\"00000000-0000-4000-8000-000000000111\",\"claim\":\"claim\",\"entityKey\":\"e\",\"entityType\":\"t\",\"sourceQuote\":\"quote\"},\"effectiveAccepted\":[]}";
            const string additionalExpected = "{\"state\":\"Accepted\"}";
            var question = "Question-" + privateContent;
            var factCsv = $"Number,Question,Category,Type,Input,Expected\n1,{question},Category,Type,{Cell(factInput)},{Cell(factExpected)}\n";
            var additionalCsv = $"Number,Question,Category,Type,Input,Expected\n1,{question},Category,Type,{Cell(additionalInput)},{Cell(additionalExpected)}\n";
            foreach (var suite in new[] { "search", "extraction", "verification" })
                await File.WriteAllTextAsync(Path.Combine(dir, ProjectTimeline.Evaluation.EvaluationTestRun.CorpusFiles[suite]), factCsv);
            await File.WriteAllTextAsync(Path.Combine(dir, ProjectTimeline.Evaluation.EvaluationTestRun.CorpusFiles["reconciliation"]), additionalCsv);
            var captures = 0; var judgments = 0; var sink = new Sink();
            void AssertPhase(string phase)
            {
                var current = Activity.Current;
                while (current is not null && current.OperationName != "judge.phase") current = current.Parent;
                Assert.NotNull(current); Assert.Equal(phase, current.GetTagItem("judge.phase"));
                Assert.Equal("judge.case", current.Parent?.OperationName);
                Assert.Equal("judge.suite", current.Parent?.Parent?.OperationName);
                Assert.Equal("judge.run", current.Parent?.Parent?.Parent?.OperationName);
            }
            using var targetClient = new HttpClient(new ScriptedHandler((_, _) =>
            {
                captures++; AssertPhase("capture");
                return Task.FromResult(FactTestRun.Extraction);
            }));
            using var judgeClient = new HttpClient(new ScriptedHandler((_, ct) =>
            {
                judgments++; AssertPhase("judge");
                if (mode == "cancel") { cancellation.Cancel(); ct.ThrowIfCancellationRequested(); }
                return Task.FromResult(mode == "failure" ? "{\"Rating\":\"invalid\",\"Explanation\":\"synthetic\"}" : "{\"Rating\":\"Good\",\"Explanation\":\"synthetic\"}");
            }));
            Task<int> Other(string[] _, TextWriter __, TextWriter ___, Func<string, string?> ____, ProjectTimeline.BusinessLogic.Agents.Framework.AgentTelemetryOptions policy, CancellationToken _____) => throw new InvalidOperationException();
            async Task<int> Fact(string[] _, TextWriter output, TextWriter error, Func<string, string?> lookup, ProjectTimeline.BusinessLogic.Agents.Framework.AgentTelemetryOptions policy, CancellationToken ct)
            {
                var options = ProjectTimeline.FactsEvaluator.FactEvaluatorCommand.Parse(["judge-extract", "--test-id", "private-test-id", "--evaluations-root", dir]);
                return await ProjectTimeline.FactsEvaluator.FactManagedRunner.RunAsync(options, "private-test-id", output, error, lookup,
                    (_, model) => ProjectTimeline.FactsEvaluator.FactEvaluationAgents.CreateOpenAI("offline", model, targetClient, telemetryOptions: policy),
                    (_, model, seconds) => ProjectTimeline.EvaluationAgents.StructuredComparisonJudge.CreateOpenAI("offline", ProjectTimeline.FactsEvaluator.FactComparisonInput.Instructions, model, TimeSpan.FromSeconds(seconds), judgeClient, telemetryOptions: policy), ct);
            }
            async Task<int> Additional(string[] _, TextWriter output, TextWriter error, Func<string, string?> lookup, ProjectTimeline.BusinessLogic.Agents.Framework.AgentTelemetryOptions policy, CancellationToken ct)
            {
                Task<ProjectTimeline.Judges.Comparison.ComparisonRequest> Capture(ProjectTimeline.Evaluation.EvaluationScenario row, CancellationToken token)
                {
                    captures++; AssertPhase("capture");
                    var payload = "{\"AdditionalSuite\":\"reconciliation\",\"Question\":" + System.Text.Json.JsonSerializer.Serialize(row.Question) + ",\"Authored\":" + additionalInput + ",\"Runtime\":" + additionalInput + ",\"Expected\":" + additionalExpected + ",\"Response\":{\"state\":\"Accepted\",\"reason\":null,\"relatedIds\":[]},\"EmittedFacts\":null,\"Binding\":null}";
                    return Task.FromResult(ProjectTimeline.EvaluationAgents.StructuredComparisonJudge.Project(System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(payload)));
                }
                Task<ProjectTimeline.EvaluationAgents.ComparisonJudgment> Judge(ProjectTimeline.Judges.Comparison.ComparisonRequest _, CancellationToken token)
                {
                    judgments++; AssertPhase("judge");
                    if (mode == "cancel") { cancellation.Cancel(); token.ThrowIfCancellationRequested(); }
                    if (mode == "failure") throw new InvalidOperationException(privateContent);
                    return Task.FromResult(new ProjectTimeline.EvaluationAgents.ComparisonJudgment(ProjectTimeline.Evaluation.EvaluationRating.Good, "synthetic"));
                }
                return await ProjectTimeline.JudgeTestRunner.Additional.AdditionalManagedRunner.RunAsync(dir, "private-test-id", "reconciliation", output, error, Capture, Judge, ct);
            }
            string? Lookup(string name) => name switch { "Logfire__Endpoint" => "https://logfire-eu.pydantic.dev/v1/traces", "Logfire__Token" => "synthetic_token", "OPENAI_API_KEY" => "offline", "DOTNET_ENVIRONMENT" => "Development", "Logfire__CaptureAgentContent" => capture.ToString(), _ => null };
            var output = new StringWriter(); var error = new StringWriter();
            var exit = await JudgeTestRunnerCommand.RunConfiguredAsync([kind == "fact" ? "extraction" : "reconciliation", "--test-id", "private-test-id", "--evaluations-root", dir], output, error,
                Fact, Other, Additional, Lookup, cancellation.Token, () => sink);
            Assert.Equal(expectedExit, exit); Assert.Equal(1, captures); Assert.Equal(1, judgments);
            // Provider lifetime, not the OTLP exporter's ownership of a caller-supplied handler,
            // determines whether this command leaves a runner listener behind.
            using var probe = new ActivitySource("ProjectTimeline.Judges.Runner");
            Assert.False(probe.HasListeners());
            var requests = sink.Requests.ToArray(); Assert.NotEmpty(requests);
            foreach (var request in requests)
            {
                Assert.Equal("synthetic_token", request.Authorization);
                var data = System.Text.Encoding.UTF8.GetString(request.Body);
                Assert.DoesNotContain("synthetic_token", data);
                if (!capture) Assert.DoesNotContain(privateContent, data);
                Assert.DoesNotContain("private-test-id", data); Assert.DoesNotContain(dir, data);
            }
            var scopes = requests.SelectMany(request => OpenTelemetry.Proto.Collector.Trace.V1.ExportTraceServiceRequest.Parser.ParseFrom(request.Body).ResourceSpans)
                .SelectMany(resource => resource.ScopeSpans).ToArray();
            var spans = scopes.SelectMany(scope => scope.Spans).ToArray();
            var runnerSpans = scopes.Where(scope => scope.Scope.Name == ProjectTimeline.UI.WebApi.LogfireTelemetry.RunnerSourceName).SelectMany(scope => scope.Spans).ToArray();
            var root = Assert.Single(runnerSpans, span => span.Name == "judge.run");
            var suiteSpan = Assert.Single(runnerSpans, span => span.Name == "judge.suite");
            var caseSpan = Assert.Single(spans, span => span.Name == "judge.case");
            var phases = spans.Where(span => span.Name == "judge.phase").ToArray();
            Assert.Equal(2, phases.Length);
            Assert.Equal(root.SpanId, suiteSpan.ParentSpanId); Assert.Equal(suiteSpan.SpanId, caseSpan.ParentSpanId);
            Assert.All(phases, phase => { Assert.Equal(root.TraceId, phase.TraceId); Assert.Equal(caseSpan.SpanId, phase.ParentSpanId); });
            Assert.Equal(new[] { "capture", "judge" }, phases.Select(p => p.Attributes.Single(a => a.Key == "judge.phase").Value.StringValue).Order().ToArray());
            Assert.Equal("success", phases.Single(p => p.Attributes.Any(a => a.Key == "judge.phase" && a.Value.StringValue == "capture")).Attributes.Single(a => a.Key == "judge.outcome").Value.StringValue);
            Assert.Equal(mode switch { "success" => "success", "failure" => "failure", _ => "cancelled" }, phases.Single(p => p.Attributes.Any(a => a.Key == "judge.phase" && a.Value.StringValue == "judge")).Attributes.Single(a => a.Key == "judge.outcome").Value.StringValue);
            Assert.Equal(1, caseSpan.Attributes.Single(a => a.Key == "judge.case.number").Value.IntValue);
            Assert.Equal(kind == "fact" ? "extraction" : "reconciliation", suiteSpan.Attributes.Single(a => a.Key == "judge.suite").Value.StringValue);
            string[] permitted = ["judge.run.id", "judge.suite", "judge.case.number", "judge.phase", "judge.outcome", "judge.published", "judge.failures"];
            Assert.All(runnerSpans, span => Assert.All(span.Attributes, attribute => Assert.Contains(attribute.Key, permitted)));
            if (kind == "fact")
            {
                var framework = scopes.Where(scope => scope.Scope.Name == ProjectTimeline.BusinessLogic.Agents.Framework.AgentTelemetry.SourceName).SelectMany(scope => scope.Spans).ToArray();
                var native = scopes.Where(scope => scope.Scope.Name == ProjectTimeline.BusinessLogic.Agents.Framework.AgentTelemetry.NativeSourceName).SelectMany(scope => scope.Spans).ToArray();
                Assert.NotEmpty(framework); Assert.NotEmpty(native);
                if (capture)
                {
                    var attributes = native.SelectMany(span => span.Attributes).ToArray();
                    Assert.Contains(attributes, a => a.Key == "gen_ai.system_instructions" && a.Value.StringValue.Length > 30);
                    Assert.Contains(attributes, a => a.Key == "gen_ai.input.messages" && a.Value.StringValue.Contains(privateContent, StringComparison.Ordinal));
                    Assert.Contains(attributes, a => a.Key == "gen_ai.output.messages" && a.Value.StringValue.Contains("claims", StringComparison.Ordinal));
                    Assert.Contains(attributes, a => a.Key == "gen_ai.output.messages" && a.Value.StringValue.Contains("Rating", StringComparison.Ordinal));
                }
                Assert.Contains(framework, span => span.Attributes.Any(a => a.Key == "agent.wrapper" && a.Value.StringValue == "local"));
                Assert.Contains(native, span => span.Attributes.Any(a => a.Key == "gen_ai.operation.name" && a.Value.StringValue == "invoke_agent"));
                foreach (var child in framework.Concat(native))
                {
                    Assert.Equal(root.TraceId, child.TraceId);
                    var current = child;
                    var visited = new HashSet<Google.Protobuf.ByteString>();
                    while (current.SpanId != root.SpanId)
                    {
                        Assert.True(visited.Add(current.SpanId));
                        current = Assert.Single(spans, parent => parent.SpanId == current.ParentSpanId);
                    }
                }
            }
            if (mode != "cancel")
            {
                Assert.Equal(mode == "success" ? 2 : 1, suiteSpan.Attributes.Single(a => a.Key == "judge.published").Value.IntValue);
                Assert.Equal(mode == "success" ? 0 : 1, suiteSpan.Attributes.Single(a => a.Key == "judge.failures").Value.IntValue);
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class ScriptedHandler(Func<HttpRequestMessage, CancellationToken, Task<string>> response) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            new(System.Net.HttpStatusCode.OK) { Content = new StringContent(FactTestRun.Completion(await response(request, cancellationToken)), System.Text.Encoding.UTF8, "application/json") };
    }

    private sealed class Sink : HttpMessageHandler
    {
        internal System.Collections.Concurrent.ConcurrentQueue<(byte[] Body, string? Authorization)> Requests { get; } = new();
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => SendAsync(request, cancellationToken).GetAwaiter().GetResult();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue((await request.Content!.ReadAsByteArrayAsync(cancellationToken), request.Headers.TryGetValues("Authorization", out var values) ? values.Single() : null));
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }

    [Fact]
    public void SharedTelemetryIsIndependentOfWebAssembly()
    {
        Assert.DoesNotContain(typeof(JudgeTestRunnerCommand).Assembly.GetReferencedAssemblies(), a => a.Name == "ProjectTimeline.UI.WebApi");
        Assert.DoesNotContain(typeof(ProjectTimeline.UI.WebApi.LogfireTelemetry).Assembly.GetReferencedAssemblies(), a => a.Name == "ProjectTimeline.UI.WebApi");
    }
}
