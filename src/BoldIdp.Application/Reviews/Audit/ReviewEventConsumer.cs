using BoldIdp.Application.Abstractions.Repositories;
using Bold.IDP.Application.Abstractions.Queue;
using BoldIdp.Domain.Processing;
using BoldIdp.Domain.Reviews;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Reviews.Audit;

/// <summary>
/// Handles one published review outcome (S-004R §2.6, §9.2; D-S004R-08-03). A rejection with RequiresReExtraction creates a
/// processing job for the review's document and places it on the background queue; it never runs extraction inline.
/// Approval has no downstream processor yet: it is consumed and logged (the extension point for later packages).
/// </summary>
public sealed class ReviewEventProcessor
{
    private readonly IReviewRepository _reviews;
    private readonly IProcessingJobRepository _jobs;
    private readonly IBackgroundJobQueue _queue;
    private readonly ILogger<ReviewEventProcessor> _logger;
    private readonly BoldIdp.Application.Exports.CreateExportJobHandler? _exportJobs;
    private readonly BoldIdp.Application.Processing.IRematchQueue? _rematch;

    public ReviewEventProcessor(IReviewRepository reviews, IProcessingJobRepository jobs, IBackgroundJobQueue queue, ILogger<ReviewEventProcessor> logger, BoldIdp.Application.Exports.CreateExportJobHandler? exportJobs = null,
        BoldIdp.Application.Processing.IRematchQueue? rematch = null)
    {
        _rematch = rematch;
        _exportJobs = exportJobs;
        _reviews = reviews;
        _jobs = jobs;
        _queue = queue;
        _logger = logger;
    }

    public async Task ProcessAsync(ReviewDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        switch (domainEvent)
        {
            case ReviewRejected { RequiresReExtraction: true } rejected:
                var review = await _reviews.GetAsync(rejected.TenantId, rejected.ReviewId, cancellationToken);
                if (review is null)
                {
                    _logger.LogWarning("ReviewRejected for unknown review {ReviewId}; re-extraction not queued.", rejected.ReviewId);
                    return;
                }

                var job = new DocumentProcessingJob { DocumentId = review.DocumentId, Status = "Queued", CurrentStage = "Queued", Progress = 0 };
                await _jobs.SaveAsync(job, cancellationToken);
                await _queue.QueueAsync(job.JobId, cancellationToken);
                _logger.LogInformation("Re-extraction queued JobId={JobId} ReviewId={ReviewId} DocumentId={DocumentId}", job.JobId, rejected.ReviewId, review.DocumentId);
                break;
            case ReviewRejected rejected:
                _logger.LogInformation("ReviewRejected consumed ReviewId={ReviewId}; no re-extraction requested.", rejected.ReviewId);
                break;
            case ReviewSuperseded superseded:
                // The schema changed: the document is processed again against the new schema and gets a fresh review.
                var old = await _reviews.GetAsync(superseded.TenantId, superseded.ReviewId, cancellationToken);
                if (old is null)
                {
                    _logger.LogWarning("ReviewSuperseded for unknown review {ReviewId}; reprocessing not queued.", superseded.ReviewId);
                    return;
                }

                // A manual reprocess classifies again on the upload queue: from the saved extraction, or with OCR and extraction when asked.
                // A schema change only re-matches (no OCR or re-extraction) on its own queue, so it never holds up new uploads; without a
                // re-match queue the document is processed in full on the upload queue, as before.
                var manual = superseded.Reason is Review.ManualReprocessReason or Review.ManualReextractReason;
                var stage = superseded.Reason == Review.ManualReprocessReason ? BoldIdp.Application.Processing.ManualReprocess.ReclassifyStage
                    : manual || _rematch is null ? "Queued"
                    : BoldIdp.Application.Processing.Rematch.Stage;
                var reprocess = new DocumentProcessingJob { DocumentId = old.DocumentId, Status = "Queued", CurrentStage = stage, Progress = 0 };
                await _jobs.SaveAsync(reprocess, cancellationToken);
                if (!manual && _rematch is not null) await _rematch.QueueAsync(reprocess.JobId, cancellationToken);
                else await _queue.QueueAsync(reprocess.JobId, cancellationToken);
                _logger.LogInformation("Reprocessing queued after schema change JobId={JobId} ReviewId={ReviewId} DocumentId={DocumentId} Rematch={Rematch}", reprocess.JobId, superseded.ReviewId, old.DocumentId, _rematch is not null);
                break;
            case ReviewCompleted completed when _exportJobs is not null:
                await _exportJobs.HandleAsync(completed, cancellationToken);
                break;
            case ReviewApproved approved:
                _logger.LogInformation("ReviewApproved consumed ReviewId={ReviewId} TenantId={TenantId}.", approved.ReviewId, approved.TenantId);
                break;
        }
    }
}

/// <summary>
/// Reads the publisher until shutdown and hands each event to <see cref="ReviewEventProcessor"/> with retry (D-S004R-08-04).
/// Transient failures are retried per <see cref="IReviewEventRetryPolicy"/>; permanent failures and exhausted retries go to the
/// dead-letter store, so a failing event cannot stall the stream and is never lost silently.
/// </summary>
public sealed class ReviewEventConsumerHostedService : BackgroundService
{
    private readonly IReviewEventSource _source;
    private readonly IServiceScopeFactory _scopes;
    private readonly IReviewEventRetryPolicy _retry;
    private readonly IReviewDeadLetterStore _deadLetters;
    private readonly ILogger<ReviewEventConsumerHostedService> _logger;

    public ReviewEventConsumerHostedService(IReviewEventSource source, IServiceScopeFactory scopes, IReviewEventRetryPolicy retry, IReviewDeadLetterStore deadLetters, ILogger<ReviewEventConsumerHostedService> logger)
    {
        _source = source;
        _scopes = scopes;
        _retry = retry;
        _deadLetters = deadLetters;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var e in _source.ReadAllAsync(stoppingToken))
            {
                await HandleWithRetryAsync(e, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task HandleWithRetryAsync(ReviewDomainEvent e, CancellationToken stoppingToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ReviewEventProcessor>().ProcessAsync(e, stoppingToken);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                await InterruptedAsync(e, attempt);
                throw;
            }
            catch (Exception ex)
            {
                var transient = _retry.IsTransient(ex);
                if (transient && attempt < _retry.MaxAttempts)
                {
                    _logger.LogWarning(ex, "Review event {EventType} for review {ReviewId} failed (attempt {Attempt}/{Max}); retrying.", e.GetType().Name, e.ReviewId, attempt, _retry.MaxAttempts);
                    try
                    {
                        await Task.Delay(_retry.GetDelay(attempt), stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        await InterruptedAsync(e, attempt);
                        throw;
                    }

                    continue;
                }

                _logger.LogError(ex, "Review event {EventType} for review {ReviewId} dead-lettered after {Attempt} attempt(s).", e.GetType().Name, e.ReviewId, attempt);
                await _deadLetters.AddAsync(new ReviewDeadLetter
                {
                    Event = e,
                    Reason = transient ? "RetriesExhausted" : "PermanentFailure",
                    ErrorType = ex.GetType().Name,
                    LastError = ex.Message,
                    Attempts = attempt
                }, CancellationToken.None);
                return;
            }
        }
    }

    // An in-flight event interrupted by shutdown would otherwise vanish with the in-memory channel: keep it traceable (D-S004R-08-05).
    private Task InterruptedAsync(ReviewDomainEvent e, int attempt) =>
        _deadLetters.AddAsync(new ReviewDeadLetter { Event = e, Reason = "ShutdownInterrupted", ErrorType = nameof(OperationCanceledException), LastError = "Host stopped while the event was being processed or waiting to retry.", Attempts = attempt }, CancellationToken.None);
}
