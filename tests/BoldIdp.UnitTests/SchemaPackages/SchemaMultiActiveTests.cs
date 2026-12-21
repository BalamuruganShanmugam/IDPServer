using BoldIdp.Application.Processing;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests.SchemaPackages;

public sealed class SchemaMultiActiveTests
{
    private sealed class TwoInvoiceSource(SchemaPackage system, SchemaPackage custom) : ISchemaPackageSource
    {
        private readonly SystemSchemaPackageLibrary _library = new();
        public IReadOnlyList<SchemaPackage> GetAll() => [system, custom, .. _library.GetAll().Where(p => p.DocumentType != system.DocumentType)];
        public SchemaPackage? FindByDocumentType(string documentType) => GetAll().FirstOrDefault(p => string.Equals(p.DocumentType, documentType, StringComparison.OrdinalIgnoreCase));
        public SchemaPackage? FindBySchemaName(string schemaName) => GetAll().FirstOrDefault(p => string.Equals(p.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Matched_Schema_Is_Used_Before_The_Document_Type_When_Two_Schemas_Share_A_Type()
    {
        var system = new SystemSchemaPackageLibrary().FindByDocumentType("Invoice")!;
        var custom = new SchemaPackage(system.Metadata, system.DocumentType, "Custom Invoice", system.Schema, system.Classifier, system.Documentation);
        var resolver = new DocumentSchemaResolver(new StaticSchemaMatchEngine(new TwoInvoiceSource(system, custom)));

        Assert.Equal("Custom Invoice", resolver.Resolve("Invoice", "Custom Invoice").SchemaName);
        Assert.Equal(system.SchemaName, resolver.Resolve("Invoice", null).SchemaName);
        Assert.Equal(system.SchemaName, resolver.Resolve("Invoice", "No Such Schema").SchemaName);
    }
}
