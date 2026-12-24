using BoldIdp.Application;
using BoldIdp.Application.Documents;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Work item 0001: what the document page shows: each line item in its own row, and after approval only what was approved.</summary>
public sealed class DocumentPageValuesTests
{
    private static readonly Guid Tenant = TenantGuard.EnsureTenant((Guid?)null);
    private readonly DocumentContext _document = new() { Id = Guid.NewGuid(), TenantId = Tenant, SchemaName = "Invoice", DisplayFileName = "a.pdf", DocumentType = "Invoice" };

    // Three rows, read from the page top to bottom.
    private readonly List<DocumentExtractionField> _extracted =
    [
        F("InvoiceNo", "INV-1", 10), F("LineItems.Item", "Bolt", 100), F("LineItems.Qty", "1", 101), F("LineItems.Item", "Nut", 120), F("LineItems.Qty", "2", 121),
        F("LineItems.Item", "Washer", 140), F("LineItems.Qty", "3", 141),
    ];

    [Fact]
    public async Task Line_items_stay_in_their_rows_whatever_order_the_table_returns()
    {
        for (var i = 0; i < _extracted.Count; i++) _extracted[i].Position = i;
        Assert.Equal(["Bolt 1", "Nut 2", "Washer 3"], Rows(await ShowAsync(ExtractionFieldOrder.Sort(Shuffled()))));
    }

    [Fact]
    public async Task An_older_document_without_a_review_takes_its_order_from_the_place_on_the_page()
    {
        Assert.Equal(["Bolt 1", "Nut 2", "Washer 3"], Rows(await ShowAsync(ExtractionFieldOrder.Sort(Shuffled()))));
    }

    [Fact]
    public async Task An_older_reviewed_document_takes_its_order_from_the_saved_review()
    {
        foreach (var field in _extracted) field.LocationMetadata = null;
        Assert.Equal(["Bolt 1", "Nut 2", "Washer 3"], Rows(await ShowAsync(Shuffled(), NewReview())));
    }

    [Fact]
    public async Task After_approval_only_the_approved_values_are_shown()
    {
        var review = NewReview();
        var user = Guid.NewGuid();
        var now = DateTime.UtcNow;
        review.AcquireLock(user, TimeSpan.FromMinutes(15), now);
        review.Approve(user, [new FieldChange(_extracted[0].Id, "INV-9"), new FieldChange(_extracted[3].Id, "Hex nut")], null, [], now.AddMinutes(1));

        var shown = await ShowAsync(Shuffled(), review);

        Assert.Equal("INV-9", shown.Single(f => f.FieldName == "InvoiceNo").FieldValue);
        Assert.Equal(["Bolt 1", "Hex nut 2", "Washer 3"], Rows(shown));
        Assert.DoesNotContain(shown, f => f.FieldValue is "INV-1" or "Nut");
        Assert.All(shown, f => Assert.InRange(f.Confidence, 90, 100));
    }

    [Fact]
    public async Task Before_approval_the_extracted_values_are_shown()
    {
        Assert.Equal("INV-1", (await ShowAsync(Shuffled(), NewReview())).Single(f => f.FieldName == "InvoiceNo").FieldValue);
    }

    private static DocumentExtractionField F(string name, string value, int top) => new()
    {
        FieldName = name,
        FieldValue = value,
        Confidence = 95m,
        PageNumber = 1,
        Source = "x",
        ValidationStatus = "Validated",
        LocationMetadata = $$"""{"PageNumber":1,"X":10,"Y":{{top}},"Width":20,"Height":8}""",
    };

    // Not the document order: the second row's item before the first one's, the quantities the other way round.
    private List<DocumentExtractionField> Shuffled() => new[] { 6, 3, 1, 5, 4, 0, 2 }.Select(i => _extracted[i]).ToList();

    private Review NewReview() => Review.Create(Tenant, _document.Id, Guid.NewGuid(), "a.pdf", "Invoice", "Invoice", "1.0", [ReviewReason.ManualReviewRequired],
        _extracted.Select(f => new DocumentExtractionField { Id = f.Id, FieldName = f.FieldName, FieldValue = f.FieldValue, Confidence = 0.95m, PageNumber = 1, Source = "x", ValidationStatus = "Validated" }), DateTime.UtcNow);

    private static string[] Rows(IReadOnlyCollection<ExtractedFieldDto> fields) => fields.Where(f => f.RowIndex is not null).GroupBy(f => f.RowIndex!.Value).OrderBy(g => g.Key)
        .Select(g => string.Join(' ', g.OrderBy(f => f.SchemaPath, StringComparer.Ordinal).Select(f => f.FieldValue))).ToArray();

    private async Task<IReadOnlyCollection<ExtractedFieldDto>> ShowAsync(IEnumerable<DocumentExtractionField> stored, Review? review = null)
    {
        var packages = new InMemorySchemaPackageRepository(new NoSystemPackages());
        var meta = new PackageMetadata(new PackageId("invoice"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow, SchemaSource.TenantDefined, true);
        var schema = new SchemaDefinition("Invoice", "Invoice",
        [
            new FieldDefinition("InvoiceNo", FieldDataType.String, false, null, 1),
            new FieldDefinition("LineItems", FieldDataType.Table, false, null, 2, children: [new FieldDefinition("Item", FieldDataType.String, false, null, 1), new FieldDefinition("Qty", FieldDataType.Number, false, null, 2)]),
        ]);
        await packages.AddAsync(new SchemaPackage(meta, "Invoice", "Invoice", schema, new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(), [], []));
        var reviews = new InMemoryReviewRepository();
        if (review is not null) await reviews.SaveAsync(review);
        var extractions = new Extractions(new DocumentExtraction(_document.Id, "Invoice", "x", "1", 95m, DateTimeOffset.UtcNow, stored.ToList()));
        // Finished with no review is an auto-approved document.
        if (review is null)
        {
            _document.ClassificationConfidence = 0.95m;
            _document.SchemaVersion = "1.0";
            _document.TransitionTo(DocumentStatus.Processing);
            _document.TransitionTo(DocumentStatus.Ready);
            _document.TransitionTo(DocumentStatus.Completed);
        }

        var shown = await new GetDocumentExtractionQueryHandler(new Documents(_document), extractions, reviews, packages).Handle(new GetDocumentExtractionQuery(_document.Id, "viewer", Tenant), default);
        return shown!.Fields;
    }

    private sealed class NoSystemPackages : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private sealed class Documents(DocumentContext item) : IDocumentRepository
    {
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<DocumentContext?>(item);
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>([item]);
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Extractions(DocumentExtraction item) : IDocumentExtractionRepository
    {
        public Task<DocumentExtraction> CreateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DocumentExtraction?> UpdateExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DocumentExtraction?> GetByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default) => Task.FromResult<DocumentExtraction?>(item);
        public Task<int> DeleteByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DocumentExtraction?> GetExtractionAsync(Guid extractionId, CancellationToken cancellationToken = default) => Task.FromResult<DocumentExtraction?>(item);
        public Task<DocumentExtractionField?> GetFieldAsync(Guid extractionId, Guid fieldId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DocumentExtractionField?> UpdateValidationStatusAsync(Guid extractionId, Guid fieldId, string validationStatus, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyCollection<FieldHighlight>> GetHighlightsAsync(Guid documentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
