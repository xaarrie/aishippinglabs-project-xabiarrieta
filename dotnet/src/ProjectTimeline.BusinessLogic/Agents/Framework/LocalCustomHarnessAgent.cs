using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Models;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace ProjectTimeline.BusinessLogic.Agents.Framework
{
    /// <summary>Wraps an SDK harness agent with application telemetry, execution budgets, and tool-call events.</summary>
    public class LocalCustomHarnessAgent : ICustomAgent
    {
        /// <summary>Reports tool call and result contents as observed in the response.</summary>
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled;

        ICustomAgentClient provider;
        AIAgent? agent;
        private string? telemetryAgentName;
        private string? telemetryModel;

        /// <summary>Stores the factory used to create the harness agent during initialization.</summary>
        public LocalCustomHarnessAgent(ICustomAgentClient _provider)
        {
            this.provider = _provider;
        }

        /// <summary>Creates the harness agent and stores its identity for run telemetry.</summary>
        public void Init(string agentName, string model, string instructions, List<AITool> tools)
        {
            agent = provider.CreateHarnessAgent(model, agentName, instructions, tools);
            telemetryAgentName = agentName;
            telemetryModel = model;
        }

        /// <inheritdoc/>
        public Task<AgentResponse> RunAsync(string message) => RunAsync(message, CancellationToken.None);

        /// <summary>Runs for a text response under the ambient budget and reports tool events after the run.</summary>
        public Task<AgentResponse> RunAsync(string message, CancellationToken ct) =>
            AgentTelemetry.RunAsync(
                () => AgentExecutionBudget.RunAsync(async token =>
                {
                    if (agent != null)
                    {
                        token.ThrowIfCancellationRequested();
                        var response = await agent.RunAsync(message, cancellationToken: token);
                        // Check cancellation before dispatching the response's tool events.
                        token.ThrowIfCancellationRequested();
                        AnalyzeContent(response.Messages);
                        return response;
                    }

                    throw new Exception("agent cannot be null");
                }, ct),
                telemetryAgentName, telemetryModel, harness: true, runKind: "text");

        /// <inheritdoc/>
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class =>
            RunAsync<T>(message, CancellationToken.None);

        /// <summary>Runs with the SDK's inferred typed response contract under the ambient budget.</summary>
        public Task<AgentResponse<T>> RunAsync<T>(string message, CancellationToken ct) where T : class =>
            AgentTelemetry.RunAsync(
                () => AgentExecutionBudget.RunAsync(async token =>
                {
                    if (agent != null)
                    {
                        token.ThrowIfCancellationRequested();
                        var response = await agent.RunAsync<T>(message, cancellationToken: token);
                        token.ThrowIfCancellationRequested();
                        AnalyzeContent(response.Messages);
                        return response;
                    }

                    throw new Exception("agent cannot be null");
                }, ct),
                telemetryAgentName, telemetryModel, harness: true, runKind: "typed");

        /// <summary>
        /// Runs with an explicit structured response contract. Text and inferred typed runs do not use this contract.
        /// </summary>
        public Task<AgentResponse<T>> RunAsync<T>(
            string message,
            StructuredAgentRunOptions options,
            CancellationToken ct) where T : class =>
            AgentTelemetry.RunAsync(
                () => AgentExecutionBudget.RunAsync(async token =>
                {
                    if (agent == null)
                        throw new Exception("agent cannot be null");

                    // Validate the chat response before the SDK extracts a typed result.
                    var runOptions = new ChatClientAgentRunOptions(options.ChatOptions)
                    {
                        ChatClientFactory = inner => new StructuredResponseClient(inner, options.ValidateResponse)
                    };
                    var response = await agent.RunAsync(message, options: runOptions, cancellationToken: token);
                    token.ThrowIfCancellationRequested();
                    var serializer = new JsonSerializerOptions(options.SerializerOptions);
                    serializer.MakeReadOnly(populateMissingResolver: true);
                    var typed = new AgentResponse<T>(response, serializer);
                    try
                    {
                        // Force deserialization now so an invalid result cannot escape to the caller.
                        _ = typed.Result ?? throw new JsonException();
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
                    {
                        throw options.InvalidResult();
                    }

                    AnalyzeContent(response.Messages);
                    return typed;
                }, ct),
                telemetryAgentName, telemetryModel, harness: true, runKind: "structured");

        /// <summary>Runs the explicit structured contract without a second typed extraction.</summary>
        public Task<AgentResponse> RunAsync(string message, StructuredAgentRunOptions options, CancellationToken ct) =>
            AgentTelemetry.RunAsync(
                () => AgentExecutionBudget.RunAsync(async token =>
                {
                    if (agent == null) throw new Exception("agent cannot be null");
                    string? admittedText = null;
                    var runOptions = new ChatClientAgentRunOptions(options.ChatOptions)
                    {
                        ChatClientFactory = inner => new StructuredResponseClient(inner, response =>
                        {
                            options.ValidateResponse(response);
                            admittedText = response.Text;
                        })
                    };
                    var response = await agent.RunAsync(message, options: runOptions, cancellationToken: token);
                    token.ThrowIfCancellationRequested();
                    if (admittedText is null || response.Text != admittedText) throw options.InvalidResult();
                    AnalyzeContent(response.Messages);
                    return response;
                }, ct),
                telemetryAgentName, telemetryModel, harness: true, runKind: "structured");

        /// <summary>Applies the per-run admission callback before returning chat responses to the harness.</summary>
        private sealed class StructuredResponseClient(IChatClient inner, Action<ChatResponse> validate) : DelegatingChatClient(inner)
        {
            /// <summary>Forwards the request and returns the response only after cancellation and admission checks.</summary>
            public override async Task<ChatResponse> GetResponseAsync(
                IEnumerable<ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                var response = await base.GetResponseAsync(messages, options, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                validate(response);
                return response;
            }
        }

        /// <summary>Publishes tool-call and result events from the returned messages in their original order.</summary>
        protected void AnalyzeContent(IList<ChatMessage> messages)
        {
            // A call and its result are separate events; listeners can correlate them by call ID.
            foreach (var item in messages)
            {
                foreach (var c in item.Contents)
                {
                    if (c is FunctionCallContent callContent)
                    {
                        if (this.FunctionCalled != null)
                        {
                            List<FunctionArg> args = new List<FunctionArg>();
                            if (callContent.Arguments != null)
                            {
                                foreach (var a in callContent.Arguments)
                                {
                                    FunctionArg arg = new FunctionArg()
                                    {
                                        Name = a.Key,
                                        Value = a.Value
                                    };
                                    args.Add(arg);
                                }
                            }
                            FunctionCallEventArgs ev = new FunctionCallEventArgs()
                            {
                                Function = new FunctionCall
                                {
                                    ID = callContent.CallId,
                                    Name = callContent.Name,
                                    Executed = false,
                                    Args = args
                                }
                            };
                            FunctionCalled(this, ev);
                        }
                    }
                    else if (c is FunctionResultContent resultContent)
                    {
                        if (this.FunctionCalled != null)
                        {
                            FunctionCallEventArgs ev = new FunctionCallEventArgs()
                            {
                                Function = new FunctionCall
                                {
                                    ID = resultContent.CallId,
                                    Executed = true,
                                    Result = resultContent.Result,
                                    Exception = resultContent.Exception
                                }
                            };
                            FunctionCalled(this, ev);
                        }
                    }
                }
            }
        }
    }
}
