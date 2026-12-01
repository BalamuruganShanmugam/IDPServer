using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>
/// The fields a reviewer works on (S005R FR-7D.3). Like ABBYY Vantage, Azure Content Understanding, AWS Bedrock Data Automation and
/// Google Document AI, review covers the fields the schema defines: an extracted value that matches no schema field is kept on the
/// review (audit, history) but is not shown and does not block approval. A schema field whose value was not extracted is also out of
/// scope unless the schema marks it required. "Extracted" is judged on the original extracted value, so clearing a value while
/// reviewing never hides the field. With no enabled package for the review's schema, every field is in scope, as before.
/// </summary>
public static class ReviewScope
{
    /// <summary>Ids of the in-scope fields, or null when no package applies (no filtering).</summary>
    public static IReadOnlySet<Guid>? Resolve(SchemaPackage? package, IReadOnlyList<DocumentExtractionField> effective, IReadOnlyList<DocumentExtractionField> originals)
    {
        ArgumentNullException.ThrowIfNull(effective);
        ArgumentNullException.ThrowIfNull(originals);
        if (package is null) return null;

        var placements = ReviewFieldStructure.Place(effective.Select(f => f.FieldName).ToList(), package.Schema);
        var extracted = originals.Where(f => !string.IsNullOrWhiteSpace(f.FieldValue)).Select(f => f.Id).ToHashSet();
        return effective
            .Where((f, i) => placements[i].SchemaPath is not null && (extracted.Contains(f.Id) || placements[i].Required))
            .Select(f => f.Id)
            .ToHashSet();
    }

    /// <summary>The enabled package of the review's schema, or null.</summary>
    public static async Task<SchemaPackage?> FindPackageAsync(BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? packages, string? schemaName, CancellationToken cancellationToken)
    {
        if (packages is null || string.IsNullOrWhiteSpace(schemaName)) return null;
        return (await packages.ListAsync(false, cancellationToken))
            .FirstOrDefault(r => r.Package.Enabled && string.Equals(r.Package.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase))?.Package;
    }
}
