using BoldIdp.Application.Documents;
using BoldIdp.Application.MappingProfiles;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ClassificationPersistenceTests
{
    private static DocumentContext Doc(string fileName, string contentType, string? hint = null) =>
        new(Guid.NewGuid(), fileName, contentType, 10, "Upload", hint, "u", fileName, 1, ProcessingStage.Queued);

    [Theory]
    [InlineData("invoice.pdf", "application/pdf", "Invoice")]
    [InlineData("passport.jpg", "image/jpeg", "Passport")]
    public void Mapping_Returns_Null_For_Unprocessed_Document_Without_FileName_Extension_Or_ContentType_Fallback(string name, string type, string hint)
    {
        var document = Doc(name, type, hint);
        Assert.Null(DocumentMappingProfile.ToRepositoryDto(document).DocumentType);
        Assert.Null(DocumentMappingProfile.ToSummaryDto(document).DocumentType);
    }

    [Fact]
    public void Mapping_Returns_Persisted_DocumentType_Regardless_Of_File_Metadata()
    {
        var document = Doc("passport.jpg", "image/jpeg", "Passport");
        document.DocumentType = "Invoice";
        Assert.Equal("Invoice", DocumentMappingProfile.ToRepositoryDto(document).DocumentType);
        Assert.Equal("Invoice", DocumentMappingProfile.ToSummaryDto(document).DocumentType);
    }

    [Fact]
    public void Mapping_Uses_Persisted_ClassificationConfidence_For_Read_Models()
    {
        var document = Doc("a.pdf", "application/pdf");
        document.DocumentType = "Receipt";
        document.ClassificationConfidence = 0.5m;
        document.SourceDocumentType = "Invoice";
        document.ClassificationResult = new ClassificationResult(document.Id, "Receipt", 0.9m, "m", "1", "Completed", new[] { "Receipt" })
        {
            ClassificationConfidence = 0.9m
        };

        Assert.Equal(0.5m, DocumentMappingProfile.ToRepositoryDto(document).ClassificationConfidence);
        Assert.Equal(0.5m, DocumentMappingProfile.ToSummaryDto(document).ClassificationConfidence);
        Assert.Equal(0.5d, DocumentMappingProfile.ToClassificationSummaryDto(document).Confidence);
        Assert.Equal(0.5d, DocumentMappingProfile.ToReviewDto(document).ClassificationConfidence);
    }

    [Fact]
    public void Mapping_Does_Not_Derive_ClassificationConfidence_From_SourceDocumentType_Or_Result()
    {
        var document = Doc("a.pdf", "application/pdf");
        document.SourceDocumentType = "Invoice";
        document.DocumentType = "Receipt";
        document.ClassificationResult = new ClassificationResult(document.Id, "Receipt", 0.9m, "m", "1", "Completed", new[] { "Receipt" })
        {
            ClassificationConfidence = 0.9m
        };

        Assert.Equal(0m, DocumentMappingProfile.ToRepositoryDto(document).ClassificationConfidence ?? 0m);
        Assert.Equal(0d, DocumentMappingProfile.ToClassificationSummaryDto(document).Confidence);
    }

    [Fact]
    public void Mapping_Returns_Zero_When_ClassificationConfidence_Is_Null()
    {
        var document = Doc("a.pdf", "application/pdf");
        document.DocumentType = "Receipt";
        document.ClassificationResult = new ClassificationResult(document.Id, "Receipt", 0.9m, "m", "1", "Completed", new[] { "Receipt" });

        Assert.Equal(0m, DocumentMappingProfile.ToRepositoryDto(document).ClassificationConfidence ?? 0m);
        Assert.Equal(0d, DocumentMappingProfile.ToClassificationSummaryDto(document).Confidence);
        Assert.Equal(0d, DocumentMappingProfile.ToReviewDto(document).ClassificationConfidence);
    }

    [Fact]
    public async Task Override_Persists_Type_ManualOverride_Source_Confidence_One_And_History()
    {
        var document = Doc("invoice.pdf", "application/pdf", "Invoice");
        document.DocumentType = "Invoice";
        document.ClassificationConfidence = 0.7m;
        document.ClassificationSource = "Engine";
        var repo = new Repo(document);
        var handler = new OverrideDocumentClassificationCommandHandler(repo, Resolver());
        document.SchemaName = "Invoice Processing";

        var dto = await handler.Handle(new OverrideDocumentClassificationCommand(document.Id, "Passport", "wrong", document.TenantId), default);

        var saved = (await repo.GetByIdAsync(document.Id))!;
        Assert.Equal("Passport", saved.DocumentType);
        Assert.Equal("Passport Processing", saved.SchemaName);
        Assert.Equal("1.0", saved.SchemaVersion);
        Assert.Equal("System", saved.SchemaSource);
        Assert.Equal(1.0m, saved.ClassificationConfidence);
        Assert.Equal("ManualOverride", saved.ClassificationSource);
        Assert.NotNull(saved.ClassificationTimestamp);
        Assert.Equal("Passport", dto!.DocumentType);
        Assert.Single(saved.AuditTrail, a => a.Action == HistoryEventTypes.ClassificationOverridden);
    }

    [Fact]
    public async Task Override_History_Has_Old_And_New_Type_And_Schema()
    {
        var document = Doc("invoice.pdf", "application/pdf", "Invoice");
        document.DocumentType = "Invoice";
        document.SchemaName = "Invoice Processing";
        var handler = new OverrideDocumentClassificationCommandHandler(new Repo(document), Resolver());

        await handler.Handle(new OverrideDocumentClassificationCommand(document.Id, "Passport", "wrong", document.TenantId), default);

        var meta = document.AuditTrail.Single(a => a.Action == HistoryEventTypes.ClassificationOverridden).Metadata;
        Assert.Equal("Invoice", meta["oldDocumentType"]);
        Assert.Equal("Passport", meta["newDocumentType"]);
        Assert.Equal("Invoice Processing", meta["oldSchemaName"]);
        Assert.Equal("Passport Processing", meta["newSchemaName"]);
    }

    private static BoldIdp.Application.Processing.ISchemaResolver Resolver() =>
        new BoldIdp.Application.Processing.DocumentSchemaResolver(new BoldIdp.Application.Processing.StaticSchemaMatchEngine(new BoldIdp.Application.SchemaPackages.SystemSchemaPackageLibrary()));

    [Fact]
    public void Mapping_Schema_And_SchemaName_Are_The_Persisted_Value_And_Never_Upload_Hint_Or_DocumentType()
    {
        var document = Doc("a.pdf", "application/pdf", "Passport");
        document.DocumentType = "Invoice";
        Assert.Null(DocumentMappingProfile.ToRepositoryDto(document).Schema);
        Assert.Null(DocumentMappingProfile.ToRepositoryDto(document).SchemaName);

        document.SchemaName = "Invoice Processing";
        var dto = DocumentMappingProfile.ToRepositoryDto(document);
        Assert.Equal("Invoice Processing", dto.Schema);
        Assert.Equal(dto.SchemaName, dto.Schema);
    }

    private sealed class Repo : IDocumentRepository
    {
        private readonly Dictionary<Guid, DocumentContext> _d = new();
        public Repo(DocumentContext d) => _d[d.Id] = d;
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) { _d.TryGetValue(id, out var x); return Task.FromResult(x); }
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>(_d.Values.ToArray());
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) { _d[document.Id] = document; return Task.CompletedTask; }
    }
}
