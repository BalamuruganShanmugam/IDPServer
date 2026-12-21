using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Processing;

/// <summary>
/// Resolves a persisted document type to <see cref="SchemaMetadata"/> (FR-6). This is the only entry point for schema
/// resolution; callers depend on this interface and never on a match engine or package details.
/// Future Schema Registry seam: swapping the registered <see cref="ISchemaMatchEngine"/> changes how schemas are
/// resolved without any caller change.
/// </summary>
public interface ISchemaResolver
{
    /// <summary>Resolves the schema for a document type (case-insensitive). Never returns null; unresolved input gives Document Classifier.</summary>
    SchemaMetadata Resolve(string? documentType);

    /// <summary>Resolves the schema the classifier matched first, then falls back to the document type.</summary>
    SchemaMetadata Resolve(string? documentType, string? matchedSchema) => Resolve(documentType);
}

/// <summary>
/// Default <see cref="ISchemaResolver"/>. It delegates to <see cref="ISchemaMatchEngine"/> and projects the match as
/// <see cref="SchemaMetadata"/> (package-based resolution). It performs no file, database, HTTP or configuration I/O and
/// holds no mapping logic, so a registry-backed engine can replace the static one without changing this class.
/// </summary>
public sealed class DocumentSchemaResolver : ISchemaResolver
{
    private readonly ISchemaMatchEngine _engine;

    /// <summary>Creates the resolver over a match engine.</summary>
    public DocumentSchemaResolver(ISchemaMatchEngine engine) => _engine = engine;

    /// <inheritdoc />
    public SchemaMetadata Resolve(string? documentType) => _engine.Match(documentType).Schema;

    /// <inheritdoc />
    public SchemaMetadata Resolve(string? documentType, string? matchedSchema) => _engine.Match(documentType, matchedSchema).Schema;
}
