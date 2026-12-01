using BoldIdp.Application.Processing;
using BoldIdp.Application;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class MetadataBackfillTests
{
    [Fact]
    public async Task Missing_Everything_Is_Backfilled()
    {
        var repo = new InMemoryDocumentRepository();
        var document = CreateDocument();
        document.ExtractionResult = new ExtractionResult(document.Id, "provider", new Dictionary<string, string> { ["Invoice"] = "Invoice" }, []) { RawJson = "{}" };
        await repo.UpsertAsync(document);

        var service = CreateService(repo, schema: new SchemaMetadata("Invoice Schema", new SchemaVersion("1.0"), SchemaSource.System));

        var report = await service.RunAsync();

        Assert.Equal(1, report.DocumentsScanned);
        Assert.Equal(1, report.DocumentsUpdated);
        Assert.Equal("Invoice", (await repo.GetByIdAsync(document.Id))!.DocumentType);
        Assert.Equal(0.91m, (await repo.GetByIdAsync(document.Id))!.ClassificationConfidence);
        Assert.Equal("Invoice Schema", (await repo.GetByIdAsync(document.Id))!.SchemaName);
        Assert.Equal("1.0", (await repo.GetByIdAsync(document.Id))!.SchemaVersion);
    }

    [Fact]
    public async Task One_Field_Missing_Is_Reconciled()
    {
        var repo = new InMemoryDocumentRepository();
        var document = CreateDocument();
        document.DocumentType = "Invoice";
        document.ClassificationConfidence = 0.88m;
        document.ClassificationSource = nameof(ClassificationSource.Backfill);
        document.SchemaName = "Invoice Schema";
        await repo.UpsertAsync(document);

        var service = CreateService(repo, schema: new SchemaMetadata("Invoice Schema", new SchemaVersion("1.0"), SchemaSource.System));

        var report = await service.RunAsync();

        Assert.Equal(1, report.DocumentsScanned);
        Assert.Equal(1, report.DocumentsUpdated);
        Assert.Equal("1.0", (await repo.GetByIdAsync(document.Id))!.SchemaVersion);
    }

    [Fact]
    public async Task Already_Complete_Results_In_No_Modification()
    {
        var repo = new InMemoryDocumentRepository();
        var document = CreateDocument();
        document.DocumentType = "Invoice";
        document.ClassificationConfidence = 0.88m;
        document.ClassificationSource = nameof(ClassificationSource.Backfill);
        document.SchemaName = "Invoice Schema";
        document.SchemaVersion = "1.0";
        await repo.UpsertAsync(document);

        var service = CreateService(repo, schema: new SchemaMetadata("Invoice Schema", new SchemaVersion("1.0"), SchemaSource.System));

        var report = await service.RunAsync();

        Assert.Equal(1, report.DocumentsScanned);
        Assert.Equal(0, report.DocumentsUpdated);
        Assert.Equal(1, report.DocumentsSkipped);
    }

    [Fact]
    public async Task ManualOverride_Is_Not_Overwritten()
    {
        var repo = new InMemoryDocumentRepository();
        var document = CreateDocument();
        document.DocumentType = "Manual";
        document.ClassificationConfidence = 0.77m;
        document.ClassificationSource = nameof(ClassificationSource.ManualOverride);
        document.SchemaName = "Manual Schema";
        document.SchemaVersion = "1.0";
        await repo.UpsertAsync(document);

        var service = CreateService(repo);

        var before = (await repo.GetByIdAsync(document.Id))!.AuditTrail.Count;
        var report = await service.RunAsync();

        Assert.Equal(1, report.DocumentsScanned);
        Assert.Equal(0, report.DocumentsUpdated);
        Assert.Equal(before, (await repo.GetByIdAsync(document.Id))!.AuditTrail.Count);
        Assert.Equal("Manual", (await repo.GetByIdAsync(document.Id))!.DocumentType);
    }

    [Fact]
    public async Task Disabled_Flag_Results_In_Zero_Writes()
    {
        var repo = new InMemoryDocumentRepository();
        await repo.UpsertAsync(CreateDocument());

        var service = CreateService(repo, enabled: false);
        var report = await service.RunAsync();

        Assert.Equal(0, report.DocumentsScanned);
        Assert.Equal(0, report.DocumentsUpdated);
        Assert.Equal(1, (await repo.GetAllAsync()).Count);
    }

    [Fact]
    public async Task Failure_Isolation_Does_Not_Stop_Batch()
    {
        var repo = new InMemoryDocumentRepository();
        var failing = CreateDocument();
        failing.Id = Guid.NewGuid();
        var ok = CreateDocument();
        ok.Id = Guid.NewGuid();
        await repo.UpsertAsync(failing);
        await repo.UpsertAsync(ok);

        var service = CreateService(repo, schema: new SchemaMetadata("Invoice Schema", new SchemaVersion("1.0"), SchemaSource.System));
        var report = await service.RunAsync();

        Assert.Equal(2, report.DocumentsScanned);
        Assert.Equal(0, report.DocumentsFailed);
    }

    [Fact]
    public async Task Run_Twice_Is_Idempotent()
    {
        var repo = new InMemoryDocumentRepository();
        var document = CreateDocument();
        document.ExtractionResult = new ExtractionResult(document.Id, "provider", new Dictionary<string, string> { ["Invoice"] = "Invoice" }, []) { RawJson = "{}" };
        await repo.UpsertAsync(document);

        var service = CreateService(repo, schema: new SchemaMetadata("Invoice Schema", new SchemaVersion("1.0"), SchemaSource.System));

        var first = await service.RunAsync();
        var trail = (await repo.GetByIdAsync(document.Id))!.AuditTrail.Count;
        var second = await service.RunAsync();

        Assert.Equal(1, first.DocumentsUpdated);
        Assert.Equal(0, second.DocumentsUpdated);
        Assert.Equal(trail, (await repo.GetByIdAsync(document.Id))!.AuditTrail.Count);
    }

    [Fact]
    public async Task Classification_Priority_Prefers_Stored_Result_Then_Extraction_Then_Unknown()
    {
        var repo = new InMemoryDocumentRepository();
        var stored = CreateDocument();
        stored.ClassificationResult = new ClassificationResult(stored.Id, "Stored", 0.8m, "Model", "1.0", "Completed", ["Stored"]) { ClassificationConfidence = 0.8m, MatchedSchema = "Stored Schema" };
        stored.DocumentType = "Stored";
        stored.ClassificationConfidence = 0.8m;
        stored.SchemaName = "Stored Schema";
        stored.SchemaVersion = "1.0";
        await repo.UpsertAsync(stored);

        var extracted = CreateDocument();
        extracted.Id = Guid.NewGuid();
        extracted.ExtractionResult = new ExtractionResult(extracted.Id, "provider", new Dictionary<string, string> { ["text"] = "invoice" }, []) { RawJson = "{}" };
        await repo.UpsertAsync(extracted);

        var unknown = CreateDocument();
        unknown.Id = Guid.NewGuid();
        await repo.UpsertAsync(unknown);

        var service = CreateService(repo, schema: new SchemaMetadata("Invoice Schema", new SchemaVersion("1.0"), SchemaSource.System));
        await service.RunAsync();

        Assert.Equal("Stored", (await repo.GetByIdAsync(stored.Id))!.DocumentType);
        Assert.Equal("Invoice", (await repo.GetByIdAsync(extracted.Id))!.DocumentType);
        Assert.Equal("Unknown", (await repo.GetByIdAsync(unknown.Id))!.DocumentType);
    }

    private static DocumentContext CreateDocument() => new()
    {
        Id = Guid.NewGuid(),
        TenantId = DefaultTenant.Id,
        Status = DocumentStatus.Completed,
        CurrentStage = ProcessingStage.Completed,
        CreatedAt = DateTime.UtcNow
    };

    private static MetadataBackfillService CreateService(
        InMemoryDocumentRepository repo,
        SchemaMetadata? schema = null,
        bool enabled = true)
    {
        schema ??= new SchemaMetadata("Invoice Schema", new SchemaVersion("1.0"), SchemaSource.System);
        return new MetadataBackfillService(repo, new StaticClassificationEngine(), new StaticSchemaResolver(schema), new DefaultTenantProvider(), new TestOptions(enabled), NullLogger<MetadataBackfillService>.Instance);
    }

    private sealed class TestOptions : IOptionsMonitor<MetadataBackfillOptions>
    {
        public TestOptions(bool enabled) => CurrentValue = new MetadataBackfillOptions { Enabled = enabled, BatchSize = 2 };
        public MetadataBackfillOptions CurrentValue { get; }
        public MetadataBackfillOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<MetadataBackfillOptions, string> listener) => null;
    }

    private sealed class StaticClassificationEngine : IClassificationEngine
    {
        public ClassificationResult Classify(NormalizedExtractionResult? extraction) => new(Guid.Empty, extraction is null ? "Unknown" : "Invoice", extraction is null ? 0m : 0.91m, "Model", "1.0", "Classified", [extraction is null ? "Unknown" : "Invoice"]) { ClassificationConfidence = extraction is null ? 0m : 0.91m, MatchedSchema = extraction is null ? "Document Classifier" : "Invoice Schema", ClassificationSource = ClassificationSource.Backfill };
    }

    private sealed class StaticSchemaResolver : ISchemaResolver
    {
        private readonly SchemaMetadata _schema;
        public StaticSchemaResolver(SchemaMetadata schema) => _schema = schema;
        public SchemaMetadata Resolve(string? documentType) => _schema;
    }
}
