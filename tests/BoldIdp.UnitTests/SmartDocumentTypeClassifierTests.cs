using BoldIdp.Application.Processing;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SmartDocumentTypeClassifierTests
{
    private static readonly DateTimeOffset Now = new(2026, 2, 3, 4, 5, 6, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubDetector(Func<IReadOnlyList<DetectorTypeDefinition>, DocumentTypeDetection> respond) : IDocumentTypeDetector
    {
        public IReadOnlyList<DetectorTypeDefinition> SeenTypes { get; private set; } = [];

        public DocumentTypeDetection Detect(Stream document, IReadOnlyList<DetectorTypeDefinition> types)
        {
            SeenTypes = types;
            return respond(types);
        }
    }

    private sealed class ListPackageSource(params SchemaPackage[] packages) : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => packages;
        public SchemaPackage? FindByDocumentType(string documentType) => packages.FirstOrDefault(p => string.Equals(p.DocumentType, documentType, StringComparison.OrdinalIgnoreCase));
        public SchemaPackage? FindBySchemaName(string schemaName) => packages.FirstOrDefault(p => string.Equals(p.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase));
    }

    private static SchemaPackage MakePackage(string id, string type, string schema, bool enabled = true, bool autoAssign = true, string[]? keywords = null, ClassificationFieldDefinition[]? fields = null)
    {
        var classifier = new ClassifierDefinition(
            (keywords ?? ["invoice no"]).Select(k => new KeywordDefinition(k)).ToArray(),
            null, null, 0.7, null, null, null, autoAssign,
            fields ?? [new ClassificationFieldDefinition("invoiceNumber", true, ClassificationWeight.High)]);
        return new SchemaPackage(
            new PackageMetadata(new PackageId("p." + id), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), Now, Now, SchemaSource.System, enabled),
            type, schema, new SchemaDefinition(schema, type, Array.Empty<FieldDefinition>()), classifier, new SchemaDocumentation());
    }

    private static SmartDocumentTypeClassifier Classifier(ISchemaPackageSource source, IDocumentTypeDetector detector, double minConfidence = 0.5) =>
        new(source, detector, Options.Create(new ClassificationOptions { MinConfidence = minConfidence }), new FixedClock(Now));

    [Fact]
    public void Pushes_Enabled_Packages_Keywords_And_Enabled_Fields_To_Detector()
    {
        var active = MakePackage("p1", "Invoice", "Invoice Processing", enabled: true, keywords: ["bill to"], fields:
        [
            new ClassificationFieldDefinition("invoiceNumber", enabled: true),
            new ClassificationFieldDefinition("dueDate", enabled: false)
        ]);
        var disabled = MakePackage("p2", "Receipt", "Receipt Processing", enabled: false, keywords: ["merchant"], fields: []);
        var detector = new StubDetector(_ => new DocumentTypeDetection("Invoice", 0.85, new Dictionary<string, double> { ["Invoice"] = 0.85 }));

        var result = Classifier(new ListPackageSource(active, disabled), detector).Classify(new MemoryStream([1, 2, 3]));

        Assert.NotNull(result);
        Assert.Equal("Invoice", result!.DocumentType);
        Assert.Equal("Invoice Processing", result.MatchedSchema);
        Assert.Equal(0.85m, result.ClassificationConfidence);

        var invoice = Assert.Single(detector.SeenTypes);
        Assert.Equal("Invoice", invoice.TypeName);
        Assert.Contains("bill to", invoice.Keywords);
        Assert.Contains("invoice number", invoice.Keywords);
        Assert.DoesNotContain("due date", invoice.Keywords);
    }

    [Fact]
    public void Maps_IDDocument_To_ID_Card()
    {
        var pkg = MakePackage("id", "ID Card", "Identity Documents", keywords: ["passport no"]);
        var detector = new StubDetector(_ => new DocumentTypeDetection("IDDocument", 0.8, new Dictionary<string, double> { ["IDDocument"] = 0.8 }));

        var result = Classifier(new ListPackageSource(pkg), detector).Classify(new MemoryStream([1]));

        Assert.NotNull(result);
        Assert.Equal("ID Card", result!.DocumentType);
        Assert.Equal("Identity Documents", result.MatchedSchema);
        Assert.Equal("IDDocument", Assert.Single(detector.SeenTypes).TypeName);
    }

    [Fact]
    public void Keeps_Detector_Only_Type_With_Fallback_Schema()
    {
        var detector = new StubDetector(_ => new DocumentTypeDetection("Contract", 0.78, new Dictionary<string, double> { ["Contract"] = 0.78 }));

        var result = Classifier(new ListPackageSource(MakePackage("inv", "Invoice", "Invoice Processing")), detector).Classify(new MemoryStream([1]));

        Assert.NotNull(result);
        Assert.Equal("Contract", result!.DocumentType);
        Assert.Equal("Document Classifier", result.MatchedSchema);
    }

    [Fact]
    public void Returns_Null_For_Unknown_Or_Below_MinConfidence_So_Text_Engine_Runs()
    {
        var source = new ListPackageSource(MakePackage("inv", "Invoice", "Invoice Processing"));

        var unknown = Classifier(source, new StubDetector(_ => new DocumentTypeDetection("Unknown", 0.0, new Dictionary<string, double>()))).Classify(new MemoryStream([1]));
        var low = Classifier(source, new StubDetector(_ => new DocumentTypeDetection("Invoice", 0.4, new Dictionary<string, double> { ["Invoice"] = 0.4 })), minConfidence: 0.5).Classify(new MemoryStream([1]));

        Assert.Null(unknown);
        Assert.Null(low);
    }
}
