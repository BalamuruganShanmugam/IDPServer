using BoldIdp.Application.Processing;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class DocumentSchemaResolverTests
{
    private static ISchemaResolver Create(ISchemaMatchEngine? engine = null) =>
        new DocumentSchemaResolver(engine ?? new StaticSchemaMatchEngine(new SystemSchemaPackageLibrary()));

    [Theory]
    [InlineData("Invoice", "Invoice Processing")]
    [InlineData("Purchase Order", "Purchase Orders")]
    [InlineData("Bank Statement", "Bank Statements")]
    [InlineData("Receipt", "Receipt Processing")]
    [InlineData("Tax Document", "Tax Processing")]
    [InlineData("ID Card", "Identity Documents")]
    [InlineData("Passport", "Passport Processing")]
    [InlineData("Unknown", "Document Classifier")]
    public void Resolves_Every_Table_Row_With_System_1_0_Metadata(string type, string schema)
    {
        var m = Create().Resolve(type);
        Assert.Equal(schema, m.SchemaName);
        Assert.Equal("1.0", m.SchemaVersion.ToString());
        Assert.Equal(SchemaSource.System, m.SchemaSource);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Unknown")]
    [InlineData("Insurance Claim")]
    public void Null_Empty_Whitespace_Unknown_And_Unsupported_Resolve_To_Document_Classifier(string? type)
    {
        var m = Create().Resolve(type);
        Assert.Equal("Document Classifier", m.SchemaName);
        Assert.Equal("1.0", m.SchemaVersion.ToString());
        Assert.Equal(SchemaSource.System, m.SchemaSource);
    }

    [Fact]
    public void Matching_Is_Case_Insensitive()
    {
        var r = Create();
        Assert.Equal(r.Resolve("Invoice"), r.Resolve("invoice"));
        Assert.Equal(r.Resolve("Invoice"), r.Resolve("INVOICE"));
        Assert.Equal("Invoice Processing", r.Resolve(" invoice ").SchemaName);
    }

    [Fact]
    public void Static_Engine_Scores_Mapped_Type_1_And_Fallback_0()
    {
        var e = new StaticSchemaMatchEngine(new SystemSchemaPackageLibrary());
        Assert.Equal(1.0, e.Match("Receipt").Score);
        Assert.Equal(0.0, e.Match("Nope").Score);
    }

    [Fact]
    public void Disabled_Package_Falls_Through_To_Document_Classifier()
    {
        var lib = new SystemSchemaPackageLibrary();
        var invoice = lib.FindByDocumentType("Invoice")!;
        var source = new DisabledSource(lib, invoice);
        Assert.Equal("Document Classifier", new DocumentSchemaResolver(new StaticSchemaMatchEngine(source)).Resolve("Invoice").SchemaName);
    }

    [Fact]
    public void Resolver_Callers_Are_Unchanged_When_The_Engine_Is_Replaced()
    {
        ISchemaResolver resolver = Create(new FakeEngine());
        var m = resolver.Resolve("anything");
        Assert.Equal("Fake Schema", m.SchemaName);
    }

    [Fact]
    public void Static_Mapping_Equals_System_Library()
    {
        var lib = new SystemSchemaPackageLibrary();
        var r = Create();
        foreach (var p in lib.GetAll())
            Assert.Equal(p.ToSchemaMetadata(), r.Resolve(p.DocumentType));
    }

    private sealed class FakeEngine : ISchemaMatchEngine
    {
        public SchemaMatch Match(string? documentType) =>
            new(new SchemaMetadata("Fake Schema", new SchemaVersion("2.0"), SchemaSource.Imported), 0.5);
    }

    private sealed class DisabledSource(ISchemaPackageSource inner, SchemaPackage disabled) : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => inner.GetAll();
        public SchemaPackage? FindBySchemaName(string n) => inner.FindBySchemaName(n);
        public SchemaPackage? FindByDocumentType(string t) =>
            string.Equals(t, disabled.DocumentType, StringComparison.OrdinalIgnoreCase) ? DisabledCopy() : inner.FindByDocumentType(t);
        private SchemaPackage DisabledCopy() => new(disabled.Metadata with { Enabled = false }, disabled.DocumentType, disabled.SchemaName,
            disabled.Schema, disabled.Classifier, disabled.Documentation, disabled.Mappings, disabled.Tests);
    }
}
