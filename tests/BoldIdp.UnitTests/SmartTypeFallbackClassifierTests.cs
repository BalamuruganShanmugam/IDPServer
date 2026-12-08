using BoldIdp.Application.Processing;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SmartTypeFallbackClassifierTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubSource(params SchemaPackage[] packages) : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => packages;
        public SchemaPackage? FindByDocumentType(string t) => packages.FirstOrDefault(p => p.DocumentType == t);
        public SchemaPackage? FindBySchemaName(string n) => packages.FirstOrDefault(p => p.SchemaName == n);
    }

    private sealed class StubDetector(string? result) : ISmartDocumentTypeDetector
    {
        public string? Detect(byte[] content) => result;
    }

    private static SchemaPackage Pkg(string type, string schema, string[] keywords, string[] fields, bool autoAssign = true, bool enabled = true) =>
        new(new PackageMetadata(new PackageId("p." + type), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), Now, Now, SchemaSource.System, enabled),
            type, schema, new SchemaDefinition(schema, type, Array.Empty<FieldDefinition>()),
            new ClassifierDefinition(keywords.Select(k => new KeywordDefinition(k)).ToArray(), null, null, 0.7, null, null, null, autoAssign,
                fields.Select(f => new ClassificationFieldDefinition(f)).ToArray()),
            new SchemaDocumentation());

    private static SmartTypeFallbackClassifier Classifier(StubDetector detector, params SchemaPackage[] packages) =>
        new(new StubSource(packages), detector, new FixedClock(Now));

    [Fact]
    public void Built_In_Type_With_A_Package_Is_Returned_With_Its_Schema_And_Fixed_Confidence()
    {
        var invoice = Pkg("Invoice", "Invoice Processing", ["invoice"], []);
        var r = Classifier(new StubDetector("Invoice"), invoice).TryClassify([1]);
        Assert.NotNull(r);
        Assert.Equal("Invoice", r!.DocumentType);
        Assert.Equal("Invoice Processing", r.MatchedSchema);
        Assert.Equal(0.5m, r.ClassificationConfidence);
    }

    [Fact]
    public void Unknown_Or_Non_Built_In_Result_Stays_Unknown()
    {
        var invoice = Pkg("Invoice", "Invoice Processing", ["invoice"], []);
        Assert.Null(Classifier(new StubDetector(null), invoice).TryClassify([1]));
        Assert.Null(Classifier(new StubDetector("PurchaseOrder"), invoice).TryClassify([1]));
    }

    [Fact]
    public void Built_In_Type_Without_An_Enabled_Package_Stays_Unknown()
    {
        var disabled = Pkg("Invoice", "Invoice Processing", ["invoice"], [], enabled: false);
        Assert.Null(Classifier(new StubDetector("Invoice"), disabled).TryClassify([1]));
        Assert.Null(Classifier(new StubDetector("Invoice")).TryClassify([1]));
    }

    [Fact]
    public void Auto_Assign_Off_Uses_The_Default_Schema()
    {
        var invoice = Pkg("Invoice", "Invoice Processing", ["invoice"], [], autoAssign: false);
        var r = Classifier(new StubDetector("Invoice"), invoice).TryClassify([1]);
        Assert.Equal("Document Classifier", r!.MatchedSchema);
    }
}
