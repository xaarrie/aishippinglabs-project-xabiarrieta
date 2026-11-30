using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Chat;
using System;
using System.Collections.Generic;
using System.Text;

namespace ProjectTimeline.BusinessLogic.Agents.Framework
{
    /// <summary>Builds OpenAI-backed chat, agent, and embedding clients with application-specific middleware.</summary>
    public class CustomOpenAIClient : ICustomChatClient, ICustomAgentClient, ICustomEmbeddingClient
    {
        private readonly string? openaikey;
        private readonly IChatClient? injectedClient;
        private readonly bool isolateHarnessFacilities;
        private readonly AgentTelemetryOptions telemetryOptions;
        private readonly OpenAIClient? sdkClient;
        private static readonly HttpClient BoundedTransport = new(new BoundedResponseHandler(null));

        /// <summary>Uses an explicit key and optional caller-owned HTTP transport, with SDK retries disabled.</summary>
        public CustomOpenAIClient(string apiKey, HttpClient? transport = null, bool isolateHarnessFacilities = false)
            : this(apiKey, transport, isolateHarnessFacilities, new()) { }

        /// <summary>Configures the bounded SDK transport and the caller's harness and telemetry policies.</summary>
        public CustomOpenAIClient(
            string apiKey,
            HttpClient? transport,
            bool isolateHarnessFacilities,
            AgentTelemetryOptions? telemetryOptions)
        {
            this.telemetryOptions = telemetryOptions ?? new();
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new ArgumentException("Provider credential required.");

            this.isolateHarnessFacilities = isolateHarnessFacilities;
            // Use a single SDK attempt so an application call limit is not multiplied by SDK retries.
            var bounded = transport is null ? BoundedTransport : new HttpClient(new BoundedResponseHandler(transport));
            sdkClient = new OpenAIClient(new System.ClientModel.ApiKeyCredential(apiKey), new OpenAIClientOptions
            {
                Transport = new System.ClientModel.Primitives.HttpClientPipelineTransport(bounded),
                RetryPolicy = new System.ClientModel.Primitives.ClientRetryPolicy(0),
                NetworkTimeout = TimeSpan.FromSeconds(90)
            });
        }

        /// <summary>
        /// Creates an isolated review client from a caller-supplied key without legacy SDK-default retries.
        /// Tests can supply a transport and key without accessing the environment.
        /// </summary>
        public static CustomOpenAIClient CreateReviewClient(string apiKey, HttpClient? transport = null,
            AgentTelemetryOptions? telemetryOptions = null) => new(apiKey, transport,
                isolateHarnessFacilities: true, telemetryOptions: telemetryOptions);

        /// <summary>Requests and validates one embedding and records provider usage when available.</summary>
        public Task<float[]> EmbedAsync(string input, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(input) || input.Length > 4000)
                throw new TimelineFactProviderException("InvalidResponse");

            return TimelineFactProviderCall.RunAsync(async token =>
            {
                var sdk = sdkClient ?? (openaikey is not null ? new CustomOpenAIClient(openaikey).sdkClient : null);
                if (sdk is null)
                    throw new TimelineFactProviderException("Unavailable");

                // Exact provider model used for both the request and accounting.
                const string model = "text-embedding-3-small";
                using var ownedSession = AgentCostSession.Current is null ? AgentCostSession.Start() : null;
                var session = AgentCostSession.Current;
                var admitted = session?.BeginCall(model) == true;
                OpenAI.Embeddings.OpenAIEmbeddingCollection? embeddings = null;
                try
                {
                    var result = await sdk.GetEmbeddingClient(model).GenerateEmbeddingsAsync(
                        new[] { input }, new OpenAI.Embeddings.EmbeddingGenerationOptions { Dimensions = 1536 }, token);
                    embeddings = result.Value;
                }
                finally
                {
                    // Actual provider usage may be billed even when subsequent vector validation fails.
                    if (admitted) session!.CompleteEmbeddingCall(model, embeddings);
                }
                var response = embeddings!;
                if (response.Model != model || response.Count != 1 || response[0].Index != 0)
                    throw new TimelineFactProviderException("InvalidResponse");
                var vector = response[0].ToFloats().ToArray();
                TimelineFactProcessing.ValidateVector(vector);
                return vector;
            }, ct);
        }

        /// <summary>Bounds buffered provider responses and validates successful chat completion envelopes.</summary>
        private sealed class BoundedResponseHandler(HttpClient? injected) : HttpMessageHandler
        {
            private readonly HttpClient transport = injected ?? new HttpClient();

            /// <summary>Forwards the request and buffers the response within the size limit before returning it.</summary>
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                using var forwarded = new HttpRequestMessage(request.Method, request.RequestUri) { Content = request.Content };
                foreach (var header in request.Headers)
                    forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value);

                var response = await transport.SendAsync(forwarded, HttpCompletionOption.ResponseHeadersRead, ct);
                try
                {
                    // Maximum buffer size in bytes; verify both the advertised and the actual size.
                    const int limit = 512 * 1024;
                    if (response.Content.Headers.ContentLength > limit)
                        throw new TimelineFactProviderException("InvalidResponse", "ResponseLimit");

                    await using var stream = await response.Content.ReadAsStreamAsync(ct);
                    using var buffer = new MemoryStream();
                    var chunk = new byte[8192];
                    int read;
                    while ((read = await stream.ReadAsync(chunk, ct)) > 0)
                    {
                        if (buffer.Length + read > limit)
                            throw new TimelineFactProviderException("InvalidResponse", "ResponseLimit");

                        buffer.Write(chunk, 0, read);
                    }

                    if (response.IsSuccessStatusCode && request.RequestUri!.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal))
                    {
                        try
                        {
                            using var document = System.Text.Json.JsonDocument.Parse(buffer.ToArray(), new System.Text.Json.JsonDocumentOptions { MaxDepth = 32 });
                            var choices = document.RootElement.GetProperty("choices");
                            if (choices.GetArrayLength() != 1 || !choices[0].TryGetProperty("finish_reason", out var finish)
                                || finish.ValueKind != System.Text.Json.JsonValueKind.String
                                || finish.GetString() is not ("stop" or "length" or "content_filter" or "tool_calls" or "function_call"))
                                throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                        }
                        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
                        {
                            throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                        }
                    }

                    // The original stream is consumed; replay the validated bytes with the same content headers.
                    var replacement = new ByteArrayContent(buffer.ToArray());
                    foreach (var header in response.Content.Headers)
                        replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);

                    response.Content.Dispose();
                    response.Content = replacement;
                    return response;
                }
                catch
                {
                    response.Dispose();
                    throw;
                }
            }
        }

        /// <summary>Uses the environment-selected key and retains the default SDK local facilities.</summary>
        public CustomOpenAIClient() : this(isolateHarnessFacilities: false) { }

        /// <summary>Uses the environment-selected key and allows callers to opt out of SDK local facilities.</summary>
        public CustomOpenAIClient(bool isolateHarnessFacilities) : this(isolateHarnessFacilities, new()) { }

        /// <summary>Validates the environment-selected key and stores the requested harness and telemetry policies.</summary>
        public CustomOpenAIClient(bool isolateHarnessFacilities, AgentTelemetryOptions? telemetryOptions)
        {
            this.telemetryOptions = telemetryOptions ?? new();
            this.isolateHarnessFacilities = isolateHarnessFacilities;
            openaikey = Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? "";
            if (string.IsNullOrWhiteSpace(openaikey))
                throw new InvalidOperationException("OPENAI_API_KEY environment variable is required.");
        }

        /// <summary>Uses an injected chat client for chat and agent factories, without reading an environment key.</summary>
        public CustomOpenAIClient(IChatClient chatClient, bool isolateHarnessFacilities = false)
            : this(chatClient, isolateHarnessFacilities, new()) { }

        /// <summary>Stores the injected chat client and caller-selected harness and telemetry policies.</summary>
        public CustomOpenAIClient(IChatClient chatClient, bool isolateHarnessFacilities,
            AgentTelemetryOptions? telemetryOptions)
        {
            this.telemetryOptions = telemetryOptions ?? new();
            injectedClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
            this.isolateHarnessFacilities = isolateHarnessFacilities;
        }

        /// <summary>Creates a standard SDK agent with provider accounting and native telemetry.</summary>
        /// <remarks>
        /// Content capture defaults on. Hosts still need an export privacy boundary: disabling
        /// sensitive data does not suppress SDK exception text. Web API sanitizes this source.
        /// </remarks>
        public AIAgent CreateAgent(string model, string agentName, string instructions, List<AITool> tools)
        {
            var client = GetTrackedChatClient(model);
            var agent = client.AsAIAgent(
                name: agentName,
                instructions: instructions,
                tools: tools);
            return WithNativeTelemetry(agent);
        }

        /// <summary>Creates a harness agent and instruments its provider client below the function loop.</summary>
        public AIAgent CreateHarnessAgent(string model, string agentName, string instructions, List<AITool> tools)
        {
            // Harness supplies its own chat pipeline with no deferred auto-wiring slot.
            // Instrument the leaf explicitly, below its function-invocation loop.
            var client = new OpenTelemetryChatClient(GetTrackedChatClient(model), sourceName: AgentTelemetry.NativeSourceName)
            {
                EnableSensitiveData = telemetryOptions.CaptureAgentContent
            };
            var agent = client.AsHarnessAgent(
                new HarnessAgentOptions
                {
                    Name = agentName,
                    // Replace the default-source wrapper, rather than nesting a second agent span.
                    DisableOpenTelemetry = true,
                    HarnessInstructions = "Use tools deliberately and report verified results.",
                    ChatOptions = new ChatOptions
                    {
                        Instructions = instructions,
                        Tools = tools,
                    },
                    DisableWebSearch = true,
                    DisableFileMemory = isolateHarnessFacilities,
                    DisableAgentSkillsProvider = isolateHarnessFacilities,
                    DisableTodoProvider = isolateHarnessFacilities,
                    DisableAgentModeProvider = isolateHarnessFacilities,
                    // File access and background agents remain unconfigured (SDK opt-in).
                });
            return WithNativeTelemetry(agent);
        }

        /// <summary>Builds the agent with native telemetry under the application's configured source and capture policy.</summary>
        private AIAgent WithNativeTelemetry(AIAgent agent) => agent.AsBuilder()
            // Plain agents expose the SDK slot below tool aggregation. Harness has no slot
            // and is explicitly instrumented above; auto-wiring does not add a second client.
            .UseOpenTelemetry(AgentTelemetry.NativeSourceName, configure: telemetry => telemetry.EnableSensitiveData = telemetryOptions.CaptureAgentContent)
            .Build();

        /// <summary>Builds the provider pipeline below SDK tool aggregation, even when no session exists yet.</summary>
        /// <remarks>Structured run middleware reuses this pipeline; it must not install a second accounting decorator.</remarks>
        private IChatClient GetTrackedChatClient(string model)
        {
            var client = GetChatClient(model);
            // Emit only the counted immutable exact format below input admission.
            // With no opt-in this wrapper is transparent, including already tracked clients.
            var strictClient = new StrictJsonSchemaClient(client);
            IChatClient tracked = client is UsageTrackingChatClient ? strictClient : new UsageTrackingChatClient(strictClient, model);
            // Call-time ambient input/execution admission stays above accounting and below
            // SDK tool aggregation, even for already initialized agents and every continuation.
            return new SearchResponseAdmissionClient(new StrictRequestSnapshotClient(new ExecutionBudgetChatClient(tracked)));
        }

        /// <summary>Private chat-options key for the immutable strict response format descriptor.</summary>
        internal const string StrictJsonSchemaKey = "ProjectTimeline.Response.StrictJsonSchema";

        /// <summary>
        /// Owns the original schema independently of the caller's JSON document lifetime.
        /// Holds only data: no callbacks, mutable options, ambient state, or adapter-wide strict normalization.
        /// </summary>
        internal sealed class StrictJsonSchemaSetting
        {
            private readonly string schema;
            private readonly string name;
            private readonly string? description;

            /// <summary>Detached JSON representation of the provider response format used for request counting.</summary>
            internal System.Text.Json.JsonElement WireFormat { get; }

            /// <summary>Validates and captures the supplied schema and the native format it produces.</summary>
            internal StrictJsonSchemaSetting(System.Text.Json.JsonElement schema, string name, string? description)
            {
                try
                {
                    if (schema.ValueKind != System.Text.Json.JsonValueKind.Object || string.IsNullOrEmpty(name)
                        || name.Length > 64 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))
                        || description?.Length > 4096)
                        throw new AgentInputBudgetException(AgentInputBudgetReason.InvalidRequest);
                    this.schema = schema.GetRawText();
                    if (Encoding.UTF8.GetByteCount(this.schema) > 128 * 1024)
                        throw new AgentInputBudgetException(AgentInputBudgetReason.InputLimit);
                    using var document = System.Text.Json.JsonDocument.Parse(this.schema,
                        new System.Text.Json.JsonDocumentOptions { MaxDepth = 32 });
                    this.name = name;
                    this.description = description;
                    // Count the same format the provider adapter will emit, not just the caller's schema.
                    using var wire = System.Text.Json.JsonDocument.Parse(
                        System.ClientModel.Primitives.ModelReaderWriter.Write(CreateNativeFormat()).ToMemory());
                    WireFormat = wire.RootElement.Clone();
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or ObjectDisposedException or InvalidOperationException)
                {
                    throw new AgentInputBudgetException(AgentInputBudgetReason.InvalidRequest);
                }
            }

            /// <summary>Reconstructs the native strict response format from stored data.</summary>
            internal OpenAI.Chat.ChatResponseFormat CreateNativeFormat() =>
                OpenAI.Chat.ChatResponseFormat.CreateJsonSchemaFormat(name, BinaryData.FromString(schema), description, jsonSchemaIsStrict: true);
        }

        /// <summary>Derive a closed response contract from the typed response before admission.</summary>
        public static ChatOptions StrictJsonSchemaOptions<T>(string name, string? description = null) =>
            StrictJsonSchemaOptions(ProjectTimeline.AgentFramework.StrictResponseSchema.For<T>(), name, description);

        /// <summary>One immutable exact strict format, counted before framework-owned native serialization.</summary>
        public static ChatOptions StrictJsonSchemaOptions(System.Text.Json.JsonElement schema, string name, string? description = null) => new()
        {
            AdditionalProperties = new() { [StrictJsonSchemaKey] = new StrictJsonSchemaSetting(schema, name, description) }
        };

        /// <summary>Retrieves the typed strict format descriptor, if present.</summary>
        internal static StrictJsonSchemaSetting? GetStrictJsonSchemaSetting(ChatOptions options) =>
            options.AdditionalProperties?.TryGetValue(StrictJsonSchemaKey, out var value) == true
                ? value as StrictJsonSchemaSetting : null;

        /// <summary>Replaces opted-in strict requests with privately owned snapshots before execution admission.</summary>
        private sealed class StrictRequestSnapshotClient(IChatClient inner) : DelegatingChatClient(inner)
        {
            /// <summary>Snapshots strict requests and forwards other requests unchanged.</summary>
            public override Task<ChatResponse> GetResponseAsync(
                IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                if (options?.AdditionalProperties?.ContainsKey(StrictJsonSchemaKey) != true)
                    return base.GetResponseAsync(messages, options, cancellationToken);

                return AgentExecutionBudget.RunAsync(async token =>
                {
                    (IReadOnlyList<Microsoft.Extensions.AI.ChatMessage> Messages, ChatOptions Options) owned;
                    try
                    {
                        owned = AgentRequestTokenCounter.SnapshotStrict(messages, options, token);
                    }
                    catch (AgentInputBudgetException)
                    {
                        throw;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        throw new AgentInputBudgetException(AgentInputBudgetReason.InvalidRequest);
                    }

                    token.ThrowIfCancellationRequested();
                    return await base.GetResponseAsync(owned.Messages, owned.Options, token);
                }, cancellationToken);
            }

            /// <summary>Forwards streaming only when the request does not opt into an exact strict format.</summary>
            public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
                IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                if (options?.AdditionalProperties?.ContainsKey(StrictJsonSchemaKey) == true)
                    throw new NotSupportedException("Exact strict formats support task-based runs only.");
                return base.GetStreamingResponseAsync(messages, options, cancellationToken);
            }
        }

        /// <summary>Translates the counted strict format descriptor to native provider options at the leaf.</summary>
        private sealed class StrictJsonSchemaClient(IChatClient inner) : DelegatingChatClient(inner)
        {
            /// <summary>Emits the exact native response format for requests carrying a strict descriptor.</summary>
            public override Task<ChatResponse> GetResponseAsync(
                IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                if (options is null || GetStrictJsonSchemaSetting(options) is not { } format)
                    return base.GetResponseAsync(messages, options, cancellationToken);
                var mapped = options.Clone();
                mapped.AdditionalProperties = null;
                mapped.ResponseFormat = null;
                // Pure emission from already-counted immutable data, NOT a caller factory exemption.
                // Fresh native options set ONLY response_format; the installed adapter handles the rest.
                mapped.RawRepresentationFactory = _ => new ChatCompletionOptions { ResponseFormat = format.CreateNativeFormat() };
                return base.GetResponseAsync(messages, mapped, cancellationToken);
            }
        }

        /// <summary>Private options key for a per-stage search response validator.</summary>
        private const string SearchAdmissionKey = "ProjectTimeline.Search.ResponseAdmission";

        /// <summary>Private options key for the search operation's tool-call admission state.</summary>
        private const string SearchToolAdmissionKey = "ProjectTimeline.Search.ToolCallAdmission";

        /// <summary>Wraps the operation's stateful tool-call admission callback.</summary>
        /// <param name="Validate">Validates a response and invokes an optional stage validator.</param>
        private sealed record SearchToolCallAdmission(Action<ChatResponse, Action<ChatResponse>?> Validate);

        /// <summary>Registers a stage-local validator without ambient state or retained conversation history.</summary>
        internal static void RequireSearchResponseAdmission(ChatOptions options, Action<ChatResponse> validate)
        {
            options.AdditionalProperties ??= new();
            options.AdditionalProperties[SearchAdmissionKey] = validate;
        }

        /// <summary>Registers one synchronized tool-call admission state per operation, below SDK function dispatch.</summary>
        internal static void RequireSearchToolCallAdmission(ChatOptions options, int maxRawToolCalls, bool budgetSignal = false)
        {
            if (maxRawToolCalls is < 1 or > 20)
                throw new ArgumentOutOfRangeException(nameof(maxRawToolCalls));

            options.AdditionalProperties ??= new();
            if (options.AdditionalProperties.ContainsKey(SearchToolAdmissionKey))
                throw new InvalidOperationException("Search tool admission is already configured.");
            if (options.AdditionalProperties.TryGetValue(SearchAdmissionKey, out var existing) && existing is not Action<ChatResponse>)
                throw new InvalidOperationException("Invalid search admission configuration.");

            var gate = new object();
            var admittedIds = new HashSet<string>(StringComparer.Ordinal);
            var rejected = false;
            options.AdditionalProperties[SearchToolAdmissionKey] = new SearchToolCallAdmission((response, validate) =>
            {
                lock (gate)
                {
                    // After a rejection, no later provider response can pass admission for this operation.
                    if (rejected)
                        throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");

                    try
                    {
                        var toolTurn = response.FinishReason == Microsoft.Extensions.AI.ChatFinishReason.ToolCalls
                            || response.Messages.Any(message => message.Contents.Any(content => content is FunctionCallContent));
                        if (toolTurn)
                        {
                            if (response.FinishReason != Microsoft.Extensions.AI.ChatFinishReason.ToolCalls || response.Messages.Count != 1
                                || response.Messages[0].Role != ChatRole.Assistant)
                                throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                            var contents = response.Messages[0].Contents;
                            if (contents.Count == 0 || !budgetSignal && contents.Count > maxRawToolCalls - admittedIds.Count)
                                throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                            var pending = new HashSet<string>(StringComparer.Ordinal);
                            foreach (var content in contents)
                            {
                                if (content is not FunctionCallContent call || call.Name != "search_accepted_facts"
                                    || string.IsNullOrWhiteSpace(call.CallId))
                                    throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                                // Retain bounded-size fingerprints, never provider-owned raw IDs.
                                var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.Unicode.GetBytes(call.CallId)));
                                if (admittedIds.Contains(id) || !pending.Add(id))
                                    throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                            }
                            if (contents.Count > maxRawToolCalls - admittedIds.Count)
                                throw new TimelineFactBudgetDiagnostic(TimelineFactBudgetKind.RawToolCalls,
                                    admittedIds.Count, contents.Count, maxRawToolCalls).Reject();
                            admittedIds.UnionWith(pending); // Debit the entire batch before SDK argument binding.
                        }
                        validate?.Invoke(response);
                    }
                    catch
                    {
                        rejected = true;
                        throw;
                    }
                }
            });
        }

        /// <summary>Applies search admission between provider accounting and SDK tool dispatch.</summary>
        private sealed class SearchResponseAdmissionClient(IChatClient inner) : DelegatingChatClient(inner)
        {
            /// <summary>Forwards provider-safe options and validates opted-in search responses before returning them.</summary>
            public override async Task<ChatResponse> GetResponseAsync(
                IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                if (options?.AdditionalProperties?.ContainsKey(SearchToolAdmissionKey) == true)
                {
                    if (options.AdditionalProperties[SearchToolAdmissionKey] is not SearchToolCallAdmission admission)
                        throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
                    options.AdditionalProperties.TryGetValue(SearchAdmissionKey, out var configured);
                    if (configured is not null && configured is not Action<ChatResponse>)
                        throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");

                    // Keep admission callbacks in this layer, not in the options sent to the provider.
                    var leafOptions = options.Clone();
                    leafOptions.AdditionalProperties!.Remove(SearchToolAdmissionKey);
                    leafOptions.AdditionalProperties.Remove(SearchAdmissionKey);
                    var leafResponse = await base.GetResponseAsync(messages, leafOptions, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    admission.Validate(leafResponse, configured as Action<ChatResponse>);
                    return leafResponse;
                }
                if (options?.AdditionalProperties?.TryGetValue(SearchAdmissionKey, out var value) != true
                    || value is not Action<ChatResponse> validate)
                    return await base.GetResponseAsync(messages, options, cancellationToken);

                // Strip the private callback from a clone before reaching accounting/provider adapters.
                // Validate AFTER usage capture, but BEFORE the SDK can interpret tool calls or continue.
                var providerOptions = options.Clone();
                providerOptions.AdditionalProperties!.Remove(SearchAdmissionKey);
                var response = await base.GetResponseAsync(messages, providerOptions, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                validate(response);
                return response;
            }
        }

        /// <summary>
        /// Applies Luna-specific settings at the SDK leaf after application admission.
        /// Opts out of reasoning to keep the existing small output limits useful.
        /// </summary>
        private sealed class LunaChatClient(IChatClient inner, string model) : DelegatingChatClient(inner)
        {
            /// <summary>Applies the Luna overrides without replacing an existing native response format.</summary>
            public override Task<ChatResponse> GetResponseAsync(
                IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                if ((options?.ModelId ?? model) != AgentModelPolicy.ChatModel)
                    return base.GetResponseAsync(messages, options, cancellationToken);
                var mapped = options?.Clone() ?? new ChatOptions();
                mapped.Temperature = null;
                mapped.TopP = null;
                var factory = mapped.RawRepresentationFactory;
                mapped.RawRepresentationFactory = client =>
                {
                    var native = factory?.Invoke(client) as ChatCompletionOptions ?? new ChatCompletionOptions();
                    // OpenAI 2.14 marks this documented provider option experimental.
#pragma warning disable OPENAI001
                    native.ReasoningEffortLevel = new ChatReasoningEffortLevel("none");
#pragma warning restore OPENAI001
                    native.Temperature = null;
                    native.TopP = null;
                    return native; // Preserve the caller's exact strict response format.
                };
                return base.GetResponseAsync(messages, mapped, cancellationToken);
            }
        }

        /// <summary>Returns the injected chat client or builds a provider client with model-specific settings.</summary>
        public IChatClient GetChatClient(string model)
        {
            if (injectedClient is not null)
                return injectedClient;

            var client = sdkClient ?? new OpenAIClient(openaikey!);
            var chat = client.GetChatClient(model).AsIChatClient();
            return model == AgentModelPolicy.ChatModel ? new LunaChatClient(chat, model) : chat;
        }
    }
}
