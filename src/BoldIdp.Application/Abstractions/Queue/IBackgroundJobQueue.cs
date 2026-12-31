namespace Bold.IDP.Application.Abstractions.Queue;

public interface IBackgroundJobQueue
{
    Task QueueAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task<Guid> DequeueAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// True when the queue is backed by the job store and hands a job to one worker at a time with a lease, so jobs left unfinished by a
    /// crashed server are claimed again automatically. The processor then skips its startup re-queue, which would otherwise reset jobs
    /// another server is still running.
    /// </summary>
    bool ReclaimsUnfinishedJobs => false;

    /// <summary>
    /// True when a failed <see cref="DequeueAsync"/> cannot succeed on a retry, such as a database that lacks this release's migrations.
    /// The worker then stops with the error. Any other failure is treated as an outage, and the worker keeps trying.
    /// </summary>
    bool IsPermanentFailure(Exception exception) => false;
}
