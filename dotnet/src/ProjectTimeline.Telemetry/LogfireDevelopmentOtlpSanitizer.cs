using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using OpenTelemetry.Proto.Common.V1;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Walks the complete known trace schema; this is not a detector for arbitrary unknown secrets.</summary>
internal sealed class LogfireDevelopmentOtlpSanitizer(LogfireDevelopmentContentSanitizer policy)
{
    private const string Redacted = "[REDACTED]";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Regex Credentials = new(@"(?i)(?:password|passwd|pwd|token|secret|api[_-]?key|key|authorization|connection[_ -]?string)[""']?\s*[=:]\s*(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|(?:basic|bearer)\s+[^\s,;]+|[^\s,;]+)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Bearer = new(@"(?i)\bbearer\s+[^\s,;""']+", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex UserInfo = new(@"(://)[^/@\s]+@", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal void Walk(IMessage message, int depth = 0)
    {
        if (depth > 64) throw new InvalidDataException("OTLP nesting exceeds the safety limit.");
        if (message is KeyValue pair && LogfireDevelopmentContentSanitizer.SensitiveKey(pair.Key))
        {
            pair.Key = CleanText(pair.Key, 0);
            pair.Value = new AnyValue { StringValue = Redacted };
            return;
        }
        if (message is AnyValue any && any.ValueCase == AnyValue.ValueOneofCase.BytesValue)
        {
            var decoded = StrictUtf8.GetString(any.BytesValue.ToByteArray());
            any.BytesValue = ByteString.CopyFromUtf8(CleanText(decoded, 0));
            return;
        }
        if (message is AnyValue numeric && numeric.ValueCase == AnyValue.ValueOneofCase.IntValue &&
            policy.KnownSecrets.Any(secret => numeric.IntValue.ToString(CultureInfo.InvariantCulture).Contains(secret, StringComparison.Ordinal)))
        {
            numeric.StringValue = Redacted;
            return;
        }

        if (message is AnyValue floating && floating.ValueCase == AnyValue.ValueOneofCase.DoubleValue &&
            policy.KnownSecrets.Any(secret => floating.DoubleValue.ToString("R", CultureInfo.InvariantCulture).Contains(secret, StringComparison.Ordinal)))
        {
            floating.StringValue = Redacted;
            return;
        }

        foreach (var field in message.Descriptor.Fields.InFieldNumberOrder())
        {
            if (field.ContainingOneof is not null && !field.Accessor.HasValue(message)) continue;
            var value = field.Accessor.GetValue(message);
            if (field.IsRepeated)
            {
                var list = (IList)value;
                for (int i = 0; i < list.Count; i++)
                {
                    if (field.FieldType == FieldType.String) list[i] = CleanText((string)list[i]!, 0);
                    else if (field.FieldType == FieldType.Message) Walk((IMessage)list[i]!, depth + 1);
                }
            }
            else if (field.FieldType == FieldType.String)
                field.Accessor.SetValue(message, CleanText((string)value, 0));
            else if (field.FieldType == FieldType.Message && value is IMessage child)
                Walk(child, depth + 1);
        }
    }

    private string CleanText(string text, int depth)
    {
        if (depth > 32 || text.Length > 1024 * 1024) throw new InvalidDataException("Structured content exceeds the safety limit.");
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('[') || trimmed.StartsWith('"'))
        {
            try
            {
                var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 32 });
                if (node is not null) return CleanNode(node, depth + 1).ToJsonString();
                throw new InvalidDataException("Structured content is null.");
            }
            catch (JsonException)
            {
                // Preserve simple prose such as "{broken" without allowing escaped or nested payloads
                // to evade structured inspection on parse errors (including depth exhaustion).
                if (trimmed.Length > 1 && trimmed[0] is '{' or '[' &&
                    trimmed[1..].All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_'))
                    return CleanPlainText(text);
                throw new InvalidDataException("Invalid structured content.");
            }
        }
        return CleanPlainText(text);
    }

    private string CleanPlainText(string text)
    {
        foreach (var secret in policy.KnownSecrets) text = text.Replace(secret, Redacted, StringComparison.Ordinal);
        text = Bearer.Replace(text, "Bearer " + Redacted);
        text = Credentials.Replace(text, Redacted);
        return UserInfo.Replace(text, "$1" + Redacted + "@");
    }

    private JsonNode CleanNode(JsonNode node, int depth)
    {
        if (depth > 32) throw new InvalidDataException("Structured content exceeds the safety limit.");
        if (node is JsonObject obj)
        {
            foreach (var item in obj.ToArray())
            {
                var newKey = CleanText(item.Key, depth + 1);
                var child = item.Value;
                obj.Remove(item.Key);
                if (obj.ContainsKey(newKey)) throw new InvalidDataException("Sanitized keys collide.");
                obj[newKey] = LogfireDevelopmentContentSanitizer.SensitiveKey(item.Key) ? JsonValue.Create(Redacted) : child is null ? null : CleanNode(child, depth + 1);
            }
            return obj;
        }
        if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count; i++)
            {
                var child = array[i]; if (child is null) continue;
                array[i] = null; array[i] = CleanNode(child, depth + 1);
            }
            return array;
        }
        if (node is JsonValue json && json.TryGetValue<string>(out var value)) return JsonValue.Create(CleanText(value, depth + 1))!;
        var raw = node.ToJsonString();
        return policy.KnownSecrets.Any(secret => raw.Contains(secret, StringComparison.Ordinal)) ? JsonValue.Create(Redacted)! : node;
    }
}
