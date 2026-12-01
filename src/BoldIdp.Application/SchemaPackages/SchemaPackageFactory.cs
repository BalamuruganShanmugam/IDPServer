using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>Supplies new package identifiers. Injected so package creation stays deterministic in tests.</summary>
public interface IPackageIdGenerator
{
    PackageId Next();
}

/// <summary>Default generator: <c>pkg-</c> followed by a new GUID.</summary>
public sealed class GuidPackageIdGenerator : IPackageIdGenerator
{
    public PackageId Next() => new($"pkg-{Guid.NewGuid():N}");
}

/// <summary>Why a package could not be created.</summary>
public enum SchemaPackageFactoryError
{
    None = 0,
    UnknownDocumentType,
    SchemaNameMismatch
}

/// <summary>Outcome of <see cref="ISchemaPackageFactory.Create"/>: either a package or a coded failure. Never an exception for bad input.</summary>
public sealed record SchemaPackageFactoryResult(SchemaPackage? Package, SchemaPackageFactoryError Error)
{
    public bool Succeeded => Package is not null;
}

/// <summary>
/// Pure, server-side package factory (FR-7J). Copies the library defaults (FR-7O) into a new package with a new
/// <see cref="PackageId"/> and timestamps from the injected clock. No I/O, persistence or registration.
/// </summary>
public interface ISchemaPackageFactory
{
    /// <summary>
    /// Creates a complete package (schema, classifier, mappings, tests, README, metadata) for a library template.
    /// Unknown document types are NOT replaced by the Document Classifier defaults: they return
    /// <see cref="SchemaPackageFactoryError.UnknownDocumentType"/>. A schema name that does not belong to the
    /// document type's template returns <see cref="SchemaPackageFactoryError.SchemaNameMismatch"/>. Matching is case-insensitive.
    /// </summary>
    SchemaPackageFactoryResult Create(string? documentType, string? schemaName);
}

/// <inheritdoc />
public sealed class SchemaPackageFactory : ISchemaPackageFactory
{
    private readonly ISchemaPackageSource _library;
    private readonly TimeProvider _clock;
    private readonly IPackageIdGenerator _ids;

    public SchemaPackageFactory(ISchemaPackageSource library, TimeProvider clock, IPackageIdGenerator ids)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _ids = ids ?? throw new ArgumentNullException(nameof(ids));
    }

    public SchemaPackageFactoryResult Create(string? documentType, string? schemaName)
    {
        if (string.IsNullOrWhiteSpace(documentType))
            return new(null, SchemaPackageFactoryError.UnknownDocumentType);
        var template = _library.FindByDocumentType(documentType);
        if (template is null)
            return new(null, SchemaPackageFactoryError.UnknownDocumentType);
        if (!string.Equals(template.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase))
            return new(null, SchemaPackageFactoryError.SchemaNameMismatch);

        var now = _clock.GetUtcNow();
        var m = template.Metadata;
        var metadata = new PackageMetadata(_ids.Next(), m.PackageVersion, m.SchemaVersion, now, now, m.Source, m.Enabled);

        // Artifacts are immutable records with defensively copied collections, so sharing them never exposes the template.
        var package = new SchemaPackage(metadata, template.DocumentType, template.SchemaName, template.Schema,
            template.Classifier, template.Documentation, template.Mappings.ToArray(), template.Tests.ToArray(), template.ValidationRules.ToArray(), null, template.ReviewSettings);
        return new(package, SchemaPackageFactoryError.None);
    }
}
