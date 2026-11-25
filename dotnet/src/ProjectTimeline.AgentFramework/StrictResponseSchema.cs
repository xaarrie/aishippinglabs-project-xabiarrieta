using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ProjectTimeline.AgentFramework;

/// <summary>Specifies allowed string values for a property in the generated schema.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SchemaValuesAttribute(params string[] values) : Attribute
{
    /// <summary>Gets the values to emit as the property's schema enumeration.</summary>
    public string[] Values { get; } = values;
}

/// <summary>Specifies an array property's maximum item count in the generated schema.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SchemaMaxItemsAttribute(int value) : Attribute
{
    /// <summary>Gets the value to emit as the property's <c>maxItems</c> constraint.</summary>
    public int Value { get; } = value;
}

/// <summary>
/// Builds a closed response schema from reflected properties and their annotations.
/// Each object requires all included property names and disallows additional properties.
/// </summary>
public static class StrictResponseSchema
{
    /// <summary>Builds the response type's object schema and serializes it to a JSON element.</summary>
    public static JsonElement For<T>() =>
        JsonSerializer.SerializeToElement(Object(typeof(T), new HashSet<Type>()));

    /// <summary>
    /// Builds an object schema from its public instance properties, excluding indexers and
    /// properties marked with <see cref="JsonIgnoreAttribute"/>.
    /// </summary>
    private static JsonObject Object(Type type, HashSet<Type> stack)
    {
        // Track only the current path: a repeated type here is recursive, but siblings may reuse it.
        if (!stack.Add(type))
            throw new InvalidOperationException("Recursive response types are not supported.");

        var properties = new JsonObject();
        var required = new JsonArray();

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0 ||
                property.GetCustomAttribute<JsonIgnoreAttribute>() is not null)
                continue;

            var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);

            required.Add(name);
            var nullability = new NullabilityInfoContext().Create(property);
            var schema = Value(property.PropertyType, nullability, stack);

            var values = property.GetCustomAttribute<SchemaValuesAttribute>();
            if (values is not null)
                schema["enum"] = new JsonArray(
                    values.Values
                        .Select(x => (JsonNode?)JsonValue.Create(x))
                        .ToArray());

            var min = property.GetCustomAttribute<MinLengthAttribute>();
            var max = property.GetCustomAttribute<MaxLengthAttribute>();
            if (min is not null)
                schema["minLength"] = min.Length;
            if (max is not null)
                schema["maxLength"] = max.Length;

            var items = property.GetCustomAttribute<SchemaMaxItemsAttribute>();
            if (items is not null)
                schema["maxItems"] = items.Value;

            // A nullable property still needs a key; only its value may be null.
            // Keep the constraints on the non-null branch and the description on the whole property.
            if (nullability.ReadState == NullabilityState.Nullable)
                schema = new JsonObject
                {
                    ["anyOf"] = new JsonArray(schema, new JsonObject { ["type"] = "null" })
                };

            var description = property.GetCustomAttribute<DescriptionAttribute>();
            if (description is not null)
                schema["description"] = description.Description;

            properties.Add(name, schema);
        }

        stack.Remove(type);
        return new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = required,
            ["properties"] = properties
        };
    }

    /// <summary>
    /// Maps a property or array element type to a string, a string enum, an array, or a
    /// nested object schema. Rejects types outside those supported shapes.
    /// </summary>
    private static JsonObject Value(Type type, NullabilityInfo nullability, HashSet<Type> stack)
    {
        if (type == typeof(string))
            return new JsonObject { ["type"] = "string" };

        if (type.IsEnum)
            return new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(
                    Enum.GetNames(type)
                        .Select(x => (JsonNode?)JsonValue.Create(x))
                        .ToArray())
            };

        if (type.IsArray)
            return new JsonObject
            {
                ["type"] = "array",
                ["items"] = Value(type.GetElementType()!, nullability.ElementType!, stack)
            };

        if (type.IsClass)
            return Object(type, stack);

        throw new InvalidOperationException($"Unsupported response property type: {type}.");
    }
}
