using System.Data.Common;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Fail-closed structured-content filter for synthetic Development traces, not a general secret detector.</summary>
internal sealed class LogfireDevelopmentContentSanitizer
{
    private const string Redacted = "[REDACTED]";
    private readonly string[] knownSecrets;
    private readonly bool invalidConnectionString;
    private static readonly Regex SensitiveText = new(
        @"(?i)(bearer\s+|(?:password|passwd|pwd|token|secret|api[_-]?key|key|authorization|connection[_ -]?string)\s*[=:]|(?:server|host|user id|username)\s*=|://|\bsk-[a-z0-9_-]+)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal LogfireDevelopmentContentSanitizer(IConfiguration configuration)
    {
        var secrets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in configuration.AsEnumerable())
        {
            if (string.IsNullOrEmpty(pair.Value) || !SensitiveKey(pair.Key)) continue;
            secrets.Add(pair.Value);
            var normalizedKey = new string(pair.Key.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
            if (!normalizedKey.Contains("connectionstring")) continue;
            try
            {
                var builder = new DbConnectionStringBuilder { ConnectionString = pair.Value };
                foreach (string key in builder.Keys)
                {
                    if ((SensitiveKey(key) || key.Equals("user id", StringComparison.OrdinalIgnoreCase)
                        || key.Equals("username", StringComparison.OrdinalIgnoreCase))
                        && builder[key] is string component && component.Length != 0)
                        secrets.Add(component);
                }
            }
            catch (ArgumentException) { invalidConnectionString = true; }
        }
        knownSecrets = secrets.OrderByDescending(value => value.Length).ToArray();
    }

    internal static bool SensitiveKey(string key)
    {
        var normalized = new string(key.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return normalized.Contains("key") || normalized.Contains("token") || normalized.Contains("secret")
            || normalized.Contains("password") || normalized.Contains("passwd") || normalized.Contains("pwd")
            || normalized.Contains("credential") || normalized.Contains("auth") || normalized.Contains("connectionstring");
    }

    private string Clean(string value)
    {
        // Embedded structured text may hide arbitrarily escaped credentials. Omit it entirely.
        if (value.Contains('{') || value.Contains('[')) return Redacted;
        foreach (var secret in knownSecrets)
            value = value.Replace(secret, Redacted, StringComparison.Ordinal);
        return SensitiveText.IsMatch(value) ? Redacted : value;
    }

    internal bool InvalidConnectionString => invalidConnectionString;
    internal IReadOnlyList<string> KnownSecrets => knownSecrets;
    internal string SanitizeServiceName(string value) => invalidConnectionString ? "ProjectTimeline.WebApi" : Clean(value);

    internal string? Sanitize(string input)
    {
        if (invalidConnectionString || input.Length > 32768) return null;
        try
        {
            using var document = JsonDocument.Parse(input, new JsonDocumentOptions { MaxDepth = 12 });
            if (document.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return null;
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream)) Write(writer, document.RootElement);
            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException) { return null; }
    }

    private void Write(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject())
                {
                    writer.WritePropertyName(Clean(property.Name));
                    if (SensitiveKey(property.Name)) writer.WriteStringValue(Redacted);
                    else Write(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) Write(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(Clean(value.GetString()!));
                break;
            case JsonValueKind.Number:
                var number = value.GetRawText();
                if (!string.Equals(Clean(number), number, StringComparison.Ordinal)) writer.WriteStringValue(Redacted);
                else value.WriteTo(writer);
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }
}
