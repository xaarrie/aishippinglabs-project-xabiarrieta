using System.Diagnostics;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Serializes tests that install process-wide activity listeners.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AgentTelemetryCollection
{
    /// <summary>Names the shared nonparallel xUnit collection.</summary>
    public const string Name = "Agent telemetry listeners";
}

/// <summary>Checks agent run spans, redaction, and transparent results and failures.</summary>
[Collection(AgentTelemetryCollection.Name)]
public sealed class AgentTelemetryTests
{
    /// <summary>Identifies the application activity source that the tests observe.</summary>
    private const string SourceName = "ProjectTimeline.Agents";

    /// <summary>Marks synthetic content that must not enter safe telemetry.</summary>
    private const string Secret = "PRIVATE_TELEMETRY_SENTINEL";

    /// <summary>Represents the response shape used by the typed overload tests.</summary>
    public sealed class Result
    {
        /// <summary>Gets or sets the synthetic value read from the model response.</summary>
        public string? Value { get; set; }
    }

    /// <summary>Records the ambient span and token at the fake provider boundary.</summary>
    /// <param name="respond">Callback that returns the scripted response or failure.</param>
    private sealed class Chat(Func<CancellationToken, Task<ChatResponse>> respond) : IChatClient
    {
        public int Calls;
        public CancellationToken Token;
        public Activity? Current;

        /// <summary>Captures the active context before running the scripted response callback.</summary>
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Token = cancellationToken;
            Current = Activity.Current;
            return await respond(cancellationToken);
        }

        /// <summary>Rejects streaming because the fixture sequences full responses.</summary>
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <summary>Supplies no additional services.</summary>
        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        /// <summary>Does nothing because the fake provider owns no resources.</summary>
        public void Dispose() { }
    }

    /// <summary>Collects completed activities from the configured source and owns the listener lifetime.</summary>
    private sealed class Capture : IDisposable
    {
        private readonly ActivityListener listener;

        /// <summary>Gets finished activities in stop order.</summary>
        public List<Activity> Stopped { get; } = [];

        /// <summary>Installs a listener for the given source and sampling mode.</summary>
        public Capture(string source = SourceName, ActivitySamplingResult sampling = ActivitySamplingResult.AllDataAndRecorded)
        {
            listener = new ActivityListener
            {
                ShouldListenTo = candidate => candidate.Name == source,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => sampling,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => sampling,
                ActivityStopped = activity => Stopped.Add(activity)
            };
            ActivitySource.AddActivityListener(listener);
        }

        /// <summary>Unregisters the process-wide listener.</summary>
        public void Dispose() => listener.Dispose();
    }

    /// <summary>Creates a response with distinctive IDs that the safe telemetry must not record.</summary>
    private static ChatResponse Response(string text = "{\"Value\":\"PRIVATE_TELEMETRY_SENTINEL\"}") =>
        new(new ChatMessage(ChatRole.Assistant, text)) { ResponseId = Secret, ModelId = Secret };

    /// <summary>Initializes an offline native or harness wrapper with controlled metadata and tools.</summary>
    private static ICustomAgent Create(Chat chat, bool harness = false, string name = "timelineFactExtraction", string model = "gpt-4o-mini",
        List<AITool>? tools = null)
    {
        var provider = new CustomOpenAIClient(chat, isolateHarnessFacilities: true);
        ICustomAgent agent = harness ? new LocalCustomHarnessAgent(provider) : new LocalCustomAgent(provider);
        agent.Init(name, model, Secret, tools ?? []);
        return agent;
    }

    /// <summary>Builds structured run options with configurable validation and failure callbacks.</summary>
    private static StructuredAgentRunOptions Options(Action<ChatResponse>? validate = null, Func<Exception>? invalid = null) => new()
    {
        ChatOptions = new ChatOptions(),
        SerializerOptions = new JsonSerializerOptions(),
        ValidateResponse = validate ?? (_ => { }),
        InvalidResult = invalid ?? (() => new InvalidDataException(Secret))
    };

    /// <summary>Dispatches the same synthetic input through the selected agent overload.</summary>
    private static async Task<AgentResponse> Run(ICustomAgent agent, string kind, StructuredAgentRunOptions? options = null,
        CancellationToken ct = default) => kind switch
    {
        "text" => await agent.RunAsync(Secret),
        "typed" => await agent.RunAsync<Result>(Secret),
        _ => (await agent.RunAsync<Result>(Secret, options ?? Options(), ct)).Response
    };

    /// <summary>Collects visible activity text and metadata for leak checks outside the main tag bag.</summary>
    private static string Payload(Activity activity) => string.Join("|",
        new[] { activity.OperationName, activity.DisplayName, activity.StatusDescription }
            .Concat(activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"))
            .Concat(activity.Events.SelectMany(ev => new[] { ev.Name }.Concat(ev.Tags.Select(tag => $"{tag.Key}={tag.Value}"))))
            .Concat(activity.Links.SelectMany(link => link.Tags?.Select(tag => $"{tag.Key}={tag.Value}") ?? [])));

    /// <summary>Checks the allowed run tags and requires no sensitive descriptions, events, or links.</summary>
    private static void Safe(Activity activity)
    {
        Assert.DoesNotContain(Secret, Payload(activity));
        Assert.Null(activity.StatusDescription);
        Assert.Empty(activity.Events);
        Assert.Empty(activity.Links);
        Assert.All(activity.TagObjects, tag => Assert.Contains(tag.Key, new[]
        {
            "gen_ai.agent.name", "gen_ai.request.model", "agent.wrapper", "agent.run.kind", "agent.run.outcome", "error.type"
        }));
    }

    /// <summary>Checks that an owned session parents the run and leaves no ambient session afterwards.</summary>
    private static Activity OwnedRun(Capture capture)
    {
        Assert.Equal(2, capture.Stopped.Count);
        var run = capture.Stopped[0];
        var session = capture.Stopped[1];
        Assert.Equal("agent.session", session.OperationName);
        Assert.Equal(session.SpanId, run.ParentSpanId);
        Assert.Equal(session.TraceId, run.TraceId);
        Assert.Null(AgentCostSession.Current);
        return run;
    }

    /// <summary>Checks successful result propagation and safe end-to-end spans for each supported overload.</summary>
    [Theory]
    [InlineData(false, "text")]
    [InlineData(false, "typed")]
    [InlineData(false, "structured")]
    [InlineData(true, "text")]
    [InlineData(true, "typed")]
    public async Task Every_overload_preserves_results_and_records_safe_end_to_end_success(bool harness, string kind)
    {
        using var capture = new Capture();
        using var parent = new Activity("request").Start();
        var release = new TaskCompletionSource<ChatResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var chat = new Chat(_ => { entered.SetResult(); return release.Task; });
        var agent = Create(chat, harness);
        var validated = false;
        var run = Run(agent, kind, Options(_ => { validated = true; Assert.Empty(capture.Stopped); }));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(capture.Stopped);
        var current = chat.Current;
        release.SetResult(Response());
        var response = await run;
        Assert.Contains(Secret, response.Text);
        if (response is AgentResponse<Result> typed) Assert.Equal(Secret, typed.Result.Value);
        Assert.Equal(kind == "structured", validated);
        Assert.Equal(1, chat.Calls);
        var span = OwnedRun(capture);
        Assert.Equal(SourceName, AgentTelemetry.SourceName);
        Assert.Equal(AgentTelemetry.SourceName, span.Source.Name);
        Assert.Same(span, current);
        Assert.Same(parent, Activity.Current);
        Assert.Equal(parent.SpanId, capture.Stopped[1].ParentSpanId);
        Assert.Equal(parent.TraceId, span.TraceId);
        Assert.Equal(harness ? "agent.harness.run" : "agent.run", span.OperationName);
        Assert.Equal(ActivityKind.Internal, span.Kind);
        Assert.Equal("timelineFactExtraction", span.GetTagItem("gen_ai.agent.name"));
        Assert.Equal("gpt-4o-mini", span.GetTagItem("gen_ai.request.model"));
        Assert.Equal(harness ? "harness" : "local", span.GetTagItem("agent.wrapper"));
        Assert.Equal(kind, span.GetTagItem("agent.run.kind"));
        Assert.Equal("success", span.GetTagItem("agent.run.outcome"));
        Assert.Equal(ActivityStatusCode.Ok, span.Status);
        Assert.True(span.Duration > TimeSpan.Zero);
        Safe(span);
    }

    /// <summary>Checks that provider exceptions reach callers unchanged while their content stays out of telemetry.</summary>
    [Theory]
    [InlineData(false, "text")]
    [InlineData(false, "typed")]
    [InlineData(false, "structured")]
    [InlineData(true, "text")]
    [InlineData(true, "typed")]
    public async Task Every_overload_preserves_exception_identity_without_recording_exception_payload(bool harness, string kind)
    {
        using var capture = new Capture();
        var error = new InvalidOperationException(Secret);
        var agent = Create(new Chat(_ => Task.FromException<ChatResponse>(error)), harness);
        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => Run(agent, kind)));
        var span = OwnedRun(capture);
        Assert.Equal("error", span.GetTagItem("agent.run.outcome"));
        Assert.Equal(typeof(InvalidOperationException).FullName, span.GetTagItem("error.type"));
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Safe(span);
    }

    /// <summary>Checks that provider cancellation retains its exception identity through each supported overload.</summary>
    [Theory]
    [InlineData(false, "text")]
    [InlineData(false, "typed")]
    [InlineData(false, "structured")]
    [InlineData(true, "text")]
    [InlineData(true, "typed")]
    public async Task Provider_cancellation_preserves_exception_identity_in_every_overload(bool harness, string kind)
    {
        using var capture = new Capture();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var error = new OperationCanceledException(Secret, cancel.Token);
        var agent = Create(new Chat(_ => Task.FromException<ChatResponse>(error)), harness);
        Assert.Same(error, await Assert.ThrowsAsync<OperationCanceledException>(() => Run(agent, kind)));
        var span = OwnedRun(capture);
        Assert.Equal("cancelled", span.GetTagItem("agent.run.outcome"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Null(span.GetTagItem("error.type"));
        Safe(span);
    }

    /// <summary>Checks that a pre-initialization run fails as before and reports unknown configuration safely.</summary>
    [Theory]
    [InlineData(false, "text")]
    [InlineData(false, "typed")]
    [InlineData(false, "structured")]
    [InlineData(true, "text")]
    [InlineData(true, "typed")]
    public async Task Uninitialized_runs_keep_the_existing_failure_and_record_unknown_configuration(bool harness, string kind)
    {
        using var capture = new Capture();
        var chat = new Chat(_ => Task.FromResult(Response()));
        var provider = new CustomOpenAIClient(chat, isolateHarnessFacilities: true);
        ICustomAgent agent = harness ? new LocalCustomHarnessAgent(provider) : new LocalCustomAgent(provider);
        var error = await Assert.ThrowsAsync<Exception>(() => Run(agent, kind));
        Assert.Equal("agent cannot be null", error.Message);
        Assert.Equal(0, chat.Calls);
        var span = OwnedRun(capture);
        Assert.Equal("unknown", span.GetTagItem("gen_ai.agent.name"));
        Assert.Equal("unknown", span.GetTagItem("gen_ai.request.model"));
        Assert.Equal("error", span.GetTagItem("agent.run.outcome"));
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Safe(span);
    }

    /// <summary>Checks that response validation and typed admission failures are attributed to the agent run.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Structured_validation_and_typed_admission_failures_are_inside_the_run(bool invalidJson)
    {
        using var capture = new Capture();
        var error = new InvalidDataException(Secret);
        var agent = Create(new Chat(_ => Task.FromResult(Response(invalidJson ? "not json " + Secret : "{}"))));
        var options = Options(_ =>
        {
            Assert.Empty(capture.Stopped);
            if (!invalidJson) throw error;
        }, () => error);
        Assert.Same(error, await Assert.ThrowsAsync<InvalidDataException>(() => Run(agent, "structured", options)));
        var span = OwnedRun(capture);
        Assert.Equal("error", span.GetTagItem("agent.run.outcome"));
        Assert.Equal(typeof(InvalidDataException).FullName, span.GetTagItem("error.type"));
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Safe(span);
    }

    /// <summary>Checks cancellation before the call, during chat, and during validation without replacing the caller's token.</summary>
    [Theory]
    [InlineData("before")]
    [InlineData("chat")]
    [InlineData("validation")]
    public async Task Structured_cancellation_is_distinct_and_keeps_the_callers_token(string stage)
    {
        using var capture = new Capture();
        using var cancel = new CancellationTokenSource();
        if (stage == "before") cancel.Cancel();
        var chat = new Chat(_ => { if (stage == "chat") cancel.Cancel(); return Task.FromResult(Response()); });
        var agent = Create(chat);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(agent, "structured",
            Options(_ => { if (stage == "validation") cancel.Cancel(); }), cancel.Token));
        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.Equal(stage == "before" ? 0 : 1, chat.Calls);
        if (stage != "before") Assert.Equal(cancel.Token, chat.Token);
        var span = OwnedRun(capture);
        Assert.Equal("cancelled", span.GetTagItem("agent.run.outcome"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Null(span.GetTagItem("error.type"));
        Safe(span);
    }

    /// <summary>Checks ambient parentage for nested runs without creating spans for tools that never ran.</summary>
    [Fact]
    public async Task Nested_runs_preserve_ambient_parentage_without_fabricating_tool_spans()
    {
        using var capture = new Capture();
        using var parent = new Activity("request").Start();
        var inner = Create(new Chat(_ => Task.FromResult(Response())));
        var outer = Create(new Chat(async _ => { await inner.RunAsync(Secret); return Response(); }), harness: true);
        await outer.RunAsync(Secret);
        Assert.Equal(3, capture.Stopped.Count);
        var session = capture.Stopped[2];
        Assert.Equal("agent.session", session.OperationName);
        Assert.Equal(2L, session.GetTagItem("agent.session.call_count"));
        Assert.Equal(2L, session.GetTagItem("agent.session.unknown_cost_call_count"));
        Assert.Null(AgentCostSession.Current);
        var child = capture.Stopped[0];
        var root = capture.Stopped[1];
        Assert.Equal(root.SpanId, child.ParentSpanId);
        Assert.Equal(session.SpanId, root.ParentSpanId);
        Assert.Equal(parent.SpanId, session.ParentSpanId);
        Assert.Equal(parent.TraceId, child.TraceId);
        Assert.Same(parent, Activity.Current);
        Safe(child);
        Safe(root);
    }

    /// <summary>Checks that arbitrary configuration and tool content do not become telemetry metadata.</summary>
    [Fact]
    public async Task Arbitrary_configuration_and_tool_payloads_are_not_telemetry_metadata()
    {
        using var capture = new Capture();
        var calls = 0;
        var tool = AIFunctionFactory.Create((string input) => input, "safe_tool");
        var chat = new Chat(_ => Task.FromResult(++calls == 1
            ? new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent(Secret, "safe_tool", new Dictionary<string, object?> { ["input"] = Secret })]))
            : Response()));
        var agent = Create(chat, name: Secret, model: Secret, tools: [tool]);
        var notifications = 0;
        agent.FunctionCalled += (_, _) =>
        {
            notifications++;
            Assert.Empty(capture.Stopped);
            Assert.Same(chat.Current, Activity.Current);
        };
        await agent.RunAsync(Secret);
        Assert.True(notifications >= 2);
        Assert.Equal(2, calls);
        var span = OwnedRun(capture);
        Assert.Equal("other", span.GetTagItem("gen_ai.agent.name"));
        Assert.Equal("other", span.GetTagItem("gen_ai.request.model"));
        Safe(span);
    }

    /// <summary>Checks equivalent behavior with no listener and with an unsampled run.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_listener_or_dropped_sampling_preserves_behavior(bool drop)
    {
        using var capture = drop ? new Capture(sampling: ActivitySamplingResult.None) : null;
        using var parent = new Activity("request").Start();
        var chat = new Chat(_ => Task.FromResult(Response()));
        var agent = Create(chat);
        Assert.Contains(Secret, (await agent.RunAsync(Secret)).Text);
        Assert.Same(parent, chat.Current);
        var error = new InvalidOperationException(Secret);
        var failing = Create(new Chat(_ => Task.FromException<ChatResponse>(error)));
        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => failing.RunAsync(Secret)));
        if (capture is not null) Assert.Empty(capture.Stopped);
    }

    /// <summary>Characterizes exception-text exposure in the installed SDK even with sensitive tracing disabled.</summary>
    [Fact]
    public async Task Installed_native_tracing_leaks_exception_text_even_with_sensitive_data_disabled()
    {
        // Characterization only: never enable this SDK tracing in the production factories.
        const string nativeSource = "ProjectTimeline.Tests.NativePrivacyProbe";
        using var capture = new Capture(nativeSource);
        var error = new InvalidOperationException(Secret);
        var chat = new Chat(_ => Task.FromException<ChatResponse>(error));
        var native = new CustomOpenAIClient(chat).CreateAgent("gpt-4o-mini", "probe", "instructions", [])
            .AsBuilder().UseOpenTelemetry(nativeSource, configure: telemetry => telemetry.EnableSensitiveData = false).Build();
        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => native.RunAsync("input")));
        Assert.NotEmpty(capture.Stopped);
        Assert.Contains(capture.Stopped, span => Payload(span).Contains(Secret, StringComparison.Ordinal));
    }
}
