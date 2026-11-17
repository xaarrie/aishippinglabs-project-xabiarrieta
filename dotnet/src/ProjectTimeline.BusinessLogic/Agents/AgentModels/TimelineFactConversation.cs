using System.Text;
using System.Text.Json;

namespace ProjectTimeline.BusinessLogic.Agents.AgentModels;

/// <summary>Completed conversation turns are context, never evidence or privileged messages.</summary>
public static class TimelineFactConversation
{
    public const int MaxMessages = 20;
    public const int MaxMessageLength = 4000;
    public const int MaxContentBytes = 32000;

    public static JsonElement ValidateAndCopy(JsonElement history)
    {
        if (history.ValueKind != JsonValueKind.Array || history.GetArrayLength() > MaxMessages
            || history.GetArrayLength() % 2 != 0)
            throw new ArgumentException("History must contain at most 20 completed user/assistant messages.", nameof(history));
        var index = 0;
        var bytes = 0;
        foreach (var turn in history.EnumerateArray())
        {
            if (turn.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Each history turn must be an object.", nameof(history));
            var properties = turn.EnumerateObject().ToArray();
            if (properties.Length != 2 || properties.Count(p => p.Name == "role") != 1
                || properties.Count(p => p.Name == "content") != 1)
                throw new ArgumentException("History turns require only role and content.", nameof(history));
            var role = turn.GetProperty("role");
            var content = turn.GetProperty("content");
            if (role.ValueKind != JsonValueKind.String || content.ValueKind != JsonValueKind.String
                || role.GetString() != (index++ % 2 == 0 ? "user" : "assistant"))
                throw new ArgumentException("History must alternate user and assistant turns.", nameof(history));
            var text = content.GetString()!;
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxMessageLength)
                throw new ArgumentException("History content must contain 1–4000 UTF-16 units.", nameof(history));
            bytes += Encoding.UTF8.GetByteCount(text);
            if (bytes > MaxContentBytes)
                throw new ArgumentException("History content exceeds 32000 UTF-8 bytes.", nameof(history));
        }
        return history.Clone();
    }
}
