using System.Collections.Concurrent;
using System.Threading.Channels;
using Bold.IDP.Application.Abstractions.Queue;
using BoldIdp.Application.Processing;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.Documents;
using BoldIdp.Domain.Processing;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.SharedKernel;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using ApplicationDocumentRepository = BoldIdp.Application.Abstractions.Repositories.IDocumentRepository;
using ApplicationProcessingJobRepository = BoldIdp.Application.Abstractions.Repositories.IProcessingJobRepository;

namespace BoldIdp.UnitTests;

/// <summary>
/// Schema-change reprocessing reuses the saved extraction (no OCR, no extractor run), runs on its own queue with several workers,
/// and documents on a disabled or deleted package keep using its last definition.
/// </summary>
public sealed class SchemaRematchTests
{
    // ---- re-match --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_rematch_reuses_the_saved_extraction_and_matches_it_to_the_current_schema_without_ocr_or_extraction()
    {
        var rig = await Rig.CreateAsync();
        var (docId, jobId) = await rig.AddDocumentUnderReprocessAsync();

        await rig.Processor.RematchJobAsync(jobId);

        Assert.Equal(0, rig.Ocr.Calls);
        Assert.Equal(0, rig.Extractor.Calls);
        Assert.Equal(1, rig.Replay.Calls);
        var doc = (await rig.Legacy.GetByIdAsync(docId))!;
        Assert.Equal(DocumentStatus.ReviewRequired, doc.Status);
        Assert.Contains(doc.AuditTrail, a => a.Action.StartsWith(HistoryEventTypes.SchemaRematched, StringComparison.Ordinal));
        // "Invoice Number" on the document is matched to the schema's renamed field.
        var saved = rig.Extractions.Latest(docId)!;
        Assert.Contains(saved.Fields, f => f.FieldName == "InvoiceNo" && f.FieldValue == "INV-1");
        var job = (await rig.Jobs.GetAsync(jobId))!;
        Assert.Equal("Completed", job.Status);
    }

    [Fact]
    public async Task A_rematch_falls_back_to_full_processing_when_the_saved_extraction_cannot_be_reused()
    {
        var rig = await Rig.CreateAsync();
        rig.Replay.ReturnNothing = true;
        var (docId, jobId) = await rig.AddDocumentUnderReprocessAsync();

        await rig.Processor.RematchJobAsync(jobId);

        Assert.Equal(1, rig.Ocr.Calls);
        Assert.Equal(1, rig.Extractor.Calls);
        Assert.Equal(DocumentStatus.ReviewRequired, (await rig.Legacy.GetByIdAsync(docId))!.Status);
    }

    [Fact]
    public async Task Rematch_jobs_run_in_parallel_on_their_own_queue()
    {
        var rig = await Rig.CreateAsync();
        rig.Replay.Delay = TimeSpan.FromMilliseconds(150);
        var queue = new ChannelRematchQueue();
        var jobs = new List<Guid>();
        for (var i = 0; i < 8; i++)
        {
            var (_, jobId) = await rig.AddDocumentUnderReprocessAsync();
            jobs.Add(jobId);
            await queue.QueueAsync(jobId);
        }

        var worker = new RematchWorker(queue, rig.Processor, Microsoft.Extensions.Options.Options.Create(new RematchOptions { Workers = 4 }), new NoopLogger<RematchWorker>());
        using var cts = new CancellationTokenSource();
        await worker.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var states = await Task.WhenAll(jobs.Select(j => rig.Jobs.GetAsync(j)));
            if (states.All(s => s!.Status == "Completed")) break;
            await Task.Delay(25);
        }

        await cts.CancelAsync();
        await worker.StopAsync(CancellationToken.None);

        var final = await Task.WhenAll(jobs.Select(j => rig.Jobs.GetAsync(j)));
        Assert.All(final, j => Assert.Equal("Completed", j!.Status));
        Assert.True(rig.Replay.MaxConcurrent >= 2, $"expected parallel re-match, max concurrency was {rig.Replay.MaxConcurrent}");
        Assert.True(rig.Replay.MaxConcurrent <= 4);
        Assert.Equal(0, rig.Extractor.Calls);
    }

    [Fact]
    public void Worker_count_is_kept_within_bounds()
    {
        var rig = Rig.CreateAsync().GetAwaiter().GetResult();
        RematchWorker Make(int n) => new(new ChannelRematchQueue(), rig.Processor, Microsoft.Extensions.Options.Options.Create(new RematchOptions { Workers = n }), new NoopLogger<RematchWorker>());
        Assert.Equal(1, Make(0).Workers);
        Assert.Equal(RematchOptions.MaxWorkers, Make(500).Workers);
        Assert.Equal(4, new RematchOptions().Workers);
    }

    [Fact]
    public async Task A_superseded_review_queues_a_rematch_job_on_the_rematch_queue_not_the_upload_queue()
    {
        var reviews = new InMemoryReviewRepository();
        var review = Review.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "invoice.pdf", "Invoice", [ReviewReason.ManualReviewRequired], Array.Empty<DocumentExtractionField>(), DateTime.UtcNow);
        await reviews.SaveAsync(review);
        var jobs = new JobRepo();
        var uploads = new ChannelUploadQueue();
        var rematch = new ChannelRematchQueue();
        var processor = new ReviewEventProcessor(reviews, jobs, uploads, new NoopLogger<ReviewEventProcessor>(), rematch: rematch);

        await processor.ProcessAsync(new ReviewSuperseded(review.Id, review.TenantId, BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview, "schema changed", "", DateTime.UtcNow), default);

        var job = Assert.Single(await jobs.GetAllAsync());
        Assert.Equal(Rematch.Stage, job.CurrentStage);
        Assert.Equal(0, uploads.Count);
        Assert.Equal(job.JobId, await rematch.DequeueAsync(default));
    }

    // ---- manual reprocess: classify again from the saved extraction ------------------------------------------------------

    [Fact]
    public async Task A_manual_reprocess_classifies_again_from_the_saved_extraction_without_ocr_or_extraction()
    {
        var rig = await Rig.CreateAsync();
        var (docId, jobId) = await rig.AddDocumentUnderReprocessAsync();
        var job = (await rig.Jobs.GetAsync(jobId))!;
        job.CurrentStage = ManualReprocess.ReclassifyStage;

        await rig.Processor.ProcessJobAsync(jobId);

        Assert.Equal(0, rig.Ocr.Calls);
        Assert.Equal(0, rig.Extractor.Calls);
        Assert.Equal(1, rig.Replay.Calls);
        Assert.Equal(1, rig.Engine.Calls);
        var doc = (await rig.Legacy.GetByIdAsync(docId))!;
        Assert.Equal(DocumentStatus.ReviewRequired, doc.Status);
        Assert.Contains(doc.AuditTrail, a => a.Action.StartsWith(HistoryEventTypes.SavedExtractionReused, StringComparison.Ordinal));
        Assert.Contains(doc.AuditTrail, a => a.Action.StartsWith(HistoryEventTypes.ClassificationCompleted, StringComparison.Ordinal));
        Assert.Equal("Completed", (await rig.Jobs.GetAsync(jobId))!.Status);
    }

    [Fact]
    public async Task A_manual_reprocess_runs_ocr_and_extraction_when_the_saved_extraction_cannot_be_reused()
    {
        var rig = await Rig.CreateAsync();
        rig.Replay.ReturnNothing = true;
        var (_, jobId) = await rig.AddDocumentUnderReprocessAsync();
        (await rig.Jobs.GetAsync(jobId))!.CurrentStage = ManualReprocess.ReclassifyStage;

        await rig.Processor.ProcessJobAsync(jobId);

        Assert.Equal(1, rig.Ocr.Calls);
        Assert.Equal(1, rig.Extractor.Calls);
        Assert.Equal(1, rig.Engine.Calls);
    }

    [Fact]
    public async Task A_normal_upload_job_never_reuses_a_saved_extraction()
    {
        var rig = await Rig.CreateAsync();
        var (_, jobId) = await rig.AddDocumentUnderReprocessAsync();
        (await rig.Jobs.GetAsync(jobId))!.CurrentStage = "Queued";

        await rig.Processor.ProcessJobAsync(jobId);

        Assert.Equal(0, rig.Replay.Calls);
        Assert.Equal(1, rig.Extractor.Calls);
    }

    // ---- parallel upload processing --------------------------------------------------------------------------------------

    [Fact]
    public async Task Uploaded_documents_are_processed_in_parallel_by_several_workers()
    {
        var docs = new DocRepo();
        var jobs = new JobRepo();
        var legacy = new LegacyRepo();
        var files = new Storage();
        var extractor = new CountingExtractor { Delay = TimeSpan.FromMilliseconds(150) };
        var queue = new ChannelUploadQueue();
        var processor = new BackgroundDocumentProcessor(docs, jobs, files, queue, legacy, new CountingOcr(), extractor, new ExtractionStore(), new InvoiceEngine(),
            new DocumentSchemaResolver(new StaticSchemaMatchEngine(new SystemSchemaPackageLibrary())), new NoopLogger<BackgroundDocumentProcessor>(),
            options: Microsoft.Extensions.Options.Options.Create(new ProcessingOptions { Workers = 4 }));
        Assert.Equal(4, processor.Workers);

        var ids = new List<Guid>();
        for (var i = 0; i < 8; i++)
        {
            var id = Guid.NewGuid();
            var path = $"documents/{id:N}.txt";
            files.Put(path, System.Text.Encoding.UTF8.GetBytes("Invoice Number: INV-" + i));
            await docs.SaveAsync(new Document { Id = id, FileName = $"invoice{i}.txt", StoragePath = path, ContentType = "text/plain" });
            var job = new DocumentProcessingJob { DocumentId = id, Status = "Queued", CurrentStage = "Queued" };
            await jobs.SaveAsync(job);
            await queue.QueueAsync(job.JobId);
            ids.Add(job.JobId);
        }

        using var cts = new CancellationTokenSource();
        await processor.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && (await Task.WhenAll(ids.Select(j => jobs.GetAsync(j)))).Any(j => j!.Status != "Completed"))
            await Task.Delay(25);
        await cts.CancelAsync();
        try { await processor.StopAsync(CancellationToken.None); } catch (OperationCanceledException) { }

        Assert.All(await Task.WhenAll(ids.Select(j => jobs.GetAsync(j))), j => Assert.Equal("Completed", j!.Status));
        Assert.Equal(8, extractor.Calls);
        Assert.True(extractor.MaxConcurrent >= 2, $"expected parallel processing, max concurrency was {extractor.MaxConcurrent}");
        Assert.True(extractor.MaxConcurrent <= 4);
    }

    [Fact]
    public void Upload_worker_count_follows_the_setting_or_the_machine()
    {
        Assert.Equal(6, ProcessingOptions.Resolve(6, 2));
        Assert.Equal(ProcessingOptions.MaxWorkers, ProcessingOptions.Resolve(100, 2));
        Assert.Equal(1, ProcessingOptions.Resolve(0, 1));
        Assert.Equal(2, ProcessingOptions.Resolve(0, 4));
        Assert.Equal(4, ProcessingOptions.Resolve(0, 32));
    }

    // ---- disabled / deleted packages ------------------------------------------------------------------------------------

    [Fact]
    public async Task Documents_on_a_disabled_or_deleted_package_keep_using_its_last_definition()
    {
        var repo = new InMemorySchemaPackageRepository(new NoSystemPackages());
        var package = Package("invoice", enabled: false, "InvoiceNo");
        await repo.AddAsync(package);

        var disabled = await ReviewScope.FindPackageAsync(repo, "invoice", default);
        Assert.NotNull(disabled);
        Assert.False(await ReviewScope.IsActiveAsync(repo, "Invoice", default));

        var record = (await repo.GetAsync(package.PackageId))!;
        Assert.True(await repo.ReplaceAsync(record, record with { Archive = new SchemaPackageArchive(DateTimeOffset.UtcNow, "admin", "retired") }));
        var deleted = await ReviewScope.FindPackageAsync(repo, "Invoice", default);
        Assert.NotNull(deleted);
        Assert.Equal("InvoiceNo", deleted!.Schema.Fields.Single().Name);
        Assert.Null(await ReviewScope.FindPackageAsync(repo, "Receipt", default));
    }

    [Fact]
    public async Task The_enabled_package_wins_over_a_disabled_one_with_the_same_schema_name()
    {
        var repo = new InMemorySchemaPackageRepository(new NoSystemPackages());
        await repo.AddAsync(Package("old", enabled: false, "OldField"));
        var oldRecord = (await repo.GetAsync(new PackageId("old")))!;
        await repo.ReplaceAsync(oldRecord, oldRecord with { Archive = new SchemaPackageArchive(DateTimeOffset.UtcNow, "admin", null) });
        await repo.AddAsync(Package("new", enabled: true, "NewField"));

        var found = await ReviewScope.FindPackageAsync(repo, "Invoice", default);
        Assert.Equal("NewField", found!.Schema.Fields.Single().Name);
        Assert.True(await ReviewScope.IsActiveAsync(repo, "Invoice", default));
    }

    [Fact]
    public async Task Package_usage_counts_documents_under_review_and_still_processing()
    {
        var repo = new InMemorySchemaPackageRepository(new NoSystemPackages());
        await repo.AddAsync(Package("invoice", enabled: true, "InvoiceNo"));
        var tenant = BoldIdp.Application.TenantGuard.EnsureTenant((Guid?)null);
        var reviews = new InMemoryReviewRepository();
        await reviews.SaveAsync(Review.Create(tenant, Guid.NewGuid(), Guid.NewGuid(), "a.pdf", "Invoice", "Invoice", "1.0", [ReviewReason.ManualReviewRequired], Array.Empty<DocumentExtractionField>(), DateTime.UtcNow));
        await reviews.SaveAsync(Review.Create(tenant, Guid.NewGuid(), Guid.NewGuid(), "b.pdf", "Receipt", "Receipt", "1.0", [ReviewReason.ManualReviewRequired], Array.Empty<DocumentExtractionField>(), DateTime.UtcNow));
        var legacy = new LegacyRepo();
        var processing = new DocumentContext { Id = Guid.NewGuid(), SchemaName = "Invoice" };
        processing.TransitionTo(DocumentStatus.Processing);
        await legacy.UpsertAsync(processing);
        await legacy.UpsertAsync(new DocumentContext { Id = Guid.NewGuid(), SchemaName = "Invoice" });
        var service = new SchemaChangeService(repo, null!, reviews, null!, null!, legacy);

        var usage = (await service.UsageAsync("invoice", default))!;

        Assert.Equal("Invoice", usage.SchemaName);
        Assert.Equal(1, usage.UnderReview);
        Assert.Equal(0, usage.OpenNow);
        Assert.Equal(1, usage.Processing);
        Assert.Null(usage.ReplacedBy);
        Assert.Null(await service.UsageAsync("missing", default));
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private static SchemaPackage Package(string id, bool enabled, params string[] fields)
    {
        var meta = new PackageMetadata(new PackageId(id), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow, SchemaSource.TenantDefined, enabled);
        var schema = new SchemaDefinition("Invoice", "Invoice", fields.Select((f, i) => new FieldDefinition(f, FieldDataType.String, false, null, i + 1)).ToList());
        return new SchemaPackage(meta, "Invoice", "Invoice", schema, new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(), [], []);
    }

    private sealed class Rig
    {
        public required BackgroundDocumentProcessor Processor { get; init; }
        public required DocRepo Documents { get; init; }
        public required JobRepo Jobs { get; init; }
        public required LegacyRepo Legacy { get; init; }
        public required ExtractionStore Extractions { get; init; }
        public required CountingOcr Ocr { get; init; }
        public required CountingExtractor Extractor { get; init; }
        public required FakeReplay Replay { get; init; }
        public required Storage Files { get; init; }
        public required InvoiceEngine Engine { get; init; }

        public static async Task<Rig> CreateAsync()
        {
            var packages = new InMemorySchemaPackageRepository(new NoSystemPackages());
            await packages.AddAsync(Package("invoice", enabled: true, "InvoiceNo", "Total"));
            var docs = new DocRepo();
            var jobs = new JobRepo();
            var legacy = new LegacyRepo();
            var extractions = new ExtractionStore();
            var ocr = new CountingOcr();
            var extractor = new CountingExtractor();
            var replay = new FakeReplay();
            var files = new Storage();
            var engine = new InvoiceEngine();
            var processor = new BackgroundDocumentProcessor(docs, jobs, files, new ChannelUploadQueue(), legacy, ocr, extractor, extractions, engine,
                new DocumentSchemaResolver(new StaticSchemaMatchEngine(new SystemSchemaPackageLibrary())), new NoopLogger<BackgroundDocumentProcessor>(),
                packages: packages, replay: replay, rematchQueue: new ChannelRematchQueue());
            return new Rig { Processor = processor, Documents = docs, Jobs = jobs, Legacy = legacy, Extractions = extractions, Ocr = ocr, Extractor = extractor, Replay = replay, Files = files, Engine = engine };
        }

        /// <summary>A document whose review was closed by a schema change: Processing, stage ReprocessRequired, with a saved extraction.</summary>
        public async Task<(Guid DocumentId, Guid JobId)> AddDocumentUnderReprocessAsync()
        {
            var id = Guid.NewGuid();
            var path = "documents/" + id.ToString("N") + ".txt";
            Files.Put(path, System.Text.Encoding.UTF8.GetBytes("Invoice Number: INV-1\nTotal: 10"));
            await Documents.SaveAsync(new Document { Id = id, FileName = "invoice.txt", StoragePath = path, ContentType = "text/plain", Status = "ReviewRequired", CurrentStage = "ExtractionCompleted" });
            var legacy = new DocumentContext
            {
                Id = id, TenantId = Guid.Parse("00000000-0000-0000-0000-000000000001"), FileName = "invoice.txt", DisplayFileName = "invoice.txt",
                DocumentType = "Invoice", ClassificationConfidence = 0.9m, SchemaName = "Invoice", SchemaVersion = "1.0",
                CurrentStage = ProcessingStage.ReprocessRequired
            };
            legacy.TransitionTo(DocumentStatus.Processing);
            await Legacy.UpsertAsync(legacy);
            await Extractions.SaveExtractionAsync(new DocumentExtraction(id, "Invoice", ExtractionEngineNames.SyncfusionSmartDataExtraction, "1", 90m, DateTimeOffset.UtcNow,
                [new DocumentExtractionField { FieldName = "InvoiceNumber", FieldValue = "INV-1", Confidence = 90m, Source = "x", ValidationStatus = "Validated" }], "{}", "{}"));
            var job = new DocumentProcessingJob { DocumentId = id, Status = "Queued", CurrentStage = Rematch.Stage };
            await Jobs.SaveAsync(job);
            return (id, job.JobId);
        }
    }

    private sealed class FakeReplay : IExtractionReplay
    {
        private int _running;
        public int Calls;
        public int MaxConcurrent;
        public bool ReturnNothing;
        public TimeSpan Delay = TimeSpan.Zero;

        public ExtractionResult? Replay(DocumentContext document, DocumentExtraction saved)
        {
            Interlocked.Increment(ref Calls);
            var now = Interlocked.Increment(ref _running);
            int seen;
            while ((seen = MaxConcurrent) < now && Interlocked.CompareExchange(ref MaxConcurrent, now, seen) != seen) { }
            try
            {
                if (Delay > TimeSpan.Zero) Thread.Sleep(Delay);
                if (ReturnNothing) return null;
                var fields = new[]
                {
                    new ExtractedField { Name = "Invoice No", Value = "INV-1", Confidence = 0.9m, PageNumber = 1, Source = "x" },
                    new ExtractedField { Name = "Total", Value = "10", Confidence = 0.9m, PageNumber = 1, Source = "x" }
                };
                return new ExtractionResult(document.Id, ExtractionEngineNames.SyncfusionSmartDataExtraction, ExtractedFieldNaming.ToFieldMap(fields), fields, "{}");
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }

    private sealed class CountingOcr : IOcrProvider
    {
        public int Calls;
        public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new OcrResult(document.Id, "Test", System.Text.Encoding.UTF8.GetString(document.ContentBytes), 0.99m));
        }
    }

    private sealed class CountingExtractor : IExtractionProvider
    {
        private int _running;
        public int Calls;
        public int MaxConcurrent;
        public TimeSpan Delay = TimeSpan.Zero;

        public async Task<ExtractionResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            var now = Interlocked.Increment(ref _running);
            int seen;
            while ((seen = MaxConcurrent) < now && Interlocked.CompareExchange(ref MaxConcurrent, now, seen) != seen) { }
            try
            {
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
                return Build(document);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }

        private static ExtractionResult Build(DocumentContext document)
        {
            var fields = new[] { new ExtractedField { Name = "Invoice Number", Value = "INV-1", Confidence = 0.9m, PageNumber = 1, Source = "x" } };
            return new ExtractionResult(document.Id, "Test", ExtractedFieldNaming.ToFieldMap(fields), fields, "{}")
            {
                Normalized = new NormalizedExtractionResult("Invoice Number: INV-1", null, null, null, null, null, null, null, null)
            };
        }
    }

    private sealed class InvoiceEngine : IClassificationEngine
    {
        public int Calls;
        public ClassificationResult Classify(NormalizedExtractionResult? extraction)
        {
            Interlocked.Increment(ref Calls);
            return new(Guid.Empty, "Invoice", 0.9m, "Test", "1", "Classified", ["Invoice"]);
        }
    }

    private sealed class ExtractionStore : IExtractionStorageService
    {
        private readonly ConcurrentQueue<DocumentExtraction> _items = new();
        public DocumentExtraction? Latest(Guid documentId) => _items.Where(e => e.DocumentId == documentId).LastOrDefault();
        public Task<DocumentExtraction> SaveExtractionAsync(DocumentExtraction extraction, CancellationToken cancellationToken = default) { _items.Enqueue(extraction); return Task.FromResult(extraction); }
        public Task<DocumentExtraction?> GetExtractionAsync(Guid extractionId, CancellationToken cancellationToken = default) => Task.FromResult(_items.FirstOrDefault(e => e.Id == extractionId));
        public Task<DocumentExtraction?> GetExtractionByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default) => Task.FromResult(Latest(documentId));
        public Task<IReadOnlyCollection<FieldHighlight>> GetHighlightsAsync(Guid documentId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<FieldHighlight>>([]);
    }

    private sealed class DocRepo : ApplicationDocumentRepository
    {
        private readonly ConcurrentDictionary<Guid, Document> _items = new();
        public Task SaveAsync(Document document, CancellationToken cancellationToken = default) { _items[document.Id] = document; return Task.CompletedTask; }
        public Task<Document?> GetAsync(Guid documentId, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(documentId));
        public Task<IReadOnlyCollection<Document>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<Document>>(_items.Values.ToArray());
        public Task UpdateAsync(Document document, CancellationToken cancellationToken = default) { _items[document.Id] = document; return Task.CompletedTask; }
        public Task<bool> ExistsAsync(Guid documentId, CancellationToken cancellationToken = default) => Task.FromResult(_items.ContainsKey(documentId));
    }

    private sealed class JobRepo : ApplicationProcessingJobRepository
    {
        private readonly ConcurrentDictionary<Guid, DocumentProcessingJob> _items = new();
        public Task SaveAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default) { _items[job.JobId] = job; return Task.CompletedTask; }
        public Task<DocumentProcessingJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(jobId));
        public Task UpdateAsync(DocumentProcessingJob job, CancellationToken cancellationToken = default) { _items[job.JobId] = job; return Task.CompletedTask; }
        public Task<IReadOnlyCollection<DocumentProcessingJob>> GetQueuedJobsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentProcessingJob>>(_items.Values.Where(j => j.Status == "Queued").ToArray());
        public Task<IReadOnlyCollection<DocumentProcessingJob>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentProcessingJob>>(_items.Values.ToArray());
    }

    private sealed class LegacyRepo : BoldIdp.Domain.IDocumentRepository
    {
        private readonly ConcurrentDictionary<Guid, DocumentContext> _items = new();
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>(_items.Values.ToArray());
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) { _items[document.Id] = document; return Task.CompletedTask; }
    }

    private sealed class Storage : Bold.IDP.Application.Abstractions.Storage.IDocumentStorageService
    {
        private readonly ConcurrentDictionary<string, byte[]> _files = new();
        public void Put(string path, byte[] bytes) => _files[path] = bytes;
        public Task<string> SaveAsync(Microsoft.AspNetCore.Http.IFormFile file, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(string storagePath, CancellationToken cancellationToken = default) => Task.FromResult<Stream>(new MemoryStream(_files[storagePath], writable: false));
        public Task<bool> ExistsAsync(string storagePath, CancellationToken cancellationToken = default) => Task.FromResult(_files.ContainsKey(storagePath));
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) { _files.TryRemove(storagePath, out _); return Task.CompletedTask; }
    }

    private sealed class ChannelUploadQueue : IBackgroundJobQueue
    {
        private readonly Channel<Guid> _jobs = Channel.CreateUnbounded<Guid>();
        public int Count => _jobs.Reader.Count;
        public Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default) { _jobs.Writer.TryWrite(jobId); return Task.CompletedTask; }
        public async Task<Guid> DequeueAsync(CancellationToken cancellationToken) => await _jobs.Reader.ReadAsync(cancellationToken);
    }

    private sealed class ChannelRematchQueue : IRematchQueue
    {
        private readonly Channel<Guid> _jobs = Channel.CreateUnbounded<Guid>();
        public Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default) { _jobs.Writer.TryWrite(jobId); return Task.CompletedTask; }
        public async Task<Guid> DequeueAsync(CancellationToken cancellationToken) => await _jobs.Reader.ReadAsync(cancellationToken);
    }

    private sealed class NoSystemPackages : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private sealed class NoopLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => false;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
    }
}
