using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Processing;

/// <summary>Result of a schema match: the projected metadata and a score from 0.0 to 1.0.</summary>
/// <param name="Schema">Metadata of the matched schema (never null).</param>
/// <param name="Score">1.0 for a mapped document type, 0.0 when the fallback schema was used.</param>
public sealed record SchemaMatch(SchemaMetadata Schema, double Score);

/// <summary>
/// Platform-owned contract that evaluates a document type against the available schemas (FR-6A): schema evaluation,
/// rule evaluation, match scoring and classification support. Implementations must be pure, deterministic and free of I/O.
/// <para>
/// Future Schema Registry seam: the current <see cref="StaticSchemaMatchEngine"/> matches over the
/// <see cref="BoldIdp.Application.SchemaPackages.ISchemaPackageSource"/> (package-based resolution). A registry-backed
/// engine replaces it by registering another implementation of this interface. <see cref="ISchemaResolver"/> callers
/// do not change. Packages with <c>Enabled = false</c> must not match and must yield the fallback "Document Classifier" schema.
/// </para>
/// </summary>
public interface ISchemaMatchEngine
{
    /// <summary>Matches a document type. Null, empty, whitespace, unknown and unsupported values yield the fallback schema.</summary>
    SchemaMatch Match(string? documentType);

    /// <summary>Matches the schema the classifier chose first, then falls back to the document type.</summary>
    SchemaMatch Match(string? documentType, string? matchedSchema) => Match(documentType);
}
