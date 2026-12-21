using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>
/// The packages documents are classified and resolved against (FR-7D.10): every enabled, non-archived package in the package
/// registry, built-in and custom alike, so a custom package's classifier, schema and field descriptions work exactly like a
/// built-in one's. It keeps a snapshot, refreshed by <see cref="RefreshAsync"/> before each document is classified, because the
/// classification and schema-match engines are synchronous. Until the first refresh, or without a registry, it serves the built-in
/// library, as before. When several packages share a document type, a custom (non-system) package wins, then the latest updated.
/// The exception is Unknown: the fallback is always the built-in Document Classifier (the shipped one when it is disabled), never a custom package.
/// </summary>
public sealed class ActiveSchemaPackageSource : ISchemaPackageSource
{
    private const string FallbackDocumentType = "Unknown";
    private readonly SystemSchemaPackageLibrary _library;
    private readonly ISchemaPackageRepository? _registry;
    private volatile IReadOnlyList<SchemaPackage> _packages;

    public ActiveSchemaPackageSource(SystemSchemaPackageLibrary library, ISchemaPackageRepository? registry = null)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _registry = registry;
        _packages = library.GetAll();
    }

    /// <summary>Reloads the enabled packages from the registry. A failed read keeps the previous snapshot.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_registry is null) return;
        var active = (await _registry.ListAsync(false, cancellationToken))
            .Where(r => !r.IsArchived && r.Package.Enabled)
            .Select(r => r.Package)
            .ToList();
        // The fallback is always the built-in Document Classifier: its stored version while enabled, otherwise the shipped one.
        // A custom Unknown package never takes that role, even when the built-in one is disabled.
        if (!active.Any(IsBuiltInFallback) && _library.FindByDocumentType(FallbackDocumentType) is { } fallback)
            active.Add(fallback);
        _packages = active.OrderBy(p => p.SchemaName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public IReadOnlyList<SchemaPackage> GetAll() => _packages;

    public SchemaPackage? FindByDocumentType(string documentType) =>
        _packages.Where(p => Is(p.DocumentType, documentType))
            // Unknown is the fallback for documents no schema recognises: only the built-in Document Classifier answers it, so a
            // custom Unknown package (for example an older copy of it) never takes over unrecognised documents.
            .Where(p => !Is(documentType, FallbackDocumentType) || IsBuiltInFallback(p))
            // For any other type a custom package wins over the built-in one.
            .OrderBy(p => p.SchemaSource == SchemaSource.System ? 1 : 0)
            .ThenByDescending(p => p.UpdatedDate)
            .FirstOrDefault();

    public SchemaPackage? FindBySchemaName(string schemaName) => _packages.FirstOrDefault(p => Is(p.SchemaName, schemaName));

    private static bool IsBuiltInFallback(SchemaPackage p) => p.SchemaSource == SchemaSource.System && Is(p.DocumentType, FallbackDocumentType);

    private static bool Is(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
}
