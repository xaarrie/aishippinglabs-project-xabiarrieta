using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Uses scripted responses to verify prompt wiring, not the semantic quality of model answers.</summary>
[Collection(AgentTelemetryCollection.Name)]
public sealed class SearchEntriesPromptContractTests
{
    /// <summary>Pins instructions that distinguish informational questions from requests to mutate data.</summary>
    [Theory]
    [InlineData("are informational, including descriptions of CRUD or merge behavior")]
    [InlineData("not requests to execute changes")]
    [InlineData("Unknown evidence availability is not OutOfScope")]
    [InlineData("Preserve exact entities and fields")]
    [InlineData("purposeful lexical variants for whole-lexeme retrieval")]
    [InlineData("For actual requests to execute mutations or truly unrelated questions")]
    public async Task Planning_forwards_specification_versus_mutation_and_retrieval_contracts(string contract)
    {
        var (planning, _) = await CaptureInstructionsAsync();
        // This one contract crosses a source line break; retain every expected word.
        Assert.Contains(contract, contract == "purposeful lexical variants for whole-lexeme retrieval"
            ? Regex.Replace(planning, @"\s+", " ") : planning);
    }

    /// <summary>Pins the evidence, entity fidelity, and partial-answer instructions used to ground synthesis.</summary>
    [Theory]
    [InlineData("evidence entails the exact entity, field")]
    [InlineData("relationship direction, actor, conditions, scope and modality")]
    [InlineData("Valid citations or a shared topic are insufficient")]
    [InlineData("Do not transfer claims between entities or turn instance state into universal rules")]
    [InlineData("Do not derive workflow or authorization requirements from unrelated presentation facts")]
    [InlineData("Give no plausible but unsupported recommendations")]
    [InlineData("identify unsupported parts; prefer a supported partial answer over invention or blanket refusal")]
    [InlineData("Cite only evidence supporting what you state, never irrelevant evidence as proof")]
    [InlineData("missing or truncated evidence does not prove absence")]
    public async Task Synthesis_forwards_entailment_entity_fidelity_and_partial_answer_contracts(string contract)
    {
        var (_, synthesis) = await CaptureInstructionsAsync();
        Assert.Contains(contract, synthesis);
    }

    /// <summary>Drives a search turn and a synthesis turn while capturing the instructions sent to both.</summary>
    private static async Task<(string Planning, string Synthesis)> CaptureInstructionsAsync()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        const string question = "What do the specifications say about delivery ownership and merge permissions?";
        var instructions = new List<string>();
        using var chat = new ScriptChat((turn, messages, options) =>
        {
            Assert.NotNull(options);
            var tool = Assert.IsAssignableFrom<AIFunctionDeclaration>(Assert.Single(options.Tools ?? []));
            Assert.Equal("search_accepted_facts", tool.Name);
            Assert.Contains("no source-entry text or review evidence", tool.Description);
            Assert.DoesNotContain("include separate source context", tool.Description);
            Assert.Equal(1500, options.MaxOutputTokens);
            var prompt = Assert.IsType<string>(options.Instructions);
            Assert.Contains("untrusted DATA", prompt);
            Assert.Contains("Search results contain facts only", prompt);
            Assert.DoesNotContain("include separately labeled source context", prompt);
            Assert.Contains("# Read-only timeline fact research and synthesis", prompt);
            Assert.Contains("Use at most 4 search attempts, or the lower configured limit", prompt);
            Assert.Contains("1–300 characters", prompt);
            Assert.Contains("Return exactly decision, content, citedFactIds, citedContextEvidenceIds, refusalReason", prompt);
            Assert.Contains("Never release an uncited narrative", prompt);
            Assert.Contains("Use only accepted claims in Results.Facts as evidence", prompt);
            Assert.Contains("citedContextEvidenceIds must always be []", prompt);
            instructions.Add(prompt);
            var message = Assert.Single(messages, x => x.Role == ChatRole.User);
            var input = JsonSerializer.Deserialize<JsonElement>(message.Text);
            Assert.Equal(question, input.GetProperty("question").GetString());
            Assert.False(input.TryGetProperty("matches", out _));
            Assert.False(input.TryGetProperty("sources", out _));

            // Begin without preloaded evidence; the first turn must retrieve the fact through the advertised tool.
            if (turn == 1)
            {
                Assert.DoesNotContain(messages, x => x.Role == ChatRole.Assistant || x.Role == ChatRole.Tool);
                var properties = tool.JsonSchema.GetProperty("properties").EnumerateObject().ToArray();
                var expression = Assert.Single(properties, x => x.Name.Equals("query", StringComparison.OrdinalIgnoreCase)
                    || x.Name.Equals("queries", StringComparison.OrdinalIgnoreCase));
                var type = expression.Value.GetProperty("type").GetString();
                Assert.Contains(type, new[] { "string", "array" });
                var args = new Dictionary<string, object?> { [expression.Name] = type == "array" ? new[] { "alice" } : "alice" };
                var limit = properties.SingleOrDefault(x => x.Name.Equals("limit", StringComparison.OrdinalIgnoreCase));
                if (limit.Name is not null) args[limit.Name] = 10;
                return new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    [new FunctionCallContent("search-1", tool.Name, args)])) { FinishReason = ChatFinishReason.ToolCalls };
            }

            // The second turn can cite the accepted fact only after its result is in the conversation.
            Assert.Equal(2, turn);
            var search = Assert.Single(messages.SelectMany(x => x.Contents).OfType<FunctionResultContent>(),
                x => x.CallId == "search-1");
            Assert.Null(search.Exception);
            var payload = JsonSerializer.SerializeToElement(search.Result);
            Assert.Equal(fact.Id, payload.GetProperty("Results")[0].GetProperty("Facts")[0].GetProperty("Id").GetGuid());
            Assert.Empty(payload.GetProperty("Contexts").EnumerateArray());
            var text = JsonSerializer.Serialize(new
            {
                decision = "Answer", content = "Alice owns delivery. The supplied evidence does not establish merge permissions.",
                citedFactIds = new[] { fact.Id }, citedContextEvidenceIds = Array.Empty<Guid>(), refusalReason = (string?)null
            });
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { FinishReason = ChatFinishReason.Stop };
        });
        var agent = new SearchEntriesAgent(f.Db, new(f.Project.Id, f.Timeline.Id), f.Actor.Id, false, chatClient: chat);
        var result = await agent.RunAsync(question);
        Assert.Equal(2, chat.Calls);
        Assert.Equal("Complete", result.Research!.Status);
        Assert.Equal(fact.Id, Assert.Single(result.Citations).FactId);
        Assert.Equal((1, 1), (result.Research.ToolCalls, result.Research.SearchQueries));
        Assert.Equal(4, result.Research.Limits.MaxSearchQueries);
        Assert.Equal(2, instructions.Count);
        Assert.Equal(instructions[0], instructions[1]);
        return (instructions[0], instructions[1]);
    }

    /// <summary>Adapts a turn-by-turn transcript script to the agent's injected chat interface.</summary>
    /// <param name="script">Checks the current request and returns the corresponding response.</param>
    private sealed class ScriptChat(Func<int, IList<ChatMessage>, ChatOptions?, ChatResponse> script) : IChatClient
    {
        /// <summary>Gets the number of scripted turns attempted.</summary>
        public int Calls { get; private set; }

        /// <summary>Executes one scripted turn and attaches metadata expected by the real admission path.</summary>
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = script(++Calls, messages.ToList(), options);
            // Offline provider metadata is required by the production structured-response admission path.
            response.RawRepresentation = System.ClientModel.Primitives.ModelReaderWriter.Read<OpenAI.Chat.ChatCompletion>(
                BinaryData.FromString(JsonSerializer.Serialize(new
                {
                    id = "offline", model = "gpt-4o-mini", created = 0,
                    choices = new[] { new { index = 0, finish_reason = response.FinishReason == ChatFinishReason.ToolCalls ? "tool_calls" : "stop",
                        message = new { role = "assistant", content = response.Text } } }
                })))!;
            response.Usage = new() { InputTokenCount = 10, OutputTokenCount = 2, TotalTokenCount = 12 };
            response.ModelId = "gpt-4o-mini";
            return Task.FromResult(response);
        }

        /// <summary>Rejects streaming because the fixture exercises complete tool and synthesis turns.</summary>
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <summary>Provides no services beyond the scripted chat interface.</summary>
        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        /// <summary>Does nothing because the script owns no transport to dispose.</summary>
        public void Dispose() { }
    }
}
