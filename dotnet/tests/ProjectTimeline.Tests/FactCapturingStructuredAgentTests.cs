using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using ProjectTimeline.FactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class FactCapturingStructuredAgentTests
{
    [Fact]
    public async Task Captures_before_validation_preserves_options_refs_and_never_reads_lazy_Result()
    {
        var spy = new Spy();
        var external = new FactAttemptCapture();
        var agent = new CapturingStructuredAgent(spy, external);
        var converter = new ExplodingConverter();
        var serializer = new JsonSerializerOptions { Converters = { converter } };
        var chat = new ChatOptions();
        Func<Exception> invalid = () => new InvalidDataException("sentinel");
        var response = Response("{\"value\":\"original\"}");
        spy.Responses = [response];
        var validated = false;
        var options = new StructuredAgentRunOptions
        {
            ChatOptions = chat, SerializerOptions = serializer, InvalidResult = invalid,
            ValidateResponse = actual =>
            {
                Assert.Same(response, actual);
                Assert.Equal(response.Text, agent.Capture.Text);
                Assert.Equal(FactCaptureStage.Captured, agent.Capture.Stage);
                Assert.Same(agent.Capture, external.Snapshot);
                validated = true;
            }
        };
        using var cancellation = new CancellationTokenSource();
        var result = await agent.RunAsync<Payload>("message", options, cancellation.Token);
        Assert.Same(spy.Returned, result);
        Assert.True(validated);
        Assert.NotSame(options, spy.Options);
        Assert.Same(chat, spy.Options!.ChatOptions);
        Assert.Same(serializer, spy.Options.SerializerOptions);
        Assert.Same(invalid, spy.Options.InvalidResult);
        Assert.NotSame(options.ValidateResponse, spy.Options.ValidateResponse);
        Assert.Same(chat, options.ChatOptions);
        Assert.Equal(cancellation.Token, spy.Token);
        Assert.Equal(0, converter.Reads);
        Assert.Equal(FactCaptureStage.CallbackAdmitted, agent.Capture.Stage);
        Assert.Equal(1, agent.Capture.CallbackCount);
        Assert.Equal(response.Text, agent.Capture.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_callback_replaces_state_and_last_attempt_wins_even_on_rejection(bool lastValid)
    {
        var failure = new InvalidDataException("sentinel");
        var spy = new Spy { ContinueAfterRejection = true, Responses = [Response(lastValid ? "bad" : "good"), Response(lastValid ? "good" : "bad")] };
        var agent = new CapturingStructuredAgent(spy);
        var options = Options(response =>
        {
            Assert.Equal(FactCaptureStage.Captured, agent.Capture.Stage);
            Assert.Equal(response.Text, agent.Capture.Text);
            Assert.False(agent.Capture.TextTruncated);
            if (response.Text == "bad") throw failure;
        });
        await agent.RunAsync<Payload>("message", options, default);
        Assert.Equal(lastValid ? FactCaptureStage.CallbackAdmitted : FactCaptureStage.CallbackRejected, agent.Capture.Stage);
        Assert.Equal(lastValid ? "good" : "bad", agent.Capture.Text);
        Assert.Equal(2, agent.Capture.CallbackCount);
        spy.Responses = [];
        await agent.RunAsync<Payload>("second", options, default);
        Assert.Equal(new(FactCaptureStage.NoResponse, 0, null, false), agent.Capture);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task All_overloads_forward_exactly_and_reset_stale_state(int overload)
    {
        var spy = new Spy();
        var agent = new CapturingStructuredAgent(spy);
        await agent.RunAsync<Payload>("seed", Options(_ => { }), default);
        using var cancellation = new CancellationTokenSource();
        object result = overload switch
        {
            0 => await agent.RunAsync("message"),
            1 => await agent.RunAsync<Payload>("message"),
            2 => await agent.RunAsync("message", cancellation.Token),
            3 => await agent.RunAsync<Payload>("message", cancellation.Token),
            _ => await agent.RunAsync<Payload>("message", Options(_ => { }), cancellation.Token)
        };
        Assert.Same(spy.Returned, result);
        Assert.Equal(overload, spy.Overload);
        Assert.Equal("message", spy.Message);
        Assert.Equal(overload >= 2 ? cancellation.Token : default, spy.Token);
        Assert.Equal(overload == 4 ? 1 : 0, agent.Capture.CallbackCount);
        Assert.Equal(overload == 4 ? FactCaptureStage.CallbackAdmitted : FactCaptureStage.NoResponse, agent.Capture.Stage);
    }

    [Fact]
    public void Init_and_event_add_remove_are_transparent()
    {
        var spy = new Spy();
        var agent = new CapturingStructuredAgent(spy);
        var tools = new List<AITool>();
        agent.Init("name", "model", "instructions", tools);
        Assert.Equal(("name", "model", "instructions"), spy.InitArgs);
        Assert.Same(tools, spy.Tools);
        var args = new FunctionCallEventArgs();
        object? sender = null;
        FunctionCallEventArgs? observed = null;
        EventHandler<FunctionCallEventArgs> handler = (s, a) => { sender = s; observed = a; };
        agent.FunctionCalled += handler;
        spy.Raise(args);
        Assert.Same(spy, sender);
        Assert.Same(args, observed);
        observed = null;
        agent.FunctionCalled -= handler;
        spy.Raise(args);
        Assert.Null(observed);
    }

    [Fact]
    public async Task Native_exceptions_and_cancellation_propagate_unchanged_with_capture_available()
    {
        var spy = new Spy();
        var state = new FactAttemptCapture();
        var agent = new CapturingStructuredAgent(spy, state);
        using var cancellation = new CancellationTokenSource();
        var cancelled = new OperationCanceledException(cancellation.Token);
        var caught = await Assert.ThrowsAsync<OperationCanceledException>(() => agent.RunAsync<Payload>("message", Options(_ => throw cancelled), cancellation.Token));
        Assert.Same(cancelled, caught);
        Assert.Equal(FactCaptureStage.CallbackRejected, state.Snapshot.Stage);
        var failure = new InvalidDataException("sentinel");
        spy.BeforeCallbackFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidDataException>(() => agent.RunAsync<Payload>("message", Options(_ => { }), default)));
        Assert.Equal(FactCaptureStage.NoResponse, state.Snapshot.Stage);
        spy.BeforeCallbackFailure = null;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidDataException>(() => agent.RunAsync<Payload>("message", Options(_ => throw failure), default)));
        Assert.Equal("{}", state.Snapshot.Text);
    }

    [Fact]
    public async Task Only_diagnostic_raw_text_is_bounded_and_validator_always_receives_original()
    {
        var text = new string('x', CapturingStructuredAgent.MaxDiagnosticTextCharacters + 100);
        var response = Response(text);
        var spy = new Spy { Responses = [response] };
        var agent = new CapturingStructuredAgent(spy);
        await agent.RunAsync<Payload>("message", Options(actual => Assert.Same(response, actual)), default);
        Assert.Equal(text, agent.Capture.Text);
        Assert.False(agent.Capture.TextTruncated);
        await Assert.ThrowsAsync<InvalidDataException>(() => agent.RunAsync<Payload>("message", Options(actual =>
        {
            Assert.Same(response, actual);
            Assert.Equal(text, actual.Text);
            throw new InvalidDataException();
        }), default));
        Assert.Equal(CapturingStructuredAgent.MaxDiagnosticTextCharacters, agent.Capture.Text!.Length);
        Assert.True(agent.Capture.TextTruncated);
        Assert.Equal(FactCaptureStage.CallbackRejected, agent.Capture.Stage);
    }

    [Fact]
    public async Task Diagnostic_truncation_is_surrogate_safe_and_cleared_by_the_next_callback()
    {
        var text = new string('x', CapturingStructuredAgent.MaxDiagnosticTextCharacters - 1) + "😀tail";
        var spy = new Spy { Responses = [Response(text)] };
        var agent = new CapturingStructuredAgent(spy);
        var options = Options(response => { if (response.Text == text) throw new InvalidDataException(); });
        await Assert.ThrowsAsync<InvalidDataException>(() => agent.RunAsync<Payload>("message", options, default));
        Assert.True(agent.Capture.TextTruncated);
        Assert.Equal(CapturingStructuredAgent.MaxDiagnosticTextCharacters - 1, agent.Capture.Text!.Length);
        Assert.False(char.IsHighSurrogate(agent.Capture.Text[^1]));
        spy.ContinueAfterRejection = true;
        spy.Responses = [Response(text), Response("{}")];
        await agent.RunAsync<Payload>("message", options, default);
        Assert.Equal(FactCaptureStage.CallbackAdmitted, agent.Capture.Stage);
        Assert.False(agent.Capture.TextTruncated);
        Assert.Equal("{}", agent.Capture.Text);
        Assert.Equal(2, agent.Capture.CallbackCount);
    }

    private static ChatResponse Response(string text) => new(new ChatMessage(ChatRole.Assistant, text));
    private static StructuredAgentRunOptions Options(Action<ChatResponse> validate) => new()
    {
        ChatOptions = new(), SerializerOptions = new(), ValidateResponse = validate, InvalidResult = () => new InvalidDataException()
    };
    private sealed record Payload(string Value);
    private sealed class ExplodingConverter : JsonConverter<Payload>
    {
        public int Reads;
        public override Payload Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        { Reads++; throw new InvalidDataException("Lazy Result was read."); }
        public override void Write(Utf8JsonWriter writer, Payload value, JsonSerializerOptions options) => throw new NotSupportedException();
    }
    private sealed class Spy : ICustomAgent
    {
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled;
        public void Raise(FunctionCallEventArgs args) => FunctionCalled?.Invoke(this, args);
        public (string, string, string) InitArgs;
        public List<AITool>? Tools;
        public StructuredAgentRunOptions? Options;
        public CancellationToken Token;
        public string? Message;
        public int Overload;
        public object? Returned;
        public ChatResponse[] Responses = [Response("{}")];
        public bool ContinueAfterRejection;
        public Exception? BeforeCallbackFailure;
        public void Init(string agentName, string model, string instructions, List<AITool> tools)
        { InitArgs = (agentName, model, instructions); Tools = tools; }
        public Task<AgentResponse> RunAsync(string message) => Untyped(message, 0, default);
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => Typed<T>(message, 1, default);
        public Task<AgentResponse> RunAsync(string message, CancellationToken ct) => Untyped(message, 2, ct);
        public Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class => Typed<T>(message, 3, ct);
        public Task<AgentResponse<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
        {
            Options = options;
            if (BeforeCallbackFailure is not null) throw BeforeCallbackFailure;
            foreach (var response in Responses)
            {
                try { options.ValidateResponse(response); }
                catch when (ContinueAfterRejection) { }
            }
            return Typed<T>(message, 4, ct, options.SerializerOptions);
        }
        private Task<AgentResponse> Untyped(string message, int overload, CancellationToken ct)
        {
            Message = message; Overload = overload; Token = ct;
            var result = new AgentResponse(new ChatMessage(ChatRole.Assistant, "{}"));
            Returned = result;
            return Task.FromResult(result);
        }
        private Task<AgentResponse<T>> Typed<T>(string message, int overload, CancellationToken ct, JsonSerializerOptions? serializer = null) where T : class
        {
            Message = message; Overload = overload; Token = ct;
            var result = new AgentResponse<T>(new AgentResponse(new ChatMessage(ChatRole.Assistant, "{}")), serializer ?? new());
            Returned = result;
            return Task.FromResult(result);
        }
    }
}
