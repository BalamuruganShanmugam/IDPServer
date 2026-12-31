using System.Text;
using BoldIdp.Application.Abstractions.Repositories;
using Bold.IDP.Application.Abstractions.Queue;
using Bold.IDP.Application.Abstractions.Storage;
using BoldIdp.Domain;
using BoldIdp.Domain.Documents;
using BoldIdp.Domain.Processing;
using BoldIdp.Application.Reviews.Creation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ApplicationBackgroundJobQueue = Bold.IDP.Application.Abstractions.Queue.IBackgroundJobQueue;
using ApplicationDocumentRepository = BoldIdp.Application.Abstractions.Repositories.IDocumentRepository;
using ApplicationDocumentStorageService = Bold.IDP.Application.Abstractions.Storage.IDocumentStorageService;
using ApplicationProcessingJobRepository = BoldIdp.Application.Abstractions.Repositories.IProcessingJobRepository;
using LegacyDocumentRepository = BoldIdp.Domain.IDocumentRepository;
using LegacyExtractionStorageService = BoldIdp.Domain.IExtractionStorageService;
using LegacyExtractionProvider = BoldIdp.Domain.IExtractionProvider;
using LegacyOcrProvider = BoldIdp.Domain.IOcrProvider;

namespace BoldIdp.Application.Processing;

public sealed class BackgroundDocumentProcessor : BackgroundService
{
    private const string DocumentStatusProcessing = "Processing";
    private const string DocumentStatusReviewRequired = "ReviewRequired";
    private const string DocumentStatusCompleted = "Completed";
    private const string DocumentStatusFailed = "Failed";

    private const string StageQueued = "Queued";
    private const string StageOcrProcessing = "OCRProcessing";
    private const string StageClassificationProcessing = "ClassificationProcessing";
    private const string StageExtractionProcessing = "ExtractionProcessing";
    private const string StageValidationProcessing = "ValidationProcessing";
    private const string StageExtractionCompleted = "ExtractionCompleted";
    private const string StageCompleted = "Completed";
    private const string StageFailed = "Failed";

    private readonly ApplicationDocumentRepository _documentRepository;
    private readonly ApplicationProcessingJobRepository _processingJobRepository;
    private readonly ApplicationDocumentStorageService _documentStorageService;
    private readonly ApplicationBackgroundJobQueue _backgroundJobQueue;
    private readonly LegacyDocumentRepository _legacyDocumentRepository;
    private readonly LegacyOcrProvider _ocrProvider;
    private readonly LegacyExtractionProvider _extractionProvider;
    private readonly LegacyExtractionStorageService _extractionStorageService;
    private readonly IClassificationEngine _classificationEngine;
    private readonly SmartTypeFallbackClassifier? _smartFallback;
    private readonly ILogger<BackgroundDocumentProcessor> _logger;
    private readonly BoldIdp.Application.Reviews.Creation.IReviewRecordService? _reviewRecords;

    private readonly ISchemaResolver _schemaResolver;
    private readonly BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? _packages;
    private readonly BoldIdp.Application.SchemaPackages.ActiveSchemaPackageSource? _activePackages;
    private readonly ProcessingWorkerState _workerState;
    private readonly IExtractionReplay? _replay;
    private readonly IRematchQueue? _rematchQueue;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly int _workers;
    private readonly int _maxAttempts;

    // Pause after the queue could not be read, so an outage does not become a busy loop.
    private static readonly TimeSpan QueueRetryDelay = TimeSpan.FromSeconds(2);

    // Jobs running in this process. With several workers the same job id can be dequeued twice at once (startup recovery re-queues
    // jobs that are also still waiting in the queue); the second copy is skipped instead of processing the document twice.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _running = new();

    // A re-match that cannot reuse the saved extraction falls back to full processing; those run one at a time so a schema change
    // never runs many OCR and extractor passes in parallel next to the upload worker.
    private readonly SemaphoreSlim _fullFallback = new(1, 1);

    // Jobs using each document's file bytes right now. The in-memory repository hands every job the same document instance, so the bytes are
    // only released when the last job using them ends.
    private readonly Dictionary<Guid, int> _contentUsers = new();

    private void HoldContent(Guid documentId)
    {
        lock (_contentUsers)
        {
            _contentUsers[documentId] = _contentUsers.GetValueOrDefault(documentId) + 1;
        }
    }

    /// <summary>
    /// Drops the file bytes once processing has ended, whatever the result. The original stays in file storage and is read from there again when
    /// it is needed; without this the in-memory repository keeps every uploaded file for the life of the process.
    /// </summary>
    private void ReleaseContent(Document document, DocumentContext legacyDocument)
    {
        lock (_contentUsers)
        {
            var remaining = _contentUsers.GetValueOrDefault(document.Id) - 1;
            if (remaining > 0)
            {
                _contentUsers[document.Id] = remaining;
                return;
            }

            _contentUsers.Remove(document.Id);
            if (!string.IsNullOrWhiteSpace(document.StoragePath) && !string.IsNullOrWhiteSpace(legacyDocument.StoragePath))
            {
                legacyDocument.ContentBytes = Array.Empty<byte>();
            }
        }
    }

    /// <summary>
    /// Loads the file for a run that reuses the saved extraction: rebuilding it places highlights from the PDF's text layer, and the document type
    /// fallback reads the file. A file that cannot be read is logged and the run continues without it.
    /// </summary>
    private async Task EnsureContentAsync(Document document, DocumentContext legacyDocument, CancellationToken cancellationToken)
    {
        if (legacyDocument.ContentBytes is { Length: > 0 } || string.IsNullOrWhiteSpace(document.StoragePath)) return;
        try
        {
            legacyDocument.ContentBytes = await ReadStorageBytesAsync(document.StoragePath, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The file of DocumentId={DocumentId} could not be read; the saved extraction is reused without it.", document.Id);
        }
    }

    // A failed registry read keeps the previous snapshot of packages; it never fails the document.
    private async Task RefreshPackagesAsync(CancellationToken cancellationToken)
    {
        if (_activePackages is null) return;
        try
        {
            await _activePackages.RefreshAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not refresh schema packages; classification uses the previous set.");
        }
    }

    /// <summary>How many uploaded documents this worker processes at the same time.</summary>
    public int Workers => _workers;

    public BackgroundDocumentProcessor(
        ApplicationDocumentRepository documentRepository,
        ApplicationProcessingJobRepository processingJobRepository,
        ApplicationDocumentStorageService documentStorageService,
        ApplicationBackgroundJobQueue backgroundJobQueue,
        LegacyDocumentRepository legacyDocumentRepository,
        LegacyOcrProvider ocrProvider,
        LegacyExtractionProvider extractionProvider,
        LegacyExtractionStorageService extractionStorageService,
        IClassificationEngine classificationEngine,
        ISchemaResolver schemaResolver,
        ILogger<BackgroundDocumentProcessor> logger,
        BoldIdp.Application.Reviews.Creation.IReviewRecordService? reviewRecords = null,
        ProcessingWorkerState? workerState = null,
        BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? packages = null,
        BoldIdp.Application.SchemaPackages.ActiveSchemaPackageSource? activePackages = null,
        IExtractionReplay? replay = null,
        IRematchQueue? rematchQueue = null,
        Microsoft.Extensions.Options.IOptions<ProcessingOptions>? options = null,
        SmartTypeFallbackClassifier? smartFallback = null,
        IServiceScopeFactory? scopeFactory = null)
    {
        _workers = ProcessingOptions.Resolve(options?.Value.Workers ?? 1, Environment.ProcessorCount);
        _maxAttempts = Math.Max(1, options?.Value.MaxAttempts ?? ProcessingOptions.DefaultMaxAttempts);
        _replay = replay;
        _rematchQueue = rematchQueue;
        _smartFallback = smartFallback;
        _scopeFactory = scopeFactory;
        _activePackages = activePackages;
        _packages = packages;
        _workerState = workerState ?? new ProcessingWorkerState();
        _reviewRecords = reviewRecords;
        _documentRepository = documentRepository;
        _processingJobRepository = processingJobRepository;
        _documentStorageService = documentStorageService;
        _backgroundJobQueue = backgroundJobQueue;
        _legacyDocumentRepository = legacyDocumentRepository;
        _ocrProvider = ocrProvider;
        _extractionProvider = extractionProvider;
        _extractionStorageService = extractionStorageService;
        _classificationEngine = classificationEngine;
        _schemaResolver = schemaResolver;
        _logger = logger;
    }

    public Task ProcessJobAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        RunOnceAsync(jobId, () => ProcessJobCoreAsync(jobId, cancellationToken));

    /// <summary>Runs the job unless the same job is already running in this process.</summary>
    private async Task RunOnceAsync(Guid jobId, Func<Task> run)
    {
        if (!_running.TryAdd(jobId, 0))
        {
            _logger.LogInformation("Processing job {JobId} is already running; this copy is skipped.", jobId);
            return;
        }

        try
        {
            await run();
        }
        finally
        {
            _running.TryRemove(jobId, out _);
        }
    }

    // The rule engine found nothing: try the Syncfusion built-in detector with the packages' ticked fields and keywords added.
    // A failure here never fails the document; it stays Unknown.
    private ClassificationResult? TrySmartFallback(DocumentContext legacyDocument)
    {
        try
        {
            var content = legacyDocument.ContentBytes;
            return content is { Length: > 0 } ? _smartFallback!.TryClassify(content) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Document type fallback failed; the document stays Unknown.");
            return null;
        }
    }

    /// <summary>
    /// Counts this start of the job, before any work, so a file that takes the server down is counted as well. Once the allowed number of
    /// starts is used up, the job and its document are marked Failed and false is returned.
    /// </summary>
    private async Task<bool> TryBeginAttemptAsync(DocumentProcessingJob job, CancellationToken cancellationToken)
    {
        if (job.AttemptCount < _maxAttempts)
        {
            job.AttemptCount++;
            await _processingJobRepository.UpdateAsync(job, cancellationToken);
            return true;
        }

        // The job is ended first: whatever happens while the document is loaded, the queue never hands this job out again.
        _logger.LogError("Processing job {JobId} for DocumentId={DocumentId} was started {Attempts} time(s) and never finished; it is marked Failed.", job.JobId, job.DocumentId, job.AttemptCount);
        job.Status = DocumentStatusFailed;
        job.CurrentStage = StageFailed;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await _processingJobRepository.UpdateAsync(job, cancellationToken);

        var document = await _documentRepository.GetAsync(job.DocumentId, cancellationToken);
        if (document is null)
        {
            return false;
        }

        var legacyDocument = await ResolveLegacyDocumentAsync(document, cancellationToken);
        if (legacyDocument.Status != DocumentStatus.Archived)
        {
            await MarkFailedAsync(document, job, legacyDocument, new ProcessingAttemptsExceededException(job.AttemptCount), cancellationToken);
        }

        return false;
    }

    public async Task ProcessJobCoreAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var job = await _processingJobRepository.GetAsync(jobId, cancellationToken);
        if (job is null)
        {
            _logger.LogWarning("Processing job {JobId} was not found.", jobId);
            return;
        }

        if (string.Equals(job.Status, DocumentStatusCompleted, StringComparison.OrdinalIgnoreCase) || string.Equals(job.Status, DocumentStatusFailed, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("Processing job {JobId} is already {Status}; skipped.", jobId, job.Status);
            return;
        }

        if (!await TryBeginAttemptAsync(job, cancellationToken))
        {
            return;
        }

        var document = await _documentRepository.GetAsync(job.DocumentId, cancellationToken);
        if (document is null)
        {
            _logger.LogWarning("Document {DocumentId} for job {JobId} was not found.", job.DocumentId, jobId);
            job.Status = DocumentStatusFailed;
            job.CurrentStage = StageFailed;
            await _processingJobRepository.UpdateAsync(job, cancellationToken);
            return;
        }

        var legacyDocument = await ResolveLegacyDocumentAsync(document, cancellationToken);
        if (legacyDocument.Status == DocumentStatus.Archived)
        {
            _logger.LogWarning("Processing job {JobId} rejected: document {DocumentId} is Archived and read-only.", jobId, document.Id);
            job.Status = DocumentStatusFailed;
            job.CurrentStage = StageFailed;
            job.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await _processingJobRepository.UpdateAsync(job, cancellationToken); // finished, so a shared queue never hands it out again
            return;
        }

        // One correlation id for the whole processing flow (reuse the upload's id so upload -> approval share it).
        BoldIdp.SharedKernel.CorrelationContext.Current = string.IsNullOrWhiteSpace(legacyDocument.CorrelationId) ? Guid.NewGuid().ToString("N") : legacyDocument.CorrelationId;
        legacyDocument.TenantId = BoldIdp.Application.TenantGuard.EnsureTenant(legacyDocument.TenantId);

        HoldContent(document.Id);
        try
        {
            await ProcessDocumentAsync(document, job, legacyDocument, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // the server is stopping; the job is picked up again
        }
        catch (Exception ex)
        {
            // Includes a cancellation the server did not ask for, such as a call that timed out: the document must not stay in Processing.
            await MarkFailedAsync(document, job, legacyDocument, ex, cancellationToken);
        }
        finally
        {
            ReleaseContent(document, legacyDocument);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _workerState.MarkStarted();
        try
        {
            await RecoverUnfinishedJobsSafelyAsync(stoppingToken);
            // Several uploads are processed at the same time, each loop taking the next job from the shared queue. The database queue
            // hands every job to exactly one worker (claim with lease); the in-memory queue is a multi-reader channel.
            _logger.LogInformation("Document processing started with {Workers} parallel worker(s).", _workers);
            await Task.WhenAll(Enumerable.Range(0, _workers).Select(_ => Task.Run(() => RunLoopAsync(stoppingToken), stoppingToken)));
        }
        finally
        {
            _workerState.MarkStopped();
        }
    }

    private async Task RunLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            Guid jobId;
            try
            {
                jobId = await _backgroundJobQueue.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (!_backgroundJobQueue.IsPermanentFailure(ex))
            {
                // For example a database outage that outlasts EF Core's own retries. Without this the loop ended and never came back.
                _logger.LogError(ex, "Reading the processing queue failed; retrying.");
                await Task.Delay(QueueRetryDelay, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
                continue;
            }

            await ProcessJobSafelyAsync(jobId, stoppingToken);
        }
    }

    /// <summary>
    /// IDP-BG-001: one bad job must never stop the worker. <see cref="ProcessJobAsync"/> already turns a processing failure into a Failed document, but
    /// that failure handler can itself throw (a repository error while marking the job failed), and any other unexpected error would otherwise end
    /// the hosted service, after which no queued job is ever processed again. Everything except shutdown is logged and the loop continues.
    /// </summary>
    private async Task ProcessJobSafelyAsync(Guid jobId, CancellationToken stoppingToken)
    {
        try
        {
            await ProcessJobAsync(jobId, stoppingToken);
            _workerState.RecordJobHandled();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _workerState.RecordUnexpectedFailure(ex);
            _logger.LogError(ex, "Processing job {JobId} failed unexpectedly and could not be recorded; the worker continues with the next job.", jobId);
        }
    }

    private async Task RecoverUnfinishedJobsSafelyAsync(CancellationToken cancellationToken)
    {
        if (_backgroundJobQueue.ReclaimsUnfinishedJobs)
        {
            return; // The shared queue hands unfinished jobs out again once their lease runs out; resetting them here could take a job from a running server.
        }

        try
        {
            await RecoverUnfinishedJobsAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Startup recovery of unfinished processing jobs failed; the worker starts without it.");
        }
    }

    /// <summary>
    /// IDP-OP-001: puts unfinished jobs back on the queue when the worker starts. A job still <c>Queued</c> may never have been enqueued (the upload saves
    /// the job first and enqueues second), and a job still <c>Processing</c> was interrupted, because at startup no other run can own it. Interrupted
    /// jobs go back to <c>Queued</c> before they are enqueued. Finished jobs are left alone, and a job that is also already waiting in the queue is
    /// harmless: the second pick-up finds it finished and skips it. Returns how many jobs were put back on the queue.
    /// <para>
    /// Limit: the job store and the queue are in memory, so a full process restart loses both and there is nothing to recover. This covers a worker
    /// restart or a failed enqueue inside a running process, and becomes restart recovery once the job store is durable.
    /// </para>
    /// </summary>
    public async Task<int> RecoverUnfinishedJobsAsync(CancellationToken cancellationToken = default)
    {
        var recovered = 0;
        var jobs = (await _processingJobRepository.GetAllAsync(cancellationToken))
            .Where(job => string.Equals(job.Status, StageQueued, StringComparison.OrdinalIgnoreCase) || string.Equals(job.Status, DocumentStatusProcessing, StringComparison.OrdinalIgnoreCase))
            .OrderBy(job => job.CreatedAtUtc)
            .ToList();

        foreach (var job in jobs)
        {
            var rematch = IsRematch(job) && _rematchQueue is not null;
            if (string.Equals(job.Status, DocumentStatusProcessing, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Processing job {JobId} for DocumentId={DocumentId} was interrupted at {Stage}; re-queuing it.", job.JobId, job.DocumentId, job.CurrentStage);
                job.Status = StageQueued;
                job.CurrentStage = rematch ? Rematch.Stage : StageQueued;
                job.Progress = 0;
                job.UpdatedAtUtc = DateTimeOffset.UtcNow;
                await _processingJobRepository.UpdateAsync(job, cancellationToken);
            }
            else
            {
                _logger.LogInformation("Re-queuing unfinished processing job {JobId} for DocumentId={DocumentId}.", job.JobId, job.DocumentId);
            }

            if (rematch)
            {
                await _rematchQueue!.QueueAsync(job.JobId, cancellationToken);
            }
            else
            {
                await _backgroundJobQueue.QueueAsync(job.JobId, cancellationToken);
            }

            recovered++;
        }

        _workerState.RecordRecovery(recovered);
        _logger.LogInformation("Startup recovery re-queued {RecoveredJobs} unfinished processing job(s).", recovered);
        return recovered;
    }

    private static bool IsRematch(DocumentProcessingJob job) => string.Equals(job.CurrentStage, Rematch.Stage, StringComparison.Ordinal);

    /// <summary>
    /// Schema-change reprocessing. The document's saved extraction is rebuilt from the extractor's raw output (no OCR, no extractor run),
    /// matched again to the current schema, saved, and a new review is created with the schema's current confidence, required flags and
    /// rules. Classification and the assigned schema stay as they are. When the saved extraction cannot be reused the document is
    /// processed in full. Safe to call from several workers at once for different documents.
    /// </summary>
    public Task RematchJobAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        RunOnceAsync(jobId, () => RematchJobCoreAsync(jobId, cancellationToken));

    private async Task RematchJobCoreAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _processingJobRepository.GetAsync(jobId, cancellationToken);
        if (job is null)
        {
            _logger.LogWarning("Re-match job {JobId} was not found.", jobId);
            return;
        }

        if (string.Equals(job.Status, DocumentStatusCompleted, StringComparison.OrdinalIgnoreCase) || string.Equals(job.Status, DocumentStatusFailed, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("Re-match job {JobId} is already {Status}; skipped.", jobId, job.Status);
            return;
        }

        if (!await TryBeginAttemptAsync(job, cancellationToken))
        {
            return;
        }

        var document = await _documentRepository.GetAsync(job.DocumentId, cancellationToken);
        if (document is null)
        {
            _logger.LogWarning("Document {DocumentId} for re-match job {JobId} was not found.", job.DocumentId, jobId);
            job.Status = DocumentStatusFailed;
            job.CurrentStage = StageFailed;
            await _processingJobRepository.UpdateAsync(job, cancellationToken);
            return;
        }

        var legacyDocument = await ResolveLegacyDocumentAsync(document, cancellationToken);
        if (legacyDocument.Status == DocumentStatus.Archived)
        {
            job.Status = DocumentStatusFailed;
            job.CurrentStage = StageFailed;
            job.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await _processingJobRepository.UpdateAsync(job, cancellationToken);
            return;
        }

        BoldIdp.SharedKernel.CorrelationContext.Current = string.IsNullOrWhiteSpace(legacyDocument.CorrelationId) ? Guid.NewGuid().ToString("N") : legacyDocument.CorrelationId;
        legacyDocument.TenantId = BoldIdp.Application.TenantGuard.EnsureTenant(legacyDocument.TenantId);

        HoldContent(document.Id);
        try
        {
            var replayed = string.IsNullOrWhiteSpace(legacyDocument.SchemaName) ? null : await TryReplaySavedExtractionAsync(document, legacyDocument, cancellationToken);
            if (replayed is null)
            {
                _logger.LogInformation("Re-match of DocumentId={DocumentId} cannot reuse the saved extraction; processing it in full.", document.Id);
                await _fullFallback.WaitAsync(cancellationToken);
                try
                {
                    await ProcessDocumentAsync(document, job, legacyDocument, cancellationToken);
                }
                finally
                {
                    _fullFallback.Release();
                }

                return;
            }

            _logger.LogInformation("Re-match started for JobId={JobId} DocumentId={DocumentId} Schema={Schema}", job.JobId, document.Id, legacyDocument.SchemaName);
            legacyDocument.AddAudit(HistoryEventTypes.SchemaRematched);
            // The job keeps its re-match stage until it finishes, so the upload queue never picks it up.
            await UpdateStateAsync(document, job, legacyDocument, DocumentStatusProcessing, StageExtractionProcessing, 50, DocumentStatusProcessing, Rematch.Stage, 50, DocumentStatus.Processing, ProcessingStage.ExtractionProcessing, 50, cancellationToken);

            legacyDocument.ExtractionResult = replayed;
            await MatchSaveAndReviewAsync(document, job, legacyDocument, replayed.Normalized, cancellationToken);
            _logger.LogInformation("Re-match completed for JobId={JobId} DocumentId={DocumentId}", job.JobId, document.Id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // the server is stopping; the job is picked up again
        }
        catch (Exception ex)
        {
            // Includes a cancellation the server did not ask for, such as a call that timed out: the document must not stay in Processing.
            await MarkFailedAsync(document, job, legacyDocument, ex, cancellationToken);
        }
        finally
        {
            ReleaseContent(document, legacyDocument);
        }
    }

    private async Task ProcessDocumentAsync(Document document, DocumentProcessingJob job, DocumentContext legacyDocument, CancellationToken cancellationToken)
    {
        // Read before the first state update, which moves the job's stage on.
        var reclassify = string.Equals(job.CurrentStage, ManualReprocess.ReclassifyStage, StringComparison.Ordinal);
        // ST-SCHSEL 10: a re-match that must run in full keeps the schema a person picked.
        var picked = IsRematch(job) && legacyDocument.ClassificationResult is { SchemaReview: SchemaReviewReason.PickedByPerson } pick ? pick : null;
        _logger.LogInformation(
            "Processing started for JobId={JobId} DocumentId={DocumentId} Stage={Stage}",
            job.JobId,
            document.Id,
            StageQueued);

        legacyDocument.AddAudit(HistoryEventTypes.ProcessingQueued);
        legacyDocument.AddAudit(HistoryEventTypes.ProcessingStarted);
        await UpdateStateAsync(document, job, legacyDocument, DocumentStatusProcessing, StageQueued, 0, DocumentStatusProcessing, StageQueued, 0, DocumentStatus.Processing, ProcessingStage.Queued, 0, cancellationToken);

        // A manual reprocess (default) classifies again from the saved extraction: no OCR, no extractor run. It falls back to the full
        // pipeline when the saved extraction cannot be reused (none yet, or a fallback result).
        var replayed = reclassify ? await TryReplaySavedExtractionAsync(document, legacyDocument, cancellationToken) : null;
        if (replayed is not null)
        {
            legacyDocument.ExtractionResult = replayed;
            legacyDocument.AddAudit(HistoryEventTypes.SavedExtractionReused, metadata: new Dictionary<string, string> { ["fieldCount"] = replayed.DetailedFields.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            _logger.LogInformation("Reprocess of DocumentId={DocumentId} reuses the saved extraction; classifying again.", document.Id);
        }
        else
        {
            await RunOcrAndPrepareClassificationAsync(document, job, legacyDocument, cancellationToken);
        }

        var normalized = legacyDocument.ExtractionResult?.Normalized;

        _logger.LogInformation(
            "Classification started for JobId={JobId} DocumentId={DocumentId} Stage={Stage}",
            job.JobId,
            document.Id,
            StageClassificationProcessing);

        await UpdateStateAsync(document, job, legacyDocument, DocumentStatusProcessing, StageClassificationProcessing, 50, DocumentStatusProcessing, StageClassificationProcessing, 50, DocumentStatus.Processing, ProcessingStage.ClassificationProcessing, 50, cancellationToken);

        // Classification runs once over the same normalized extraction instance; file name, extension, MIME type and upload hint are never inputs.
        legacyDocument.AddAudit(HistoryEventTypes.ClassificationStarted);
        var classificationSucceeded = false;
        var forceReview = false;
        try
        {
            // FR-7D.10: classify against the current enabled packages, custom ones included.
            await RefreshPackagesAsync(cancellationToken);
            var classification = picked ?? _classificationEngine.Classify(normalized);
            if (picked is null && _smartFallback is not null && string.Equals(classification.DocumentType, "Unknown", StringComparison.OrdinalIgnoreCase))
            {
                classification = TrySmartFallback(legacyDocument) ?? classification;
            }

            // AI (requirements FR-3): only when the rules are unsure. Its answer may replace the type; a failure keeps the rules' type.
            if (picked is null && await RunAiClassificationAsync(document, legacyDocument, classification, normalized, cancellationToken) is { } ai)
            {
                classification = ai.Result;
                forceReview = ai.ForceReview;
            }
            classification.DocumentId = legacyDocument.Id;
            legacyDocument.ClassificationResult = classification;
            classificationSucceeded = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Classification failed for DocumentId={DocumentId}; continuing as Unknown.", document.Id);
            legacyDocument.ClassificationResult = new ClassificationResult(
                legacyDocument.Id, "Unknown", 0m, "Bold-IDP-RuleBased", "1.0", "Failed", new[] { "Unknown" })
            {
                ClassifiedAtUtc = DateTimeOffset.UtcNow
            };
            legacyDocument.AddAudit(HistoryEventTypes.ClassificationFailed, metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [HistoryEventTypes.ErrorMetadata.ErrorCode] = ex.GetType().Name,
                [HistoryEventTypes.ErrorMetadata.ErrorSource] = nameof(ProcessingStage.ClassificationProcessing),
                [HistoryEventTypes.ErrorMetadata.Message] = ex.Message
            });
        }

        // Classify once, persist once: copy the engine result onto the document so every reader uses stored values.
        var classified = legacyDocument.ClassificationResult!;
        legacyDocument.DocumentType = classified.DocumentType;
        legacyDocument.ClassificationConfidence = classified.ClassificationConfidence;
        legacyDocument.ClassificationSource = classified.ClassificationSource.ToString();
        legacyDocument.ClassificationTimestamp = classified.ClassifiedAtUtc;
        legacyDocument.MatchedSchema = classified.MatchedSchema;
        if (classificationSucceeded)
        {
            legacyDocument.AddAudit(HistoryEventTypes.ClassificationCompleted, metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["documentType"] = legacyDocument.DocumentType ?? string.Empty,
                ["classificationConfidence"] = (legacyDocument.ClassificationConfidence ?? 0m).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["classificationSource"] = legacyDocument.ClassificationSource ?? string.Empty,
                ["schemaReview"] = classified.SchemaReview?.ToString() ?? string.Empty,
                ["schemaScores"] = string.Join("; ", (classified.SchemaCandidates ?? []).Select(c => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{c.SchemaName} {c.Score:0.00}")))
            });
        }

        // Resolve once, persist once: schema metadata comes from the persisted type via the single resolver call.
        var schema = _schemaResolver.Resolve(legacyDocument.DocumentType, legacyDocument.MatchedSchema);
        legacyDocument.SchemaName = schema.SchemaName;
        legacyDocument.SchemaVersion = schema.SchemaVersion.ToString();
        legacyDocument.SchemaSource = schema.SchemaSource.ToString();
        legacyDocument.AddAudit(HistoryEventTypes.SchemaAssigned, metadata: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["schemaName"] = legacyDocument.SchemaName,
            ["schemaVersion"] = legacyDocument.SchemaVersion,
            ["documentType"] = legacyDocument.DocumentType ?? string.Empty,
            ["source"] = legacyDocument.SchemaSource
        });

        _logger.LogInformation(
            "Classification completed for JobId={JobId} DocumentId={DocumentId} Stage={Stage}",
            job.JobId,
            document.Id,
            StageClassificationProcessing);

        await MatchSaveAndReviewAsync(document, job, legacyDocument, normalized, cancellationToken, forceReview);
    }

    /// <summary>
    /// The schema-dependent tail shared by full processing and re-match: match labels to the schema, save the extraction, create the review.
    /// </summary>
    private async Task MatchSaveAndReviewAsync(Document document, DocumentProcessingJob job, DocumentContext legacyDocument, NormalizedExtractionResult? normalized, CancellationToken cancellationToken, bool forceReview = false)
    {
        // REQ-3 (FR-7D.8): with the schema known, match the document's labels to schema fields (field name, then description).
        await UpdateStateAsync(document, job, legacyDocument, DocumentStatusProcessing, StageExtractionProcessing, 75, DocumentStatusProcessing, job.CurrentStage == Rematch.Stage ? Rematch.Stage : StageExtractionProcessing, 75, DocumentStatus.Processing, ProcessingStage.ExtractionProcessing, 75, cancellationToken);
        legacyDocument.AddAudit(HistoryEventTypes.ExtractionStarted);
        var package = await BoldIdp.Application.Reviews.Workspace.ReviewScope.FindPackageAsync(_packages, legacyDocument.SchemaName, cancellationToken);
        if (package is not null && legacyDocument.ExtractionResult is { DetailedFields.Count: > 0 } extracted)
        {
            var matchFields = extracted.DetailedFields.ToList();
            BoldIdp.Application.Extraction.SchemaFieldMatcher.PlaceTableRows(matchFields, package.Schema);
            var ambiguous = BoldIdp.Application.Extraction.SchemaFieldMatcher.Apply(matchFields, package.Schema);
            BoldIdp.Application.Extraction.SchemaFieldMatcher.JoinNameParts(matchFields, package.Schema);
            extracted.DetailedFields = matchFields;
            if (ambiguous.Count > 0)
                _logger.LogInformation("Schema matching left {Count} ambiguous label(s) unmatched for DocumentId={DocumentId}: {Labels}",
                    ambiguous.Count, document.Id, string.Join(", ", ambiguous));
        }

        // AI (requirements FR-4): fields the rules left empty, ambiguous or unsure are asked of the tenant's LLM, when AI is on.
        var aiOutcome = package is null ? null : await RunAiExtractionAsync(document, legacyDocument, package, normalized, cancellationToken);

        var persistedExtraction = await _extractionStorageService.SaveExtractionAsync(
            ExtractionPersistenceMapper.ToDocumentExtraction(legacyDocument),
            cancellationToken);

        legacyDocument.ExtractionResult = ExtractionPersistenceMapper.ToExtractionResult(persistedExtraction);
        if (normalized is not null && legacyDocument.ExtractionResult is not null)
        {
            // The normalized result is not persisted; carry the same instance forward for downstream consumers.
            legacyDocument.ExtractionResult.Normalized = normalized;
        }
        legacyDocument.AddAudit(HistoryEventTypes.ExtractionCompleted, metadata: new Dictionary<string, string> { ["confidence"] = (legacyDocument.ExtractionResult?.OverallConfidence ?? 0m).ToString(System.Globalization.CultureInfo.InvariantCulture), ["fieldCount"] = (legacyDocument.ExtractionResult?.DetailedFields.Count ?? 0).ToString() });
        legacyDocument.AddAudit("PersistenceCompleted");

        _logger.LogInformation(
            "Extraction and persistence completed for JobId={JobId} DocumentId={DocumentId} Stage={Stage}",
            job.JobId,
            document.Id,
            StageExtractionCompleted);

        // Review record first: if creation fails the job is marked Failed, so a ReviewRequired document never exists without a Review.
        // V1: no straight-through processing. Every successfully processed document gets a Review record and enters the queue,
        // so the pipeline never assigns Ready (the status stays in the enum for existing data).
        // Phase 1 auto approval (S-012): mandatory fields all have values at or above their thresholds -> Completed without a review.
        // A document no schema recognised (type Unknown, the Document Classifier fallback) is never auto approved: it goes to review.
        await UpdateStateAsync(document, job, legacyDocument, DocumentStatusProcessing, StageValidationProcessing, 90, DocumentStatusProcessing, job.CurrentStage == Rematch.Stage ? Rematch.Stage : StageValidationProcessing, 90, DocumentStatus.Processing, ProcessingStage.ValidationRequired, 90, cancellationToken);
        legacyDocument.AddAudit("ValidationStarted");

        var autoApproval = AutoApprovalEvaluator.Evaluate(legacyDocument.ClassificationResult, package,
            legacyDocument.ExtractionResult?.DetailedFields ?? []);
        // FR-3, FR-5: when AI was needed but failed (or was unsure of the type), the rules' result is kept and a person reviews it.
        if (autoApproval.AutoApprove && !forceReview && aiOutcome?.Status != BoldIdp.Application.Ai.AiExtractionStatus.Failed)
        {
            legacyDocument.TransitionTo(DocumentStatus.Ready);
            legacyDocument.TransitionTo(DocumentStatus.Completed);
            legacyDocument.CurrentStage = ProcessingStage.ExtractionCompleted;
            legacyDocument.Progress = 100;
            legacyDocument.AddAudit(HistoryEventTypes.ProcessingCompleted);
            legacyDocument.AddAudit(HistoryEventTypes.AutoApproved, "system:auto-approval");
            await _legacyDocumentRepository.UpsertAsync(legacyDocument, cancellationToken);
            await UpdateStateAsync(document, job, legacyDocument, DocumentStatusCompleted, StageCompleted, 100, DocumentStatusCompleted, StageCompleted, 100, DocumentStatus.Completed, ProcessingStage.ExtractionCompleted, 100, cancellationToken);
            if (_scopeFactory is not null)
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var exportHandler = scope.ServiceProvider.GetService<BoldIdp.Application.Exports.CreateExportJobHandler>();
                if (exportHandler is not null)
                {
                    await exportHandler.HandleAutoApprovedAsync(document.Id, cancellationToken);
                }
            }
            return;
        }

        var reviewNeeded = true;
        if (_reviewRecords is not null)
        {
            reviewNeeded = await _reviewRecords.EnsureReviewAsync(legacyDocument, true, cancellationToken) != BoldIdp.Application.Reviews.Creation.ReviewRecordOutcome.NotRequired;
        }

        if (!reviewNeeded)
        {
            legacyDocument.TransitionTo(DocumentStatus.Ready);
            legacyDocument.CurrentStage = ProcessingStage.ExtractionCompleted;
            legacyDocument.Progress = 100;
            legacyDocument.AddAudit(HistoryEventTypes.ProcessingCompleted);
            await _legacyDocumentRepository.UpsertAsync(legacyDocument, cancellationToken);
            await UpdateStateAsync(document, job, legacyDocument, DocumentStatusCompleted, StageCompleted, 100, DocumentStatusCompleted, StageCompleted, 100, DocumentStatus.Ready, ProcessingStage.ExtractionCompleted, 100, cancellationToken);
            return;
        }

        legacyDocument.TransitionTo(DocumentStatus.ReviewRequired);
        legacyDocument.CurrentStage = ProcessingStage.ExtractionCompleted;
        legacyDocument.Progress = 100;
        legacyDocument.AddAudit(HistoryEventTypes.ProcessingCompleted);
        legacyDocument.AddAudit(HistoryEventTypes.ReviewRequired, metadata: new Dictionary<string, string> { ["confidence"] = (legacyDocument.ExtractionResult?.OverallConfidence ?? 0m).ToString(System.Globalization.CultureInfo.InvariantCulture) });
        await _legacyDocumentRepository.UpsertAsync(legacyDocument, cancellationToken);

        _logger.LogInformation(
            "ReviewRequired Entered for DocumentId={DocumentId} Status={Status} CurrentStage={CurrentStage}",
            document.Id,
            DocumentStatusReviewRequired,
            StageExtractionCompleted);

        await UpdateStateAsync(document, job, legacyDocument, DocumentStatusReviewRequired, StageExtractionCompleted, 100, DocumentStatusCompleted, StageCompleted, 100, DocumentStatus.ReviewRequired, ProcessingStage.ExtractionCompleted, 100, cancellationToken);

        _logger.LogInformation(
            "Review required for JobId={JobId} DocumentId={DocumentId} Stage={Stage}",
            job.JobId,
            document.Id,
            StageExtractionCompleted);
    }

    /// <summary>Reads the file, runs OCR and the single extraction call (FR-4).</summary>
    /// <summary>
    /// Runs <see cref="BoldIdp.Application.Ai.AiDocumentClassifier"/> in its own scope. Null when AI classification is not available. An
    /// unexpected error is logged and treated as an AI failure: the rules' type is kept and the document goes to review.
    /// </summary>
    private async Task<BoldIdp.Application.Ai.AiClassificationOutcome?> RunAiClassificationAsync(Document document, DocumentContext legacyDocument,
        ClassificationResult rules, NormalizedExtractionResult? normalized, CancellationToken cancellationToken)
    {
        if (_scopeFactory is null) return null;
        await using var scope = _scopeFactory.CreateAsyncScope();
        var ai = scope.ServiceProvider.GetService<BoldIdp.Application.Ai.AiDocumentClassifier>();
        if (ai is null) return null;
        try
        {
            var outcome = await ai.ClassifyAsync(legacyDocument, rules, normalized, cancellationToken);
            if (outcome.Status != BoldIdp.Application.Ai.AiClassificationStatus.NotRun)
            {
                _logger.LogInformation("AI classification {Status} for DocumentId={DocumentId}: {DocumentType} ({Confidence}), rules said {RulesType} ({RulesConfidence})",
                    outcome.Status, document.Id, outcome.Result.DocumentType, outcome.Result.ClassificationConfidence, rules.DocumentType, rules.ClassificationConfidence);
            }

            return outcome;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "AI classification failed for DocumentId={DocumentId}; the rules' type is kept.", document.Id);
            legacyDocument.AddAudit(HistoryEventTypes.AiClassificationFailed, BoldIdp.Application.Ai.AiFieldExtractionService.Actor,
                metadata: new Dictionary<string, string> { [HistoryEventTypes.ErrorMetadata.Message] = "AI classification failed unexpectedly." });
            return new BoldIdp.Application.Ai.AiClassificationOutcome(BoldIdp.Application.Ai.AiClassificationStatus.Failed, rules, true, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Runs <see cref="BoldIdp.Application.Ai.AiFieldExtractionService"/> in its own scope. The positioned lines are the OCR lines of this run,
    /// or the PDF's text layer (read from storage when this run did not load the file, e.g. a re-match). An unexpected error is logged and
    /// treated as an AI failure, never as a processing failure.
    /// </summary>
    private async Task<BoldIdp.Application.Ai.AiExtractionOutcome?> RunAiExtractionAsync(Document document, DocumentContext legacyDocument,
        BoldIdp.Domain.SchemaPackages.SchemaPackage package, NormalizedExtractionResult? normalized, CancellationToken cancellationToken)
    {
        if (_scopeFactory is null) return null;
        await using var scope = _scopeFactory.CreateAsyncScope();
        var ai = scope.ServiceProvider.GetService<BoldIdp.Application.Ai.AiFieldExtractionService>();
        if (ai is null) return null;
        var textLayer = scope.ServiceProvider.GetService<BoldIdp.Application.Ai.IDocumentTextLayerReader>();

        async Task<IReadOnlyList<OcrTextLine>> ReadLinesAsync(CancellationToken ct)
        {
            if (legacyDocument.OcrResult?.Lines is { Count: > 0 } ocrLines) return ocrLines;
            if (textLayer is null) return [];
            var bytes = legacyDocument.ContentBytes is { Length: > 0 } loaded ? loaded : await ReadStorageBytesAsync(document.StoragePath, ct);
            return textLayer.Read(bytes);
        }

        try
        {
            var outcome = await ai.RunAsync(legacyDocument, package, normalized, ReadLinesAsync, cancellationToken);
            if (outcome.Status != BoldIdp.Application.Ai.AiExtractionStatus.NotRun)
            {
                _logger.LogInformation(
                    "AI extraction {Status} for DocumentId={DocumentId}: {Requested} field(s) asked, {Filled} filled, {Rejected} rejected",
                    outcome.Status, document.Id, outcome.Requested, outcome.Filled, outcome.Rejected);
            }

            return outcome;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "AI extraction failed for DocumentId={DocumentId}; the rules' result is kept.", document.Id);
            legacyDocument.AddAudit(HistoryEventTypes.AiExtractionFailed, BoldIdp.Application.Ai.AiFieldExtractionService.Actor,
                metadata: new Dictionary<string, string> { [HistoryEventTypes.ErrorMetadata.Message] = "AI extraction failed unexpectedly." });
            return new BoldIdp.Application.Ai.AiExtractionOutcome(BoldIdp.Application.Ai.AiExtractionStatus.Failed, 0, 0, 0, ex.GetType().Name);
        }
    }

    private async Task RunOcrAndPrepareClassificationAsync(Document document, DocumentProcessingJob job, DocumentContext legacyDocument, CancellationToken cancellationToken)
    {
        var fileBytes = await ReadStorageBytesAsync(document.StoragePath, cancellationToken);
        legacyDocument.ContentBytes = fileBytes;
        legacyDocument.ContentLength = fileBytes.LongLength;
        legacyDocument.FileSize = fileBytes.LongLength;
        legacyDocument.ContentType = document.ContentType;
        legacyDocument.FileName = document.FileName;
        legacyDocument.DisplayFileName = document.FileName;
        legacyDocument.StoragePath = document.StoragePath;
        legacyDocument.UpdatedAtUtc = DateTimeOffset.UtcNow;

        // IDP-273473: a damaged or incomplete file can never be read, so it fails here and never reaches OCR, review or approval.
        if (DocumentFileInspector.FindCorruption(fileBytes, document.ContentType) is { } corruption)
        {
            throw new DocumentFileFailureException(corruption);
        }

        _logger.LogInformation(
            "OCR started for JobId={JobId} DocumentId={DocumentId} Stage={Stage}",
            job.JobId,
            document.Id,
            StageOcrProcessing);

        await UpdateStateAsync(document, job, legacyDocument, DocumentStatusProcessing, StageOcrProcessing, 25, DocumentStatusProcessing, StageOcrProcessing, 25, DocumentStatus.Processing, ProcessingStage.OCRProcessing, 25, cancellationToken);
        legacyDocument.AddAudit(HistoryEventTypes.OcrStarted);
        try
        {
            legacyDocument.OcrResult = await _ocrProvider.ProcessAsync(legacyDocument, cancellationToken);
            legacyDocument.AddAudit(HistoryEventTypes.OcrCompleted);
            _logger.LogInformation(
                "OCR completed for JobId={JobId} DocumentId={DocumentId} Stage={Stage}",
                job.JobId,
                document.Id,
                StageOcrProcessing);
        }
        catch (OcrNotNeededException)
        {
            // The document already contains its text; the data extractor reads it from there.
            legacyDocument.OcrResult = null;
            legacyDocument.AddAudit(HistoryEventTypes.OcrNotNeeded);
        }
        catch (OcrUnavailableException ex)
        {
            // IDP-EX-002: no OCR result is invented. The standalone OCR stage is not an input to extraction (the data extractor runs its own OCR on
            // scans), so the document continues, but the missing OCR is recorded explicitly instead of looking like a success.
            legacyDocument.OcrResult = null;
            legacyDocument.AddAudit(HistoryEventTypes.OcrFailed, metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [HistoryEventTypes.ErrorMetadata.ErrorCode] = ex.GetType().Name,
                [HistoryEventTypes.ErrorMetadata.ErrorSource] = nameof(ProcessingStage.OCRProcessing),
                [HistoryEventTypes.ErrorMetadata.Message] = ex.Message
            });
            _logger.LogWarning(
                ex,
                "OCR unavailable for JobId={JobId} DocumentId={DocumentId} Stage={Stage}; continuing with the data extractor. Reason={Reason}",
                job.JobId,
                document.Id,
                StageOcrProcessing,
                ex.Message);
        }

        _logger.LogInformation(
            "Preparing classification inputs for JobId={JobId} DocumentId={DocumentId} Stage={Stage}",
            job.JobId,
            document.Id,
            StageOcrProcessing);


        // The provider prepares normalized inputs for classification. Schema extraction runs after classification.
        try
        {
            legacyDocument.ExtractionResult = await _extractionProvider.ProcessAsync(legacyDocument, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The stored stage is still OCR here; the failure must be recorded as one of the extraction.
            legacyDocument.CurrentStage = ProcessingStage.ExtractionProcessing;
            throw;
        }

        RecordExtractionQuality(legacyDocument, job);

        // An empty document, or one whose pages are all blank, has nothing to classify or review: it fails here, after OCR and
        // extraction (so a scan with readable text continues), with a reason the user sees on the Failed status.
        if (DocumentContentCheck.FailureReason(legacyDocument) is { } noContent)
        {
            _logger.LogWarning("No meaningful content in DocumentId={DocumentId} FileName={FileName}: {Reason}", document.Id, document.FileName, noContent);
            throw new DocumentFileFailureException(DocumentFailureReasons.NoExtractableContent, noContent);
        }
        if (DocumentFileInspector.FindEmptyContent(legacyDocument) is { } empty)
        {
            throw new DocumentFileFailureException(empty);
        }
    }

    /// <summary>The saved extraction rebuilt as the extractor produced it (no OCR, no extractor run), or null when it cannot be reused.</summary>
    private async Task<ExtractionResult?> TryReplaySavedExtractionAsync(Document document, DocumentContext legacyDocument, CancellationToken cancellationToken)
    {
        if (_replay is null) return null;
        var saved = await _extractionStorageService.GetExtractionByDocumentIdAsync(legacyDocument.Id, cancellationToken);
        if (saved is null) return null;
        await EnsureContentAsync(document, legacyDocument, cancellationToken);
        return _replay.Replay(legacyDocument, saved);
    }

    // IDP-EX-003: the processor tells a real extraction from a fallback or an empty one and records it. The document still goes to review
    // (a person decides), but the audit trail and the log now say that the extractor did not produce these fields.
    private void RecordExtractionQuality(DocumentContext legacyDocument, DocumentProcessingJob job)
    {
        var extraction = legacyDocument.ExtractionResult;
        var outcome = extraction?.Outcome ?? ExtractionOutcome.Empty;
        var metadata = extraction?.Metadata ?? ExtractionResultMetadata.Real;
        var fieldCount = extraction?.DetailedFields.Count ?? 0;

        _logger.LogInformation(
            "Extraction completed for JobId={JobId} DocumentId={DocumentId} Outcome={Outcome} ExtractionSource={ExtractionSource} FieldCount={FieldCount}",
            job.JobId, legacyDocument.Id, outcome, metadata.Source, fieldCount);

        if (outcome == ExtractionOutcome.Real)
        {
            return;
        }

        var detail = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["outcome"] = outcome.ToString(),
            ["extractionSource"] = metadata.Source.ToString(),
            ["isFallback"] = metadata.IsFallback.ToString(),
            ["failureReason"] = metadata.FailureReason ?? string.Empty,
            ["fieldCount"] = fieldCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        if (metadata.ErrorType is not null)
        {
            detail[HistoryEventTypes.ErrorMetadata.ErrorCode] = metadata.ErrorType;
        }

        if (metadata.StackTraceId is not null)
        {
            detail[HistoryEventTypes.ErrorMetadata.StackTraceId] = metadata.StackTraceId;
        }

        if (metadata.IsFallback)
        {
            _logger.LogWarning(
                "Extraction fallback used for JobId={JobId} DocumentId={DocumentId} ExtractionSource={ExtractionSource} FailureReason={FailureReason}",
                job.JobId, legacyDocument.Id, metadata.Source, metadata.FailureReason);
            legacyDocument.AddAudit(HistoryEventTypes.ExtractionFallbackUsed, metadata: detail);
        }

        if (outcome == ExtractionOutcome.Empty)
        {
            _logger.LogWarning(
                "Extraction empty for JobId={JobId} DocumentId={DocumentId}: no business field was produced.",
                job.JobId, legacyDocument.Id);
            legacyDocument.AddAudit(HistoryEventTypes.ExtractionEmpty, metadata: detail);
        }
    }

    private async Task<DocumentContext> ResolveLegacyDocumentAsync(Document document, CancellationToken cancellationToken)
    {
        var legacyDocument = await _legacyDocumentRepository.GetByIdAsync(document.Id, cancellationToken);
        if (legacyDocument is not null)
        {
            return legacyDocument;
        }

        legacyDocument = new DocumentContext
        {
            Id = document.Id,
            TenantId = BoldIdp.Application.DefaultTenant.Id, // TEMPORARY: remove when SDK-015 is implemented
            OriginalFileName = document.FileName,
            FileName = document.FileName,
            DisplayFileName = document.FileName,
            ContentType = document.ContentType,
            ContentLength = document.FileSize,
            StoragePath = document.StoragePath,
            FileSize = document.FileSize,
            FileHash = string.Empty,
            UploadedAtUtc = document.CreatedAtUtc,
            UploadedAt = document.CreatedAtUtc,
            UpdatedAtUtc = document.CreatedAtUtc,
            CreatedBy = "System",
            CreatedAt = document.CreatedAtUtc.UtcDateTime,
            CurrentStage = ProcessingStage.Queued,
            Progress = 0,
            ContentBytes = Array.Empty<byte>()
        };
        legacyDocument.TransitionTo(DocumentStatus.Processing);

        await _legacyDocumentRepository.UpsertAsync(legacyDocument, cancellationToken);
        return legacyDocument;
    }

    private async Task<byte[]> ReadStorageBytesAsync(string storagePath, CancellationToken cancellationToken)
    {
        await using var stream = await _documentStorageService.OpenReadAsync(storagePath, cancellationToken);
        await using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private async Task UpdateStateAsync(
        Document document,
        DocumentProcessingJob job,
        DocumentContext legacyDocument,
        string documentStatus,
        string documentStage,
        int documentProgress,
        string jobStatus,
        string jobStage,
        int jobProgress,
        DocumentStatus legacyStatus,
        ProcessingStage legacyStage,
        int legacyProgress,
        CancellationToken cancellationToken)
    {
        document.Status = documentStatus;
        document.CurrentStage = documentStage;
        document.Progress = documentProgress;
        document.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await _documentRepository.UpdateAsync(document, cancellationToken);

        job.Status = jobStatus;
        job.CurrentStage = jobStage;
        job.Progress = jobProgress;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await _processingJobRepository.UpdateAsync(job, cancellationToken);

        if (legacyDocument.Status != legacyStatus)
        {
            legacyDocument.TransitionTo(legacyStatus);
        }

        legacyDocument.CurrentStage = legacyStage;
        legacyDocument.Progress = legacyProgress;
        legacyDocument.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await _legacyDocumentRepository.UpsertAsync(legacyDocument, cancellationToken);

        _logger.LogInformation(
            "Lifecycle State Changed for DocumentId={DocumentId} Status={Status} CurrentStage={CurrentStage} Progress={Progress}",
            document.Id,
            document.Status,
            document.CurrentStage,
            document.Progress);

        _logger.LogInformation(
            "Repository Status Updated for DocumentId={DocumentId} Status={Status} CurrentStage={CurrentStage}",
            document.Id,
            document.Status,
            document.CurrentStage);
    }

    private async Task MarkFailedAsync(Document document, DocumentProcessingJob job, DocumentContext legacyDocument, Exception exception, CancellationToken cancellationToken)
    {
        _logger.LogError(
            exception,
            "Processing failed for JobId={JobId} DocumentId={DocumentId} Stage={Stage}",
            job.JobId,
            document.Id,
            document.CurrentStage);

        document.Status = DocumentStatusFailed;
        document.CurrentStage = StageFailed;
        document.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await _documentRepository.UpdateAsync(document, cancellationToken);

        job.Status = DocumentStatusFailed;
        job.CurrentStage = StageFailed;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await _processingJobRepository.UpdateAsync(job, cancellationToken);

        var failedStage = legacyDocument.CurrentStage;
        if (legacyDocument.Status != DocumentStatus.Failed)
        {
            if (legacyDocument.CanTransitionTo(DocumentStatus.Failed))
            {
                legacyDocument.TransitionTo(DocumentStatus.Failed);
            }
            else
            {
                _logger.LogWarning("Document {DocumentId} stays {Status}: transition to Failed is not allowed.", legacyDocument.Id, legacyDocument.Status);
            }
        }

        legacyDocument.CurrentStage = ProcessingStage.Failed;
        legacyDocument.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var failureEvent = failedStage switch
        {
            ProcessingStage.OCRProcessing or ProcessingStage.OCRCompleted => HistoryEventTypes.OcrFailed,
            ProcessingStage.ClassificationProcessing or ProcessingStage.ClassificationCompleted => HistoryEventTypes.ClassificationFailed,
            ProcessingStage.ExtractionProcessing => HistoryEventTypes.ExtractionFailed,
            _ => HistoryEventTypes.ProcessingFailed
        };
        if (exception is DocumentLifecycleException { MetadataNotReady: true })
        {
            failureEvent = HistoryEventTypes.WorkflowFailed;
        }

        var errorMetadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HistoryEventTypes.ErrorMetadata.ErrorCode] = exception.GetType().Name,
            [HistoryEventTypes.ErrorMetadata.ErrorSource] = failedStage.ToString(),
            [HistoryEventTypes.ErrorMetadata.Message] = exception.Message,
            [HistoryEventTypes.ErrorMetadata.StackTraceId] = Guid.NewGuid().ToString("N")
        };
        if (exception is DocumentFileFailureException fileFailure)
        {
            // IDP-273473: a file-level failure is one ProcessingFailed entry with the business reason, whichever stage found it.
            failureEvent = HistoryEventTypes.ProcessingFailed;
            errorMetadata[DocumentFailureReasons.MetadataKey] = fileFailure.ReasonCode;
        }
        legacyDocument.AddAudit(failureEvent, metadata: errorMetadata);
        if (failureEvent != HistoryEventTypes.ProcessingFailed)
        {
            legacyDocument.AddAudit(HistoryEventTypes.ProcessingFailed, metadata: errorMetadata);
        }

        await _legacyDocumentRepository.UpsertAsync(legacyDocument, cancellationToken);
    }
}
