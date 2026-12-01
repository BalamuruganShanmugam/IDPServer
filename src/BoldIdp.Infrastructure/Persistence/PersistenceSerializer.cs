using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using BoldIdp.Domain;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Infrastructure.Persistence;

/// <summary>
/// Turns aggregates into JSON payloads and back. Uses the web defaults (same as the schema package contracts, which are
/// round-trip tested) plus a few targeted rules for domain types that are not plain property bags.
/// </summary>
public sealed class PersistenceSerializer
{
    // Properties that must not be stored: file bytes live in file storage; the normalized model is documented as not persisted;
    // job collections point back to their parent (a cycle) and are runtime-only.
    private static readonly Dictionary<Type, HashSet<string>> IgnoredProperties = new()
    {
        [typeof(DocumentContext)] = new(StringComparer.Ordinal) { nameof(DocumentContext.ContentBytes) },
        [typeof(ExtractionResult)] = new(StringComparer.Ordinal) { nameof(ExtractionResult.Normalized) },
        [typeof(IntegrationSource)] = new(StringComparer.Ordinal) { nameof(IntegrationSource.SyncJobs) },
        [typeof(IntegrationDestination)] = new(StringComparer.Ordinal) { nameof(IntegrationDestination.DeliveryJobs) }
    };

    // Get-only auto-properties restored through their compiler-generated backing field.
    private static readonly Dictionary<Type, HashSet<string>> BackingFieldProperties = new()
    {
        [typeof(DocumentContext)] = new(StringComparer.Ordinal) { nameof(DocumentContext.AuditTrail) }
    };

    public PersistenceSerializer()
    {
        Options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { ApplyDomainContracts } },
            MaxDepth = 128
        };

        // The review aggregate keeps its state in private fields behind a private constructor; store those fields directly.
        // Domain events are transient (drained in-process) and are not stored.
        Add(new FieldwiseJsonConverter<Review>(transientFields: ["_events"]));

    }

    private readonly Dictionary<Type, IStoredNames> _stored = new();

    private void Add<T>(FieldwiseJsonConverter<T> converter) where T : class
    {
        Options.Converters.Add(converter);
        _stored[typeof(T)] = converter;
    }

    /// <summary>Names written for a type stored field by field (reviews, export jobs, delivery records). Empty for other types.</summary>
    public IReadOnlyCollection<string> WrittenNames(Type type) => _stored.TryGetValue(type, out var names) ? names.WrittenNames : [];

    /// <summary>Names read for that type: written names plus the first release's names and any aliases. A stored name must never leave this set.</summary>
    public IReadOnlyCollection<string> ReadableNames(Type type) => _stored.TryGetValue(type, out var names) ? names.ReadableNames : [];

    public JsonSerializerOptions Options { get; }

    public string Serialize(object entity) => JsonSerializer.Serialize(entity, entity.GetType(), Options);

    public object Deserialize(string payload, Type entityType) =>
        JsonSerializer.Deserialize(payload, entityType, Options)
        ?? throw new JsonException($"Stored payload for {entityType.Name} deserialized to null.");

    public static string Hash(string payload) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));

    private static void ApplyDomainContracts(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }

        if (IgnoredProperties.TryGetValue(typeInfo.Type, out var ignored))
        {
            for (var index = typeInfo.Properties.Count - 1; index >= 0; index--)
            {
                if (ignored.Contains(ClrName(typeInfo.Properties[index])))
                {
                    typeInfo.Properties.RemoveAt(index);
                }
            }
        }

        if (BackingFieldProperties.TryGetValue(typeInfo.Type, out var backed))
        {
            foreach (var property in typeInfo.Properties)
            {
                var name = ClrName(property);
                if (property.Set is not null || !backed.Contains(name))
                {
                    continue;
                }

                var field = typeInfo.Type.GetField($"<{name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
                if (field is not null)
                {
                    property.Set = (target, value) => field.SetValue(target, value);
                }
            }
        }
    }

    private static string ClrName(JsonPropertyInfo property) => (property.AttributeProvider as MemberInfo)?.Name ?? property.Name;
}

/// <summary>
/// Stores the state of an aggregate that keeps it in private fields behind a private constructor.
/// <para>
/// <b>Stored names are stable and are the contract with the database.</b> A property <c>Foo</c> is stored as <c>foo</c> and a private
/// field <c>_foo</c> is stored as <c>_foo</c>; the compiler's backing-field name is never written. Renaming a C# member therefore
/// does not change what is written, but it does change which stored name the member reads, so every stored name must stay
/// recognised: when a member is renamed, list the old stored name in the <c>aliases</c>
/// argument and old rows keep loading. The first release wrote the compiler's backing-field names
/// (<c>&lt;Foo&gt;k__BackingField</c>); those are always accepted on read.
/// </para>
/// <para>
/// Reading is tolerant by design: an unknown stored name is ignored, and a member with no stored value gets the type's default
/// (an empty instance for types with a parameterless constructor). Writing is strict and stable.
/// </para>
/// </summary>
internal interface IStoredNames
{
    /// <summary>Every name the converter understands when reading (current stored names, the first release's raw names and aliases).</summary>
    IReadOnlyCollection<string> ReadableNames { get; }

    /// <summary>The names the converter writes.</summary>
    IReadOnlyCollection<string> WrittenNames { get; }
}

internal sealed class FieldwiseJsonConverter<T> : JsonConverter<T>, IStoredNames
    where T : class
{
    private readonly FieldInfo[] _fields;
    private readonly Dictionary<string, FieldInfo> _fieldsByStoredName;
    private readonly Dictionary<FieldInfo, string> _storedNames;
    private readonly HashSet<FieldInfo> _transient;

    /// <param name="transientFields">Fields that are never stored.</param>
    /// <param name="aliases">Extra stored names that map to a member, for members renamed in a later release (old name to current member name).</param>
    public FieldwiseJsonConverter(string[]? transientFields = null, IReadOnlyDictionary<string, string>? aliases = null)
    {
        var transient = new HashSet<string>(transientFields ?? [], StringComparer.Ordinal);
        _fields = typeof(T).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).OrderBy(field => field.Name, StringComparer.Ordinal).ToArray();
        _transient = _fields.Where(field => transient.Contains(field.Name)).ToHashSet();
        _storedNames = _fields.ToDictionary(field => field, StableName);

        _fieldsByStoredName = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);
        foreach (var field in _fields)
        {
            _fieldsByStoredName[_storedNames[field]] = field;
            _fieldsByStoredName[field.Name] = field; // release 1 wrote the raw field name, including <Foo>k__BackingField
        }

        if (aliases is not null)
        {
            foreach (var (oldName, currentMember) in aliases)
            {
                var target = _fields.FirstOrDefault(field => field.Name == currentMember || _storedNames[field] == currentMember)
                    ?? throw new InvalidOperationException($"Alias '{oldName}' points at '{currentMember}', which is not a stored member of {typeof(T).Name}.");
                _fieldsByStoredName[oldName] = target;
            }
        }
    }

    /// <summary>The name written to the database: <c>foo</c> for the property <c>Foo</c>, <c>_foo</c> for a private field.</summary>
    internal static string StableName(FieldInfo field)
    {
        var name = field.Name;
        if (name.StartsWith('<'))
        {
            var end = name.IndexOf('>');
            var property = name.Substring(1, end - 1);
            return char.ToLowerInvariant(property[0]) + property.Substring(1);
        }

        return name;
    }

    public IReadOnlyCollection<string> ReadableNames => _fieldsByStoredName.Keys;

    public IReadOnlyCollection<string> WrittenNames => _fields.Where(f => !_transient.Contains(f)).Select(f => _storedNames[f]).ToArray();

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException($"Expected a JSON object for {typeof(T).Name}.");
        }

        var instance = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        var assigned = new HashSet<FieldInfo>();

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException($"Unexpected token {reader.TokenType} while reading {typeof(T).Name}.");
            }

            var name = reader.GetString() ?? string.Empty;
            reader.Read();
            if (_fieldsByStoredName.TryGetValue(name, out var field) && !_transient.Contains(field) && !assigned.Contains(field))
            {
                field.SetValue(instance, JsonSerializer.Deserialize(ref reader, field.FieldType, options));
                assigned.Add(field);
            }
            else
            {
                reader.Skip();
            }
        }

        // Members that were not stored (transient, or added in a later release) get an empty instance when possible.
        foreach (var field in _fields)
        {
            if (assigned.Contains(field) || field.FieldType.IsValueType || field.GetValue(instance) is not null)
            {
                continue;
            }

            if (field.FieldType.GetConstructor(Type.EmptyTypes) is not null)
            {
                field.SetValue(instance, Activator.CreateInstance(field.FieldType));
            }
        }

        return instance;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var field in _fields)
        {
            if (_transient.Contains(field))
            {
                continue;
            }

            writer.WritePropertyName(_storedNames[field]);
            JsonSerializer.Serialize(writer, field.GetValue(value), field.FieldType, options);
        }

        writer.WriteEndObject();
    }
}
