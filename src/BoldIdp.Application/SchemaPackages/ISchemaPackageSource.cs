using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>Read-only source of schema packages (FR-7C). No write, import or export members exist.</summary>
public interface ISchemaPackageSource
{
    /// <summary>All packages, in a stable order.</summary>
    IReadOnlyList<SchemaPackage> GetAll();

    /// <summary>Finds a package by document type (case-insensitive); null when none matches.</summary>
    SchemaPackage? FindByDocumentType(string documentType);

    /// <summary>Finds a package by schema name (case-insensitive); null when none matches.</summary>
    SchemaPackage? FindBySchemaName(string schemaName);
}
