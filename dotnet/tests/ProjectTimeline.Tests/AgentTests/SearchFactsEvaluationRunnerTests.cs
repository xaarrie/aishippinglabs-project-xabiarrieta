using System.ClientModel;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using ProjectTimeline.SearchFactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests.AgentTests;

/// <summary>Exercises evaluator input, isolated scenario execution, and persisted diagnostics without external services.</summary>
public sealed class SearchFactsEvaluationRunnerTests
{
    /// <summary>Checks CSV decoding preserves the ordered values while provenance hashes the original bytes, including the BOM.</summary>
    [Fact]
    public void Csv_preserves_order_exact_question_multiline_quotes_empty_metadata_and_byte_hash()
    {
        const string text = "question,category,type,extra\r\n\"  Who, \"\"Alice\"\"?\r\nWhy?  \", cat ,adversarial,\r\nSecond question,x,y,z\r\n";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        var input = ScenarioInput.Parse(bytes, "scenarios.csv");
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), input.Sha256);
        Assert.Equal(2, input.Scenarios.Count);
        var first = input.Scenarios[0];
        Assert.Equal(1, first.Ordinal);
        Assert.Equal("  Who, \"Alice\"?\r\nWhy?  ", first.Question);
        Assert.Equal(new[] { "question", "category", "type", "extra" }, first.Fields.Select(x => x.Header));
        Assert.Equal(new[] { first.Question, " cat ", "adversarial", "" }, first.Fields.Select(x => x.Value));
        Assert.Equal(2, input.Scenarios[1].Ordinal);
    }

    /// <summary>Requires any malformed header or row to reject the complete input.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("category,type\nx,y")]
    [InlineData("question,question\nx,y")]
    [InlineData("question,Question\nx,y")]
    [InlineData("question,\nx,y")]
    [InlineData("question,type\n")]
    [InlineData("question,type\n,x")]
    [InlineData("question,type\n   ,x")]
    [InlineData("question,type\n?!,x")]
    [InlineData("question,type\nWho?")]
    [InlineData("question,type\nWho?,x,extra")]
    [InlineData("question,type\n\"Who?,x")]
    [InlineData("question,type\nWho\"?,x")]
    [InlineData("question,type\n\"Who?\"oops,x")]
    [InlineData("question,type\nWho?,x\n\nSecond?,y")]
    [InlineData("question,type\nWho?,x\n\n")]
    public void Csv_rejects_invalid_whole_input_without_silently_skipping_rows(string text) =>
        Assert.Throws<FormatException>(() => ScenarioInput.Parse(Encoding.UTF8.GetBytes(text), "scenarios.csv"));

    /// <summary>Rejects undecodable bytes instead of replacing them with different question text.</summary>
    [Fact]
    public void Csv_rejects_invalid_utf8() =>
        Assert.Throws<FormatException>(() => ScenarioInput.Parse([0xff], "scenarios.csv"));

    private static readonly TimelineFactInformationCoverage Coverage = new(3, 1, 2, 4, false, ["Incomplete extraction"]);
    private static readonly EvaluationScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Admin", Coverage);

    /// <summary>Allocates a unique result path within the generated test artifacts directory.</summary>
    private static string Output() => Path.Combine(AppContext.BaseDirectory, $"evaluation-test-{Guid.NewGuid():N}.jsonl");

    /// <summary>Creates three scenarios with an option-like metadata value that must remain inert.</summary>
    private static ScenarioInput Input(string output) => ScenarioInput.Parse(
        Encoding.UTF8.GetBytes("question,category\nFirst question,ignore --output evil\nSecond question,normal\nThird question,normal"),
        Path.Combine(Path.GetDirectoryName(output)!, "scenarios.csv"));

    /// <summary>Checks either destination collision prevents creating sessions or changing either output.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Existing_result_or_manifest_prevents_every_execution_and_is_never_overwritten(bool manifest)
    {
        var output = Output();
        var existing = manifest ? EvaluationRunner.ManifestPath(output) : output;
        await File.WriteAllTextAsync(existing, "sentinel");
        var calls = 0;
        await Assert.ThrowsAsync<IOException>(() => EvaluationRunner.RunAsync(Input(output), Scope, output,
            () => { calls++; return new FakeSession(); }));
        Assert.Equal(0, calls);
        Assert.Equal("sentinel", await File.ReadAllTextAsync(existing));
        Assert.False(File.Exists(manifest ? output : EvaluationRunner.ManifestPath(output)));
    }

    /// <summary>Checks failed rows are durably flushed before the next independent session and only question text reaches the agent.</summary>
    [Fact]
    public async Task Failure_is_flushed_before_next_independent_session_and_original_metadata_is_not_passed_to_agent()
    {
        var output = Output();
        var sessions = new List<FakeSession>();
        var run = await EvaluationRunner.RunAsync(Input(output), Scope, output, () =>
        {
            // Inspect output when the next session starts to distinguish immediate flush from end-of-run persistence.
            if (sessions.Count > 0)
            {
                Assert.True(sessions[^1].Disposed);
                using var file = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(file);
                Assert.Equal(sessions.Count, reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
            }
            var session = new FakeSession(sessions.Count == 0 ? new InvalidOperationException("private connection detail") : null);
            sessions.Add(session);
            return session;
        });
        Assert.Equal("Completed", run.Status);
        Assert.Equal((3, 2, 1, 0, 0), (run.Persisted, run.Returned, run.Failed, run.Cancelled, run.Unstarted));
        Assert.Equal(new[] { "First question", "Second question", "Third question" }, sessions.Select(s => s.Question));
        Assert.Equal(3, sessions.Select(s => s.Cost!.SessionId).Distinct().Count());
        Assert.All(sessions, s =>
        {
            Assert.True(s.Disposed);
            Assert.True(s.Cost!.IsDisposed);
        });
        var lines = await File.ReadAllLinesAsync(output);
        var outcomes = lines.Select(x => JsonSerializer.Deserialize<ScenarioOutcome>(x, EvaluationRunner.Json)!).ToArray();
        Assert.Equal(new[] { "Failed", "Returned", "Returned" }, outcomes.Select(x => x.Outcome));
        Assert.Equal("ExecutionFailed", outcomes[0].Error!.Code);
        Assert.Null(outcomes[0].Response);
        Assert.Equal("ignore --output evil", outcomes[0].Scenario.Fields[1].Value);
        Assert.Equal("Insufficient evidence", outcomes[1].Response!.Content);
        Assert.Equal(Coverage.AcceptedValidFacts, outcomes[1].Response!.Coverage.AcceptedValidFacts);
        Assert.All(outcomes, x => { Assert.True(x.EndedUtc >= x.StartedUtc); Assert.True(x.ElapsedMilliseconds >= 0); });
        Assert.Equal(3, outcomes.Select(x => x.ScenarioId).Distinct().Count());
        Assert.All(lines, x => Assert.DoesNotContain("private connection detail", x));
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(EvaluationRunner.ManifestPath(output)));
        Assert.Equal(3, manifest.RootElement.GetProperty("observedCostSessions").GetArrayLength());
        Assert.Equal(Input(output).Sha256, manifest.RootElement.GetProperty("inputSha256").GetString());
    }

    /// <summary>Checks manifest counts for both pre-cancellation and cancellation during the first active row.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_accounts_for_active_and_unstarted_rows_without_starting_more(bool beforeStart)
    {
        var output = Output();
        using var cancellation = new CancellationTokenSource();
        if (beforeStart) cancellation.Cancel();
        var calls = 0;
        var run = await EvaluationRunner.RunAsync(Input(output), Scope, output, () =>
        {
            calls++;
            return new FakeSession(cancel: cancellation);
        }, cancellation.Token);
        Assert.Equal("Interrupted", run.Status);
        Assert.Equal(beforeStart ? 0 : 1, calls);
        Assert.Equal(beforeStart ? 0 : 1, run.Cancelled);
        Assert.Equal(beforeStart ? 3 : 2, run.Unstarted);
        Assert.Equal(beforeStart ? 0 : 1, File.ReadAllLines(output).Length);
        if (!beforeStart) Assert.Contains("Cancelled", await File.ReadAllTextAsync(output));
    }

    /// <summary>Requires a sanitized failure row before authorization loss stops all later cases.</summary>
    [Fact]
    public async Task Authorization_loss_is_persisted_then_interrupts_remaining_rows()
    {
        var output = Output();
        var run = await EvaluationRunner.RunAsync(Input(output), Scope, output, () => new FakeSession(new UnauthorizedAccessException("secret")));
        Assert.Equal("Interrupted", run.Status);
        Assert.Equal((1, 1, 2), (run.Persisted, run.Failed, run.Unstarted));
        Assert.DoesNotContain("secret", await File.ReadAllTextAsync(output));
    }

    /// <summary>Distinguishes a global interruption from completion even if there are no remaining rows.</summary>
    [Fact]
    public async Task Unsafe_global_failure_on_last_row_still_marks_manifest_interrupted()
    {
        var output = Output();
        var input = ScenarioInput.Parse(Encoding.UTF8.GetBytes("question\nOnly question"), Path.Combine(Path.GetDirectoryName(output)!, "single.csv"));
        var run = await EvaluationRunner.RunAsync(input, Scope, output, () => new FakeSession(new ScopeSafetyException(ScopeFailure.NoEligibleFacts)));
        Assert.Equal("Interrupted", run.Status);
        Assert.Equal((1, 1, 0), (run.Persisted, run.Failed, run.Unstarted));
    }

    /// <summary>Rejects conflicting modes, missing options, and repeated or unknown flags.</summary>
    [Theory]
    [InlineData("--list-scopes --actor-id bad")]
    [InlineData("--preflight")]
    [InlineData("--unknown value")]
    [InlineData("--input file --input other")]
    public void Cli_rejects_ambiguous_or_incomplete_options(string arguments) =>
        Assert.Throws<ArgumentException>(() => EvaluatorCommand.Parse(arguments.Split(' ')));

    /// <summary>Pins explicit scope identifiers as CLI inputs, separate from scenario data.</summary>
    [Fact]
    public void Cli_requires_explicit_scope_and_never_uses_scenario_metadata()
    {
        Assert.True(EvaluatorCommand.Parse(["--list-scopes"]).ListScopes);
        var command = EvaluatorCommand.Parse(["--input", "scenarios.csv", "--output", "result.jsonl",
            "--actor-id", Scope.ActorId.ToString(), "--timeline-id", Scope.TimelineId.ToString(),
            "--expected-project-id", Scope.ProjectId.ToString(), "--preflight"]);
        Assert.True(command.Preflight);
        Assert.Equal(Scope.ActorId, command.ActorId);
        Assert.Equal(Scope.ProjectId, command.ExpectedProjectId);
    }

    /// <summary>Preserves returned transcript evidence before lazy parsing while omitting failed-tool exception details.</summary>
    [Fact]
    public async Task Capture_retains_returned_messages_before_typed_result_validation_without_exception_payloads()
    {
        var capture = new CapturingAgent(new ReturnedInvalidAgent());
        var response = await capture.RunAsync<TimelineFactInformationResult>("question", CancellationToken.None);
        Assert.ThrowsAny<Exception>(() => _ = response.Result);
        Assert.Equal(3, capture.Messages.Count);
        Assert.True(capture.Messages[1].Contents[0].Failed);
        Assert.Null(capture.Messages[1].Contents[0].Payload);
        var json = JsonSerializer.Serialize(capture.Messages, EvaluationRunner.Json);
        Assert.Contains("not valid json", json);
        Assert.Contains("search_facts_batch", json);
        Assert.DoesNotContain("sensitive exception", json);
        Assert.DoesNotContain("private-header", json);
    }

    /// <summary>Checks capture keeps both returned stages and forwards the same options and token without persisting rejected content.</summary>
    [Fact]
    public async Task Structured_capture_forwards_options_and_accumulates_returned_stages()
    {
        using var cancellation = new CancellationTokenSource();
        var inner = new StructuredCaptureProbe();
        var capture = new CapturingAgent(inner);
        var options = new StructuredAgentRunOptions
        {
            ChatOptions = new(), SerializerOptions = new(JsonSerializerDefaults.Web)
            { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() },
            ValidateResponse = _ => { }, InvalidResult = () => new InvalidDataException()
        };
        capture.Init("plan", "gpt-4o-mini", "offline", []);
        var plan = await capture.RunAsync<TimelineFactInformationPlan>("original question", options, cancellation.Token);
        Assert.Equal("Search", plan.Result.Decision);
        var first = capture.Messages;
        capture.Init("synthesis", "gpt-4o-mini", "offline", []);
        var synthesis = await capture.RunAsync<TimelineFactInformationResult>("evidence", options, cancellation.Token);
        Assert.Equal("offline", synthesis.Result.Content);
        Assert.Single(first); Assert.Equal(2, capture.Messages.Count);
        Assert.Same(options, inner.Options); Assert.Equal(cancellation.Token, inner.Token);
        var original = new TimelineFactProviderException("InvalidResponse", "ResponseSchema");
        inner.Error = original; // Models can be rejected inside the structured adapter before any return.
        Assert.Same(original, await Assert.ThrowsAsync<TimelineFactProviderException>(() =>
            capture.RunAsync<TimelineFactInformationResult>("rejected", options, cancellation.Token)));
        Assert.Equal(2, capture.Messages.Count);
        Assert.Equal("ResponseSchema", capture.FailureDiagnostic!.Reason);
        Assert.DoesNotContain(DiagnosticSecret, JsonSerializer.Serialize(capture.Messages, EvaluationRunner.Json));
        Assert.Empty(new CapturingAgent(new StructuredCaptureProbe()).Messages);
    }

    /// <summary>Records the structured overload and returns different fixtures for planning and synthesis.</summary>
    private sealed class StructuredCaptureProbe : ICustomAgent
    {
        public StructuredAgentRunOptions? Options;
        public CancellationToken Token;
        public Exception? Error;
        private int calls;
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }

        /// <summary>Confirms neither scripted stage receives executable tools.</summary>
        public void Init(string name, string model, string instructions, List<AITool> tools) => Assert.Empty(tools);

        /// <summary>Fails if the capture adapter falls back to an untyped call.</summary>
        public Task<AgentResponse> RunAsync(string message) => throw new Xunit.Sdk.XunitException("Untyped path");

        /// <summary>Fails if the capture adapter discards structured options on the legacy typed path.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => throw new Xunit.Sdk.XunitException("Legacy path");

        /// <summary>Records the exact request context and distinguishes a returned message from a pre-return failure.</summary>
        public Task<StructuredAgentResult<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
        {
            Options = options;
            Token = ct;
            if (Error is not null) throw Error;
            var text = ++calls == 1 ? "{\"decision\":\"Search\",\"queries\":[\"alice\"],\"refusalReason\":null}" : "{\"content\":\"offline\",\"citedFactIds\":[],\"citedContextEvidenceIds\":[]}";
            var returned = new ChatMessage(ChatRole.Assistant, text) { AdditionalProperties = new() { ["private-header"] = DiagnosticSecret } };
            var response = new AgentResponse(returned) { RawRepresentation = new { secret = DiagnosticSecret } };
            var value = JsonSerializer.Deserialize<T>(text, options.SerializerOptions)!;
            return Task.FromResult(new StructuredAgentResult<T>(response, value));
        }
    }

    /// <summary>Checks scope inspection can succeed or fail without creating scenario sessions or result files.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Preflight_and_invalid_scope_never_create_results_or_model_sessions(bool authorized, bool preflight)
    {
        var path = Output();
        var csv = Path.ChangeExtension(path, ".csv");
        await File.WriteAllTextAsync(csv, "question,type\nWho owns delivery?,normal");
        var backend = new FakeBackend(authorized);
        using var output = new StringWriter();
        string[] arguments = ["--input", csv, "--output", path, "--actor-id", Scope.ActorId.ToString(),
            "--timeline-id", Scope.TimelineId.ToString(), "--expected-project-id", Scope.ProjectId.ToString()];
        var exit = await ProjectTimeline.SearchFactsEvaluator.Program.ExecuteAsync(preflight ? [..arguments, "--preflight"] : arguments,
            key => key == "ConnectionStrings__ProjectTimeline" ? "Host=localhost;Database=fixture;Username=fixture"
                : key == "OPENAI_API_KEY" && !preflight ? "synthetic-test-key" : throw new InvalidOperationException("Unexpected credential lookup"),
            output, (_, _) => backend);
        Assert.Equal(authorized ? 0 : 2, exit);
        Assert.Equal(1, backend.Inspections);
        Assert.Equal(0, backend.Sessions);
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(EvaluationRunner.ManifestPath(path)));
        Assert.DoesNotContain("private database failure", output.ToString());
    }

    /// <summary>Rejects malformed later rows and occupied outputs before reading configuration or constructing a backend.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Whole_csv_and_both_output_paths_are_validated_before_backend_creation(bool invalidCsv)
    {
        var path = Output();
        var csv = Path.ChangeExtension(path, ".csv");
        await File.WriteAllTextAsync(csv, "question,type\nValid question,normal\n" + (invalidCsv ? "Missing field" : "Other question,normal"));
        if (!invalidCsv) await File.WriteAllTextAsync(EvaluationRunner.ManifestPath(path), "existing manifest");
        var environmentCalls = 0;
        var backendCalls = 0;
        using var output = new StringWriter();
        var exit = await ProjectTimeline.SearchFactsEvaluator.Program.ExecuteAsync(["--input", csv, "--output", path,
            "--actor-id", Scope.ActorId.ToString(), "--timeline-id", Scope.TimelineId.ToString(), "--expected-project-id", Scope.ProjectId.ToString()],
            _ => { environmentCalls++; throw new InvalidOperationException("Environment must not be read"); }, output,
            (_, _) => { backendCalls++; throw new InvalidOperationException("Backend must not be created"); });
        Assert.Equal(1, exit);
        Assert.Equal(0, environmentCalls);
        Assert.Equal(0, backendCalls);
        Assert.False(File.Exists(path));
        if (!invalidCsv) Assert.Equal("existing manifest", await File.ReadAllTextAsync(EvaluationRunner.ManifestPath(path)));
    }

    /// <summary>Requires scope discovery to list only metadata with no provider key lookup, inspection, or execution.</summary>
    [Fact]
    public async Task Discovery_uses_no_provider_credential_and_does_not_execute_sessions()
    {
        var backend = new FakeBackend(true);
        using var output = new StringWriter();
        var exit = await ProjectTimeline.SearchFactsEvaluator.Program.ExecuteAsync(["--list-scopes"],
            key => key == "ConnectionStrings__ProjectTimeline" ? "Host=localhost;Database=fixture;Username=fixture"
                : throw new InvalidOperationException("Unexpected credential lookup"), output, (_, _) => backend);
        Assert.Equal(0, exit);
        Assert.Equal(1, backend.Lists);
        Assert.Equal(0, backend.Sessions);
        Assert.Equal(0, backend.Inspections);
        Assert.Equal("[]", output.ToString().Trim());
    }

    /// <summary>Checks the normalized diagnostic fields and requires a causal-chain projection.</summary>
    private static void AssertDiagnostic(AgentFailureDiagnostic expected, AgentFailureDiagnostic? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal((expected.Category, expected.ExceptionType, expected.HttpStatus, expected.ProviderCode),
            (actual.Category, actual.ExceptionType, actual.HttpStatus, actual.ProviderCode));
        Assert.NotNull(actual.CausalChain);
    }

    /// <summary>Marks synthetic private data that safe diagnostics must not expose.</summary>
    private const string DiagnosticSecret = "PRIVATE_DIAGNOSTIC_SENTINEL";

    /// <summary>Checks each capture overload records a safe JSON error category without substituting the original exception.</summary>
    [Theory]
    [InlineData("init")]
    [InlineData("text")]
    [InlineData("typed")]
    [InlineData("text-token")]
    [InlineData("typed-token")]
    public async Task Diagnostic_captures_local_json_error_and_rethrows_the_identical_exception(string operation)
    {
        var original = new JsonException(DiagnosticSecret);
        var capture = new CapturingAgent(new DiagnosticAgent(original, failInit: operation == "init"));
        var thrown = operation == "init"
            ? Record.Exception(() => capture.Init("offline", "gpt-4o-mini", "offline", []))
            : await Record.ExceptionAsync(() => operation switch
            {
                "text" => capture.RunAsync("offline"),
                "typed" => capture.RunAsync<TimelineFactInformationResult>("offline"),
                "text-token" => capture.RunAsync("offline", CancellationToken.None),
                _ => capture.RunAsync<TimelineFactInformationResult>("offline", CancellationToken.None)
            });
        Assert.Same(original, thrown);
        AssertDiagnostic(new("JsonSchemaParse", "JsonException"), capture.FailureDiagnostic);
        Assert.DoesNotContain(DiagnosticSecret, JsonSerializer.Serialize(capture.FailureDiagnostic, EvaluationRunner.Json));
    }

    /// <summary>Pins safe status and provider codes from one HTTP attempt through capture and persisted failure rows.</summary>
    [Theory]
    [InlineData(401, "invalid_api_key", "invalid_api_key")]
    [InlineData(400, "model_not_found", "model_not_found")]
    [InlineData(429, "rate_limit_exceeded", "rate_limit_exceeded")]
    [InlineData(429, "insufficient_quota", "insufficient_quota")]
    [InlineData(503, DiagnosticSecret, "Other")]
    [InlineData(401, null, null)]
    public async Task Diagnostic_extracts_only_allowlisted_provider_fields_from_one_offline_attempt(int status, string? code, string? expected)
    {
        using var handler = new DiagnosticHttp(status, code);
        using var http = new HttpClient(handler);
        var capture = new CapturingAgent(new LocalCustomHarnessAgent(new CustomOpenAIClient("offline-synthetic-key", http,
            isolateHarnessFacilities: true, telemetryOptions: new(false))));
        capture.Init("offline", "gpt-4o-mini", "offline", []);
        var error = await Record.ExceptionAsync(() => capture.RunAsync<TimelineFactInformationResult>("offline", CancellationToken.None));
        Assert.NotNull(error);
        Assert.Equal(1, handler.Calls);
        AssertDiagnostic(new("HttpProvider", "ClientResultException", status, expected), capture.FailureDiagnostic);
        var json = JsonSerializer.Serialize(capture.FailureDiagnostic, EvaluationRunner.Json);
        Assert.DoesNotContain(DiagnosticSecret, json);
        Assert.DoesNotContain("offline-synthetic-key", json);
        Assert.DoesNotContain("https://", json);
        var terminal = TimelineFactFailureContext.Record(new TimelineFactInformationSynthesisException(error), TimelineFactExecutionStage.Model);
        var path = Output();
        await EvaluationRunner.RunAsync(Input(path), Scope, path, () => new OuterFailureSession(terminal));
        foreach (var line in await File.ReadAllLinesAsync(path))
        {
            var row = JsonSerializer.Deserialize<ScenarioOutcome>(line, EvaluationRunner.Json)!;
            Assert.Equal(new("Agent", "SynthesisUnavailable"), row.Error);
            Assert.Equal("Synthesis", row.AgentFailure!.Category);
            Assert.Equal("Model", row.AgentFailure.ExecutionStage);
            Assert.Contains(row.AgentFailure.CausalChain!, node => node.ExceptionType == "ClientResultException"
                && node.HttpStatus == status && node.ProviderCode == expected);
            Assert.DoesNotContain(DiagnosticSecret, line);
            Assert.DoesNotContain("offline-synthetic-key", line);
            Assert.DoesNotContain("https://", line);
        }
    }

    /// <summary>Requires missing codes to stay absent when response text is malformed, too large, too deep, or only a message.</summary>
    [Theory]
    [InlineData("malformed")]
    [InlineData("oversized")]
    [InlineData("deep")]
    [InlineData("message-only")]
    public async Task Diagnostic_does_not_infer_codes_from_unavailable_or_out_of_bounds_response_content(string mode)
    {
        var body = mode switch
        {
            "malformed" => "{" + DiagnosticSecret,
            "oversized" => JsonSerializer.Serialize(new { error = new { code = "invalid_api_key", message = new string('x', 17000) + DiagnosticSecret } }),
            "deep" => "{\"error\":{\"code\":\"invalid_api_key\"},\"ignored\":" + new string('[', 20) + "0" + new string(']', 20) + "}",
            _ => JsonSerializer.Serialize(new { error = new { message = "invalid_api_key " + DiagnosticSecret } })
        };
        using var handler = new DiagnosticHttp(400, null, body);
        using var http = new HttpClient(handler);
        var capture = new CapturingAgent(new LocalCustomHarnessAgent(new CustomOpenAIClient("offline-synthetic-key", http,
            isolateHarnessFacilities: true, telemetryOptions: new(false))));
        capture.Init("offline", "gpt-4o-mini", "offline", []);
        await Assert.ThrowsAsync<ClientResultException>(() => capture.RunAsync("offline", CancellationToken.None));
        Assert.Equal(1, handler.Calls);
        AssertDiagnostic(new("HttpProvider", "ClientResultException", 400), capture.FailureDiagnostic);
        Assert.DoesNotContain(DiagnosticSecret, JsonSerializer.Serialize(capture.FailureDiagnostic, EvaluationRunner.Json));
    }

    /// <summary>Preserves a status from a transport exception without fabricating an upstream application code.</summary>
    [Theory]
    [InlineData(401)]
    [InlineData(400)]
    [InlineData(429)]
    [InlineData(503)]
    public void Diagnostic_http_request_status_is_observed_without_inventing_a_provider_code(int status)
    {
        var error = new HttpRequestException(DiagnosticSecret, null, (HttpStatusCode)status);
        AssertDiagnostic(new("HttpProvider", "HttpRequestException", status), AgentFailureDiagnostic.FromException(error));
    }

    /// <summary>Checks fallback classification and the depth boundary on causal inspection without leaking exception contents.</summary>
    [Fact]
    public void Diagnostic_chain_is_bounded_and_unknown_types_transport_and_cancellation_are_safe()
    {
        AssertDiagnostic(new("Other", "Other"), AgentFailureDiagnostic.FromException(new PrivateDiagnosticException()));
        AssertDiagnostic(new("Transport", "HttpRequestException"), AgentFailureDiagnostic.FromException(new HttpRequestException(DiagnosticSecret)));
        AssertDiagnostic(new("Cancellation", "TaskCanceledException"), AgentFailureDiagnostic.FromException(new TaskCanceledException(DiagnosticSecret)));
        AssertDiagnostic(new("Cancellation", "OperationCanceledException"), AgentFailureDiagnostic.FromException(new OperationCanceledException(DiagnosticSecret)));
        AssertDiagnostic(new("JsonSchemaParse", "FormatException"), AgentFailureDiagnostic.FromException(new FormatException(DiagnosticSecret)));
        Exception chain = new JsonException(DiagnosticSecret);
        for (var i = 0; i < 7; i++) chain = new Exception(DiagnosticSecret, chain);
        AssertDiagnostic(new("JsonSchemaParse", "JsonException"), AgentFailureDiagnostic.FromException(chain));
        var bounded = AgentFailureDiagnostic.FromException(new Exception(DiagnosticSecret, chain));
        AssertDiagnostic(new("Other", "Other"), bounded);
        Assert.Equal(8, bounded.CausalChain!.Count);
        Assert.DoesNotContain(DiagnosticSecret, JsonSerializer.Serialize(bounded, EvaluationRunner.Json));
    }

    /// <summary>Requires persisted failures to keep both the normalized outer result and the safe captured cause.</summary>
    [Fact]
    public async Task Diagnostic_row_keeps_normalized_synthesis_error_and_safe_underlying_cause()
    {
        var path = Output();
        var run = await EvaluationRunner.RunAsync(Input(path), Scope, path, () => new NormalizingDiagnosticSession());
        Assert.Equal((3, 3), (run.Persisted, run.Failed));
        foreach (var line in await File.ReadAllLinesAsync(path))
        {
            var row = JsonSerializer.Deserialize<ScenarioOutcome>(line, EvaluationRunner.Json)!;
            Assert.Equal(new("Agent", "SynthesisUnavailable"), row.Error);
            AssertDiagnostic(new("Synthesis", "TimelineFactInformationSynthesisException"), row.AgentFailure);
            Assert.Equal(new("JsonSchemaParse", "JsonException"), row.AgentFailure!.AgentObservation);
            Assert.Empty(row.Messages);
            Assert.Null(row.Response);
            Assert.DoesNotContain(DiagnosticSecret, line);
        }
    }

    /// <summary>Clears stale observations after a good call and omits empty diagnostic fields for legacy sessions.</summary>
    [Fact]
    public async Task Diagnostic_success_clears_prior_failure_and_optional_field_is_omitted_for_legacy_sessions()
    {
        var inner = new DiagnosticAgent(new JsonException(DiagnosticSecret));
        var capture = new CapturingAgent(inner);
        await Assert.ThrowsAsync<JsonException>(() => capture.RunAsync("offline"));
        Assert.NotNull(capture.FailureDiagnostic);
        inner.Fail = false;
        await capture.RunAsync("offline");
        Assert.Null(capture.FailureDiagnostic);
        var path = Output();
        await EvaluationRunner.RunAsync(Input(path), Scope, path, () => new FakeSession());
        foreach (var line in await File.ReadAllLinesAsync(path))
        {
            using var row = JsonDocument.Parse(line);
            Assert.False(row.RootElement.TryGetProperty("agentFailure", out _));
            Assert.False(row.RootElement.TryGetProperty("citationDiagnostics", out _));
            var legacy = JsonSerializer.Deserialize<ScenarioOutcome>(line, EvaluationRunner.Json)!;
            Assert.Null(legacy.AgentFailure); Assert.Null(legacy.CitationDiagnostics);
        }
    }

    /// <summary>Requires failures outside the capture decorator to retain their execution stage and safe terminal classification.</summary>
    [Theory]
    [InlineData("lazy", "ResultParsing", "JsonSchemaParse", null)]
    [InlineData("ledger", "ResultParsing", "StructuredResponse", "Other")]
    [InlineData("revision", "Revalidation", "Research", "FactRevisionChanged")]
    [InlineData("citation", "Synthesis", "Synthesis", "UnknownFactCitation")]
    [InlineData("context", "Synthesis", "Synthesis", "UnknownContextCitation")]
    [InlineData("blank", "Synthesis", "Synthesis", "MissingContent")]
    [InlineData("null", "ResultParsing", "Synthesis", null)]
    [InlineData("coverage", "Coverage", "Authorization", null)]
    [InlineData("initialization", "Initialization", "InvalidOperation", null)]
    public async Task Terminal_row_captures_late_Search_failures_without_decorator_failure(string kind, string stage, string category, string? reason)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var fake = new InformationFakeAgent { Result = new() { Content = "Answer", CitedFactIds = [fact.Id] } };
        if (kind == "ledger") fake.Script = async () =>
        {
            var searchTool = Assert.IsAssignableFrom<AIFunction>(Assert.Single(fake.Tools));
            var control = Assert.IsType<JsonElement>(await searchTool.InvokeAsync(new AIFunctionArguments { ["query"] = "Alice" }));
            Assert.Equal("{\"Status\":\"BudgetExceeded\"}", control.GetRawText());
        };
        if (kind == "lazy") fake.Json = "PRIVATE_INVALID_JSON";
        if (kind == "null") fake.Json = "null";
        if (kind == "citation") fake.Result.CitedFactIds = [Guid.NewGuid()];
        if (kind == "context") fake.Result.CitedContextEvidenceIds = [Guid.NewGuid()];
        if (kind == "blank") fake.Result.Content = " ";
        if (kind == "coverage")
        {
            f.Actor.IsActive = false;
            await f.Db.SaveChangesAsync();
        }
        if (kind == "revision") fake.Script = async () =>
        {
            using var raw = f.Unguarded();
            raw.Set<Timeline>().Single().FactRevision++;
            await raw.SaveChangesAsync();
        };
        var capture = new CapturingAgent(fake);
        var search = new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false,
            () => kind == "initialization" ? throw new InvalidOperationException(DiagnosticSecret) : capture,
            options: kind == "ledger" ? new(maxToolCalls: 1) : null);
        var path = Output();
        var input = ScenarioInput.Parse(Encoding.UTF8.GetBytes("question\nAlice"), Path.Combine(Path.GetDirectoryName(path)!, "single.csv"));
        await EvaluationRunner.RunAsync(input, Scope, path, () => new SearchSession(search, capture));
        var line = Assert.Single(await File.ReadAllLinesAsync(path));
        using var row = JsonDocument.Parse(line);
        var diagnostic = row.RootElement.GetProperty("agentFailure");
        Assert.Equal(stage, diagnostic.GetProperty("executionStage").GetString());
        var chain = diagnostic.GetProperty("causalChain").EnumerateArray().ToArray();
        Assert.Contains(chain, node => node.GetProperty("category").GetString() == category
            && (reason is null || node.GetProperty("reason").GetString() == reason));
        Assert.Null(capture.FailureDiagnostic);
        Assert.DoesNotContain(DiagnosticSecret, line);
        // Returned raw model text remains captured; exception payloads do not.
        if (kind == "lazy") Assert.Contains("PRIVATE_INVALID_JSON", line);
        if (kind == "ledger")
        {
            Assert.Equal("Failed", row.RootElement.GetProperty("outcome").GetString());
            Assert.Equal(JsonValueKind.Null, row.RootElement.GetProperty("response").ValueKind);
            Assert.Equal("Execution", row.RootElement.GetProperty("error").GetProperty("type").GetString());
        }
        Assert.Equal(kind switch { "ledger" => "ExecutionFailed", "revision" => "EvidenceChanged", "coverage" => "AccessDenied", _ => "SynthesisUnavailable" },
            row.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>Checks that a supplemental cancellation observation cannot replace the root evidence-read failure.</summary>
    [Fact]
    public async Task Terminal_domain_failure_wins_over_supplementary_loop_cancellation()
    {
        var path = Output();
        await EvaluationRunner.RunAsync(Input(path), Scope, path, () => new OuterFailureSession(
            new TimelineFactResearchException("EvidenceReadFailed"), new("Cancellation", "OperationCanceledException")));
        foreach (var line in await File.ReadAllLinesAsync(path))
        {
            using var row = JsonDocument.Parse(line);
            var diagnostic = row.RootElement.GetProperty("agentFailure");
            Assert.Equal("Research", diagnostic.GetProperty("category").GetString());
            Assert.Equal("EvidenceReadFailed", diagnostic.GetProperty("reason").GetString());
            Assert.DoesNotContain(DiagnosticSecret, line);
        }
    }

    /// <summary>Requires failures at either end of session lifetime to produce sanitized terminal rows.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Session_creation_and_disposal_failures_receive_terminal_diagnostics(bool disposal)
    {
        var path = Output();
        await EvaluationRunner.RunAsync(Input(path), Scope, path, () => disposal
            ? new OuterFailureSession(null, disposeFailure: true) : throw new FormatException(DiagnosticSecret));
        foreach (var line in await File.ReadAllLinesAsync(path))
        {
            var row = JsonSerializer.Deserialize<ScenarioOutcome>(line, EvaluationRunner.Json)!;
            Assert.Equal("Failed", row.Outcome);
            Assert.Equal("JsonSchemaParse", row.AgentFailure!.Category);
            Assert.Null(row.Response);
            Assert.DoesNotContain(DiagnosticSecret, line);
        }
    }

    /// <summary>Checks typed categories, safe unknown-enum fallback, and compatibility with older diagnostic JSON.</summary>
    [Fact]
    public void Diagnostic_domain_subclasses_unknown_codes_and_legacy_payloads_stay_safe()
    {
        var research = AgentFailureDiagnostic.FromException(new TimelineFactResearchException(DiagnosticSecret));
        Assert.Equal("Research", research.Category);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(research, EvaluationRunner.Json));
        Assert.Equal("Other", json.RootElement.GetProperty("reason").GetString());
        Assert.DoesNotContain(DiagnosticSecret, json.RootElement.GetRawText());
        var legacy = JsonSerializer.Deserialize<AgentFailureDiagnostic>("{\"category\":\"Other\",\"exceptionType\":\"Other\"}", EvaluationRunner.Json);
        Assert.Equal(new("Other", "Other"), legacy);
        using var budget = AgentExecutionBudget.Start(new(1, 1, TimeSpan.FromSeconds(60)));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        // Exercise the real budget subtype instead of its OperationCanceledException base.
        var error = Assert.Throws<AgentExecutionBudgetException>(() =>
        {
            using var stopped = AgentExecutionBudget.Start(new(1, 1, TimeSpan.FromSeconds(60)), cancel.Token);
            stopped.ThrowIfStopped();
        });
        Assert.Equal("Budget", AgentFailureDiagnostic.FromException(error).Category);
        var unknown = TimelineFactFailureContext.Record(new TimelineFactInformationSynthesisException((TimelineFactSynthesisFailureReason)int.MaxValue),
            (TimelineFactExecutionStage)int.MaxValue);
        var safe = AgentFailureDiagnostic.FromException(unknown);
        Assert.Equal("Other", safe.Reason);
        Assert.Null(safe.ExecutionStage);
        Assert.Equal("Other", AgentFailureDiagnostic.FromException(new ScopeSafetyException((ScopeFailure)int.MaxValue)).Reason);
    }

    /// <summary>Requires known research reasons to survive classification through their general exception base.</summary>
    [Theory]
    [InlineData("InvalidQueryBatch")]
    [InlineData("InvalidQuery")]
    [InlineData("EvidenceChanged")]
    [InlineData("UnknownOrInvalidEntryIds")]
    [InlineData("MissingResearchPhase")]
    [InlineData("ToolCallBudgetExhausted")]
    [InlineData("InvalidResearchPhase")]
    [InlineData("SourceContextUnavailable")]
    [InlineData("FactRevisionChanged")]
    [InlineData("EvidenceBudgetExhausted")]
    [InlineData("AccessDenied")]
    [InlineData("ScopeUnavailable")]
    [InlineData("EvidenceReadFailed")]
    public void Known_research_reasons_are_not_hidden_by_InvalidOperationException(string code)
    {
        var diagnostic = AgentFailureDiagnostic.FromException(new TimelineFactResearchException(code));
        Assert.Equal("Research", diagnostic.Category);
        Assert.Equal("TimelineFactResearchException", diagnostic.ExceptionType);
        Assert.Equal(code, diagnostic.Reason);
    }

    /// <summary>Connects the real search workflow and its diagnostic capture to the evaluation session contract.</summary>
    /// <param name="search">Search operation under test.</param>
    /// <param name="capture">Adapter that observes returned messages and agent failures.</param>
    private sealed class SearchSession(SearchEntriesAgent search, CapturingAgent capture) : IScenarioSession
    {
        private readonly TimelineFactCitationCapture citations = new();

        /// <summary>Gets the latest citation state published by the search operation.</summary>
        public TimelineFactCitationSnapshot? CitationDiagnostics => citations.Snapshot;

        /// <summary>Gets the transcript captured from returned agent messages.</summary>
        public IReadOnlyList<CapturedMessage> Messages => capture.Messages;

        /// <summary>Gets no accounting snapshot for this scripted session.</summary>
        public AgentCostSnapshot? Cost => null;

        /// <summary>Gets the decorator's safe observation, distinct from the outer search failure.</summary>
        public AgentFailureDiagnostic? AgentFailure => capture.FailureDiagnostic;

        /// <summary>Runs scoped search while collecting citation diagnostics for the persisted output.</summary>
        public Task<TimelineFactInformationResponse> RunAsync(string question, CancellationToken ct) => search.RunAsync(question, ct, citations);

        /// <summary>Completes immediately because the test owns the fixture lifetime.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Checks the runner samples citation diagnostics after disposal for success, failure, cancellation, and disposal failure.</summary>
    [Theory]
    [InlineData("response")]
    [InlineData("failure")]
    [InlineData("cancel")]
    [InlineData("dispose")]
    public async Task Citation_snapshot_is_serialized_after_disposal_for_every_terminal_outcome(string ending)
    {
        var path = Output();
        var input = ScenarioInput.Parse(Encoding.UTF8.GetBytes("question\nOnly question"), Path.Combine(Path.GetDirectoryName(path)!, "single.csv"));
        using var stop = new CancellationTokenSource();
        var session = new CitationSnapshotSession(ending, stop);
        await EvaluationRunner.RunAsync(input, Scope, path, () => session, stop.Token);
        var line = Assert.Single(await File.ReadAllLinesAsync(path));
        var row = JsonSerializer.Deserialize<ScenarioOutcome>(line, EvaluationRunner.Json)!;
        Assert.Equal(ending == "response" ? "Returned" : ending == "cancel" ? "Cancelled" : "Failed", row.Outcome);
        Assert.Equal<Guid>(session.CitationDiagnostics!.Available!.AvailableFactIds, row.CitationDiagnostics!.Available!.AvailableFactIds);
        Assert.Equal(1, row.CitationDiagnostics.Available.AvailableFactCount);
        Assert.Null(row.CitationDiagnostics.Observed); Assert.Null(row.CitationDiagnostics.FinalLedger);
        Assert.DoesNotContain(DiagnosticSecret, line);
    }

    /// <summary>Exposes citation data only after cleanup so sampling order can be asserted.</summary>
    /// <param name="ending">Selects the simulated terminal path.</param>
    /// <param name="stop">Source used to trigger cancellation during execution.</param>
    private sealed class CitationSnapshotSession(string ending, CancellationTokenSource stop) : IScenarioSession
    {
        private bool disposed;
        private readonly TimelineFactCitationSnapshot snapshot = new(new([Guid.NewGuid()], 1, [], 0, [], 0, false, false), null, false, null, false, false);

        /// <summary>Gets the prepared snapshot after verifying disposal has started.</summary>
        public TimelineFactCitationSnapshot? CitationDiagnostics
        {
            get
            {
                Assert.True(disposed);
                return snapshot;
            }
        }

        /// <summary>Gets an empty transcript because the result is produced directly.</summary>
        public IReadOnlyList<CapturedMessage> Messages => [];

        /// <summary>Gets no cost for the scripted response.</summary>
        public AgentCostSnapshot? Cost => null;

        /// <summary>Returns the fixture result unless the selected case throws or cancels.</summary>
        public Task<TimelineFactInformationResponse> RunAsync(string question, CancellationToken ct)
        {
            if (ending == "failure") throw new InvalidOperationException(DiagnosticSecret);
            if (ending == "cancel") { stop.Cancel(); ct.ThrowIfCancellationRequested(); }
            return Task.FromResult(new TimelineFactInformationResponse("Returned", [], [], Coverage));
        }
        /// <summary>Marks the snapshot ready even when the fixture simulates a cleanup failure.</summary>
        public ValueTask DisposeAsync()
        {
            disposed = true;
            if (ending == "dispose") throw new InvalidOperationException(DiagnosticSecret);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Provides independent outer and decorator failure controls for normalization tests.</summary>
    /// <param name="error">Exception raised by execution, if configured.</param>
    /// <param name="observation">Independent safe observation exposed by the session.</param>
    /// <param name="disposeFailure">Whether cleanup should throw a separate failure.</param>
    private sealed class OuterFailureSession(Exception? error, AgentFailureDiagnostic? observation = null, bool disposeFailure = false) : IScenarioSession
    {
        /// <summary>Gets an empty transcript for this diagnostic-only fixture.</summary>
        public IReadOnlyList<CapturedMessage> Messages => [];

        /// <summary>Gets no cost because no provider is invoked.</summary>
        public AgentCostSnapshot? Cost => null;

        /// <summary>Gets the optional supplemental observation.</summary>
        public AgentFailureDiagnostic? AgentFailure => observation;

        /// <summary>Returns a synthetic result or throws the exact arranged outer error.</summary>
        public Task<TimelineFactInformationResponse> RunAsync(string question, CancellationToken ct) => error is null
            ? Task.FromResult(new TimelineFactInformationResponse("Returned", [], [], Coverage)) : throw error;

        /// <summary>Completes or raises an independent synthetic cleanup failure.</summary>
        public ValueTask DisposeAsync() => disposeFailure ? throw new FormatException(DiagnosticSecret) : ValueTask.CompletedTask;
    }

    /// <summary>Checks complete persisted rows cannot expose arbitrary exception text or data and do not mutate the exception.</summary>
    [Fact]
    public async Task Full_failure_rows_exclude_unknown_exception_messages_Data_and_ToString()
    {
        var original = new PrivateDiagnosticException();
        original.Data[DiagnosticSecret] = DiagnosticSecret;
        var path = Output();
        await EvaluationRunner.RunAsync(Input(path), Scope, path, () => new OuterFailureSession(original));
        foreach (var line in await File.ReadAllLinesAsync(path))
        {
            var row = JsonSerializer.Deserialize<ScenarioOutcome>(line, EvaluationRunner.Json)!;
            Assert.Equal("Other", row.AgentFailure!.Category);
            Assert.DoesNotContain(DiagnosticSecret, line);
        }
        Assert.Equal(DiagnosticSecret, original.Data[DiagnosticSecret]);
    }

    /// <summary>Supplies a private marker through both exception text surfaces.</summary>
    private sealed class PrivateDiagnosticException() : Exception(DiagnosticSecret)
    {
        /// <summary>Returns the marker to detect accidental stringification by reporting code.</summary>
        public override string ToString() => DiagnosticSecret;
    }

    /// <summary>Triggers the same exception across initialization and run overloads until switched to success.</summary>
    /// <param name="error">Exception instance used for identity assertions.</param>
    /// <param name="failInit">Whether initialization throws the arranged error.</param>
    private sealed class DiagnosticAgent(Exception error, bool failInit = false) : ICustomAgent
    {
        /// <summary>Gets or sets whether execution throws rather than returning the success control.</summary>
        public bool Fail { get; set; } = true;
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }

        /// <summary>Injects the configured initialization failure without invoking a model.</summary>
        public void Init(string name, string model, string instructions, List<AITool> tools)
        {
            if (failInit)
                throw error;
        }

        /// <summary>Routes the untyped overload to the same failure control without a supplied token.</summary>
        public Task<AgentResponse> RunAsync(string message) => RunAsync(message, CancellationToken.None);

        /// <summary>Routes legacy typed execution to the cancellable typed overload with no token.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => RunAsync<T>(message, CancellationToken.None);

        /// <summary>Throws the arranged instance or returns the empty object used to clear failure state.</summary>
        public Task<AgentResponse> RunAsync(string message, CancellationToken ct)
        {
            if (Fail) throw error;
            return Task.FromResult(new AgentResponse(new ChatMessage(ChatRole.Assistant, "{}")));
        }

        /// <summary>Preserves the same execution outcome while wrapping a successful response for typed access.</summary>
        public async Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class =>
            new(await RunAsync(message, ct), JsonSerializerOptions.Default);
    }

    /// <summary>Simulates the boundary that normalizes a captured parse error into a synthesis failure.</summary>
    private sealed class NormalizingDiagnosticSession : IScenarioSession
    {
        private readonly CapturingAgent capture = new(new DiagnosticAgent(new JsonException(DiagnosticSecret)));

        /// <summary>Gets messages observed before the failure, if any.</summary>
        public IReadOnlyList<CapturedMessage> Messages => capture.Messages;

        /// <summary>Gets no cost because the failure is injected locally.</summary>
        public AgentCostSnapshot? Cost => null;

        /// <summary>Gets the captured parse observation even though a different exception terminates the run.</summary>
        public AgentFailureDiagnostic? AgentFailure => capture.FailureDiagnostic;

        /// <summary>Raises the outer synthesis error after the capture adapter records the inner failure.</summary>
        public async Task<TimelineFactInformationResponse> RunAsync(string question, CancellationToken ct)
        {
            try { await capture.RunAsync<TimelineFactInformationResult>(question, ct); }
            catch (Exception) { throw new TimelineFactInformationSynthesisException(); }
            throw new InvalidOperationException("Synthetic failure expected");
        }
        /// <summary>Completes immediately because the synthetic failure owns no resources.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Returns an offline provider error with private markers in the body and headers.</summary>
    /// <param name="status">HTTP status to return.</param>
    /// <param name="code">Optional provider code for the default body.</param>
    /// <param name="body">Exact body override for malformed or bounded-input cases.</param>
    private sealed class DiagnosticHttp(int status, string? code, string? body = null) : HttpMessageHandler
    {
        /// <summary>Gets the number of attempts, allowing retry behavior to be checked.</summary>
        public int Calls { get; private set; }

        /// <summary>Returns the configured status and diagnostic fixture without network access.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var response = new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(body ?? JsonSerializer.Serialize(new { error = new
                    { code, message = DiagnosticSecret, type = DiagnosticSecret }, secret = DiagnosticSecret }), Encoding.UTF8, "application/json")
            };
            response.Headers.Add("x-private", DiagnosticSecret);
            return Task.FromResult(response);
        }
    }

    /// <summary>Counts which preflight paths reached the backend without opening a database.</summary>
    /// <param name="authorized">Whether inspecting the fixture scope succeeds.</param>
    private sealed class FakeBackend(bool authorized) : IEvaluationBackend
    {
        /// <summary>Gets the number of scope inspection attempts.</summary>
        public int Inspections { get; private set; }

        /// <summary>Gets the number of session constructions.</summary>
        public int Sessions { get; private set; }

        /// <summary>Gets the number of discovery requests.</summary>
        public int Lists { get; private set; }

        /// <summary>Records discovery and returns an empty candidate list.</summary>
        public Task<IReadOnlyList<ScopeCandidate>> ListScopesAsync(CancellationToken ct)
        {
            Lists++;
            return Task.FromResult<IReadOnlyList<ScopeCandidate>>([]);
        }

        /// <summary>Returns the arranged scope or simulates an authorization failure.</summary>
        public Task<EvaluationScope> InspectAsync(EvaluatorCommand command, CancellationToken ct)
        {
            Inspections++;
            if (!authorized) throw new UnauthorizedAccessException("private database failure");
            return Task.FromResult(Scope);
        }

        /// <summary>Records session construction and issues a separate synthetic session.</summary>
        public IScenarioSession CreateSession(EvaluatorCommand command)
        {
            Sessions++;
            return new FakeSession();
        }
    }

    /// <summary>Returns messages and a failed tool result before lazy access detects malformed final JSON.</summary>
    private sealed class ReturnedInvalidAgent : ICustomAgent
    {
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }

        /// <summary>Does not initialize tools because the transcript is prebuilt.</summary>
        public void Init(string agentName, string model, string instructions, List<AITool> tools) { }

        /// <summary>Rejects untyped execution because it would bypass lazy typed parsing.</summary>
        public Task<AgentResponse> RunAsync(string message) => throw new NotSupportedException();

        /// <summary>Returns the same typed fixture without requiring a caller token.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => RunAsync<T>(message, CancellationToken.None);

        /// <summary>Builds the transcript with private metadata and an intentionally invalid final message.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class
        {
            var call = new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("1", "search_facts_batch",
                new Dictionary<string, object?> { ["queries"] = JsonSerializer.SerializeToElement(new[] { "Alice" }) })]);
            call.AdditionalProperties = new() { ["private-header"] = "sensitive exception" };
            var tool = new ChatMessage(ChatRole.Tool, [new FunctionResultContent("1", "not public")
                { Exception = new InvalidOperationException("sensitive exception") }]);
            var result = new AgentResponse([call, tool, new ChatMessage(ChatRole.Assistant, "not valid json")]);
            return Task.FromResult(new AgentResponse<T>(result, JsonSerializerOptions.Default));
        }
    }

    /// <summary>Exercises isolated scenario accounting and records what the runner passed to the session.</summary>
    /// <param name="error">Optional exception to raise after checking cancellation.</param>
    /// <param name="cancel">Optional source to cancel during execution.</param>
    private sealed class FakeSession(Exception? error = null, CancellationTokenSource? cancel = null) : IScenarioSession
    {
        /// <summary>Gets whether the runner disposed the session.</summary>
        public bool Disposed { get; private set; }

        /// <summary>Gets the exact question passed to execution.</summary>
        public string? Question { get; private set; }

        /// <summary>Gets a fixed transcript marker for the outcome row.</summary>
        public IReadOnlyList<CapturedMessage> Messages => [new("assistant", [new("text", "returned message")])];

        /// <summary>Gets the snapshot taken after the per-call cost scope has closed.</summary>
        public AgentCostSnapshot? Cost { get; private set; }

        /// <summary>Runs under a fresh cost scope and simulates success, failure, or cancellation.</summary>
        public async Task<TimelineFactInformationResponse> RunAsync(string question, CancellationToken ct)
        {
            Question = question;
            using var cost = AgentCostSession.Start();
            try
            {
                await Task.Yield();
                cancel?.Cancel();
                ct.ThrowIfCancellationRequested();
                if (error is not null) throw error;
                return new("Insufficient evidence", [], [], Coverage);
            }
            finally
            {
                cost.Dispose();
                Cost = cost.GetSnapshot();
            }
        }

        /// <summary>Records cleanup so the next session can verify lifetime isolation.</summary>
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
