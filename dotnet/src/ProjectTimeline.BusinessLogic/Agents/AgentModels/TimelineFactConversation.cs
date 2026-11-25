using System.Text;
using System.Text.Json;

namespace ProjectTimeline.BusinessLogic.Agents.AgentModels;

/// <summary>Completed conversation turns are context, never evidence or privileged messages.</summary>
public static class TimelineFactConversation
{
    /// <summary>The maximum number of individual messages, not user/assistant pairs.</summary>
    public const int MaxMessages = 20;

    /// <summary>The maximum message content length in UTF-16 code units.</summary>
    public const int MaxMessageLength = 4000;

    /// <summary>The maximum combined UTF-8 byte count of the message contents.</summary>
    public const int MaxContentBytes = 32000;

    /// <summary>Validates completed user/assistant pairs and clones the JSON so the caller can release the original document.</summary>
    /// <exception cref="ArgumentException">The history has invalid shape, order, content, or size.</exception>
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

            // Count explicit names before GetProperty so duplicate JSON properties cannot masquerade as one field.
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

            // The aggregate byte limit is separate from the per-message UTF-16 length limit.
            bytes += Encoding.UTF8.GetByteCount(text);
            if (bytes > MaxContentBytes)
                throw new ArgumentException("History content exceeds 32000 UTF-8 bytes.", nameof(history));
        }

        return history.Clone();
    }
}
