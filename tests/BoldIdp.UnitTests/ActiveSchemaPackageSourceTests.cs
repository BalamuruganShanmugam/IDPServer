using BoldIdp.Application.Processing;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>FR-7D.10: custom packages are classified and resolved like built-in ones, so their field descriptions are used too.</summary>
public sealed class ActiveSchemaPackageSourceTests
{
    private sealed class Registry(params SchemaPackageRecord[] records) : ISchemaPackageRepository
    {
        public SchemaPackageRecord[] Records { get; set; } = records;
        public bool Fail { get; set; }
        public Task<IReadOnlyList<SchemaPackageRecord>> ListAsync(bool includeArchived = false, CancellationToken cancellationToken = default) =>
            Fail ? throw new InvalidOperationException("database down") : Task.FromResult<IReadOnlyList<SchemaPackageRecord>>(Records.Where(r => includeArchived || !r.IsArchived).ToList());
        public Task<SchemaPackageRecord?> GetAsync(PackageId packageId, CancellationToken cancellationToken = default) => Task.FromResult<SchemaPackageRecord?>(null);
        public Task AddAsync(SchemaPackage package, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> ReplaceAsync(SchemaPackageRecord expected, SchemaPackageRecord replacement, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> PurgeAsync(PackageId packageId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private static readonly SystemSchemaPackageLibrary Library = new();
    private static readonly SchemaPackage Invoice = Library.FindByDocumentType("Invoice")!;

    private static SchemaPackage Custom(string id, string schemaName, string documentType, bool enabled = true, string field = "SupplierRef") =>
        new(Invoice.Metadata with { PackageId = new PackageId(id), Source = SchemaSource.TenantDefined, Enabled = enabled, UpdatedDate = DateTimeOffset.UtcNow },
            documentType, schemaName,
            new SchemaDefinition(schemaName, documentType, [new FieldDefinition(field, FieldDataType.String, true, ["Supplier Ref, Vendor Reference"], 1)]),
            Invoice.Classifier, Invoice.Documentation, Invoice.Mappings, Invoice.Tests, Invoice.ValidationRules, Invoice.TestAssetFiles, Invoice.ReviewSettings);

    [Fact]
    public async Task A_Custom_Package_Is_Found_And_Resolved_Like_A_Built_In_One()
    {
        var custom = Custom("tenant.supplier-bills", "Supplier Bills", "Supplier Bill");
        var source = new ActiveSchemaPackageSource(Library, new Registry(new SchemaPackageRecord(Invoice), new SchemaPackageRecord(custom)));
        Assert.Null(source.FindByDocumentType("Supplier Bill")); // before the first refresh: built-in library only
        await source.RefreshAsync();

        Assert.Same(custom, source.FindByDocumentType("supplier bill"));
        Assert.Same(custom, source.FindBySchemaName("Supplier Bills"));
        var match = new StaticSchemaMatchEngine(source).Match("Supplier Bill");
        Assert.Equal("Supplier Bills", match.Schema.SchemaName);
        // Its description is what schema matching reads.
        Assert.Equal("Supplier Ref, Vendor Reference", source.FindBySchemaName("Supplier Bills")!.Schema.Fields[0].Hints[0]);
    }

    [Fact]
    public async Task A_Custom_Package_Wins_Over_A_Built_In_One_With_The_Same_Document_Type()
    {
        var custom = Custom("tenant.invoices", "Our Invoices", "Invoice");
        var source = new ActiveSchemaPackageSource(Library, new Registry(new SchemaPackageRecord(Invoice), new SchemaPackageRecord(custom)));
        await source.RefreshAsync();
        Assert.Equal("Our Invoices", new StaticSchemaMatchEngine(source).Match("Invoice").Schema.SchemaName);
    }

    [Fact]
    public async Task Disabled_And_Archived_Packages_Are_Ignored_And_The_Fallback_Is_Kept()
    {
        var disabled = Custom("tenant.off", "Off", "Off Type", enabled: false);
        var archived = new SchemaPackageRecord(Custom("tenant.old", "Old", "Old Type"), new SchemaPackageArchive(DateTimeOffset.UtcNow, "admin", null));
        var source = new ActiveSchemaPackageSource(Library, new Registry(new SchemaPackageRecord(disabled), archived));
        await source.RefreshAsync();
        Assert.Null(source.FindByDocumentType("Off Type"));
        Assert.Null(source.FindByDocumentType("Old Type"));
        Assert.NotNull(source.FindByDocumentType("Unknown"));
        Assert.Equal(new StaticSchemaMatchEngine(Library).Match(null).Schema.SchemaName, new StaticSchemaMatchEngine(source).Match("Off Type").Schema.SchemaName);
    }

    [Fact]
    public async Task The_Built_In_Document_Classifier_Stays_The_Fallback_Over_A_Custom_Unknown_Package()
    {
        // A copy of the Document Classifier made before duplicates became "Other" still has the Unknown type.
        var builtIn = Library.FindByDocumentType("Unknown")!;
        var copy = Custom("tenant.copy", "Claims Copy", "Unknown");
        var source = new ActiveSchemaPackageSource(Library, new Registry(new SchemaPackageRecord(builtIn), new SchemaPackageRecord(copy)));
        await source.RefreshAsync();
        Assert.Equal(builtIn.SchemaName, source.FindByDocumentType("Unknown")!.SchemaName);
    }

    [Fact]
    public async Task The_Shipped_Document_Classifier_Is_The_Fallback_When_The_Built_In_One_Is_Disabled()
    {
        var builtIn = Library.FindByDocumentType("Unknown")!;
        var disabled = new SchemaPackage(builtIn.Metadata with { Enabled = false }, builtIn.DocumentType, builtIn.SchemaName, builtIn.Schema, builtIn.Classifier,
            builtIn.Documentation, builtIn.Mappings, builtIn.Tests, builtIn.ValidationRules, builtIn.TestAssetFiles, builtIn.ReviewSettings);
        var copy = Custom("tenant.copy", "Claims Copy", "Unknown");
        var source = new ActiveSchemaPackageSource(Library, new Registry(new SchemaPackageRecord(disabled), new SchemaPackageRecord(copy)));
        await source.RefreshAsync();
        var fallback = source.FindByDocumentType("Unknown")!;
        Assert.Equal(SchemaSource.System, fallback.SchemaSource);
        Assert.Equal(builtIn.SchemaName, fallback.SchemaName);
    }

    [Fact]
    public async Task A_Failed_Read_Leaves_The_Previous_Snapshot()
    {
        var registry = new Registry(new SchemaPackageRecord(Custom("tenant.a", "A", "Type A")));
        var source = new ActiveSchemaPackageSource(Library, registry);
        await source.RefreshAsync();
        registry.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.RefreshAsync());
        Assert.NotNull(source.FindByDocumentType("Type A"));
    }
}
