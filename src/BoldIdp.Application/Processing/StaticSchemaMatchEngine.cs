using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Processing;

/// <summary>
/// Initial <see cref="ISchemaMatchEngine"/>: a pure, in-memory view over <see cref="ISchemaPackageSource"/>. It holds no
/// mapping table of its own, so it cannot drift from the System Package Library (R11/R16). Replace it with a
/// Schema Registry runtime engine without changing resolver callers.
/// </summary>
public sealed class StaticSchemaMatchEngine : ISchemaMatchEngine
{
    private const string FallbackDocumentType = "Unknown";
    private readonly ISchemaPackageSource _packages;

    /// <summary>Creates the engine over a package source.</summary>
    public StaticSchemaMatchEngine(ISchemaPackageSource packages) => _packages = packages;

    /// <inheritdoc />
    public SchemaMatch Match(string? documentType, string? matchedSchema)
    {
        if (!string.IsNullOrWhiteSpace(matchedSchema))
        {
            var package = _packages.FindBySchemaName(matchedSchema.Trim());
            if (package is { Enabled: true }
                && !string.Equals(package.DocumentType, FallbackDocumentType, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(documentType) || string.Equals(package.DocumentType, documentType.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return new SchemaMatch(package.ToSchemaMetadata(), 1.0);
            }
        }

        return Match(documentType);
    }

    /// <inheritdoc />
    public SchemaMatch Match(string? documentType)
    {
        if (!string.IsNullOrWhiteSpace(documentType))
        {
            var package = _packages.FindByDocumentType(documentType.Trim());
            if (package is { Enabled: true } && !string.Equals(package.DocumentType, FallbackDocumentType, StringComparison.OrdinalIgnoreCase))
            {
                return new SchemaMatch(package.ToSchemaMetadata(), 1.0);
            }
        }

        var fallback = _packages.FindByDocumentType(FallbackDocumentType)
            ?? throw new InvalidOperationException("The package source must contain the Unknown (Document Classifier) package.");
        return new SchemaMatch(fallback.ToSchemaMetadata(), 0.0);
    }
}
