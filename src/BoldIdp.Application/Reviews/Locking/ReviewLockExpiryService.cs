using BoldIdp.Application.Abstractions.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Reviews.Locking;

/// <summary>
/// Releases locks whose lease ended or whose holder was inactive too long, so an abandoned review returns to Needs Review without
/// anyone touching it. Runs every <see cref="ReviewLockOptions.CleanupIntervalSeconds"/>; also at start-up, which clears locks left by a restart.
/// Safe on several servers: each release goes through the same conditional update as any lock change.
/// </summary>
public sealed class ReviewLockExpiryService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ReviewLockOptions _options;
    private readonly ILogger<ReviewLockExpiryService> _logger;

    public ReviewLockExpiryService(IServiceScopeFactory scopes, ReviewLockOptions options, ILogger<ReviewLockExpiryService> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.CleanupIntervalSeconds));
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Review lock expiry sweep failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One sweep. Returns how many locks were released.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var reviews = scope.ServiceProvider.GetRequiredService<IReviewRepository>();
        var locks = scope.ServiceProvider.GetRequiredService<ReviewLockService>();
        var released = 0;
        foreach (var (tenantId, reviewId) in await reviews.ListLockedAsync(ct))
        {
            try
            {
                if (await locks.ReleaseExpiredAsync(tenantId, reviewId, ct))
                {
                    released++;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception, "Could not release expired lock ReviewId={ReviewId}.", reviewId);
            }
        }

        if (released > 0)
        {
            _logger.LogInformation("Released {Count} expired review locks.", released);
        }

        return released;
    }
}
