namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Origin of a schema package / schema metadata (FR-7A, FR-7M). Names are reserved contract values.</summary>
public enum SchemaSource
{
    System = 0,
    Imported = 1,
    TenantDefined = 2
}
