using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Saving a schema asks for confirmation when a field is renamed, and a confirmed save goes through.</summary>
public sealed class SaveArtifactBreakingChangeTests
{
    private sealed class EmptySource : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private static FieldDefinition Field(string name, int order) => new(name, FieldDataType.String, false, null, order, name);

    private static async Task<(SaveArtifactCommandHandler Handler, string Id, string Version)> NewPackageAsync(bool processedDocument = true)
    {
        var repo = new InMemorySchemaPackageRepository(new EmptySource());
        var created = await new CreateBlankPackageCommandHandler(repo, TimeProvider.System, new GuidPackageIdGenerator())
            .Handle(new CreateBlankPackageCommand(new CreateBlankPackageRequest("Statements", null, "Statement", null), true), default);
        Assert.Equal(SchemaPackageOutcome.Success, created.Outcome);
        var documents = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        if (processedDocument) await documents.UpsertAsync(new BoldIdp.Domain.DocumentContext { Id = Guid.NewGuid(), SchemaName = "Statements" });
        return (new SaveArtifactCommandHandler(repo, TimeProvider.System, documents: documents), created.Package!.Summary.Id, created.Package.Summary.PackageVersion);
    }

    private static SaveArtifactCommand Save(string id, string version, bool confirm, params FieldDefinition[] fields) =>
        new(id, version, new SchemaArtifactChange(new SchemaDefinition("Statements", "Statement", fields)), true, confirm);

    [Fact]
    public async Task Adding_A_Field_Needs_No_Confirmation()
    {
        var (handler, id, version) = await NewPackageAsync();
        var result = await handler.Handle(Save(id, version, false, Field("DocumentNumber", 1), Field("Total", 2)), default);
        Assert.Equal(SchemaPackageOutcome.Success, result.Outcome);
    }

    [Fact]
    public async Task Two_Fields_With_The_Same_Name_Are_Refused()
    {
        var (handler, id, version) = await NewPackageAsync();
        var result = await handler.Handle(Save(id, version, true, Field("DocumentNumber", 1), Field("documentnumber", 2)), default);
        Assert.Equal(SchemaPackageOutcome.Invalid, result.Outcome);
        Assert.Contains("Duplicate field name: DocumentNumber", result.Errors);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(49, false)]
    [InlineData(50, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public async Task A_Confidence_Threshold_Outside_50_To_100_Is_Refused_Also_On_A_Column(int threshold, bool saved)
    {
        var limited = new FieldDefinition("Total", FieldDataType.Number, true, null, 2, confidenceThreshold: threshold);
        var table = new FieldDefinition("Items", FieldDataType.Table, false, null, 2, children: [limited]);
        foreach (var field in new[] { limited, table })
        {
            var (handler, id, version) = await NewPackageAsync();
            var result = await handler.Handle(Save(id, version, false, Field("DocumentNumber", 1), field), default);
            Assert.Equal(saved ? SchemaPackageOutcome.Success : SchemaPackageOutcome.Invalid, result.Outcome);
            if (!saved) Assert.Contains("Confidence threshold for Total must be between 50 and 100.", result.Errors);
        }
    }

    [Fact]
    public async Task A_Renamed_Field_Is_Refused_Until_Confirmed()
    {
        var (handler, id, version) = await NewPackageAsync();
        var refused = await handler.Handle(Save(id, version, false, Field("StatementNumber", 1)), default);
        Assert.Equal(SchemaPackageOutcome.BreakingChange, refused.Outcome);
        Assert.Equal(["Renamed: DocumentNumber to StatementNumber"], refused.Errors);

        var confirmed = await handler.Handle(Save(id, version, true, Field("StatementNumber", 1)), default);
        Assert.Equal(SchemaPackageOutcome.Success, confirmed.Outcome);
    }

    [Fact]
    public async Task A_Renamed_Field_Needs_No_Confirmation_When_No_Document_Was_Processed()
    {
        var (handler, id, version) = await NewPackageAsync(processedDocument: false);
        var result = await handler.Handle(Save(id, version, false, Field("StatementNumber", 1)), default);
        Assert.Equal(SchemaPackageOutcome.Success, result.Outcome);
    }
}
