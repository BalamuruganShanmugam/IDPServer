using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Text;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Processing;
using BoldIdp.Domain;
using BoldIdp.Domain.Documents;
using BoldIdp.Domain.Processing;
using Bold.IDP.Application.Abstractions.Queue;
using Bold.IDP.Application.Abstractions.Storage;
using ApplicationDocumentRepository = BoldIdp.Application.Abstractions.Repositories.IDocumentRepository;
using ApplicationProcessingJobRepository = BoldIdp.Application.Abstractions.Repositories.IProcessingJobRepository;
using ApplicationDocumentStorageService = Bold.IDP.Application.Abstractions.Storage.IDocumentStorageService;
using ApplicationBackgroundJobQueue = Bold.IDP.Application.Abstractions.Queue.IBackgroundJobQueue;
using LegacyDocumentRepository = BoldIdp.Domain.IDocumentRepository;
using LegacyExtractionProvider = BoldIdp.Domain.IExtractionProvider;
using LegacyExtractionStorageService = BoldIdp.Domain.IExtractionStorageService;
using LegacyOcrProvider = BoldIdp.Domain.IOcrProvider;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class BackgroundDocumentProcessorTests
{
    [Fact]
    public async Task ProcessJobAsync_Should_Persist_Completed_ReviewRequired_State_And_Extraction_Data()
    {
        var documentRepository = new TestDocumentRepository();
        var jobRepository = new TestJobRepository();
        var storageService = new TestStorageService();
        var queue = new TestQueue();
        var legacyRepository = new TestLegacyDocumentRepository();
        var extractionStorage = new TestExtractionStorageService(legacyRepository);
        var ocrProvider = new TestOcrProvider();
        var extractionProvider = new TestExtractionProvider();
        var reviewRecords = new RecordingReviewRecordService();
        var processor = CreateProcessor(documentRepository, jobRepository, storageService, queue, legacyRepository, ocrProvider, extractionProvider, extractionStorage, reviewRecords);

        var documentId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var content = "Invoice Number: INV-123\nTotal: 123.45\nCustomer: Contoso";
        var fileName = "Invoice.pdf";
        var contentType = "application/pdf";
        var storagePath = await storageService.SaveAsync(CreateFile(fileName, contentType, content));

        var document = new Document
        {
            Id = documentId,
            FileName = fileName,
            StoragePath = storagePath,
            ContentType = contentType,
            FileSize = System.Text.Encoding.UTF8.GetByteCount(content),
            Status = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        await documentRepository.SaveAsync(document);

        var job = new DocumentProcessingJob
        {
            JobId = jobId,
            DocumentId = documentId,
            Status = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        await jobRepository.SaveAsync(job);

        var legacyDocument = new DocumentContext(
            Guid.NewGuid(),
            fileName,
            contentType,
            System.Text.Encoding.UTF8.GetByteCount(content),
            sourceSystem: "Capture",
            sourceDocumentType: "Invoice",
            createdBy: "tester",
            displayFileName: fileName,
            version: 1,
            currentStage: ProcessingStage.Queued)
        {
            Id = documentId,
            StoragePath = storagePath,
            ContentBytes = System.Text.Encoding.UTF8.GetBytes(content),
            ContentLength = System.Text.Encoding.UTF8.GetByteCount(content),
            FileSize = System.Text.Encoding.UTF8.GetByteCount(content),
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.Queued,
            Progress = 0,
            UploadedAtUtc = DateTimeOffset.UtcNow,
            UploadedAt = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        await legacyRepository.UpsertAsync(legacyDocument);

        await processor.ProcessJobAsync(jobId, CancellationToken.None);

        Assert.Equal(new[] { documentId }, reviewRecords.Ensured);

        var savedDocument = await documentRepository.GetAsync(documentId);
        var savedJob = await jobRepository.GetAsync(jobId);
        var savedLegacyDocument = await legacyRepository.GetByIdAsync(documentId);
        var savedExtraction = await extractionStorage.GetExtractionByDocumentIdAsync(documentId);

        Assert.NotNull(savedDocument);
        Assert.Equal("ReviewRequired", savedDocument!.Status);
        Assert.Equal("ExtractionCompleted", savedDocument.CurrentStage);
        Assert.Equal(100, savedDocument.Progress);

        Assert.NotNull(savedJob);
        Assert.Equal("Completed", savedJob!.Status);
        Assert.Equal("Completed", savedJob.CurrentStage);
        Assert.Equal(100, savedJob.Progress);

        Assert.NotNull(savedLegacyDocument);
        Assert.Equal(DocumentStatus.ReviewRequired, savedLegacyDocument!.Status);
        Assert.Equal(ProcessingStage.ExtractionCompleted, savedLegacyDocument.CurrentStage);
        Assert.Equal(100, savedLegacyDocument.Progress);
        Assert.NotNull(savedLegacyDocument.ClassificationResult);
        Assert.NotNull(savedLegacyDocument.ExtractionResult);

        Assert.NotNull(savedExtraction);
        Assert.NotEmpty(savedExtraction!.Fields);
    }

    [Fact]
    public async Task Upload_Registers_The_Document_Before_The_Job_Can_Be_Claimed()
    {
        // The database queue claims any Queued job row by polling, so the document row must exist by the time the job row is saved.
        // Otherwise a worker builds its own document row while the upload saves the real one, and the second insert fails (duplicate key).
        var legacy = new TestLegacyDocumentRepository();
        var jobs = new DocumentCheckingJobRepository(legacy);
        var handler = new BoldIdp.Application.Documents.UploadDocumentCommandHandler(
            new TestDocumentRepository(), jobs, new TestQueue(), new TestStorageService(), legacy, new FixedTenantProvider());

        await handler.Handle(
            new BoldIdp.Application.Documents.UploadDocumentCommand(new BoldIdp.Contracts.Documents.UploadDocumentRequest
            {
                TenantId = BoldIdp.Application.DefaultTenant.Id,
                FileName = "Invoice.pdf",
                ContentType = "application/pdf",
                ContentBytes = FrameAsValidFile("application/pdf", Encoding.UTF8.GetBytes("Invoice Number: 1"))
            }),
            CancellationToken.None);

        Assert.True(jobs.Saved, "the upload must save a job");
        Assert.True(jobs.DocumentExistedWhenJobWasSaved, "the document row must exist before the job row is saved");
    }

    [Fact]
    public async Task ProcessJobAsync_Should_Not_Reach_ReviewRequired_When_Review_Creation_Fails()
    {
        var documentRepository = new TestDocumentRepository();
        var jobRepository = new TestJobRepository();
        var storageService = new TestStorageService();
        var queue = new TestQueue();
        var legacyRepository = new TestLegacyDocumentRepository();
        var extractionStorage = new TestExtractionStorageService(legacyRepository);
        var ocrProvider = new TestOcrProvider();
        var extractionProvider = new TestExtractionProvider();
        var reviewRecords = new RecordingReviewRecordService { Fail = true };
        var processor = CreateProcessor(documentRepository, jobRepository, storageService, queue, legacyRepository, ocrProvider, extractionProvider, extractionStorage, reviewRecords);

        var documentId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var content = "Invoice Number: INV-123\nTotal: 123.45\nCustomer: Contoso";
        var fileName = "Invoice.pdf";
        var contentType = "application/pdf";
        var storagePath = await storageService.SaveAsync(CreateFile(fileName, contentType, content));

        var document = new Document
        {
            Id = documentId,
            FileName = fileName,
            StoragePath = storagePath,
            ContentType = contentType,
            FileSize = System.Text.Encoding.UTF8.GetByteCount(content),
            Status = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        await documentRepository.SaveAsync(document);

        var job = new DocumentProcessingJob
        {
            JobId = jobId,
            DocumentId = documentId,
            Status = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        await jobRepository.SaveAsync(job);

        var legacyDocument = new DocumentContext(
            Guid.NewGuid(),
            fileName,
            contentType,
            System.Text.Encoding.UTF8.GetByteCount(content),
            sourceSystem: "Capture",
            sourceDocumentType: "Invoice",
            createdBy: "tester",
            displayFileName: fileName,
            version: 1,
            currentStage: ProcessingStage.Queued)
        {
            Id = documentId,
            StoragePath = storagePath,
            ContentBytes = System.Text.Encoding.UTF8.GetBytes(content),
            ContentLength = System.Text.Encoding.UTF8.GetByteCount(content),
            FileSize = System.Text.Encoding.UTF8.GetByteCount(content),
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.Queued,
            Progress = 0,
            UploadedAtUtc = DateTimeOffset.UtcNow,
            UploadedAt = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        await legacyRepository.UpsertAsync(legacyDocument);

        await processor.ProcessJobAsync(jobId, CancellationToken.None);

        Assert.Empty(reviewRecords.Ensured);
        var saved = await legacyRepository.GetByIdAsync(documentId);
        Assert.NotNull(saved);
        Assert.NotEqual(DocumentStatus.ReviewRequired, saved!.Status);
        Assert.Equal(DocumentStatus.Failed, saved.Status);
    }

    [Fact]
    public async Task ProcessJobAsync_Should_Set_Ready_When_No_Review_Is_Required()
    {
        var documentRepository = new TestDocumentRepository();
        var jobRepository = new TestJobRepository();
        var storageService = new TestStorageService();
        var queue = new TestQueue();
        var legacyRepository = new TestLegacyDocumentRepository();
        var extractionStorage = new TestExtractionStorageService(legacyRepository);
        var ocrProvider = new TestOcrProvider();
        var extractionProvider = new TestExtractionProvider();
        var reviewRecords = new RecordingReviewRecordService { NotRequired = true };
        var processor = CreateProcessor(documentRepository, jobRepository, storageService, queue, legacyRepository, ocrProvider, extractionProvider, extractionStorage, reviewRecords);

        var documentId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var content = "Invoice Number: INV-123\nTotal: 123.45\nCustomer: Contoso";
        var fileName = "Invoice.pdf";
        var contentType = "application/pdf";
        var storagePath = await storageService.SaveAsync(CreateFile(fileName, contentType, content));

        var document = new Document
        {
            Id = documentId,
            FileName = fileName,
            StoragePath = storagePath,
            ContentType = contentType,
            FileSize = System.Text.Encoding.UTF8.GetByteCount(content),
            Status = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        await documentRepository.SaveAsync(document);

        var job = new DocumentProcessingJob
        {
            JobId = jobId,
            DocumentId = documentId,
            Status = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        await jobRepository.SaveAsync(job);

        var legacyDocument = new DocumentContext(
            Guid.NewGuid(),
            fileName,
            contentType,
            System.Text.Encoding.UTF8.GetByteCount(content),
            sourceSystem: "Capture",
            sourceDocumentType: "Invoice",
            createdBy: "tester",
            displayFileName: fileName,
            version: 1,
            currentStage: ProcessingStage.Queued)
        {
            Id = documentId,
            StoragePath = storagePath,
            ContentBytes = System.Text.Encoding.UTF8.GetBytes(content),
            ContentLength = System.Text.Encoding.UTF8.GetByteCount(content),
            FileSize = System.Text.Encoding.UTF8.GetByteCount(content),
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.Queued,
            Progress = 0,
            UploadedAtUtc = DateTimeOffset.UtcNow,
            UploadedAt = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        await legacyRepository.UpsertAsync(legacyDocument);

        await processor.ProcessJobAsync(jobId, CancellationToken.None);

        var saved = await legacyRepository.GetByIdAsync(documentId);
        Assert.NotNull(saved);
        Assert.Equal(DocumentStatus.Ready, saved!.Status);
        Assert.DoesNotContain(saved.AuditTrail, a => a.Action == "ReviewRequired");
    }

    [Fact]
    public async Task ProcessJobAsync_Should_Mark_Job_And_Document_Failed_When_File_Is_Missing()
    {
        var documentRepository = new TestDocumentRepository();
        var jobRepository = new TestJobRepository();
        var storageService = new TestStorageService();
        var queue = new TestQueue();
        var legacyRepository = new TestLegacyDocumentRepository();
        var extractionStorage = new TestExtractionStorageService(legacyRepository);
        var ocrProvider = new TestOcrProvider();
        var extractionProvider = new TestExtractionProvider();
        var processor = CreateProcessor(documentRepository, jobRepository, storageService, queue, legacyRepository, ocrProvider, extractionProvider, extractionStorage);

        var documentId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var fileName = "Missing.pdf";
        var contentType = "application/pdf";
        var missingStoragePath = Path.Combine("storage", "documents", "missing.pdf");

        var document = new Document
        {
            Id = documentId,
            FileName = fileName,
            StoragePath = missingStoragePath,
            ContentType = contentType,
            FileSize = 128,
            Status = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        await documentRepository.SaveAsync(document);

        var job = new DocumentProcessingJob
        {
            JobId = jobId,
            DocumentId = documentId,
            Status = "Queued",
            CurrentStage = "Queued",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        await jobRepository.SaveAsync(job);

        var legacyDocument = new DocumentContext(
            Guid.NewGuid(),
            fileName,
            contentType,
            128,
            sourceSystem: "Capture",
            sourceDocumentType: "Invoice",
            createdBy: "tester",
            displayFileName: fileName,
            version: 1,
            currentStage: ProcessingStage.Queued)
        {
            Id = documentId,
            StoragePath = missingStoragePath,
            ContentBytes = Array.Empty<byte>(),
            ContentLength = 128,
            FileSize = 128,
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.Queued,
            Progress = 0,
            UploadedAtUtc = DateTimeOffset.UtcNow,
            UploadedAt = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        await legacyRepository.UpsertAsync(legacyDocument);

        await processor.ProcessJobAsync(jobId, CancellationToken.None);

        var savedDocument = await documentRepository.GetAsync(documentId);
        var savedJob = await jobRepository.GetAsync(jobId);
        var savedLegacyDocument = await legacyRepository.GetByIdAsync(documentId);

        Assert.NotNull(savedDocument);
        Assert.Equal("Failed", savedDocument!.Status);
        Assert.Equal("Failed", savedDocument.CurrentStage);
        Assert.Equal(0, savedDocument.Progress);

        Assert.NotNull(savedJob);
        Assert.Equal("Failed", savedJob!.Status);
        Assert.Equal("Failed", savedJob.CurrentStage);
        Assert.Equal(0, savedJob.Progress);

        Assert.NotNull(savedLegacyDocument);
        Assert.Equal(DocumentStatus.Failed, savedLegacyDocument!.Status);
        Assert.Equal(ProcessingStage.Failed, savedLegacyDocument.CurrentStage);
        Assert.Equal(0, savedLegacyDocument.Progress);
    }

    private sealed class RecordingReviewRecordService : BoldIdp.Application.Reviews.Creation.IReviewRecordService
    {
        public List<Guid> Ensured { get; } = new();

        public bool Fail { get; init; }

        public bool NotRequired { get; init; }

        public Task<BoldIdp.Application.Reviews.Creation.ReviewRecordOutcome> EnsureReviewAsync(DocumentContext document, bool forceReview, CancellationToken cancellationToken = default) =>
            EnsureReviewAsync(document, cancellationToken);

        public Task<BoldIdp.Application.Reviews.Creation.ReviewRecordOutcome> EnsureReviewAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            if (NotRequired)
            {
                return Task.FromResult(BoldIdp.Application.Reviews.Creation.ReviewRecordOutcome.NotRequired);
            }

            if (Fail)
            {
                throw new InvalidOperationException("review store unavailable");
            }

            Ensured.Add(document.Id);
            return Task.FromResult(BoldIdp.Application.Reviews.Creation.ReviewRecordOutcome.Created);
        }
    }

    // ---- WP001: single extraction + engine-driven classification ----

    private static async Task<(DocumentContext Doc, SpyExtractionProvider Spy, KeywordEngine Engine)> RunAsync(string fileName, string contentType, string hint, string content, KeywordEngine? engine = null, SpyExtractionProvider? spy = null, BoldIdp.Application.Processing.ISchemaResolver? resolver = null, LegacyOcrProvider? ocr = null)
    {
        var documentRepository = new TestDocumentRepository();
        var jobRepository = new TestJobRepository();
        var storageService = new TestStorageService();
        var legacyRepository = new TestLegacyDocumentRepository();
        var extractionStorage = new TestExtractionStorageService(legacyRepository);
        spy ??= new SpyExtractionProvider();
        engine ??= new KeywordEngine();
        var processor = new BackgroundDocumentProcessor(documentRepository, jobRepository, storageService, new TestQueue(), legacyRepository,
            ocr ?? new TestOcrProvider(), spy, extractionStorage, engine, resolver ?? RealResolver(), new NoopLogger<BackgroundDocumentProcessor>(), new RecordingReviewRecordService());

        var id = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var path = await storageService.SaveAsync(CreateFile(fileName, contentType, content));
        await documentRepository.SaveAsync(new Document { Id = id, FileName = fileName, StoragePath = path, ContentType = contentType, FileSize = content.Length, Status = "Queued", CurrentStage = "Queued", CreatedAtUtc = DateTimeOffset.UtcNow });
        await jobRepository.SaveAsync(new DocumentProcessingJob { JobId = jobId, DocumentId = id, Status = "Queued", CurrentStage = "Queued", CreatedAtUtc = DateTimeOffset.UtcNow });
        await legacyRepository.UpsertAsync(new DocumentContext(Guid.NewGuid(), fileName, contentType, content.Length, sourceSystem: "Capture", sourceDocumentType: hint, createdBy: "tester", displayFileName: fileName, version: 1, currentStage: ProcessingStage.Queued)
        {
            Id = id,
            StoragePath = path,
            ContentBytes = Encoding.UTF8.GetBytes(content),
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.Queued,
            UploadedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        await processor.ProcessJobAsync(jobId, CancellationToken.None);
        return ((await legacyRepository.GetByIdAsync(id))!, spy, engine);
    }

    [Fact]
    public async Task Extraction_Called_Once_Engine_Called_Once_And_Same_Normalized_Instance_Is_Reused()
    {
        var (doc, spy, engine) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1\nTotal: 5");
        Assert.Equal(1, spy.Calls);
        Assert.Equal(1, engine.Calls);
        Assert.Same(spy.LastNormalized, engine.LastInput);
        Assert.Same(spy.LastNormalized, doc.ExtractionResult!.Normalized);
    }

    [Theory]
    [InlineData("Invoice Number: 1\nTotal: 5", "Invoice")]
    [InlineData("PO Number: 9\nVendor: X", "Purchase Order")]
    [InlineData("zzz: qqq", "Unknown")]
    public async Task Classification_Comes_From_Content_Not_FileName_Extension_MimeType_Or_Hint(string content, string expected)
    {
        var (doc, _, _) = await RunAsync("purchase-order.png", "image/png", "Bank Statement", content);
        Assert.Equal(expected, doc.ClassificationResult!.DocumentType);
        Assert.Equal("Bank Statement", doc.SourceDocumentType);
    }

    private static BoldIdp.Application.Processing.ISchemaResolver RealResolver() =>
        new BoldIdp.Application.Processing.DocumentSchemaResolver(new BoldIdp.Application.Processing.StaticSchemaMatchEngine(new BoldIdp.Application.SchemaPackages.SystemSchemaPackageLibrary()));

    private sealed class SpyResolver : BoldIdp.Application.Processing.ISchemaResolver
    {
        private readonly BoldIdp.Application.Processing.ISchemaResolver _inner = RealResolver();
        public List<string?> Inputs { get; } = new();
        public BoldIdp.Domain.SchemaPackages.SchemaMetadata Resolve(string? documentType) { Inputs.Add(documentType); return _inner.Resolve(documentType); }
    }

    // ---- WP004: persisted schema metadata ----

    [Theory]
    [InlineData("Invoice Number: 1\nTotal: 5", "Invoice Processing")]
    [InlineData("PO Number: 9\nVendor: X", "Purchase Orders")]
    [InlineData("zzz: qqq", "Document Classifier")]
    public async Task Schema_Metadata_Is_Resolved_Once_From_Persisted_Type_And_Persisted(string content, string schema)
    {
        var spy = new SpyResolver();
        var (doc, _, _) = await RunAsync("x.pdf", "application/pdf", "Receipt", content, resolver: spy);
        Assert.Single(spy.Inputs);
        Assert.Equal(doc.DocumentType, spy.Inputs[0]);
        Assert.Equal(schema, doc.SchemaName);
        Assert.Equal("1.0", doc.SchemaVersion);
        Assert.Equal("System", doc.SchemaSource);
    }

    // ---- WP006: history integration ----

    private static Dictionary<string, string> Meta(DocumentContext doc, string action) =>
        new(doc.AuditTrail.Single(a => a.Action == action).Metadata, StringComparer.Ordinal);

    [Fact]
    public async Task Classification_Completed_Carries_Type_Confidence_And_Source()
    {
        var (doc, _, _) = await RunAsync("x.pdf", "application/pdf", "Receipt", "Invoice Number: 1\nTotal: 5");
        var meta = Meta(doc, HistoryEventTypes.ClassificationCompleted);
        Assert.Equal(doc.DocumentType, meta["documentType"]);
        Assert.Equal(doc.ClassificationConfidence!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), meta["classificationConfidence"]);
        Assert.Equal(doc.ClassificationSource, meta["classificationSource"]);
    }

    [Fact]
    public async Task Schema_Assigned_Carries_Name_Version_Type_And_Source_Exactly_Once()
    {
        var (doc, _, _) = await RunAsync("x.pdf", "application/pdf", "Receipt", "Invoice Number: 1\nTotal: 5");
        var meta = Meta(doc, HistoryEventTypes.SchemaAssigned);
        Assert.Equal("Invoice Processing", meta["schemaName"]);
        Assert.Equal("1.0", meta["schemaVersion"]);
        Assert.Equal(doc.DocumentType, meta["documentType"]);
        Assert.Equal("System", meta["source"]);
    }

    [Fact]
    public async Task History_Order_Is_Deterministic_With_No_Duplicates()
    {
        var (doc, _, _) = await RunAsync("x.pdf", "application/pdf", "Receipt", "Invoice Number: 1\nTotal: 5");
        var expected = new[]
        {
            // The extraction is complete only after the values are matched to the schema, which classification picks.
            HistoryEventTypes.ProcessingStarted, HistoryEventTypes.ClassificationStarted, HistoryEventTypes.ClassificationCompleted,
            HistoryEventTypes.SchemaAssigned, HistoryEventTypes.ExtractionCompleted, HistoryEventTypes.DocumentStatusChanged
        };
        var actions = doc.AuditTrail.Select(a => a.Action).Where(expected.Contains).ToList();
        Assert.Equal(expected.Take(5), actions.Take(5));
        Assert.Equal(HistoryEventTypes.DocumentStatusChanged, actions[5]);
        Assert.Single(doc.AuditTrail, a => a.Action == HistoryEventTypes.SchemaAssigned);
        Assert.Single(doc.AuditTrail, a => a.Action == HistoryEventTypes.ClassificationCompleted);
        var change = doc.AuditTrail.Last(a => a.Action == HistoryEventTypes.DocumentStatusChanged);
        Assert.Equal("Processing", change.Metadata["from"]);
        Assert.Equal("ReviewRequired", change.Metadata["to"]);
    }

    [Fact]
    public async Task Classification_Failure_Persists_Document_Classifier_Schema()
    {
        var (doc, _, _) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1", new KeywordEngine { Throw = true });
        Assert.Equal("Document Classifier", doc.SchemaName);
        Assert.Equal("1.0", doc.SchemaVersion);
    }

    // ---- WP002: persisted classification metadata ----

    [Fact]
    public async Task Processed_Invoice_Persists_DocumentType_Confidence_Source_Timestamp_And_Schema_After_Reload()
    {
        var (doc, _, _) = await RunAsync("x.pdf", "application/pdf", "Receipt", "Invoice Number: 1\nTotal: 5");
        Assert.Equal("Invoice", doc.DocumentType);
        Assert.InRange(doc.ClassificationConfidence!.Value, 0m, 1m);
        Assert.Equal(doc.ClassificationResult!.ClassificationConfidence, doc.ClassificationConfidence);
        Assert.Equal("Engine", doc.ClassificationSource);
        Assert.Equal(doc.ClassificationResult.ClassifiedAtUtc, doc.ClassificationTimestamp);
        Assert.Equal(doc.ClassificationResult.MatchedSchema, doc.MatchedSchema);
        Assert.Equal("Receipt", doc.SourceDocumentType);
    }

    [Fact]
    public async Task Classification_Failure_Persists_Unknown_With_Zero_Confidence()
    {
        var (doc, _, _) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1", new KeywordEngine { Throw = true });
        Assert.Equal("Unknown", doc.DocumentType);
        Assert.Equal(0m, doc.ClassificationConfidence);
        Assert.Equal("Engine", doc.ClassificationSource);
    }

    [Fact]
    public async Task Hint_Invoice_With_Purchase_Order_Content_Keeps_Both()
    {
        var (doc, _, _) = await RunAsync("x.pdf", "application/pdf", "Invoice", "PO Number: 9");
        Assert.Equal("Invoice", doc.SourceDocumentType);
        Assert.Equal("Purchase Order", doc.ClassificationResult!.DocumentType);
    }

    [Fact]
    public async Task Classification_Failure_Yields_Unknown_Zero_Confidence_History_And_Continues()
    {
        var (doc, spy, engine) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1", new KeywordEngine { Throw = true });
        Assert.Equal("Unknown", doc.ClassificationResult!.DocumentType);
        Assert.Equal(0m, doc.ClassificationResult.ConfidenceScore);
        Assert.Equal(DocumentStatus.ReviewRequired, doc.Status);
        Assert.Contains(doc.AuditTrail, h => h.Action == HistoryEventTypes.ClassificationFailed);
        Assert.Equal(1, spy.Calls);
        Assert.Equal(1, engine.Calls);
    }

    [Fact]
    public async Task Extraction_Failure_Is_Fatal_And_Skips_Classification()
    {
        var (doc, _, engine) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1", spy: new SpyExtractionProvider { Throw = true });
        Assert.Equal(DocumentStatus.Failed, doc.Status);
        Assert.Equal(0, engine.Calls);
    }

    // ---- Phase 4: IDP-BG-001 worker resilience, IDP-OP-001 startup recovery ----

    private sealed class Rig
    {
        public readonly TestDocumentRepository Documents = new();
        public readonly TestJobRepository Jobs = new();
        public readonly TestLegacyDocumentRepository Legacy = new();
        public readonly TestQueue Queue = new();
        public readonly ProcessingWorkerState State = new();
        public readonly TestStorageService Storage = new();
        public BackgroundDocumentProcessor Processor = null!;

        public static Rig Create(LegacyExtractionProvider? extraction = null, TestJobRepository? jobs = null, TestDocumentRepository? documents = null)
        {
            var rig = new Rig();
            var legacy = rig.Legacy;
            rig.Processor = new BackgroundDocumentProcessor(
                documents ?? rig.Documents, jobs ?? rig.Jobs, rig.Storage, rig.Queue, legacy, new TestOcrProvider(), extraction ?? new TestExtractionProvider(),
                new TestExtractionStorageService(legacy), new KeywordEngine(), RealResolver(), new NoopLogger<BackgroundDocumentProcessor>(), new RecordingReviewRecordService(), rig.State);
            return rig;
        }

        public async Task<(Guid JobId, Guid DocumentId)> SeedAsync(string status = "Queued", string content = "Invoice Number: 1\nTotal: 5")
        {
            var documentId = Guid.NewGuid();
            var jobId = Guid.NewGuid();
            var path = await Storage.SaveAsync(CreateFile("a.pdf", "application/pdf", content));
            await Documents.SaveAsync(new Document { Id = documentId, FileName = "a.pdf", StoragePath = path, ContentType = "application/pdf", FileSize = content.Length, Status = status, CurrentStage = status, CreatedAtUtc = DateTimeOffset.UtcNow });
            await Jobs.SaveAsync(new DocumentProcessingJob { JobId = jobId, DocumentId = documentId, Status = status, CurrentStage = status, CreatedAtUtc = DateTimeOffset.UtcNow });
            await Legacy.UpsertAsync(new DocumentContext(Guid.NewGuid(), "a.pdf", "application/pdf", content.Length, sourceSystem: "Capture", sourceDocumentType: "Invoice", createdBy: "tester", displayFileName: "a.pdf", version: 1, currentStage: ProcessingStage.Queued)
            {
                Id = documentId,
                StoragePath = path,
                ContentBytes = Encoding.UTF8.GetBytes(content),
                Status = DocumentStatus.Processing,
                CurrentStage = ProcessingStage.Queued,
                UploadedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
            return (jobId, documentId);
        }

        public async Task<IReadOnlyList<Guid>> DrainQueueAsync()
        {
            var ids = new List<Guid>();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            try
            {
                while (true) ids.Add(await Queue.DequeueAsync(cts.Token));
            }
            catch (OperationCanceledException)
            {
                return ids;
            }
        }
    }

    /// <summary>A job store whose update fails for chosen jobs, so the failure handler itself throws.</summary>
    private sealed class FlakyJobRepository : ApplicationProcessingJobRepository
    {
        private readonly TestJobRepository _inner = new();
        public Func<DocumentProcessingJob, bool> FailUpdate { get; set; } = _ => false;

        public Task SaveAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default) => _inner.SaveAsync(job, cancellationToken);

        public Task<DocumentProcessingJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default) => _inner.GetAsync(jobId, cancellationToken);

        public Task UpdateAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default) =>
            FailUpdate(job) ? throw new InvalidOperationException("job store unavailable") : _inner.UpdateAsync(job, cancellationToken);

        public Task<IReadOnlyCollection<DocumentProcessingJob>> GetQueuedJobsAsync(CancellationToken cancellationToken = default) => _inner.GetQueuedJobsAsync(cancellationToken);

        public Task<IReadOnlyCollection<DocumentProcessingJob>> GetAllAsync(CancellationToken cancellationToken = default) => _inner.GetAllAsync(cancellationToken);
    }

    private static async Task<T> WithRunningWorker<T>(BackgroundDocumentProcessor worker, Func<Task<T>> act)
    {
        await worker.StartAsync(CancellationToken.None);
        try
        {
            return await act();
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(20);
        }

        Assert.Fail("The condition was not reached in time.");
    }

    [Fact]
    public async Task The_Worker_Survives_A_Failure_Handler_That_Throws_And_Processes_The_Next_Job()
    {
        // Two jobs on one worker: the first fails in extraction AND its failure handler throws; the second must still be processed.
        var flaky = new FlakyJobRepository();
        var shared = new Rig();
        shared.Processor = new BackgroundDocumentProcessor(shared.Documents, flaky, shared.Storage, shared.Queue, shared.Legacy, new TestOcrProvider(),
            new SelectiveExtractionProvider(), new TestExtractionStorageService(shared.Legacy), new KeywordEngine(), RealResolver(), new NoopLogger<BackgroundDocumentProcessor>(), new RecordingReviewRecordService(), shared.State);
        var bad = await SeedInto(shared, flaky, "BAD");
        var ok = await SeedInto(shared, flaky, "Invoice Number: 1\nTotal: 5");
        flaky.FailUpdate = job => job.JobId == bad.JobId && job.Status == "Failed";

        await WithRunningWorker(shared.Processor, async () =>
        {
            await shared.Queue.QueueAsync(bad.JobId);
            await shared.Queue.QueueAsync(ok.JobId);
            await WaitUntilAsync(async () => (await shared.Legacy.GetByIdAsync(ok.DocumentId))!.Status == DocumentStatus.ReviewRequired);
            return 0;
        });

        var snapshot = shared.State.Snapshot();
        Assert.Equal(1, snapshot.UnexpectedFailures);
        Assert.Contains("job store unavailable", snapshot.LastFailure);
        Assert.True(snapshot.JobsHandled >= 1, "the job after the broken one was handled");
        Assert.Equal(0, snapshot.ConsecutiveUnexpectedFailures);
        Assert.False(snapshot.Running);
    }

    // ---- release audit B1: an outage of the queue does not end the worker; B2: a job that never finishes is not started forever ----

    /// <summary>A queue whose first reads fail, as during a database outage.</summary>
    private sealed class FailingQueue(int failures, bool permanent = false) : ApplicationBackgroundJobQueue
    {
        private readonly TestQueue _inner = new();
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default) => _inner.QueueAsync(jobId, cancellationToken);

        public Task<Guid> DequeueAsync(CancellationToken cancellationToken) =>
            Interlocked.Increment(ref _reads) <= failures ? throw new InvalidOperationException("database unavailable") : _inner.DequeueAsync(cancellationToken);

        public bool IsPermanentFailure(Exception exception) => permanent;
    }

    private static BackgroundDocumentProcessor ProcessorOn(Rig rig, ApplicationBackgroundJobQueue queue) =>
        new(rig.Documents, rig.Jobs, rig.Storage, queue, rig.Legacy, new TestOcrProvider(), new TestExtractionProvider(), new TestExtractionStorageService(rig.Legacy),
            new KeywordEngine(), RealResolver(), new NoopLogger<BackgroundDocumentProcessor>(), new RecordingReviewRecordService(), rig.State);

    [Fact]
    public async Task The_Worker_Keeps_Trying_While_The_Queue_Cannot_Be_Read()
    {
        var rig = new Rig();
        var queue = new FailingQueue(failures: 2);
        rig.Processor = ProcessorOn(rig, queue);
        var (_, documentId) = await SeedInto(rig, rig.Jobs, "Invoice Number: 1");

        // Startup recovery puts the waiting job on the queue.
        await WithRunningWorker(rig.Processor, async () =>
        {
            await WaitUntilAsync(async () => (await rig.Legacy.GetByIdAsync(documentId))!.Status == DocumentStatus.ReviewRequired);
            return 0;
        });

        Assert.True(queue.Reads >= 3);
    }

    [Fact]
    public async Task The_Worker_Stops_When_The_Queue_Failure_Is_Permanent()
    {
        var rig = new Rig();
        var queue = new FailingQueue(failures: int.MaxValue, permanent: true);
        rig.Processor = ProcessorOn(rig, queue);

        await rig.Processor.StartAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Processor.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(rig.State.Snapshot().Running);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Job_That_Never_Finishes_Is_Failed_After_The_Allowed_Number_Of_Starts(bool rematch)
    {
        var rig = Rig.Create();
        var (jobId, documentId) = await rig.SeedAsync();
        var job = (await rig.Jobs.GetAsync(jobId))!;
        job.AttemptCount = ProcessingOptions.DefaultMaxAttempts;

        await (rematch ? rig.Processor.RematchJobAsync(jobId) : rig.Processor.ProcessJobAsync(jobId));

        var document = (await rig.Legacy.GetByIdAsync(documentId))!;
        Assert.Equal("Failed", (await rig.Jobs.GetAsync(jobId))!.Status);
        Assert.Equal("Failed", (await rig.Documents.GetAsync(documentId))!.Status);
        Assert.Equal(DocumentStatus.Failed, document.Status);
        Assert.DoesNotContain(HistoryEventTypes.ExtractionStarted, AuditActions(document));
        Assert.Contains(document.AuditTrail, a => a.Metadata.TryGetValue(HistoryEventTypes.ErrorMetadata.ErrorCode, out var code) && code == nameof(ProcessingAttemptsExceededException));
    }

    [Fact]
    public async Task The_Last_Allowed_Start_Still_Processes_The_Document_And_Every_Start_Is_Counted_First()
    {
        var rig = Rig.Create();
        var (jobId, documentId) = await rig.SeedAsync();
        (await rig.Jobs.GetAsync(jobId))!.AttemptCount = ProcessingOptions.DefaultMaxAttempts - 1;

        await rig.Processor.ProcessJobAsync(jobId);

        Assert.Equal(DocumentStatus.ReviewRequired, (await rig.Legacy.GetByIdAsync(documentId))!.Status);
        Assert.Equal(ProcessingOptions.DefaultMaxAttempts, (await rig.Jobs.GetAsync(jobId))!.AttemptCount);
    }

    // ---- memory: the file bytes are released once a job ends ----

    [Theory]
    [InlineData("Invoice Number: 1", DocumentStatus.ReviewRequired)]
    [InlineData("BAD", DocumentStatus.Failed)]
    public async Task File_Bytes_Are_Released_When_Processing_Ends_And_The_Original_Stays_In_Storage(string content, DocumentStatus expected)
    {
        var rig = new Rig();
        rig.Processor = ProcessorWith(rig, new SelectiveExtractionProvider());
        var (jobId, documentId) = await SeedInto(rig, rig.Jobs, content);

        await rig.Processor.ProcessJobAsync(jobId);

        var document = (await rig.Legacy.GetByIdAsync(documentId))!;
        Assert.Equal(expected, document.Status);
        Assert.Empty(document.ContentBytes);
        Assert.True(document.ContentLength > 0);
        Assert.True(await rig.Storage.ExistsAsync(document.StoragePath!));
    }

    [Fact]
    public async Task File_Bytes_Stay_Until_The_Last_Job_Using_The_Document_Ends()
    {
        var rig = new Rig();
        var extractor = new BlockFirstExtractionProvider();
        rig.Processor = ProcessorWith(rig, extractor);
        var (firstJob, documentId) = await SeedInto(rig, rig.Jobs, "Invoice Number: 1");
        var secondJob = Guid.NewGuid();
        await rig.Jobs.SaveAsync(new DocumentProcessingJob { JobId = secondJob, DocumentId = documentId, Status = "Queued", CurrentStage = "Queued", CreatedAtUtc = DateTimeOffset.UtcNow });

        var first = rig.Processor.ProcessJobAsync(firstJob);
        await extractor.FirstStarted.Task;
        await rig.Processor.ProcessJobAsync(secondJob);
        var document = (await rig.Legacy.GetByIdAsync(documentId))!;
        Assert.NotEmpty(document.ContentBytes);

        extractor.Release.SetResult();
        await first;
        Assert.Empty(document.ContentBytes);
    }

    [Fact]
    public async Task A_Call_That_Times_Out_Fails_The_Document_Instead_Of_Leaving_It_In_Processing()
    {
        var rig = new Rig();
        rig.Processor = ProcessorWith(rig, new TimingOutExtractionProvider());
        var (jobId, documentId) = await SeedInto(rig, rig.Jobs, "Invoice Number: 1");

        await rig.Processor.ProcessJobAsync(jobId);

        Assert.Equal(DocumentStatus.Failed, (await rig.Legacy.GetByIdAsync(documentId))!.Status);
        Assert.Equal("Failed", (await rig.Jobs.GetAsync(jobId))!.Status);
    }

    [Fact]
    public async Task Stopping_The_Server_Does_Not_Fail_The_Document()
    {
        var rig = new Rig();
        using var stopping = new CancellationTokenSource();
        rig.Processor = ProcessorWith(rig, new TimingOutExtractionProvider(stopping));
        var (jobId, documentId) = await SeedInto(rig, rig.Jobs, "Invoice Number: 1");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Processor.ProcessJobAsync(jobId, stopping.Token));

        Assert.Equal(DocumentStatus.Processing, (await rig.Legacy.GetByIdAsync(documentId))!.Status);
    }

    private sealed class TimingOutExtractionProvider(CancellationTokenSource? stopping = null) : LegacyExtractionProvider
    {
        public Task<ExtractionResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            stopping?.Cancel();
            throw new TaskCanceledException("timed out");
        }
    }

    private static BackgroundDocumentProcessor ProcessorWith(Rig rig, LegacyExtractionProvider extractor) =>
        new(rig.Documents, rig.Jobs, rig.Storage, rig.Queue, rig.Legacy, new TestOcrProvider(), extractor, new TestExtractionStorageService(rig.Legacy),
            new KeywordEngine(), RealResolver(), new NoopLogger<BackgroundDocumentProcessor>(), new RecordingReviewRecordService(), rig.State);

    private sealed class BlockFirstExtractionProvider : LegacyExtractionProvider
    {
        private int _calls;
        public readonly TaskCompletionSource FirstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ExtractionResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                FirstStarted.SetResult();
                await Release.Task;
            }

            return await new TestExtractionProvider().ProcessAsync(document, cancellationToken);
        }
    }

    private sealed class SelectiveExtractionProvider : LegacyExtractionProvider
    {
        public Task<ExtractionResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default) =>
            Encoding.UTF8.GetString(document.ContentBytes).Contains("BAD", StringComparison.Ordinal) ? throw new InvalidOperationException("extraction boom") : new TestExtractionProvider().ProcessAsync(document, cancellationToken);
    }

    private static async Task<(Guid JobId, Guid DocumentId)> SeedInto(Rig rig, ApplicationProcessingJobRepository jobs, string content)
    {
        var documentId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var path = await rig.Storage.SaveAsync(CreateFile("a.pdf", "application/pdf", content));
        await rig.Documents.SaveAsync(new Document { Id = documentId, FileName = "a.pdf", StoragePath = path, ContentType = "application/pdf", FileSize = content.Length, Status = "Queued", CurrentStage = "Queued", CreatedAtUtc = DateTimeOffset.UtcNow });
        await jobs.SaveAsync(new DocumentProcessingJob { JobId = jobId, DocumentId = documentId, Status = "Queued", CurrentStage = "Queued", CreatedAtUtc = DateTimeOffset.UtcNow });
        await rig.Legacy.UpsertAsync(new DocumentContext(Guid.NewGuid(), "a.pdf", "application/pdf", content.Length, sourceSystem: "Capture", sourceDocumentType: "Invoice", createdBy: "tester", displayFileName: "a.pdf", version: 1, currentStage: ProcessingStage.Queued)
        {
            Id = documentId,
            StoragePath = path,
            ContentBytes = Encoding.UTF8.GetBytes(content),
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.Queued,
            UploadedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        return (jobId, documentId);
    }

    [Fact]
    public async Task A_Job_That_Cannot_Even_Be_Loaded_Does_Not_Stop_The_Worker()
    {
        var rig = Rig.Create();
        var (jobId, documentId) = await rig.SeedAsync();

        await WithRunningWorker(rig.Processor, async () =>
        {
            await rig.Queue.QueueAsync(Guid.NewGuid());
            await rig.Queue.QueueAsync(jobId);
            await WaitUntilAsync(async () => (await rig.Legacy.GetByIdAsync(documentId))!.Status == DocumentStatus.ReviewRequired);
            return 0;
        });

        Assert.Equal(0, rig.State.Snapshot().UnexpectedFailures);
    }

    [Fact]
    public async Task Startup_Recovery_Requeues_Queued_And_Interrupted_Jobs_Oldest_First_And_Leaves_Finished_Ones()
    {
        var rig = Rig.Create();
        var interrupted = await rig.SeedAsync("Processing");
        var queued = await rig.SeedAsync("Queued");
        var done = await rig.SeedAsync("Completed");
        var failed = await rig.SeedAsync("Failed");
        (await rig.Jobs.GetAsync(interrupted.JobId))!.CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10);

        var recovered = await rig.Processor.RecoverUnfinishedJobsAsync();

        Assert.Equal(2, recovered);
        Assert.Equal([interrupted.JobId, queued.JobId], await rig.DrainQueueAsync());
        Assert.Equal("Queued", (await rig.Jobs.GetAsync(interrupted.JobId))!.Status);
        Assert.Equal("Completed", (await rig.Jobs.GetAsync(done.JobId))!.Status);
        Assert.Equal("Failed", (await rig.Jobs.GetAsync(failed.JobId))!.Status);
        Assert.Equal(2, rig.State.Snapshot().RecoveredJobs);
    }

    [Fact]
    public async Task A_Recovered_Job_Is_Processed_To_Review_And_A_Duplicate_Queue_Entry_Is_Skipped()
    {
        var rig = Rig.Create();
        var (jobId, documentId) = await rig.SeedAsync("Processing");

        await WithRunningWorker(rig.Processor, async () =>
        {
            await rig.Queue.QueueAsync(jobId); // the original entry, as if the enqueue had also succeeded
            await WaitUntilAsync(async () => (await rig.Legacy.GetByIdAsync(documentId))!.Status == DocumentStatus.ReviewRequired);
            await rig.Queue.QueueAsync(jobId); // a duplicate after completion must not run again
            await WaitUntilAsync(async () => rig.State.Snapshot().JobsHandled >= 3);
            return 0;
        });

        var document = (await rig.Legacy.GetByIdAsync(documentId))!;
        Assert.Equal(1, document.AuditTrail.Count(a => a.Action == HistoryEventTypes.ExtractionStarted));
        Assert.Equal("Completed", (await rig.Jobs.GetAsync(jobId))!.Status);
    }

    [Fact]
    public async Task Recovery_Failure_Is_Logged_And_The_Worker_Still_Starts()
    {
        var jobs = new FlakyJobRepository { FailUpdate = _ => true };
        var rig = new Rig();
        rig.Processor = new BackgroundDocumentProcessor(rig.Documents, jobs, rig.Storage, rig.Queue, rig.Legacy, new TestOcrProvider(), new TestExtractionProvider(),
            new TestExtractionStorageService(rig.Legacy), new KeywordEngine(), RealResolver(), new NoopLogger<BackgroundDocumentProcessor>(), new RecordingReviewRecordService(), rig.State);
        await SeedInto(rig, jobs, "Invoice Number: 1");
        var interrupted = await SeedInto(rig, jobs, "x");
        (await jobs.GetAsync(interrupted.JobId))!.Status = "Processing";

        await WithRunningWorker(rig.Processor, async () =>
        {
            await WaitUntilAsync(() => Task.FromResult(rig.State.Snapshot().Running));
            return 0;
        });

        Assert.True(rig.State.Snapshot().EverStarted);
    }

    // ---- IDP-EX-002: OCR that cannot run is recorded, never invented ----

    private sealed class UnavailableOcr : LegacyOcrProvider
    {
        public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default) =>
            throw new OcrUnavailableException("OCR of PDF pages is not available here.");
    }

    [Fact]
    public async Task Unavailable_Ocr_Is_Recorded_As_OcrFailed_And_Leaves_No_Ocr_Result_But_The_Document_Continues()
    {
        var (doc, spy, _) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1\nTotal: 5", ocr: new UnavailableOcr());

        Assert.Null(doc.OcrResult);
        var failed = Assert.Single(doc.AuditTrail, a => a.Action == HistoryEventTypes.OcrFailed);
        Assert.Equal(nameof(OcrUnavailableException), failed.Metadata[HistoryEventTypes.ErrorMetadata.ErrorCode]);
        Assert.Contains("not available", failed.Metadata[HistoryEventTypes.ErrorMetadata.Message]);
        Assert.DoesNotContain(HistoryEventTypes.OcrCompleted, doc.AuditTrail.Select(a => a.Action));
        Assert.Equal(1, spy.Calls);
        Assert.Equal(DocumentStatus.ReviewRequired, doc.Status);
    }

    private sealed class NotNeededOcr : LegacyOcrProvider
    {
        public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default) =>
            throw new OcrNotNeededException("The PDF has a text layer.");
    }

    [Fact]
    public async Task A_Pdf_With_Its_Own_Text_Records_OcrNotNeeded_And_No_Failure()
    {
        var (doc, _, _) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1\nTotal: 5", ocr: new NotNeededOcr());

        Assert.Null(doc.OcrResult);
        Assert.Contains(HistoryEventTypes.OcrNotNeeded, doc.AuditTrail.Select(a => a.Action));
        Assert.DoesNotContain(HistoryEventTypes.OcrFailed, doc.AuditTrail.Select(a => a.Action));
        Assert.Equal(HistoryCategories.System, HistoryEventTypes.Catalogue[HistoryEventTypes.OcrNotNeeded].Category);
    }

    [Fact]
    public async Task Working_Ocr_Still_Records_OcrCompleted_And_No_Failure()
    {
        var (doc, _, _) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1\nTotal: 5");

        Assert.NotNull(doc.OcrResult);
        Assert.Contains(HistoryEventTypes.OcrCompleted, doc.AuditTrail.Select(a => a.Action));
        Assert.DoesNotContain(HistoryEventTypes.OcrFailed, doc.AuditTrail.Select(a => a.Action));
    }

    [Fact]
    public async Task A_Different_Ocr_Error_Is_Not_Swallowed_And_Fails_The_Job()
    {
        var (doc, _, _) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1", ocr: new ExplodingOcr());

        Assert.Equal(DocumentStatus.Failed, doc.Status);
    }

    private sealed class ExplodingOcr : LegacyOcrProvider
    {
        public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default) => throw new InvalidOperationException("ocr boom");
    }

    // ---- IDP-EX-003: the processor tells a real extraction from a fallback and from an empty one ----

    private static IEnumerable<string> AuditActions(DocumentContext doc) => doc.AuditTrail.Select(a => a.Action);

    [Fact]
    public async Task Real_Extraction_Records_No_Fallback_Or_Empty_Event()
    {
        var (doc, _, _) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1\nTotal: 5");

        Assert.Equal(ExtractionOutcome.Real, doc.ExtractionResult!.Outcome);
        Assert.Contains(HistoryEventTypes.ExtractionCompleted, AuditActions(doc));
        Assert.DoesNotContain(HistoryEventTypes.ExtractionFallbackUsed, AuditActions(doc));
        Assert.DoesNotContain(HistoryEventTypes.ExtractionEmpty, AuditActions(doc));
    }

    [Fact]
    public async Task Fallback_Extraction_Records_FallbackUsed_With_Source_And_Reason_And_Still_Reaches_Review()
    {
        var spy = new SpyExtractionProvider { Metadata = ExtractionResultMetadata.Fallback(ExtractionSource.OcrTextFallback, "DllNotFoundException: libSkiaSharp", "DllNotFoundException", "trace-1") };

        var (doc, _, _) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1\nTotal: 5", spy: spy);

        var entry = Assert.Single(doc.AuditTrail, a => a.Action == HistoryEventTypes.ExtractionFallbackUsed);
        Assert.Equal("OcrTextFallback", entry.Metadata["extractionSource"]);
        Assert.Equal("True", entry.Metadata["isFallback"]);
        Assert.Equal("DllNotFoundException: libSkiaSharp", entry.Metadata["failureReason"]);
        Assert.Equal("DllNotFoundException", entry.Metadata[HistoryEventTypes.ErrorMetadata.ErrorCode]);
        Assert.Equal("trace-1", entry.Metadata[HistoryEventTypes.ErrorMetadata.StackTraceId]);
        Assert.DoesNotContain(HistoryEventTypes.ExtractionEmpty, AuditActions(doc));
        Assert.Equal(DocumentStatus.ReviewRequired, doc.Status);
    }

    [Fact]
    public async Task Empty_Extraction_Records_ExtractionEmpty()
    {
        var spy = new SpyExtractionProvider { Metadata = ExtractionResultMetadata.Fallback(ExtractionSource.MetadataOnly, "NoOutput"), OnlyMetadataFields = true };

        var (doc, _, _) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1", spy: spy);

        Assert.Equal(ExtractionOutcome.Empty, doc.ExtractionResult!.Outcome);
        var empty = Assert.Single(doc.AuditTrail, a => a.Action == HistoryEventTypes.ExtractionEmpty);
        Assert.Equal("Empty", empty.Metadata["outcome"]);
        Assert.Equal("MetadataOnly", empty.Metadata["extractionSource"]);
        Assert.Contains(HistoryEventTypes.ExtractionFallbackUsed, AuditActions(doc));
    }

    [Fact]
    public async Task Extraction_Exception_Still_Fails_The_Job_And_Records_ExtractionFailed()
    {
        var (doc, _, _) = await RunAsync("a.pdf", "application/pdf", "Invoice", "Invoice Number: 1", spy: new SpyExtractionProvider { Throw = true });

        Assert.Equal(DocumentStatus.Failed, doc.Status);
        var failed = Assert.Single(doc.AuditTrail, a => a.Action == HistoryEventTypes.ExtractionFailed);
        Assert.Equal("InvalidOperationException", failed.Metadata[HistoryEventTypes.ErrorMetadata.ErrorCode]);
        Assert.Equal("extraction boom", failed.Metadata[HistoryEventTypes.ErrorMetadata.Message]);
        Assert.DoesNotContain(doc.AuditTrail, a => a.Action == HistoryEventTypes.OcrFailed);
    }

    // ---- IDP-273473: blank and corrupted files fail at file level and never reach review ----

    private static async Task<(DocumentContext Doc, SpyExtractionProvider Spy, KeywordEngine Engine, RecordingReviewRecordService Reviews)> RunRawAsync(string fileName, string contentType, byte[] bytes, SpyExtractionProvider? spy = null, LegacyOcrProvider? ocr = null)
    {
        var documentRepository = new TestDocumentRepository();
        var jobRepository = new TestJobRepository();
        var storageService = new TestStorageService();
        var legacyRepository = new TestLegacyDocumentRepository();
        spy ??= new SpyExtractionProvider();
        var engine = new KeywordEngine();
        var reviews = new RecordingReviewRecordService();
        var processor = new BackgroundDocumentProcessor(documentRepository, jobRepository, storageService, new TestQueue(), legacyRepository,
            ocr ?? new TestOcrProvider(), spy, new TestExtractionStorageService(legacyRepository), engine, RealResolver(), new NoopLogger<BackgroundDocumentProcessor>(), reviews);

        var id = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var file = new Microsoft.AspNetCore.Http.FormFile(new MemoryStream(bytes), 0, bytes.Length, "document", fileName)
        {
            Headers = new Microsoft.AspNetCore.Http.HeaderDictionary(),
            ContentType = contentType
        };
        var path = await storageService.SaveAsync(file);
        await documentRepository.SaveAsync(new Document { Id = id, FileName = fileName, StoragePath = path, ContentType = contentType, FileSize = bytes.Length, Status = "Queued", CurrentStage = "Queued", CreatedAtUtc = DateTimeOffset.UtcNow });
        await jobRepository.SaveAsync(new DocumentProcessingJob { JobId = jobId, DocumentId = id, Status = "Queued", CurrentStage = "Queued", CreatedAtUtc = DateTimeOffset.UtcNow });
        await legacyRepository.UpsertAsync(new DocumentContext(Guid.NewGuid(), fileName, contentType, bytes.Length, sourceSystem: "Capture", sourceDocumentType: "Invoice", createdBy: "tester", displayFileName: fileName, version: 1, currentStage: ProcessingStage.Queued)
        {
            Id = id,
            StoragePath = path,
            ContentBytes = bytes,
            Status = DocumentStatus.Processing,
            CurrentStage = ProcessingStage.Queued,
            UploadedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        await processor.ProcessJobAsync(jobId, CancellationToken.None);
        return ((await legacyRepository.GetByIdAsync(id))!, spy, engine, reviews);
    }

    private static void AssertFailedAtFileLevel(DocumentContext doc, SpyExtractionProvider spy, KeywordEngine engine, RecordingReviewRecordService reviews, string reasonCode, string? text = null)
    {
        text ??= DocumentFailureReasons.Get(reasonCode).Text;
        Assert.Equal(DocumentStatus.Failed, doc.Status);
        Assert.Equal(0, engine.Calls);
        Assert.Empty(reviews.Ensured);
        var failed = Assert.Single(doc.AuditTrail, a => a.Action == HistoryEventTypes.ProcessingFailed);
        Assert.Equal(reasonCode, failed.Metadata[DocumentFailureReasons.MetadataKey]);
        Assert.Equal(text, failed.Metadata[HistoryEventTypes.ErrorMetadata.Message]);
        Assert.Equal(text, BoldIdp.Application.MappingProfiles.DocumentMappingProfile.ToRepositoryDto(doc).FailureReason);
        Assert.Equal(DocumentFailureReasons.Get(reasonCode).Code, BoldIdp.Application.Processing.DocumentFailureInfo.FileLevelReason(doc)?.Code);
        Assert.False(BoldIdp.Application.MappingProfiles.DocumentMappingProfile.ToRepositoryDto(doc).CanReprocess);
    }

    [Fact]
    public async Task A_truncated_pdf_fails_as_invalid_or_corrupted_and_never_reaches_extraction_or_review()
    {
        var (doc, spy, engine, reviews) = await RunRawAsync("cut.pdf", "application/pdf", "%PDF-1.4\n1 0 obj << /Type /Catalog"u8.ToArray());

        Assert.Equal(0, spy.Calls);
        AssertFailedAtFileLevel(doc, spy, engine, reviews, DocumentFailureReasons.InvalidOrCorruptedDocument);
    }

    [Theory]
    [InlineData("application/pdf", "zero.pdf", new byte[0])]
    [InlineData("application/pdf", "notpdf.pdf", new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x00 })]
    [InlineData("image/png", "bad.png", new byte[] { 0x01, 0x02, 0x03, 0x04 })]
    public async Task Empty_or_wrongly_typed_bytes_fail_as_invalid_or_corrupted(string contentType, string fileName, byte[] bytes)
    {
        var (doc, spy, engine, reviews) = await RunRawAsync(fileName, contentType, bytes);

        Assert.Equal(0, spy.Calls);
        AssertFailedAtFileLevel(doc, spy, engine, reviews, DocumentFailureReasons.InvalidOrCorruptedDocument);
    }

    [Fact]
    public async Task A_valid_pdf_with_readable_content_is_not_failed_at_file_level()
    {
        var (doc, _, _, _) = await RunRawAsync("ok.pdf", "application/pdf", "%PDF-1.4\nInvoice Number: 1\nTotal: 5\n%%EOF"u8.ToArray());

        Assert.Equal(DocumentStatus.ReviewRequired, doc.Status);
        Assert.DoesNotContain(doc.AuditTrail, a => a.Metadata.ContainsKey(DocumentFailureReasons.MetadataKey));
    }

    [Theory]
    [InlineData("blank.pdf", "application/pdf", "%PDF-1.4\n1 0 obj << /Type /Catalog >>\n%%EOF")]
    [InlineData("blank.png", "image/png", "\x89PNG\r\n\x1a\n")]
    [InlineData("whitespace.pdf", "application/pdf", "%PDF-1.4\n1 0 obj << /Type /Catalog >>\n%%EOF")]
    public async Task Blank_or_whitespace_only_document_after_extraction_fails_with_NoExtractableContent_and_creates_no_review(
        string fileName, string contentType, string rawText)
    {
        var bytes = Encoding.Latin1.GetBytes(rawText);
        var (doc, spy, engine, reviews) = await RunRawAsync(fileName, contentType, bytes, new SpyExtractionProvider { Blank = true }, new BlankOcr());

        Assert.Equal(1, spy.Calls);
        AssertFailedAtFileLevel(doc, spy, engine, reviews, DocumentFailureReasons.NoExtractableContent,
            contentType == "image/png" ? DocumentContentCheck.BlankImageReason : DocumentContentCheck.EmptyDocumentReason);
    }

    [Fact]
    public async Task Noise_only_ocr_result_on_blank_image_fails_with_NoExtractableContent()
    {
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
        var (doc, spy, engine, reviews) = await RunRawAsync("noise.png", "image/png", pngBytes, new SpyExtractionProvider { Blank = true }, new BlankOcr());

        Assert.Equal(1, spy.Calls);
        AssertFailedAtFileLevel(doc, spy, engine, reviews, DocumentFailureReasons.NoExtractableContent, DocumentContentCheck.BlankImageReason);
    }

    private sealed class BlankOcr : LegacyOcrProvider
    {
        public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default)
            => Task.FromResult(new OcrResult { RawText = "   \n\t  " });
    }

    [Fact]
    public async Task Scanned_document_with_readable_ocr_text_continues_to_review()
    {
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
        var (doc, spy, _, reviews) = await RunRawAsync("scan.png", "image/png", pngBytes);

        Assert.Equal(1, spy.Calls);
        Assert.Equal(DocumentStatus.ReviewRequired, doc.Status);
        Assert.Single(reviews.Ensured);
    }

    [Fact]
    public async Task A_document_failed_at_file_level_is_not_reprocessed_but_other_failures_still_are()
    {
        var (blank, _, _, _) = await RunRawAsync("zero.pdf", "application/pdf", []);
        var other = new DocumentContext { Id = Guid.NewGuid(), TenantId = Guid.NewGuid(), Status = DocumentStatus.Failed };
        Assert.NotNull(BoldIdp.Application.Processing.DocumentFailureInfo.FileLevelReason(blank));
        Assert.Null(BoldIdp.Application.Processing.DocumentFailureInfo.FileLevelReason(other));
    }

    private sealed class SpyExtractionProvider : LegacyExtractionProvider
    {
        public bool Blank;
        public int Calls;
        public bool Throw;
        public ExtractionResultMetadata? Metadata;
        public bool OnlyMetadataFields;
        public NormalizedExtractionResult? LastNormalized;

        public async Task<ExtractionResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Throw) throw new InvalidOperationException("extraction boom");
            var result = await new TestExtractionProvider().ProcessAsync(document, cancellationToken);
            if (Blank)
            {
                result.DetailedFields = new[] { new ExtractedField { Name = "FileName", Value = document.FileName, Confidence = 1m } };
                result.Normalized = NormalizedExtractionResult.Empty;
                return result;
            }
            if (Metadata is not null) result.Metadata = Metadata;
            if (OnlyMetadataFields)
            {
                result.DetailedFields = new[] { new ExtractedField { Name = "FileName", Value = document.FileName, Confidence = 1m } };
                result.Normalized = NormalizedExtractionResult.Empty;
                return result;
            }
            result.Normalized = new NormalizedExtractionResult(result.RawJson, null, null, null, null);
            LastNormalized = result.Normalized;
            return result;
        }
    }

    private sealed class KeywordEngine : IClassificationEngine
    {
        public int Calls;
        public bool Throw;
        public NormalizedExtractionResult? LastInput;

        public ClassificationResult Classify(NormalizedExtractionResult? extraction)
        {
            Calls++;
            LastInput = extraction;
            if (Throw) throw new InvalidOperationException("engine boom");
            var text = extraction?.Text ?? string.Empty;
            var type = text.Contains("Invoice Number", StringComparison.OrdinalIgnoreCase) ? "Invoice"
                : text.Contains("PO Number", StringComparison.OrdinalIgnoreCase) ? "Purchase Order" : "Unknown";
            return new ClassificationResult(Guid.Empty, type, type == "Unknown" ? 0m : 0.9m, "Test", "1", "Classified", new[] { type });
        }
    }

    private static BackgroundDocumentProcessor CreateProcessor(
        TestDocumentRepository documentRepository,
        TestJobRepository jobRepository,
        TestStorageService storageService,
        TestQueue queue,
        TestLegacyDocumentRepository legacyRepository,
        TestOcrProvider ocrProvider,
        TestExtractionProvider extractionProvider,
        TestExtractionStorageService extractionStorage,
        BoldIdp.Application.Reviews.Creation.IReviewRecordService? reviewRecords = null,
        IClassificationEngine? engine = null)
    {
        return new BackgroundDocumentProcessor(
            documentRepository,
            jobRepository,
            storageService,
            queue,
            legacyRepository,
            ocrProvider,
            extractionProvider,
            extractionStorage,
            engine ?? new KeywordEngine(),
            RealResolver(),
            new NoopLogger<BackgroundDocumentProcessor>(),
            reviewRecords);
    }

    /// <summary>The fixtures keep their text as the body; a PDF or PNG gets the header and end marker a real file has (IDP-273473 rejects files without them).</summary>
    private static byte[] FrameAsValidFile(string contentType, byte[] body) => contentType switch
    {
        "application/pdf" => [.. "%PDF-1.4\n"u8, .. body, .. "\n%%EOF"u8],
        "image/png" => [0x89, 0x50, 0x4E, 0x47, (byte)'\n', .. body],
        _ => body
    };

    private static Microsoft.AspNetCore.Http.IFormFile CreateFile(string fileName, string contentType, string content)
    {
        var bytes = FrameAsValidFile(contentType, System.Text.Encoding.UTF8.GetBytes(content));
        var stream = new MemoryStream(bytes);
        return new Microsoft.AspNetCore.Http.FormFile(stream, 0, bytes.Length, "document", fileName)
        {
            Headers = new Microsoft.AspNetCore.Http.HeaderDictionary(),
            ContentType = contentType
        };
    }

    private sealed class TestDocumentRepository : ApplicationDocumentRepository
    {
        private readonly ConcurrentDictionary<Guid, Document> _documents = new();

        public Task SaveAsync(Document document, CancellationToken cancellationToken = default)
        {
            _documents[document.Id] = document;
            return Task.CompletedTask;
        }

        public Task<Document?> GetAsync(Guid documentId, CancellationToken cancellationToken = default)
        {
            _documents.TryGetValue(documentId, out var document);
            return Task.FromResult(document);
        }

        public Task<IReadOnlyCollection<Document>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyCollection<Document> documents = _documents.Values.ToArray();
            return Task.FromResult(documents);
        }

        public Task UpdateAsync(Document document, CancellationToken cancellationToken = default)
        {
            _documents[document.Id] = document;
            return Task.CompletedTask;
        }

        public Task<bool> ExistsAsync(Guid documentId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_documents.ContainsKey(documentId));
        }
    }

    private sealed class TestJobRepository : ApplicationProcessingJobRepository
    {
        private readonly ConcurrentDictionary<Guid, DocumentProcessingJob> _jobs = new();

        public Task SaveAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default)
        {
            _jobs[job.JobId] = job;
            return Task.CompletedTask;
        }

        public Task<DocumentProcessingJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            _jobs.TryGetValue(jobId, out var job);
            return Task.FromResult(job);
        }

        public Task UpdateAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default)
        {
            _jobs[job.JobId] = job;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyCollection<DocumentProcessingJob>> GetQueuedJobsAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyCollection<DocumentProcessingJob> jobs = _jobs.Values.Where(job => string.Equals(job.Status, "Queued", StringComparison.OrdinalIgnoreCase)).ToArray();
            return Task.FromResult(jobs);
        }

        public Task<IReadOnlyCollection<DocumentProcessingJob>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyCollection<DocumentProcessingJob> jobs = _jobs.Values.ToArray();
            return Task.FromResult(jobs);
        }
    }

    private sealed class TestQueue : ApplicationBackgroundJobQueue
    {
        private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>();

        public Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            _channel.Writer.TryWrite(jobId);
            return Task.CompletedTask;
        }

        public async Task<Guid> DequeueAsync(CancellationToken cancellationToken)
        {
            return await _channel.Reader.ReadAsync(cancellationToken);
        }
    }

    private sealed class TestStorageService : ApplicationDocumentStorageService
    {
        private readonly ConcurrentDictionary<string, byte[]> _files = new();

        public async Task<string> SaveAsync(Microsoft.AspNetCore.Http.IFormFile file, CancellationToken cancellationToken = default)
        {
            await using var stream = file.OpenReadStream();
            await using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);

            var fileName = Guid.NewGuid().ToString("N") + Path.GetExtension(file.FileName);
            var storagePath = Path.Combine("storage", "documents", fileName).Replace(Path.DirectorySeparatorChar, '/');
            _files[storagePath] = buffer.ToArray();
            return storagePath;
        }

        public Task<Stream> OpenReadAsync(string storagePath, CancellationToken cancellationToken = default)
        {
            if (!_files.TryGetValue(storagePath, out var bytes))
            {
                throw new FileNotFoundException("The requested document could not be found.", storagePath);
            }

            Stream stream = new MemoryStream(bytes, writable: false);
            return Task.FromResult(stream);
        }

        public Task<bool> ExistsAsync(string storagePath, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_files.ContainsKey(storagePath));
        }

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default)
        {
            _files.TryRemove(storagePath, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class TestLegacyDocumentRepository : LegacyDocumentRepository
    {
        private readonly ConcurrentDictionary<Guid, DocumentContext> _documents = new();

        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            _documents.TryGetValue(id, out var document);
            return Task.FromResult(document);
        }

        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyCollection<DocumentContext> documents = _documents.Values.ToArray();
            return Task.FromResult(documents);
        }

        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            _documents[document.Id] = document;
            return Task.CompletedTask;
        }
    }

    private sealed class TestOcrProvider : LegacyOcrProvider
    {
        public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            var text = Encoding.UTF8.GetString(document.ContentBytes);
            var result = new OcrResult(document.Id, "TestOcrProvider", text, 0.99m);
            return Task.FromResult(result);
        }
    }

    private sealed class TestExtractionProvider : LegacyExtractionProvider
    {
        public Task<ExtractionResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            var text = Encoding.UTF8.GetString(document.ContentBytes);
            var fields = text
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split(':', 2, StringSplitOptions.TrimEntries))
                .Where(parts => parts.Length == 2)
                .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.OrdinalIgnoreCase);

            if (fields.Count == 0)
            {
                fields["FileName"] = document.FileName;
            }

            var detailedFields = fields.Select((pair, index) => new ExtractedField
            {
                Name = pair.Key,
                Value = pair.Value,
                Confidence = 1m,
                PageNumber = 1,
                Source = "TestExtractionProvider",
                LocationMetadata = null,
                ConfidenceSource = "Test",
                Id = Guid.NewGuid()
            }).ToArray();

            var result = new ExtractionResult(document.Id, "TestExtractionProvider", fields, detailedFields, text)
            {
                OverallConfidence = 0.95m
            };

            return Task.FromResult(result);
        }
    }

    private sealed class TestExtractionStorageService : LegacyExtractionStorageService
    {
        private readonly TestLegacyDocumentRepository _documentRepository;
        private readonly ConcurrentDictionary<Guid, DocumentExtraction> _extractions = new();

        public TestExtractionStorageService(TestLegacyDocumentRepository documentRepository)
        {
            _documentRepository = documentRepository;
        }

        public async Task<DocumentExtraction> SaveExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default)
        {
            _extractions[extraction.Id] = extraction;

            var document = await _documentRepository.GetByIdAsync(extraction.DocumentId, cancellationToken);
            if (document is not null)
            {
                document.ExtractionResult = ExtractionPersistenceMapper.ToExtractionResult(extraction);
                await _documentRepository.UpsertAsync(document, cancellationToken);
            }

            return extraction;
        }

        public Task<DocumentExtraction?> GetExtractionAsync(Guid extractionId, CancellationToken cancellationToken = default)
        {
            _extractions.TryGetValue(extractionId, out var extraction);
            return Task.FromResult(extraction);
        }

        public Task<DocumentExtraction?> GetExtractionByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default)
        {
            var extraction = _extractions.Values.FirstOrDefault(item => item.DocumentId == documentId);
            return Task.FromResult(extraction);
        }

        public Task<IReadOnlyCollection<FieldHighlight>> GetHighlightsAsync(Guid documentId, CancellationToken cancellationToken = default)
        {
            IReadOnlyCollection<FieldHighlight> highlights = Array.Empty<FieldHighlight>();
            return Task.FromResult(highlights);
        }
    }

    private sealed class FixedTenantProvider : BoldIdp.Application.ITenantProvider
    {
        public Guid GetTenantId() => BoldIdp.Application.DefaultTenant.Id;
    }

    /// <summary>Records whether the legacy document row already existed at the moment the job row was saved.</summary>
    private sealed class DocumentCheckingJobRepository(TestLegacyDocumentRepository legacy) : ApplicationProcessingJobRepository
    {
        private readonly TestJobRepository _inner = new();

        public bool Saved { get; private set; }

        public bool DocumentExistedWhenJobWasSaved { get; private set; }

        public async Task SaveAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default)
        {
            Saved = true;
            DocumentExistedWhenJobWasSaved = await legacy.GetByIdAsync(job.DocumentId, cancellationToken) is not null;
            await _inner.SaveAsync(job, cancellationToken);
        }

        public Task<DocumentProcessingJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default) => _inner.GetAsync(jobId, cancellationToken);

        public Task UpdateAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default) => _inner.UpdateAsync(job, cancellationToken);

        public Task<IReadOnlyCollection<DocumentProcessingJob>> GetQueuedJobsAsync(CancellationToken cancellationToken = default) => _inner.GetQueuedJobsAsync(cancellationToken);

        public Task<IReadOnlyCollection<DocumentProcessingJob>> GetAllAsync(CancellationToken cancellationToken = default) => _inner.GetAllAsync(cancellationToken);
    }

    private sealed class NoopLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => false;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose()
            {
            }
        }
    }
}
