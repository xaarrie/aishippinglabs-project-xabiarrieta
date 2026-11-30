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
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in root.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw new JsonException();
            if (property.Name.Equals("OPENAI_API_KEY", StringComparison.OrdinalIgnoreCase))
                key = ReadString(property.Value);
            else if (property.Name.Equals("profiles", StringComparison.OrdinalIgnoreCase))
            {
                (profileKey, profileConnection) = ReadProfiles(property.Value);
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
            _ => null
        });
    }

    private static (string? Key, string? Connection) ReadProfiles(JsonElement profiles)
    {
        if (profiles.ValueKind != JsonValueKind.Object) throw new JsonException();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? selectedKey = null, selectedConnection = null;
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
                }
                if (!hasKey) continue;
                if (selected) throw new JsonException();
                selected = true;
                selectedKey = key;
                selectedConnection = connection;
            }
        }
        return (selectedKey, selectedConnection);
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
