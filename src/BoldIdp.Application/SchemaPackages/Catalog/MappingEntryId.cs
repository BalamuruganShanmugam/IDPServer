using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages.Catalog;

/// <summary>Names one mapping entry as <c>{destination}:{index}</c>, for example <c>SAP:0</c>.</summary>
public static class MappingEntryId
{
    /// <exception cref="ArgumentException">The text does not name an entry.</exception>
    public static (MappingDestination Destination, int Index) Parse(string entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId))
            throw new ArgumentException("Entry id is required.", nameof(entryId));

        var parts = entryId.Split(':', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !Enum.TryParse<MappingDestination>(parts[0], ignoreCase: true, out var destination))
            throw new ArgumentException("Entry id must be in '{destination}:{index}' format.", nameof(entryId));

        if (!int.TryParse(parts[1], out var index) || index < 0)
            throw new ArgumentException("Entry id index must be a non-negative integer.", nameof(entryId));

        return (destination, index);
    }
}
