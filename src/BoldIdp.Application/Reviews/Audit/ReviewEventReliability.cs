using BoldIdp.Domain.Reviews;

namespace BoldIdp.Application.Reviews.Audit;

/// <summary>Lifecycle of a publication that failed after its audit entry was stored (D-S004R-08-04).</summary>
public enum FailedEventState
{
    PendingRetry,
    Republished,
    DeadLettered
}

/// <summary>Evidence that an event was audited but could not be published. Preserves the event itself so nothing is silently lost.</summary>
public sealed class FailedEventRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required ReviewDomainEvent Event { get; init; }
    public required string CorrelationId { get; init; }
    public required string Error { get; init; }
    public required string ErrorType { get; init; }
    /// <summary>False when the failure is permanent per <see cref="IReviewEventRetryPolicy"/>; such records are dead-lettered by the first sweep.</summary>
    public bool Transient { get; init; } = true;
    public DateTime FailedAtUtc { get; init; } = DateTime.UtcNow;
    public int Attempts { get; set; } = 1;
    public FailedEventState State { get; set; } = FailedEventState.PendingRetry;
}

/// <summary>Phase 1 store: in memory. Phase 2: the transactional outbox row carries this state (D-S004R-08-04).</summary>
public interface IReviewFailedEventStore
{
    Task RecordAsync(FailedEventRecord record, CancellationToken cancellationToken = default);

    /// <summary>System-level scan used only by the retry worker (all tenants). Never expose to operator tooling.</summary>
    Task<IReadOnlyList<FailedEventRecord>> ListRetryableAsync(CancellationToken cancellationToken = default);

    /// <summary>Tenant-scoped query for support tooling. <paramref name="tenantId"/> is required; other tenants' records are never returned (D-S004R-08-05).</summary>
    Task<IReadOnlyList<FailedEventRecord>> GetFailedEventsAsync(Guid tenantId, Guid? reviewId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the changes the retry worker made to a record it got from <see cref="ListRetryableAsync"/> (attempt count and state).
    /// The in-memory store holds the same object, so for it this does nothing.
    /// </summary>
    Task UpdateAsync(FailedEventRecord record, CancellationToken cancellationToken = default);
}

/// <summary>An event that exhausted its retries (or failed with a non-transient error) in the consumer.</summary>
public sealed class ReviewDeadLetter
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required ReviewDomainEvent Event { get; init; }
    public required string Reason { get; init; }
    public required string ErrorType { get; init; }
    public required string LastError { get; init; }
    public required int Attempts { get; init; }
    public DateTime DeadLetteredAtUtc { get; init; } = DateTime.UtcNow;
}

/// <summary>Phase 1: in memory. Phase 2: PostgreSQL ReviewEventDeadLetter table (D-S004R-08-04).</summary>
public interface IReviewDeadLetterStore
{
    Task AddAsync(ReviewDeadLetter deadLetter, CancellationToken cancellationToken = default);

    /// <summary>Tenant-scoped query. <paramref name="tenantId"/> is required; other tenants' dead letters are never returned (D-S004R-08-05).</summary>
    Task<IReadOnlyList<ReviewDeadLetter>> GetDeadLettersAsync(Guid tenantId, Guid? reviewId = null, CancellationToken cancellationToken = default);
}

/// <summary>Consumer retry behaviour: attempt limit, backoff schedule and transient/permanent classification.</summary>
public interface IReviewEventRetryPolicy
{
    int MaxAttempts { get; }
    TimeSpan GetDelay(int failedAttempt);
    bool IsTransient(Exception exception);
}

/// <summary>Phase 1 default: 3 attempts, exponential backoff 1s then 2s (base x 2^(n-1)); validation/programming errors are permanent.</summary>
public sealed class DefaultReviewEventRetryPolicy : IReviewEventRetryPolicy
{
    private readonly TimeSpan _baseDelay;

    public DefaultReviewEventRetryPolicy() : this(TimeSpan.FromSeconds(1), 3)
    {
    }

    public DefaultReviewEventRetryPolicy(TimeSpan baseDelay, int maxAttempts)
    {
        _baseDelay = baseDelay;
        MaxAttempts = maxAttempts;
    }

    public int MaxAttempts { get; }

    public TimeSpan GetDelay(int failedAttempt) => TimeSpan.FromTicks(_baseDelay.Ticks * (1L << Math.Max(0, failedAttempt - 1)));

    public bool IsTransient(Exception exception) =>
        exception is not (ArgumentException or NotSupportedException or NotImplementedException or InvalidCastException or ReviewDomainException);
}

/// <summary>Settings of the failed-event retry worker (D-S004R-08-05). Defaults are safe for Phase 1.</summary>
public sealed class ReviewEventRetryOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Seconds between sweeps of the failed-event store.</summary>
    public double RetrySweepIntervalSeconds { get; set; } = 30;

    /// <summary>Total publish attempts (the first failed publish counts as 1) before the event is dead-lettered.</summary>
    public int MaxRetryCount { get; set; } = 5;
}

/// <summary>
/// One sweep over the failed-event store: republish each pending record; a success completes it, a failure increments the
/// attempt counter, and reaching <see cref="ReviewEventRetryOptions.MaxRetryCount"/> (or a permanent failure) dead-letters it.
/// </summary>
public sealed class ReviewFailedEventRetrier
{
    public const string RetriesExhaustedReason = "PublishRetriesExhausted";
    public const string PermanentFailureReason = "PublishPermanentFailure";

    private readonly IReviewFailedEventStore _store;
    private readonly IReviewEventPublisher _publisher;
    private readonly IReviewDeadLetterStore _deadLetters;
    private readonly ReviewEventRetryOptions _options;

    public ReviewFailedEventRetrier(IReviewFailedEventStore store, IReviewEventPublisher publisher, IReviewDeadLetterStore deadLetters, ReviewEventRetryOptions options)
    {
        _store = store;
        _publisher = publisher;
        _deadLetters = deadLetters;
        _options = options;
    }

    /// <summary>Returns the number of events republished in this sweep.</summary>
    public async Task<int> RetryAsync(CancellationToken cancellationToken = default)
    {
        var done = 0;
        foreach (var record in await _store.ListRetryableAsync(cancellationToken))
        {
            if (!record.Transient)
            {
                await DeadLetterAsync(record, PermanentFailureReason, record.ErrorType, record.Error);
                continue;
            }

            var attempt = record.Attempts + 1;
            try
            {
                await _publisher.PublishAsync(record.Event, cancellationToken);
                record.Attempts = attempt;
                record.State = FailedEventState.Republished;
                await _store.UpdateAsync(record, cancellationToken);
                done++;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                record.Attempts = attempt;
                if (attempt >= _options.MaxRetryCount)
                {
                    await DeadLetterAsync(record, RetriesExhaustedReason, ex.GetType().Name, ex.Message);
                }
                else
                {
                    await _store.UpdateAsync(record, cancellationToken);
                }
            }
        }

        return done;
    }

    private async Task DeadLetterAsync(FailedEventRecord record, string reason, string errorType, string lastError)
    {
        await _deadLetters.AddAsync(new ReviewDeadLetter { Event = record.Event, Reason = reason, ErrorType = errorType, LastError = lastError, Attempts = record.Attempts }, CancellationToken.None);
        record.State = FailedEventState.DeadLettered;
        await _store.UpdateAsync(record, CancellationToken.None);
    }
}

/// <summary>Raised when a publication failure could not be recorded either; the request fails (D-S004R-08-05).</summary>
public sealed class ReviewEventRecordingException : Exception
{
    public ReviewEventRecordingException(string message, Exception recordingFailure) : base(message, recordingFailure)
    {
    }
}

/// <summary>Periodically runs <see cref="ReviewFailedEventRetrier"/> until shutdown (D-S004R-08-05). Replaced by the outbox publisher in Phase 2.</summary>
public sealed class ReviewFailedEventRetryHostedService : Microsoft.Extensions.Hosting.BackgroundService
{
    private readonly Microsoft.Extensions.DependencyInjection.IServiceScopeFactory _scopes;
    private readonly ReviewEventRetryOptions _options;
    private readonly Microsoft.Extensions.Logging.ILogger<ReviewFailedEventRetryHostedService> _logger;

    public ReviewFailedEventRetryHostedService(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopes, ReviewEventRetryOptions options, Microsoft.Extensions.Logging.ILogger<ReviewFailedEventRetryHostedService> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(0.001, _options.RetrySweepIntervalSeconds));
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var retrier = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ReviewFailedEventRetrier>(scope.ServiceProvider);
                    await retrier.RetryAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    Microsoft.Extensions.Logging.LoggerExtensions.LogError(_logger, ex, "Failed-event retry sweep failed; will try again next interval.");
                }

                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
