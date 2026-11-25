using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProjectTimeline.Judges.Comparison;

/// <summary>Known field names observed on an evidence record, including explicit nulls.</summary>
public abstract record EvidenceWireShape
{
    [JsonIgnore]
    public IReadOnlyList<string>? ObservedFields { get; init; }
}

/// <summary>Preserves field spelling and presence without storing JSON values in judge contracts.</summary>
public sealed class EvidenceWireConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type type) => typeof(EvidenceWireShape).IsAssignableFrom(type)
        && !type.IsAbstract && type != typeof(ExtractionComparisonRequest) && type != typeof(ValidationComparisonRequest);

    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(type))!;

    private sealed class Converter<T> : JsonConverter<T> where T : EvidenceWireShape
    {
        private static readonly ConstructorInfo Constructor = typeof(T).GetConstructors().Single();
        private static readonly ParameterInfo[] Parameters = Constructor.GetParameters();
        private static readonly PropertyInfo[] Properties = Parameters.Select(parameter =>
            typeof(T).GetProperty(parameter.Name!, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)!).ToArray();

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
            var values = Parameters.Select(p => p.HasDefaultValue ? p.DefaultValue :
                p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
            var names = new List<string>();
            var used = new HashSet<int>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException();
                var name = reader.GetString()!;
                var index = Array.FindIndex(Properties, p => string.Equals(
                    p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name, name, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || !used.Add(index) || !reader.Read()) throw new JsonException();
                names.Add(name);
                values[index] = JsonSerializer.Deserialize(ref reader, Properties[index].PropertyType, options);
            }
            if (reader.TokenType != JsonTokenType.EndObject) throw new JsonException();
            try { return (T)Constructor.Invoke(values) with { ObservedFields = names }; }
            catch (TargetInvocationException) { throw new JsonException(); }
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            if (value.ObservedFields is { } names)
            {
                foreach (var name in names)
                {
                    var property = Properties.SingleOrDefault(p => string.Equals(
                        p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name, name, StringComparison.OrdinalIgnoreCase))
                        ?? throw new JsonException();
                    writer.WritePropertyName(name);
                    JsonSerializer.Serialize(writer, property.GetValue(value), property.PropertyType, options);
                }
            }
            else
            {
                foreach (var property in Properties)
                {
                    var item = property.GetValue(value);
                    if (item is null && options.DefaultIgnoreCondition == JsonIgnoreCondition.WhenWritingNull) continue;
                    var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ??
                        options.PropertyNamingPolicy?.ConvertName(property.Name) ?? property.Name;
                    writer.WritePropertyName(name);
                    JsonSerializer.Serialize(writer, item, property.PropertyType, options);
                }
            }
            writer.WriteEndObject();
        }
    }
}
