using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BoldIdp.Infrastructure.Persistence;

/// <summary>
/// Stores one nested part of an object (a list of fields, a result, a trail) in a single text column as JSON. Used only for parts that are
/// lists, dictionaries or deep structures; every plain value has its own column.
/// </summary>
internal static class JsonColumn
{
    /// <summary>One serializer for every JSON column, so all of them read and write the same way.</summary>
    public static readonly PersistenceSerializer Serializer = new();

    public static ValueConverter<TModel, string> Converter<TModel>(Type? runtimeType = null)
        where TModel : class =>
        new(
            value => Serializer.Serialize(value),
            text => (TModel)Serializer.Deserialize(text, runtimeType ?? typeof(TModel)));

    /// <summary>Two values are equal when they serialize to the same text, which is what the column stores.</summary>
    public static ValueComparer<TModel> Comparer<TModel>(Type? runtimeType = null)
        where TModel : class =>
        new(
            (a, b) => (a == null && b == null) || (a != null && b != null && Serializer.Serialize(a) == Serializer.Serialize(b)),
            value => value == null ? 0 : Serializer.Serialize(value).GetHashCode(),
            value => value == null ? null! : (TModel)Serializer.Deserialize(Serializer.Serialize(value), runtimeType ?? typeof(TModel)));
}
