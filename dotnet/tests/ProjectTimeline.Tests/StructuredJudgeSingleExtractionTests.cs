using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ChatCompletion = OpenAI.Chat.ChatCompletion;
using ProjectTimeline.AgentFramework;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Models;
using ProjectTimeline.Judges.GuidedPair;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises injected-agent admission without a provider.</summary>
public sealed class StructuredJudgeSingleExtractionTests
{
    private sealed class Policy : IAgentRunPolicy
    {
        public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> run, CancellationToken ct, string? name, string? model, string kind, bool budget) => throw new NotSupportedException();
    }

    private sealed class Agent(string attack) : ICustomAgent
    {
        public event EventHandler<FunctionCallEventArgs>? FunctionCalled { add { } remove { } }
        public void Init(string name, string model, string instructions, List<AITool> tools) { }
        public Task<AgentResponse> RunAsync(string message) => throw new NotSupportedException();
        public Task<AgentResponse<T>> RunAsync<T>(string message) where T : class => throw new NotSupportedException();
        public Task<StructuredAgentResult<T>> RunAsync<T>(string message, StructuredAgentRunOptions options, CancellationToken ct) where T : class
        {
            using var input = JsonDocument.Parse(message);
            var pair = input.RootElement.GetProperty("pair");
            var text = JsonSerializer.Serialize(new { inputId = "nonce", viewId = pair.GetProperty("sourceView").GetProperty("viewId").GetString(),
                leftId = pair.GetProperty("left").GetProperty("value").GetString(), rightId = pair.GetProperty("right").GetProperty("value").GetString(), state = "Conflict", rationale = "reason" });
            text = attack switch
            {
                "missing" => text.Replace("\"state\":\"Conflict\",", ""),
                "extra" => text.Insert(1, "\"extra\":true,"),
                "duplicate" => text.Insert(1, "\"state\":\"Conflict\","),
                "type" => text.Replace("\"state\":\"Conflict\"", "\"state\":1"),
                "case" => text.Replace("\"state\"", "\"State\""),
                "null" => text.Replace("\"state\":\"Conflict\"", "\"state\":null"),
                "syntax" => "{",
                _ => text
            };
            var native = JsonSerializer.Serialize(new { id = "offline", model = "offline", created = 0,
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = text } } } });
            var raw = System.ClientModel.Primitives.ModelReaderWriter.Read<ChatCompletion>(BinaryData.FromString(native))!;
            var messageResponse = new ChatMessage(ChatRole.Assistant, text);
            var chat = new ChatResponse(messageResponse) { RawRepresentation = raw };
            if (attack != "omitted") options.ValidateResponse(chat);
            if (attack == "repeated") options.ValidateResponse(chat);
            var response = new AgentResponse(new ChatMessage(ChatRole.Assistant, attack == "changed" ? text + " " : text));
            return Task.FromResult(StructuredAgentExecution.Extract<T>(response, options));
        }
    }

    [Theory]
    [InlineData("omitted")][InlineData("repeated")][InlineData("changed")]
    [InlineData("missing")][InlineData("extra")][InlineData("duplicate")]
    [InlineData("type")][InlineData("case")][InlineData("null")][InlineData("syntax")]
    public async Task Guided_pair_requires_admission_and_preserves_error_classification(string attack)
    {
        var id = Guid.NewGuid();
        var claim = new GuidedPairClaim("claim", "entity", "type", "quote", "source");
        var request = new GuidedPairRequest("nonce", new(new(id, id, 1), new(id, id), new(id, id)), claim, claim);
        var judge = new GuidedPairJudge(() => throw new NotSupportedException(), new Policy(), () => new InvalidOperationException("invalid judge response"), () => new Agent(attack));
        Task Run() => judge.RunAsync(request, "model", new ChatOptions(), (_, _, _) => { }, default);
        if (attack == "syntax") await Assert.ThrowsAsync<JsonException>(Run);
        else Assert.Equal("invalid judge response", (await Assert.ThrowsAsync<InvalidOperationException>(Run)).Message);
    }
}
