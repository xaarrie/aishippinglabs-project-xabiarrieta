using System.Text.Json;

namespace ProjectTimeline.JudgeTestRunner;

/// <summary>Loads only the explicitly requested configuration file; never modifies the process environment.</summary>
internal static class RunnerConfiguration
{
    internal static Func<string, string?> Load(string path, Func<string, string?> environment)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        string? key = null, connection = null, profileKey = null, profileConnection = null;
        var logfire = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var profileLogfire = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in root.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw new JsonException();
            if (property.Name.Equals("OPENAI_API_KEY", StringComparison.OrdinalIgnoreCase))
                key = ReadString(property.Value);
            else if (property.Name.Equals("profiles", StringComparison.OrdinalIgnoreCase))
            {
                (profileKey, profileConnection, profileLogfire) = ReadProfiles(property.Value);
            }
            else if (property.Name.Equals("Logfire", StringComparison.OrdinalIgnoreCase))
            {
                if (property.Value.ValueKind != JsonValueKind.Object) throw new JsonException();
                var children = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var child in property.Value.EnumerateObject())
                {
                    if (!children.Add(child.Name)) throw new JsonException();
                    if (child.Name.Equals("CaptureAgentContent", StringComparison.OrdinalIgnoreCase))
                        logfire["Logfire__CaptureAgentContent"] = child.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
                            ? child.Value.GetRawText() : ReadString(child.Value);
                    else if (child.Name.Equals("Endpoint", StringComparison.OrdinalIgnoreCase) ||
                        child.Name.Equals("Token", StringComparison.OrdinalIgnoreCase) ||
                        child.Name.Equals("ServiceName", StringComparison.OrdinalIgnoreCase))
                        logfire["Logfire__" + child.Name] = ReadString(child.Value);
                }
            }
            else if (property.Name.Equals("ConnectionStrings", StringComparison.OrdinalIgnoreCase))
            {
                if (property.Value.ValueKind != JsonValueKind.Object) throw new JsonException();
                var children = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var child in property.Value.EnumerateObject())
                {
                    if (!children.Add(child.Name)) throw new JsonException();
                    if (child.Name.Equals("ProjectTimeline", StringComparison.OrdinalIgnoreCase)) connection = ReadString(child.Value);
                }
            }
        }
        // Root appsettings values retain precedence if both shapes are present.
        key ??= profileKey;
        connection ??= profileConnection;
        return name => environment(name) ?? (name switch
        {
            "OPENAI_API_KEY" => key,
            "ConnectionStrings__ProjectTimeline" => connection,
            _ => logfire.GetValueOrDefault(name) ?? profileLogfire.GetValueOrDefault(name)
        });
    }

    private static (string? Key, string? Connection, Dictionary<string, string?> Logfire) ReadProfiles(JsonElement profiles)
    {
        if (profiles.ValueKind != JsonValueKind.Object) throw new JsonException();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? selectedKey = null, selectedConnection = null;
        var selectedLogfire = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var selected = false;
        foreach (var profile in profiles.EnumerateObject())
        {
            if (!names.Add(profile.Name) || profile.Value.ValueKind != JsonValueKind.Object) throw new JsonException();
            var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in profile.Value.EnumerateObject())
            {
                if (!fields.Add(field.Name)) throw new JsonException();
                if (!field.Name.Equals("environmentVariables", StringComparison.OrdinalIgnoreCase)) continue;
                if (field.Value.ValueKind != JsonValueKind.Object) throw new JsonException();
                var variables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string? key = null, connection = null;
                var profileLogfire = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                var hasKey = false;
                foreach (var variable in field.Value.EnumerateObject())
                {
                    if (!variables.Add(variable.Name)) throw new JsonException();
                    if (variable.Name.Equals("OPENAI_API_KEY", StringComparison.OrdinalIgnoreCase))
                    {
                        hasKey = true;
                        key = ReadProfileString(variable.Value);
                    }
                    else if (variable.Name.Equals("ConnectionStrings__ProjectTimeline", StringComparison.OrdinalIgnoreCase))
                        connection = ReadProfileString(variable.Value);
                    else if (variable.Name.Equals("Logfire__Endpoint", StringComparison.OrdinalIgnoreCase) ||
                             variable.Name.Equals("Logfire__Token", StringComparison.OrdinalIgnoreCase) ||
                             variable.Name.Equals("Logfire__ServiceName", StringComparison.OrdinalIgnoreCase) ||
                             variable.Name.Equals("Logfire__CaptureAgentContent", StringComparison.OrdinalIgnoreCase) ||
                             variable.Name.Equals("LOGFIRE_TOKEN", StringComparison.OrdinalIgnoreCase))
                    {
                        var name = variable.Name.Equals("LOGFIRE_TOKEN", StringComparison.OrdinalIgnoreCase) ? "Logfire__Token" : variable.Name;
                        if (!profileLogfire.TryAdd(name, ReadProfileString(variable.Value))) throw new JsonException();
                    }
                }
                if (!hasKey) continue;
                if (selected) throw new JsonException();
                selected = true;
                selectedKey = key;
                selectedConnection = connection;
                selectedLogfire = profileLogfire;
            }
        }
        return (selectedKey, selectedConnection, selectedLogfire);
    }

    private static string ReadProfileString(JsonElement element) =>
        element.ValueKind == JsonValueKind.String ? element.GetString()! : throw new JsonException();

    private static string? ReadString(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Null => null,
        _ => throw new JsonException()
    };
}
