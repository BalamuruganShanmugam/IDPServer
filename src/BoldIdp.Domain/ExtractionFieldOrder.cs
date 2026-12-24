using System.Text.Json;

namespace BoldIdp.Domain;

/// <summary>
/// The order of the extracted fields of a document. A table column has one field per row, all with the same name, so the order decides
/// which row a value is shown in. The extraction table returns its rows in no fixed order, so the order is stored with each field.
/// </summary>
public static class ExtractionFieldOrder
{
    /// <summary>Gives every field its place in the list.</summary>
    public static void Number(IReadOnlyList<DocumentExtractionField> fields)
    {
        for (var i = 0; i < fields.Count; i++) fields[i].Position = i;
    }

    /// <summary>
    /// The fields in their stored order. Fields stored before the order was recorded are sorted by their place on the page: page, then from
    /// top to bottom, then from left to right. Fields with no place on the page come last, in the order given.
    /// </summary>
    public static List<DocumentExtractionField> Sort(IEnumerable<DocumentExtractionField> fields)
    {
        var list = fields.ToList();
        if (list.All(f => f.Position is not null)) return list.OrderBy(f => f.Position).ToList();
        return list.Select(f => (Field: f, Place: PlaceOnPage(f)))
            .OrderBy(x => x.Place.Page).ThenBy(x => x.Place.Top).ThenBy(x => x.Place.Left)
            .Select(x => x.Field)
            .ToList();
    }

    private static (int Page, decimal Top, decimal Left) PlaceOnPage(DocumentExtractionField field)
    {
        var page = field.PageNumber ?? int.MaxValue;
        if (string.IsNullOrWhiteSpace(field.LocationMetadata)) return (page, decimal.MaxValue, decimal.MaxValue);
        try
        {
            using var json = JsonDocument.Parse(field.LocationMetadata);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return (page, decimal.MaxValue, decimal.MaxValue);
            decimal Read(string name) => json.RootElement.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.Number } n
                && n.TryGetDecimal(out var value) ? value : decimal.MaxValue;
            return (page, Read("Y"), Read("X"));
        }
        catch (JsonException)
        {
            return (page, decimal.MaxValue, decimal.MaxValue);
        }
    }
}
