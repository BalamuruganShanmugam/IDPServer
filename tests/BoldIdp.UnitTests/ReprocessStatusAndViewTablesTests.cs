using BoldIdp.Application.Documents;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// A document being reprocessed is listed as reprocessing whatever sent it back; the document view lays tables out like review
/// (same rows) and mirrors the current review after a reprocess.
/// </summary>
public sealed class ReprocessStatusAndViewTablesTests
{
    private sealed class Documents : BoldIdp.Domain.IDocumentRepository
    {
        public readonly Dictionary<Guid, DocumentContext> Items = new();
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Items.GetValueOrDefault(id));
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>(Items.Values.ToList());
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) { Items[document.Id] = document; return Task.CompletedTask; }
    }

    private sealed class Extractions : IDocumentExtractionRepository
    {
        public DocumentExtraction? Item;
        public Task<DocumentExtraction> CreateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default) => Task.FromResult(Item = extraction);
        public Task<DocumentExtraction?> UpdateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default) => Task.FromResult<DocumentExtraction?>(Item = extraction);
        public Task<DocumentExtraction?> GetByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default) => Task.FromResult(Item);
        public Task<DocumentExtraction?> GetExtractionAsync(Guid extractionId, CancellationToken cancellationToken = default) => Task.FromResult(Item);
        public Task<DocumentExtractionField?> GetFieldAsync(Guid extractionId, Guid fieldId, CancellationToken cancellationToken = default) => Task.FromResult<DocumentExtractionField?>(null);
        public Task<DocumentExtractionField?> UpdateValidationStatusAsync(Guid extractionId, Guid fieldId, string validationStatus, CancellationToken cancellationToken = default) => Task.FromResult<DocumentExtractionField?>(null);
        public Task<IReadOnlyCollection<FieldHighlight>> GetHighlightsAsync(Guid documentId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<FieldHighlight>>([]);
    }

    private sealed class NoSystemPackages : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private static DocumentContext Processing(params string[] actions)
    {
        var document = new DocumentContext { Id = Guid.NewGuid(), SchemaName = "Invoice", DisplayFileName = "a.pdf" };
        document.TransitionTo(DocumentStatus.Processing);
        foreach (var action in actions)
            document.AddAudit(action, metadata: action == HistoryEventTypes.ReprocessRequested ? new Dictionary<string, string> { ["reason"] = Review.ManualReprocessReason } : null);
        return document;
    }

    [Fact]
    public async Task Any_document_sent_back_for_processing_is_listed_as_reprocessing_until_it_finishes()
    {
        var documents = new Documents();
        var manual = Processing(HistoryEventTypes.ProcessingCompleted, HistoryEventTypes.ReprocessRequested, HistoryEventTypes.ProcessingStarted);
        var finished = Processing(HistoryEventTypes.ReprocessRequested, HistoryEventTypes.ProcessingCompleted);
        var firstUpload = Processing(HistoryEventTypes.ProcessingStarted);
        foreach (var d in new[] { manual, finished, firstUpload }) await documents.UpsertAsync(d);
        var service = new SchemaChangeService(new InMemorySchemaPackageRepository(new NoSystemPackages()), null!, new InMemoryReviewRepository(), null!, null!, documents);

        var listed = await service.ReprocessingAsync(null, default);

        var only = Assert.Single(listed);
        Assert.Equal(manual.Id, only.DocumentId);
        Assert.Equal(Review.ManualReprocessReason, only.Reason);
        Assert.Empty(await service.ReprocessingAsync("Receipt", default));
        Assert.Single(await service.ReprocessingAsync("invoice", default));
    }

    [Fact]
    public async Task The_document_view_lays_table_rows_out_like_review_using_the_current_review()
    {
        var packages = new InMemorySchemaPackageRepository(new NoSystemPackages());
        var meta = new PackageMetadata(new PackageId("invoice"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow, SchemaSource.TenantDefined, true);
        var schema = new SchemaDefinition("Invoice", "Invoice",
        [
            new FieldDefinition("InvoiceNo", FieldDataType.String, false, null, 1),
            new FieldDefinition("LineItems", FieldDataType.Table, false, null, 2, children:
            [
                new FieldDefinition("Qty", FieldDataType.Number, false, null, 1),
                new FieldDefinition("Amount", FieldDataType.Number, false, null, 2),
            ]),
        ]);
        await packages.AddAsync(new SchemaPackage(meta, "Invoice", "Invoice", schema, new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(), [], []));

        var tenant = BoldIdp.Application.TenantGuard.EnsureTenant((Guid?)null);
        var document = new DocumentContext { Id = Guid.NewGuid(), TenantId = tenant, SchemaName = "Invoice", DisplayFileName = "a.pdf" };
        var documents = new Documents();
        await documents.UpsertAsync(document);
        DocumentExtractionField F(string name, string value) => new() { FieldName = name, FieldValue = value, Confidence = 95m, Source = "x", ValidationStatus = "Validated" };
        // Three rows stored with the same names (no "(n)"), as schema matching leaves them.
        var fields = new List<DocumentExtractionField> { F("InvoiceNo", "INV-1") };
        for (var i = 1; i <= 3; i++) { fields.Add(F("LineItems.Qty", $"{i}")); fields.Add(F("LineItems.Amount", $"{i * 10}")); }
        var extractions = new Extractions { Item = new DocumentExtraction(document.Id, "Invoice", "x", "1", 95m, DateTimeOffset.UtcNow, fields) };

        var reviews = new InMemoryReviewRepository();
        // An older replaced review from before a reprocess, with other field ids, must not decide what is shown.
        var old = Review.Create(tenant, document.Id, Guid.NewGuid(), "a.pdf", "Invoice", "Invoice", "1.0", [ReviewReason.ManualReviewRequired], [F("InvoiceNo", "OLD")], DateTime.UtcNow.AddHours(-1));
        old.CloseForReprocess(false, "reprocessed", DateTime.UtcNow.AddMinutes(-30));
        await reviews.SaveAsync(old);
        await reviews.SaveAsync(Review.Create(tenant, document.Id, Guid.NewGuid(), "a.pdf", "Invoice", "Invoice", "1.0", [ReviewReason.ManualReviewRequired], fields, DateTime.UtcNow));

        var dto = (await new GetDocumentExtractionQueryHandler(documents, extractions, reviews, packages).Handle(new GetDocumentExtractionQuery(document.Id, "viewer", tenant), default))!;

        Assert.Equal(7, dto.Fields.Count);
        Assert.Equal([1, 2, 3], dto.Fields.Where(f => f.SchemaPath == "LineItems.Qty").Select(f => f.RowIndex!.Value).OrderBy(n => n));
        Assert.Equal([1, 2, 3], dto.Fields.Where(f => f.SchemaPath == "LineItems.Amount").Select(f => f.RowIndex!.Value).OrderBy(n => n));
        var invoiceNo = dto.Fields.Single(f => f.FieldName == "InvoiceNo");
        Assert.Equal("InvoiceNo", invoiceNo.SchemaPath);
        Assert.Null(invoiceNo.RowIndex);
    }

    // A document approved automatically has no review; one reprocessed and then approved has only replaced reviews (possibly of another
    // schema). Its document view shows the fields of its own schema, by the same rules as review, instead of nothing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_finished_document_without_an_active_review_shows_the_fields_of_its_own_schema(bool hasReplacedReview)
    {
        var packages = new InMemorySchemaPackageRepository(new NoSystemPackages());
        var meta = new PackageMetadata(new PackageId("contract"), new PackageVersion("1.0.0"), new SchemaVersion("1.1"), DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow, SchemaSource.TenantDefined, true);
        var schema = new SchemaDefinition("Contract", "Other",
        [
            new FieldDefinition("EffectiveDate", FieldDataType.Date, false, null, 1),
            new FieldDefinition("Customer", FieldDataType.String, false, null, 2),
            new FieldDefinition("CustomerEntityType", FieldDataType.String, false, null, 3),
        ]);
        await packages.AddAsync(new SchemaPackage(meta, "Other", "Contract", schema, new ClassifierDefinition(null, null, null, 0.5, null, null), new SchemaDocumentation(), [], []));

        var tenant = BoldIdp.Application.TenantGuard.EnsureTenant((Guid?)null);
        // Ready needs the classification result (type, confidence, schema version), as an auto-approved document has.
        var document = new DocumentContext
        {
            Id = Guid.NewGuid(),
            TenantId = tenant,
            SchemaName = "Contract",
            DisplayFileName = "Contract.pdf",
            DocumentType = "Other",
            ClassificationConfidence = 0.95m,
            SchemaVersion = "1.1"
        };
        document.TransitionTo(DocumentStatus.Processing);
        document.TransitionTo(DocumentStatus.Ready);
        document.TransitionTo(DocumentStatus.Completed);
        var documents = new Documents();
        await documents.UpsertAsync(document);
        DocumentExtractionField F(string name, string value) => new() { FieldName = name, FieldValue = value, Confidence = 98m, Source = "x", ValidationStatus = "Validated" };
        var fields = new List<DocumentExtractionField>
        {
            F("EffectiveDate", "September 01, 2026"), F("Customer", "Acme Corporation"), F("CustomerEntityType", "Delaware Corporation"),
            F("Vendor", "Global Tech Services, Inc."),
        };
        var extractions = new Extractions { Item = new DocumentExtraction(document.Id, "Other", "x", "1", 98m, DateTimeOffset.UtcNow, fields) };

        var reviews = new InMemoryReviewRepository();
        if (hasReplacedReview)
        {
            var old = Review.Create(tenant, document.Id, Guid.NewGuid(), "Contract.pdf", "Unknown", "Document Classifier", "1.0", [ReviewReason.ManualReviewRequired], [F("DetectedType", "")], DateTime.UtcNow.AddHours(-1));
            old.CloseForReprocess(false, "reprocessed", DateTime.UtcNow.AddMinutes(-30));
            await reviews.SaveAsync(old);
        }

        var dto = (await new GetDocumentExtractionQueryHandler(documents, extractions, reviews, packages).Handle(new GetDocumentExtractionQuery(document.Id, "viewer", tenant), default))!;

        Assert.Equal(["Customer", "CustomerEntityType", "EffectiveDate"], dto.Fields.Select(f => f.FieldName).OrderBy(n => n, StringComparer.Ordinal));
        Assert.All(dto.Fields, f => Assert.Equal(f.FieldName, f.SchemaPath));
    }

    [Fact]
    public async Task A_document_still_processing_with_no_review_shows_nothing_as_before()
    {
        var packages = new InMemorySchemaPackageRepository(new NoSystemPackages());
        var tenant = BoldIdp.Application.TenantGuard.EnsureTenant((Guid?)null);
        var document = new DocumentContext { Id = Guid.NewGuid(), TenantId = tenant, SchemaName = "Contract", DisplayFileName = "Contract.pdf" };
        document.TransitionTo(DocumentStatus.Processing);
        var documents = new Documents();
        await documents.UpsertAsync(document);
        var extractions = new Extractions
        {
            Item = new DocumentExtraction(document.Id, "Other", "x", "1", 98m, DateTimeOffset.UtcNow,
            [new DocumentExtractionField { FieldName = "Customer", FieldValue = "Acme Corporation", Confidence = 98m, Source = "x" }])
        };

        var dto = (await new GetDocumentExtractionQueryHandler(documents, extractions, new InMemoryReviewRepository(), packages).Handle(new GetDocumentExtractionQuery(document.Id, "viewer", tenant), default))!;

        Assert.Empty(dto.Fields);
    }
}
