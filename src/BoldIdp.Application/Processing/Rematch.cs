using BoldIdp.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Processing;

/// <summary>
/// Schema-change reprocessing ("re-match"). A schema edit changes only what the schema decides (which label is which field, confidence,
/// required, rules), never what the document says, so the saved extraction is re-read instead of running OCR and the extractor again.
/// Re-match jobs run on their own queue, so they never delay new uploads, and several run at the same time.
/// </summary>
public static class Rematch
{
    /// <summary>The job stage that marks a re-match job until it finishes; the upload queue skips jobs with this stage.</summary>
    public const string Stage = "SchemaRematch";
}

/// <summary>
/// Manual reprocess from the document page or the Documents list. By default the document is classified again from its saved
/// extraction (no OCR), so a schema that was added or deleted is taken into account; a re-extract also runs OCR and extraction again.
/// Both run on the upload queue.
/// </summary>
public static class ManualReprocess
{
    /// <summary>The queued job stage that asks the processor to reuse the saved extraction instead of running OCR and extraction.</summary>
    public const string ReclassifyStage = "Reclassify";
}

/// <summary>The queue of re-match jobs, separate from the upload queue.</summary>
public interface IRematchQueue
{
    Task QueueAsync(Guid jobId, CancellationToken cancellationToken = default);

    Task<Guid> DequeueAsync(CancellationToken cancellationToken);

    /// <summary>True when the queue is the job table with leases, so interrupted jobs are claimed again without a startup re-queue.</summary>
    bool ReclaimsUnfinishedJobs => false;
}

/// <summary>A job was started the allowed number of times and never finished, so it is not started again.</summary>
public sealed class ProcessingAttemptsExceededException(int attempts) : Exception(
    $"Processing was started {attempts} time(s) and never finished, because the server stopped or crashed each time. It is not started again automatically. Check the file, then reprocess the document.");

/// <summary>
/// Rebuilds the extractor's fields from a saved extraction's raw output, as they were before schema matching, without OCR or the extractor.
/// Returns null when that is not possible (no raw output, or the saved result was a fallback); the document is then processed in full.
/// </summary>
public interface IExtractionReplay
{
    ExtractionResult? Replay(DocumentContext document, DocumentExtraction saved);
}

/// <summary>
/// Upload processing (OCR, extraction, classification). Several documents are processed at the same time; each job uses its own
/// OCR and extractor instance. OCR is CPU and memory heavy, so the default follows the machine: half its cores, between 1 and 4.
/// </summary>
public sealed class ProcessingOptions
{
    public const string SectionName = "Processing";

    /// <summary>How many uploaded documents are processed at the same time. 0 (default) picks half the CPU cores, between 1 and 4.</summary>
    public int Workers { get; set; }

    public const int MaxWorkers = 16;

    /// <summary>
    /// How many times one job may be started before its document is marked Failed. More than one start happens only when a run did not
    /// finish, because the server crashed or was stopped. Values below 1 count as 1.
    /// </summary>
    public int MaxAttempts { get; set; } = DefaultMaxAttempts;

    public const int DefaultMaxAttempts = 3;

    public static int Resolve(int configured, int processorCount) =>
        configured > 0 ? Math.Min(configured, MaxWorkers) : Math.Clamp(processorCount / 2, 1, 4);
}

public sealed class RematchOptions
{
    public const string SectionName = "Processing:SchemaRematch";

    /// <summary>How many re-match jobs run at the same time. Each one only reads the database and matches in memory, so this can be higher than the upload worker.</summary>
    public int Workers { get; set; } = 4;

    public const int MaxWorkers = 16;
}

/// <summary>Runs re-match jobs with <see cref="RematchOptions.Workers"/> loops in parallel. One bad job never stops a loop.</summary>
public sealed class RematchWorker : BackgroundService
{
    private readonly IRematchQueue _queue;
    private readonly BackgroundDocumentProcessor _processor;
    private readonly ILogger<RematchWorker> _logger;
    private readonly int _workers;

    public RematchWorker(IRematchQueue queue, BackgroundDocumentProcessor processor, IOptions<RematchOptions> options, ILogger<RematchWorker> logger)
    {
        _queue = queue;
        _processor = processor;
        _logger = logger;
        _workers = Math.Clamp(options.Value.Workers, 1, RematchOptions.MaxWorkers);
    }

    public int Workers => _workers;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Schema re-match worker started with {Workers} parallel worker(s).", _workers);
        return Task.WhenAll(Enumerable.Range(0, _workers).Select(_ => Task.Run(() => LoopAsync(stoppingToken), stoppingToken)));
    }

    private async Task LoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            Guid jobId;
            try
            {
                jobId = await _queue.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Reading the re-match queue failed; retrying.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
                continue;
            }

            try
            {
                await _processor.RematchJobAsync(jobId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Re-match job {JobId} failed unexpectedly; the worker continues with the next job.", jobId);
            }
        }
    }
}
