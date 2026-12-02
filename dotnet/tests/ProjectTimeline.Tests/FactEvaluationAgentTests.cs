using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Models;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Evaluation;
using ProjectTimeline.FactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises real fact agent adapters offline and checks capture stages and failures.</summary>
[Collection(AgentTelemetryCollection.Name)]
public sealed class FactEvaluationAgentTests
{
    /// <summary>A structurally valid but unsupported candidate.</summary>
    private const string Claim = "{\"claim\":\"An unsupported but structurally valid assertion\",\"entityKey\":\"entity\",\"entityType\":\"Thing\",\"sourceQuote\":\"Content\"}";

    /// <summary>Extraction JSON with spacing that distinguishes capture from reserialization.</summary>
    private const string Extraction = "{ \"claims\" : [" + Claim + "], \"questions\" : [] }";

    /// <summary>Checks that the real extractor keeps the original admitted JSON rather than reserializing its outcome.</summary>
    [Fact]
    public async Task Extraction_uses_actual_individual_agent_and_canonical_original_not_domain_serialization()
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        using var handler = new OfflineHandler(_ => Completion(Extraction));
        using var http = new HttpClient(handler);
        var attempt = await FactEvaluationAgents.CreateOpenAI("offline-only", "chosen-model", http).ExtractAsync(fixture);
        Assert.Null(attempt.Failure);
        Assert.NotNull(attempt.Outcome);
        Assert.Single(attempt.Outcome.Candidates);
        Assert.Empty(attempt.Outcome.Evidence); // Extraction is not independent semantic verification.
        AssertCanonical(attempt, Extraction);
        AssertRequest(handler, "chosen-model", "entry_claims", "timelineFactExtraction");
        Assert.Contains("An unsupported but structurally valid assertion", attempt.Response!.Value.GetRawText());
    }

    /// <summary>Admits questions with or without provisional claims preserved in the original answer.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Extraction_questions_are_admitted_and_original_provisional_claims_are_retained(bool withClaims)
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        var text = "{\"claims\":[" + (withClaims ? Claim : "") + "],\"questions\":[" + Question(fixture) + "]}";
        using var handler = new OfflineHandler(_ => Completion(text));
        using var http = new HttpClient(handler);
        var attempt = await FactEvaluationAgents.CreateOpenAI("offline-only", transport: http).ExtractAsync(fixture);
        Assert.Null(attempt.Failure);
        Assert.NotNull(attempt.Outcome);
        Assert.Empty(attempt.Outcome.Candidates);
        Assert.Single(attempt.Outcome.Questions);
        AssertCanonical(attempt, text);
        Assert.Equal(withClaims ? 1 : 0, attempt.Response!.Value.GetProperty("claims").GetArrayLength());
        Assert.Single(attempt.Response.Value.GetProperty("questions").EnumerateArray());
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Distinguishes valid semantic dispositions from transport or validation failures.</summary>
    [Theory]
    [InlineData(true, false, TimelineFactVerificationDisposition.Approved)]
    [InlineData(false, false, TimelineFactVerificationDisposition.Rejected)]
    [InlineData(false, true, TimelineFactVerificationDisposition.NeedsClarification)]
    public async Task Valid_semantic_rejection_or_clarification_is_an_answer_not_technical_failure(bool supported, bool questions,
        TimelineFactVerificationDisposition disposition)
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        var text = Verification(fixture, supported, questions);
        string? wireText = null;
        using var handler = new OfflineHandler(request =>
        {
            using var envelope = JsonDocument.Parse(request);
            using var payload = JsonDocument.Parse(envelope.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var wire = payload.RootElement.GetProperty("sourceSpans").EnumerateArray().ToArray();
            var canonical = TimelineFactSourceEvidence.Create(fixture.Source);
            wireText = text;
            for (var index = 0; index < wire.Length; index++)
                wireText = wireText.Replace(canonical[index].Id, wire[index].GetProperty("id").GetString()!, StringComparison.Ordinal);
            Assert.NotEqual(text, wireText);
            return Completion(wireText);
        });
        using var http = new HttpClient(handler);
        var capture = new FactAttemptCapture();
        var attempt = await FactEvaluationAgents.CreateOpenAI("offline-only", transport: http).VerifyAsync(fixture, capture, default);
        Assert.Equal(wireText, capture.Snapshot.Text);
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(text),
            System.Text.Json.Nodes.JsonNode.Parse(attempt.Response!.Value.GetRawText())));
        Assert.Null(attempt.Failure);
        Assert.Equal(disposition, attempt.Outcome!.Disposition);
        AssertCanonical(attempt, text);
        AssertRequest(handler, "gpt-5.6-luna", "fact_semantic_assessments", "timelineFactSemanticVerifier");
    }

    /// <summary>Checks that actual answer evidence reaches the verifier even when the initial candidate uses the Entry kind.</summary>
    [Fact]
    public async Task Answer_backed_candidate_starts_Entry_and_verifier_receives_actual_answer_bound_spans()
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Unknown", [new("owner", "Who owns it?", "Nela")]);
        var answerSpan = TimelineFactSourceEvidence.Create(fixture.Source).Single(x => x.Source == "Answer");
        var text = Verification(fixture, true, false, answerSpan.Id);
        using var handler = new OfflineHandler(_ => Completion(text));
        using var http = new HttpClient(handler);
        var attempt = await FactEvaluationAgents.CreateOpenAI("offline-only", transport: http).VerifyAsync(fixture);
        AssertCanonical(attempt, text);
        using var request = JsonDocument.Parse(handler.Request!);
        var payload = request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!;
        using var input = JsonDocument.Parse(payload);
        Assert.Equal("Entry", input.RootElement.GetProperty("candidates")[0].GetProperty("candidate").GetProperty("sourceKind").GetString());
        var span = input.RootElement.GetProperty("sourceSpans").EnumerateArray().Single(x => x.GetProperty("source").GetString() == "Answer");
        Assert.Equal("Clarification", span.GetProperty("sourceKind").GetString());
        Assert.Equal(fixture.Source.Input!.Answers[0].Id, span.GetProperty("answerId").GetGuid());
    }

    /// <summary>Retains callback-admitted JSON only as a diagnostic when a later stage rejects it.</summary>
    [Theory]
    [InlineData(false, "typed", "CandidateShape")]
    [InlineData(false, "shape", "CandidateShape")]
    [InlineData(false, "question", "InvalidQuestions")]
    [InlineData(false, "question-evidence", "InvalidEvidence")]
    [InlineData(true, "typed", "MalformedAssessment")]
    [InlineData(true, "shape", "MalformedAssessment")]
    [InlineData(true, "evidence", "InvalidEvidence")]
    [InlineData(true, "question", "InvalidQuestions")]
    [InlineData(true, "question-evidence", "InvalidEvidence")]
    public async Task Callback_success_followed_by_SDK_typed_or_domain_rejection_is_diagnostic_only(bool verifier, string mutation, string diagnostic)
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        var text = verifier ? Verification(fixture, true, false) : Extraction;
        text = mutation switch
        {
            "typed" => verifier ? text.Replace("\"candidateIndex\":0", "\"extra\":true,\"candidateIndex\":0")
                : text.Replace("\"entityKey\":", "\"extra\":true,\"entityKey\":"),
            "shape" => verifier ? text.Replace("\"candidateIndex\":0", "\"candidateIndex\":-1") : text.Replace("\"entity\"", "\"\""),
            "evidence" => Verification(fixture, true, false, "not-current-evidence"),
            "question" => WithQuestion(text, Question(fixture).Replace("MissingInformation", "NotAReason")),
            "question-evidence" => WithQuestion(text, Question(fixture, "not-current-evidence")),
            _ => throw new InvalidOperationException()
        };
        using var handler = new OfflineHandler(_ => Completion(text));
        using var http = new HttpClient(handler);
        var agents = FactEvaluationAgents.CreateOpenAI("offline-only", transport: http);
        if (verifier) AssertDiagnostic(await agents.VerifyAsync(fixture), text, diagnostic);
        else AssertDiagnostic(await agents.ExtractAsync(fixture), text, diagnostic);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Keeps rejected native envelopes and invalid JSON in the unadmitted diagnostic layer.</summary>
    [Theory]
    [InlineData(false, "length", null, "ResponseTruncated")]
    [InlineData(false, "content_filter", null, "ResponseRefused")]
    [InlineData(false, "stop", "PRIVATE refusal", "ResponseRefused")]
    [InlineData(false, "tool_calls", null, "ResponseEnvelope")]
    [InlineData(false, "stop", null, "ResponseSchema")]
    [InlineData(true, "length", null, "ResponseTruncated")]
    [InlineData(true, "stop", "PRIVATE refusal", "ResponseRefused")]
    [InlineData(true, "stop", null, "MalformedAssessment")]
    public async Task Rejected_native_envelope_or_strict_JSON_is_unadmitted_raw_text(bool verifier, string finish, string? refusal, string diagnostic)
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        const string text = "PRIVATE invalid JSON";
        using var handler = new OfflineHandler(_ => Completion(text, finish, refusal));
        using var http = new HttpClient(handler);
        var agents = FactEvaluationAgents.CreateOpenAI("offline-only", transport: http);
        if (verifier) AssertUnadmitted(await agents.VerifyAsync(fixture), text, diagnostic);
        else AssertUnadmitted(await agents.ExtractAsync(fixture), text, diagnostic);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Checks explicit truncation of raw diagnostics without producing a truncated canonical answer.</summary>
    [Fact]
    public async Task Raw_diagnostics_are_bounded_with_explicit_truncation_not_canonical_truncation()
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        var text = new string('x', CapturingStructuredAgent.MaxDiagnosticTextCharacters + 1);
        using var handler = new OfflineHandler(_ => Completion(text));
        using var http = new HttpClient(handler);
        var attempt = await FactEvaluationAgents.CreateOpenAI("offline-only", transport: http).ExtractAsync(fixture);
        Assert.Null(attempt.Response);
        Assert.Null(attempt.CallbackAdmittedJson);
        Assert.True(attempt.RawTextTruncated);
        Assert.Equal(CapturingStructuredAgent.MaxDiagnosticTextCharacters, attempt.UnadmittedRawText!.Length);
    }

    /// <summary>Checks that empty verification needs no factory or transport and does not invent a model answer.</summary>
    [Fact]
    public async Task Empty_verifier_is_Approved_without_factory_or_provider_or_fabricated_model_answer()
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content") with { Candidates = [] };
        using var handler = new OfflineHandler(_ => throw new InvalidOperationException("Must not call HTTP"));
        using var http = new HttpClient(handler);
        var client = new CustomOpenAIClient("offline-only", http, true, new AgentTelemetryOptions(false));
        var agents = new FactEvaluationAgents(client, agentFactory: () => throw new InvalidOperationException("Must not create agent"));
        var capture = new FactAttemptCapture();
        var attempt = await agents.VerifyAsync(fixture, capture);
        Assert.Null(attempt.Failure);
        Assert.Equal(TimelineFactVerificationDisposition.Approved, attempt.Outcome!.Disposition);
        Assert.Empty(attempt.Outcome.Result.Assessments);
        AssertNoAnswer(attempt);
        Assert.Equal(0, handler.Calls);
        Assert.Equal(FactCaptureStage.NoResponse, capture.Snapshot.Stage);
    }

    /// <summary>Checks that a pre-callback failure produces no answer and hides provider details.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provider_failure_before_callback_has_no_response_or_message_leak(bool verifier)
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        using var handler = new OfflineHandler(_ => throw new HttpRequestException("PRIVATE body credential"));
        using var http = new HttpClient(handler);
        var agents = FactEvaluationAgents.CreateOpenAI("offline-only", transport: http);
        if (verifier) Check(await agents.VerifyAsync(fixture));
        else Check(await agents.ExtractAsync(fixture));
        Assert.Equal(1, handler.Calls);
        // Both adapters must expose the same safe state when the callback never ran.
        static void Check<T>(FactAgentAttempt<T> attempt) where T : class
        {
            AssertNoAnswer(attempt);
            Assert.Null(attempt.Outcome);
            Assert.Equal("Unavailable", attempt.Failure!.Code);
            Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(attempt));
        }
    }

    /// <summary>Checks that the factory uses the real local agent and leaves shared transport ownership with the caller.</summary>
    [Fact]
    public async Task Explicit_injected_factory_wraps_real_Local_agent_and_shared_transport_remains_caller_owned()
    {
        using var handler = new OfflineHandler(_ => Completion(Extraction));
        using var http = new HttpClient(handler);
        var client = new CustomOpenAIClient("offline-only", http, true, new AgentTelemetryOptions(false));
        var created = 0;
        var agents = new FactEvaluationAgents(client, agentFactory: () => { created++; return new LocalCustomAgent(client); });
        var source = FactScenarioMaterializerTests.Make("Title", "Content");
        AssertCanonical(await agents.ExtractAsync(source), Extraction);
        AssertCanonical(await agents.ExtractAsync(source), Extraction);
        Assert.Equal(2, created);
        Assert.Equal(2, handler.Calls);
        Assert.False(handler.Disposed);
    }

    /// <summary>Checks that native cancellation propagates while captured data remains readable.</summary>
    [Fact]
    public async Task Caller_cancellation_remains_native_and_capture_is_readable_without_an_attempt_result()
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        using var cancellation = new CancellationTokenSource();
        using var handler = new OfflineHandler(_ => { cancellation.Cancel(); throw new OperationCanceledException(cancellation.Token); });
        using var http = new HttpClient(handler);
        var capture = new FactAttemptCapture();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FactEvaluationAgents.CreateOpenAI("offline-only", transport: http)
            .ExtractAsync(fixture, capture, cancellation.Token));
        Assert.Equal(FactCaptureStage.NoResponse, capture.Snapshot.Stage);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Checks that explicit client telemetry omits source, answer, and failure content across outcomes.</summary>
    [Theory]
    [InlineData("success")]
    [InlineData("provider")]
    [InlineData("status")]
    [InlineData("refusal")]
    [InlineData("typed")]
    public async Task Explicit_client_disables_content_telemetry_including_source_answer_and_provider_failures(string mode)
    {
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("ProjectTimeline.Agents", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => stopped.Add(activity)
        };
        ActivitySource.AddActivityListener(listener);
        var fixture = FactScenarioMaterializerTests.Make("PRIVATE_SOURCE", "PRIVATE_CONTENT");
        var text = Extraction.Replace("unsupported", "PRIVATE_ANSWER");
        using var handler = new OfflineHandler(_ => mode switch
        {
            "provider" => throw new HttpRequestException("PRIVATE_PROVIDER_FAILURE"),
            "status" => "{\"error\":{\"message\":\"PRIVATE_PROVIDER_BODY\"}}",
            "refusal" => Completion("PRIVATE_REJECTED_JSON", refusal: "PRIVATE_REFUSAL"),
            "typed" => Completion(text.Replace("\"entityKey\":", "\"PRIVATE_EXTRA\":true,\"entityKey\":")),
            _ => Completion(text)
        }) { Status = mode == "status" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK };
        using var http = new HttpClient(handler);
        var attempt = await FactEvaluationAgents.CreateOpenAI("PRIVATE_CREDENTIAL", transport: http).ExtractAsync(fixture);
        if (mode == "success") AssertCanonical(attempt, text);
        else { Assert.Null(attempt.Response); Assert.NotNull(attempt.Failure); }
        Assert.NotEmpty(stopped);
        var telemetry = string.Join("\n", stopped.Select(activity => activity.DisplayName + " " + activity.StatusDescription + " " +
            string.Join(" ", activity.TagObjects.Select(tag => tag.Key + "=" + tag.Value)) + " " +
            string.Join(" ", activity.Events.Select(e => e.Name + string.Join(" ", e.Tags.Select(tag => tag.Key + "=" + tag.Value))))));
        Assert.DoesNotContain("PRIVATE_", telemetry);
    }

    /// <summary>Preserves an admitted response beyond the diagnostic cap and clears capture on an empty run.</summary>
    [Fact]
    public async Task Admitted_original_larger_than_diagnostic_budget_is_not_truncated_and_empty_bypass_resets_capture()
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        var text = Extraction.Replace("{ ", "{ " + new string(' ', CapturingStructuredAgent.MaxDiagnosticTextCharacters + 1));
        using var handler = new OfflineHandler(_ => Completion(text));
        using var http = new HttpClient(handler);
        var agents = FactEvaluationAgents.CreateOpenAI("offline-only", transport: http);
        var capture = new FactAttemptCapture();
        AssertCanonical(await agents.ExtractAsync(fixture, capture), text);
        Assert.Equal(text, capture.Snapshot.Text);
        AssertNoAnswer(await agents.VerifyAsync(fixture with { Candidates = [] }, capture));
        Assert.Equal(FactCaptureStage.NoResponse, capture.Snapshot.Stage);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Checks safe codes for HTTP errors or a malformed envelope, with no callback or retry.</summary>
    [Theory]
    [InlineData(429, "RateLimited", null)]
    [InlineData(503, "Unavailable", null)]
    [InlineData(200, "InvalidResponse", "ResponseEnvelope")]
    public async Task HTTP_errors_or_malformed_native_envelope_fail_before_callback_without_retry(int status, string code, string? diagnostic)
    {
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        using var handler = new OfflineHandler(_ => status == 200 ? "{\"choices\":[]}" : "{\"error\":{\"message\":\"PRIVATE_BODY\"}}")
            { Status = (HttpStatusCode)status };
        using var http = new HttpClient(handler);
        var attempt = await FactEvaluationAgents.CreateOpenAI("offline-only", transport: http).ExtractAsync(fixture);
        AssertNoAnswer(attempt);
        Assert.Equal(code, attempt.Failure!.Code);
        Assert.Equal(diagnostic, attempt.Failure.DiagnosticCode);
        Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(attempt));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Preserves the capture after cancellation without returning a canonical attempt.</summary>
    [Fact]
    public async Task Native_cancellation_after_admitted_callback_leaves_capture_but_never_returns_canonical_attempt()
    {
        using var cancellation = new CancellationTokenSource();
        using var handler = new OfflineHandler(_ => Completion(Extraction));
        using var http = new HttpClient(handler);
        var client = new CustomOpenAIClient("offline-only", http, true, new AgentTelemetryOptions(false));
        var agents = new FactEvaluationAgents(client, agentFactory: () => new CancelAfterRun(client, cancellation));
        var capture = new FactAttemptCapture();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => agents.ExtractAsync(
            FactScenarioMaterializerTests.Make("Title", "Content"), capture, cancellation.Token));
        Assert.Equal(FactCaptureStage.CallbackAdmitted, capture.Snapshot.Stage);
        Assert.Equal(Extraction, capture.Snapshot.Text);
        Assert.Equal(1, capture.Snapshot.CallbackCount);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Checks shared chat ownership and rejects invalid source kinds before accessing the factory.</summary>
    [Fact]
    public async Task Shared_injected_chat_is_not_disposed_and_invalid_initial_kind_still_fails_before_factory()
    {
        using var handler = new OfflineHandler(_ => Completion(Extraction));
        using var http = new HttpClient(handler);
        var provider = new CustomOpenAIClient("offline-only", http, true, new AgentTelemetryOptions(false));
        using var chat = new SharedChat(provider.GetChatClient("gpt-4o-mini"));
        var client = new ChatOnly(chat);
        var agents = new FactEvaluationAgents(client);
        var fixture = FactScenarioMaterializerTests.Make("Title", "Content");
        AssertCanonical(await agents.ExtractAsync(fixture), Extraction);
        AssertCanonical(await agents.ExtractAsync(fixture), Extraction);
        Assert.False(chat.Disposed);
        Assert.False(handler.Disposed);
        var invalid = fixture with { Candidates = [fixture.Candidates[0] with { SourceKind = "Clarification" }] };
        var attempt = await agents.VerifyAsync(invalid);
        AssertNoAnswer(attempt);
        Assert.Equal("CandidateShape", attempt.Failure!.DiagnosticCode);
        Assert.Equal(2, handler.Calls);
        Assert.Equal(2, client.Calls);
    }

    /// <summary>Checks that a successful outcome exposes the original JSON without diagnostic copies.</summary>
    private static void AssertCanonical<T>(FactAgentAttempt<T> attempt, string text) where T : class
    {
        Assert.NotNull(attempt.Outcome);
        Assert.Null(attempt.Failure);
        using var original = JsonDocument.Parse(text);
        if (attempt.Outcome is ProjectTimeline.BusinessLogic.Agents.AgentModels.TimelineFactVerificationOutcome verification)
        {
            Assert.Equal(JsonSerializer.Serialize(verification.Result, new JsonSerializerOptions(JsonSerializerDefaults.Web)), attempt.Response!.Value.GetRawText());
            Assert.Null(attempt.CallbackAdmittedJson);
        }
        else
        {
            Assert.Equal(original.RootElement.GetRawText(), attempt.Response!.Value.GetRawText());
            Assert.Null(attempt.CallbackAdmittedJson);
        }
        Assert.Null(attempt.UnadmittedRawText);
        Assert.False(attempt.RawTextTruncated);
        Assert.Equal(FactCaptureStage.CallbackAdmitted, attempt.CaptureStage);
        Assert.Equal(1, attempt.CallbackCount);
    }

    /// <summary>Checks that admitted JSON is diagnostic-only when a later stage fails.</summary>
    private static void AssertDiagnostic<T>(FactAgentAttempt<T> attempt, string text, string diagnostic) where T : class
    {
        Assert.Null(attempt.Outcome);
        Assert.Null(attempt.Response);
        using var original = JsonDocument.Parse(text);
        Assert.Equal(original.RootElement.GetRawText(), attempt.CallbackAdmittedJson!.Value.GetRawText());
        Assert.Null(attempt.UnadmittedRawText);
        Assert.Equal(FactCaptureStage.CallbackAdmitted, attempt.CaptureStage);
        Assert.Equal(1, attempt.CallbackCount);
        Assert.Equal("InvalidResponse", attempt.Failure!.Code);
        Assert.Equal(diagnostic, attempt.Failure.DiagnosticCode);
    }

    /// <summary>Checks that a rejected callback keeps only raw text and a safe diagnostic code.</summary>
    private static void AssertUnadmitted<T>(FactAgentAttempt<T> attempt, string text, string diagnostic) where T : class
    {
        Assert.Null(attempt.Outcome);
        Assert.Null(attempt.Response);
        Assert.Null(attempt.CallbackAdmittedJson);
        Assert.Equal(text, attempt.UnadmittedRawText);
        Assert.False(attempt.RawTextTruncated);
        Assert.Equal(FactCaptureStage.CallbackRejected, attempt.CaptureStage);
        Assert.Equal(1, attempt.CallbackCount);
        Assert.Equal("InvalidResponse", attempt.Failure!.Code);
        Assert.Equal(diagnostic, attempt.Failure.DiagnosticCode);
    }

    /// <summary>Checks that an attempt with no callback leaves all response layers empty.</summary>
    private static void AssertNoAnswer<T>(FactAgentAttempt<T> attempt) where T : class
    {
        Assert.Null(attempt.Response);
        Assert.Null(attempt.CallbackAdmittedJson);
        Assert.Null(attempt.UnadmittedRawText);
        Assert.False(attempt.RawTextTruncated);
        Assert.Equal(FactCaptureStage.NoResponse, attempt.CaptureStage);
        Assert.Equal(0, attempt.CallbackCount);
    }

    /// <summary>Checks model, strict schema, agent instructions, and absence of tools in the request.</summary>
    private static void AssertRequest(OfflineHandler handler, string model, string schemaName, string agentName)
    {
        Assert.Equal(1, handler.Calls);
        using var document = JsonDocument.Parse(handler.Request!);
        var root = document.RootElement;
        Assert.Equal(model, root.GetProperty("model").GetString());
        Assert.False(root.TryGetProperty("tools", out var tools) && tools.GetArrayLength() > 0);
        var schema = root.GetProperty("response_format").GetProperty("json_schema");
        Assert.Equal(schemaName, schema.GetProperty("name").GetString());
        Assert.True(schema.GetProperty("strict").GetBoolean());
        var system = root.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.StartsWith("# ", system);
        Assert.Contains(agentName == "timelineFactExtraction" ? "fact extraction" : "semantic verification", system);
    }

    /// <summary>Builds a clarification question linked to a real source span or a supplied test ID.</summary>
    private static string Question(MaterializedFactScenario fixture, string? id = null) => JsonSerializer.Serialize(new
    {
        key = "gap", text = "Who owns the item?", reason = "MissingInformation",
        evidenceIds = new[] { id ?? TimelineFactSourceEvidence.Create(fixture.Source).Last().Id }
    });

    /// <summary>Builds a one-candidate assessment and optionally includes a clarification question.</summary>
    private static string Verification(MaterializedFactScenario fixture, bool supported, bool questions, string? id = null) =>
        JsonSerializer.Serialize(new
        {
            assessments = new[] { new { candidateIndex = 0, supported, supportScore = 0.0,
                issues = supported ? Array.Empty<string>() : ["Unsupported"],
                evidenceIds = new[] { id ?? TimelineFactSourceEvidence.Create(fixture.Source).Last().Id } } },
            questions = questions ? new[] { JsonSerializer.Deserialize<JsonElement>(Question(fixture)) } : []
        });

    /// <summary>Replaces the fixture's questions array with the supplied question JSON.</summary>
    private static string WithQuestion(string json, string question)
    {
        // Test-only fixture composition; production adapters never rewrite original responses.
        using var document = JsonDocument.Parse(json);
        return "{" + string.Join(",", document.RootElement.EnumerateObject().Where(p => p.Name != "questions")
            .Select(p => JsonSerializer.Serialize(p.Name) + ":" + p.Value.GetRawText())) + ",\"questions\":[" + question + "]}";
    }

    /// <summary>Wraps the answer in a completion envelope with configurable finish and refusal fields.</summary>
    private static string Completion(string text, string finish = "stop", string? refusal = null) => JsonSerializer.Serialize(new
    {
        id = "offline", model = "gpt-4o-mini", created = 0,
        choices = new[] { new { index = 0, finish_reason = finish, message = new { role = "assistant", content = text, refusal } } },
        usage = new { prompt_tokens = 7, completion_tokens = 3, total_tokens = 10 }
    });

    /// <summary>Delegates to the real agent and injects cancellation after a successful structured run.</summary>
    /// <param name="client">Client used by the real inner agent.</param>
    /// <param name="cancellation">Source cancelled before returning the structured result.</param>
    private sealed class CancelAfterRun(CustomOpenAIClient client, CancellationTokenSource cancellation) : ICustomAgent
    {
        private readonly ICustomAgent inner = new LocalCustomAgent(client);
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled
        {
            add => inner.FunctionCalled += value;
            remove => inner.FunctionCalled -= value;
        }

        /// <summary>Initializes the inner agent with the original arguments.</summary>
        public void Init(string agentName, string model, string instructions, List<AITool> tools) => inner.Init(agentName, model, instructions, tools);

        /// <summary>Forwards the text-only run unchanged.</summary>
        public Task<AgentResponse> RunAsync(string message) => inner.RunAsync(message);

        /// <summary>Forwards the typed run unchanged.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => inner.RunAsync<T>(message);

        /// <summary>Forwards the text-only run with the caller's token.</summary>
        public Task<AgentResponse> RunAsync(string message, CancellationToken ct) => inner.RunAsync(message, ct);

        /// <summary>Forwards the typed run with the caller's token.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class => inner.RunAsync<T>(message, ct);

        /// <summary>Cancels after real structured validation succeeds but before returning the result.</summary>
        public async Task<StructuredAgentResult<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
        {
            var result = await inner.RunAsync<T>(message, options, ct);
            cancellation.Cancel();
            return result;
        }
    }

    /// <summary>Counts requests for the same injected chat client.</summary>
    /// <param name="chat">Chat client returned for every requested model.</param>
    private sealed class ChatOnly(IChatClient chat) : ICustomChatClient
    {
        public int Calls;

        /// <summary>Records acquisition and returns the shared instance.</summary>
        public IChatClient GetChatClient(string model)
        {
            Calls++;
            return chat;
        }
    }

    /// <summary>Makes disposal of a shared chat observable.</summary>
    /// <param name="inner">Chat client delegated to by the wrapper.</param>
    private sealed class SharedChat(IChatClient inner) : DelegatingChatClient(inner)
    {
        public bool Disposed;

        /// <summary>Records disposal before invoking the base implementation.</summary>
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    /// <summary>Observes the SDK body and supplies a scripted HTTP response.</summary>
    /// <param name="respond">Callback that maps the serialized request to response content.</param>
    private sealed class OfflineHandler(Func<string, string> respond) : HttpMessageHandler
    {
        public int Calls;
        public string? Request;
        public bool Disposed;
        public HttpStatusCode Status = HttpStatusCode.OK;

        /// <summary>Captures the request and returns the scripted content with the configured status.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Request = await request.Content!.ReadAsStringAsync(ct);
            return new(Status) { Content = new StringContent(respond(Request), Encoding.UTF8, "application/json") };
        }

        /// <summary>Records whether the transport was disposed.</summary>
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
