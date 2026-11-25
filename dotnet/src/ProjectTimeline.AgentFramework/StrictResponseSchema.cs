using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ProjectTimeline.AgentFramework;

[AttributeUsage(AttributeTargets.Property)]
public sealed class SchemaValuesAttribute(params string[] values) : Attribute
{
    public string[] Values { get; } = values;
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class SchemaMaxItemsAttribute(int value) : Attribute
{
    public int Value { get; } = value;
}

/// <summary>Derives the closed provider contract from a response type and its property annotations.</summary>
public static class StrictResponseSchema
{
    public static JsonElement For<T>() => JsonSerializer.SerializeToElement(Object(typeof(T), new HashSet<Type>()));

    private static JsonObject Object(Type type, HashSet<Type> stack)
    {
        if (!stack.Add(type)) throw new InvalidOperationException("Recursive response types are not supported.");
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0 || property.GetCustomAttribute<JsonIgnoreAttribute>() is not null)
                continue;
            var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            required.Add(name);
            var nullability = new NullabilityInfoContext().Create(property);
            var schema = Value(property.PropertyType, nullability, stack);
            var values = property.GetCustomAttribute<SchemaValuesAttribute>();
            if (values is not null) schema["enum"] = new JsonArray(values.Values.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
            var min = property.GetCustomAttribute<MinLengthAttribute>();
            var max = property.GetCustomAttribute<MaxLengthAttribute>();
            if (min is not null) schema["minLength"] = min.Length;
            if (max is not null) schema["maxLength"] = max.Length;
            var items = property.GetCustomAttribute<SchemaMaxItemsAttribute>();
            if (items is not null) schema["maxItems"] = items.Value;
            if (nullability.ReadState == NullabilityState.Nullable)
                schema = new JsonObject { ["anyOf"] = new JsonArray(schema, new JsonObject { ["type"] = "null" }) };
            var description = property.GetCustomAttribute<DescriptionAttribute>();
            if (description is not null) schema["description"] = description.Description;
            properties.Add(name, schema);
        }
        stack.Remove(type);
        return new JsonObject { ["type"] = "object", ["additionalProperties"] = false, ["required"] = required, ["properties"] = properties };
    }

    private static JsonObject Value(Type type, NullabilityInfo nullability, HashSet<Type> stack)
    {
        if (type == typeof(string)) return new JsonObject { ["type"] = "string" };
        if (type.IsEnum) return new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(Enum.GetNames(type).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()) };
        if (type.IsArray)
            return new JsonObject { ["type"] = "array", ["items"] = Value(type.GetElementType()!, nullability.ElementType!, stack) };
        if (type.IsClass) return Object(type, stack);
        throw new InvalidOperationException($"Unsupported response property type: {type}.");
    }
}
