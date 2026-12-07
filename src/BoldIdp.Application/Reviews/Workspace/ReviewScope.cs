using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>
/// The fields a reviewer works on (S005R FR-7D.3). Like ABBYY Vantage, Azure Content Understanding, AWS Bedrock Data Automation and
/// Google Document AI, review covers the fields the schema defines: an extracted value that matches no schema field is kept on the
/// review (audit, history) but is not shown and does not block approval. A schema field whose value was not extracted is also out of
/// scope unless the schema marks it required. "Extracted" is judged on the original extracted value, so clearing a value while
/// reviewing never hides the field. Required fields are matched by id (FR-7D.4). With no enabled package for the review's schema,
/// every field is in scope, as before.
/// </summary>
public static class ReviewScope
{
    /// <summary>
    /// The review's fields as the schema sees them, or null when no package applies (no filtering, name-based required fields).
    /// Visible: placed fields whose original value was extracted, plus required ones. Required (FR-7D.4): placed fields the schema
    /// requires, every cell of a required column included. MissingRequired: required schema fields with no extracted field at all.
    /// </summary>
    public static ReviewFieldScope? Resolve(SchemaPackage? package, IReadOnlyList<DocumentExtractionField> effective, IReadOnlyList<DocumentExtractionField> originals)
    {
        ArgumentNullException.ThrowIfNull(effective);
        ArgumentNullException.ThrowIfNull(originals);
        if (package is null) return null;

        var placements = ReviewFieldStructure.Place(effective.Select(f => f.FieldName).ToList(), package.Schema);
        var originalIds = originals.Select(f => f.Id).ToHashSet();
        var extracted = originals.Where(f => !string.IsNullOrWhiteSpace(f.FieldValue)).Select(f => f.Id).ToHashSet();
        // REQ-1: a single-value field keeps its best value; the other candidates are out of scope (chosen on the original extraction).
        var candidates = BestValue.LosingIds(originals, package.Schema);
        var visible = new HashSet<Guid>();
        var required = new HashSet<Guid>();
        for (var i = 0; i < effective.Count; i++)
        {
            var placement = placements[i];
            if (placement.SchemaPath is null || candidates.Contains(effective[i].Id)) continue;
            if (placement.Required) required.Add(effective[i].Id);
            // A cell the reviewer added (not among the originals) is always shown, so a new row can be filled in.
            if (placement.Required || extracted.Contains(effective[i].Id) || placement.RowIndex is not null || !originalIds.Contains(effective[i].Id)) visible.Add(effective[i].Id);
        }

        var placedPaths = placements.Where(p => p.SchemaPath is not null).Select(p => p.SchemaPath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = ReviewFieldStructure.RequiredWithoutRows(package.Schema)
            .Where(r => !r.Paths.Any(placedPaths.Contains))
            .Select(r => r.Name)
            .ToList();
        return new ReviewFieldScope(visible, required, missing);
    }

    /// <summary>
    /// The package of a document or review that is already assigned to this schema: the enabled package, otherwise the last definition of a
    /// disabled package, otherwise of a deleted (archived) one. Disabling or deleting a package stops new documents from matching it, but the
    /// documents already on it finish their review, delivery and export with its last definition. Null when no package ever had the name.
    /// </summary>
    public static async Task<SchemaPackage?> FindPackageAsync(BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? packages, string? schemaName, CancellationToken cancellationToken)
    {
        if (packages is null || string.IsNullOrWhiteSpace(schemaName)) return null;
        var named = (await packages.ListAsync(true, cancellationToken))
            .Where(r => string.Equals(r.Package.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return named.FirstOrDefault(r => r.Package.Enabled && !r.IsArchived)?.Package
            ?? named.Where(r => !r.IsArchived).OrderByDescending(r => r.Package.Metadata.UpdatedDate).FirstOrDefault()?.Package
            ?? named.OrderByDescending(r => r.Package.Metadata.UpdatedDate).FirstOrDefault()?.Package;
    }

    /// <summary>True when the schema's package is enabled; false when documents on it run on a disabled or deleted package's last definition.</summary>
    public static async Task<bool> IsActiveAsync(BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? packages, string? schemaName, CancellationToken cancellationToken)
    {
        if (packages is null || string.IsNullOrWhiteSpace(schemaName)) return false;
        return (await packages.ListAsync(false, cancellationToken))
            .Any(r => r.Package.Enabled && string.Equals(r.Package.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase));
    }
}
