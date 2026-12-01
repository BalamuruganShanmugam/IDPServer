using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Infrastructure.Persistence;

/// <summary>
/// Stores review domain events as JSON with their type name. The events are records whose constructor parameters share names
/// with their properties, so the default serializer cannot read them; this stores each instance field and rebuilds the record
/// without calling a constructor, the same way the review aggregate itself is stored.
/// </summary>
public static class ReviewEventSerializer
{
    private static readonly Dictionary<string, Type> Types = typeof(ReviewDomainEvent).Assembly.GetTypes()
        .Where(type => typeof(ReviewDomainEvent).IsAssignableFrom(type) && !type.IsAbstract)
        .ToDictionary(type => type.Name, StringComparer.Ordinal);

    private static readonly Dictionary<Type, FieldInfo[]> Fields = Types.Values.ToDictionary(
        type => type,
        type => FieldsOf(type));

    public static string Serialize(PersistenceSerializer serializer, ReviewDomainEvent domainEvent)
    {
        var type = domainEvent.GetType();
        if (!Fields.TryGetValue(type, out var fields))
        {
            throw new InvalidOperationException($"Review event type '{type.Name}' is not registered for storage.");
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("$type", type.Name);
            foreach (var field in fields)
            {
                writer.WritePropertyName(StoredName(field));
                JsonSerializer.Serialize(writer, field.GetValue(domainEvent), field.FieldType, serializer.Options);
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public static ReviewDomainEvent Deserialize(PersistenceSerializer serializer, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var name = root.GetProperty("$type").GetString() ?? throw new JsonException("Stored review event has no type.");
        if (!Types.TryGetValue(name, out var type))
        {
            throw new JsonException($"Unknown stored review event type '{name}'.");
        }

        var instance = RuntimeHelpers.GetUninitializedObject(type);
        foreach (var field in Fields[type])
        {
            // Stable name first; rows written by the first release used the compiler's raw field name.
            if (root.TryGetProperty(StoredName(field), out var value) || root.TryGetProperty(field.Name, out value))
            {
                field.SetValue(instance, JsonSerializer.Deserialize(value.GetRawText(), field.FieldType, serializer.Options));
            }
        }

        return (ReviewDomainEvent)instance;
    }

    /// <summary>
    /// The name written to the database: the member name inside the compiler's <c>&lt;Name&gt;k__BackingField</c>, keeping its case.
    /// Case matters here: the base record's property <c>ReviewId</c> and the derived record's constructor parameter <c>reviewId</c>
    /// are two different fields and must not share a name.
    /// </summary>
    public static string StoredName(FieldInfo field)
    {
        var name = field.Name;
        return name.StartsWith('<') ? name.Substring(1, name.IndexOf('>') - 1) : name;
    }

    /// <summary>Every name an event type is written under, for the release guard test.</summary>
    public static IReadOnlyList<string> StoredNames(Type type) => Fields[type].Select(StoredName).ToArray();

    public static IReadOnlyCollection<Type> EventTypes => Types.Values;

    // Every instance field up the hierarchy (the record's backing fields), base type first.
    private static FieldInfo[] FieldsOf(Type type)
    {
        var chain = new List<Type>();
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            chain.Insert(0, current);
        }

        return chain
            .SelectMany(t => t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .ToArray();
    }
}
