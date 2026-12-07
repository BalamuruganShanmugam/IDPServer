using System.Collections.Concurrent;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Domain.Reviews;
using FluentValidation;
using MediatR;
using System.Text.Json.Serialization;

namespace BoldIdp.Application.Reviews.Locking;

/// <summary>Lock duration (S-004R §4.1): default 15 minutes, configurable within 5–60.</summary>
public sealed class ReviewLockOptions
{
    public const int MinMinutes = 5;
    public const int MaxMinutes = 60;
    public const int DefaultMinutes = 15;

    public int DurationMinutes { get; set; } = DefaultMinutes;

    public TimeSpan Duration => TimeSpan.FromMinutes(Math.Clamp(DurationMinutes, MinMinutes, MaxMinutes));
}

/// <summary>Optional body of POST /lock (S-004R §2.4).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AcquireReviewLockRequest(Guid? CorrelationId = null);

public sealed record ReviewLockResponse(
    Guid ReviewId,
    Guid LockedBy,
    string? LockedByName,
    DateTime AcquiredAt,
    DateTime ExpiresAt,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ReviewStatus ReviewStatus,
    string? RowVersion = null);

/// <summary>
/// Acquire, renew and release (S-004R §4). Operations on one review are serialized so two simultaneous requests
/// cannot both win (process-local, Phase 1); expiry is evaluated at read time by the aggregate.
/// </summary>
public sealed class ReviewLockService
{
    private static readonly ConcurrentDictionary<Guid, Gate> Gates = new();

    /// <summary>Reference-counted per-review semaphore; removed when the last user leaves so the map cannot grow without bound (D-S004R-07-01 §5).</summary>
    private sealed class Gate
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int Users;
    }

    public static int ActiveGateCount => Gates.Count;

    private static Gate Enter(Guid reviewId)
    {
        while (true)
        {
            var gate = Gates.GetOrAdd(reviewId, _ => new Gate());
            lock (gate)
            {
                if (gate.Users < 0)
                {
                    continue; // retired concurrently; fetch a fresh one
                }

                gate.Users++;
                return gate;
            }
        }
    }

    private static void Leave(Guid reviewId, Gate gate)
    {
        lock (gate)
        {
            if (--gate.Users == 0)
            {
                gate.Users = -1;
                Gates.TryRemove(new KeyValuePair<Guid, Gate>(reviewId, gate));
            }
        }
    }

    private readonly ReviewTenantGuard _guard;
    private readonly IReviewRepository _reviews;
    private readonly ReviewLockOptions _options;
    private readonly ReviewEventDrain _drain;

    public ReviewLockService(ReviewTenantGuard guard, IReviewRepository reviews, ReviewLockOptions options, ReviewEventDrain drain)
    {
        _guard = guard;
        _reviews = reviews;
        _options = options;
        _drain = drain;
    }

    public ReviewLockOptions Options => _options;

    public async Task<Review> AcquireAsync(Guid tenantId, Guid reviewId, Guid userId, bool canManage, CancellationToken ct)
    {
        return await WithGateAsync(tenantId, reviewId, ct, (review, now) => review.AcquireLock(userId, _options.Duration, now, canManage));
    }

    public async Task<Review> ReleaseAsync(Guid tenantId, Guid reviewId, Guid userId, bool force, CancellationToken ct)
    {
        return await WithGateAsync(tenantId, reviewId, ct, (review, now) => review.ReleaseLock(userId, force, now));
    }

    private async Task<Review> WithGateAsync(Guid tenantId, Guid reviewId, CancellationToken ct, Action<Review, DateTime> action)
    {
        return await RunExclusiveAsync(tenantId, reviewId, async (review, now) =>
        {
            var correlation = ReviewCorrelation.Resolve(null, BoldIdp.SharedKernel.CorrelationContext.Current);
            await _drain.DrainAsync(review, correlation, ct);
            action(review, now);
            await _reviews.UpdateAsync(review, ct);
            await _drain.DrainAsync(review, correlation, ct);
            return review;
        }, ct);
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the freshly loaded review while holding the review's gate, so draft/approve/reject
    /// serialize with lock operations (D-S004R-07-01). 404 for unknown or foreign-tenant reviews.
    /// </summary>
    public async Task<T> RunExclusiveAsync<T>(Guid tenantId, Guid reviewId, Func<Review, DateTime, Task<T>> work, CancellationToken ct)
    {
        await _guard.GetReviewAsync(tenantId, reviewId, ct);
        var gate = Enter(reviewId);
        try
        {
            await gate.Semaphore.WaitAsync(ct);
        }
        catch
        {
            Leave(reviewId, gate);
            throw;
        }

        try
        {
            var review = await _guard.GetReviewAsync(tenantId, reviewId, ct);
            return await work(review, DateTime.UtcNow);
        }
        finally
        {
            gate.Semaphore.Release();
            Leave(reviewId, gate);
        }
    }
}

/// <summary>Shared rowVersion check for mutating handlers (S-004R §4.1.1). Mismatch is 409 state-conflict.</summary>
public static class ReviewConcurrencyGuard
{
    public static void EnsureRowVersion(Review review, string? submittedRowVersion)
    {
        if (!ReviewRowVersion.TryDecode(submittedRowVersion, out var submitted) || !submitted.AsSpan().SequenceEqual(review.RowVersion))
        {
            throw new ReviewConcurrencyException();
        }
    }
}

public sealed record AcquireReviewLockCommand(Guid TenantId, Guid UserId, Guid ReviewId, bool CanManage, Guid? CorrelationId = null) : IRequest<ReviewLockResponse>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Work;
}

public sealed record ReleaseReviewLockCommand(Guid TenantId, Guid UserId, Guid ReviewId, bool CanForceUnlock) : IRequest<Unit>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Work;
}

public sealed class AcquireReviewLockCommandValidator : AbstractValidator<AcquireReviewLockCommand>
{
    public AcquireReviewLockCommandValidator() =>
        RuleFor(x => x.ReviewId).NotEmpty().OverridePropertyName("reviewId").WithErrorCode("Required");
}

public sealed class ReleaseReviewLockCommandValidator : AbstractValidator<ReleaseReviewLockCommand>
{
    public ReleaseReviewLockCommandValidator() =>
        RuleFor(x => x.ReviewId).NotEmpty().OverridePropertyName("reviewId").WithErrorCode("Required");
}

public sealed class AcquireReviewLockCommandHandler : IRequestHandler<AcquireReviewLockCommand, ReviewLockResponse>
{
    private readonly ReviewLockService _service;

    public AcquireReviewLockCommandHandler(ReviewLockService service) => _service = service;

    public async Task<ReviewLockResponse> Handle(AcquireReviewLockCommand request, CancellationToken cancellationToken)
    {
        var review = await _service.AcquireAsync(request.TenantId, request.ReviewId, request.UserId, request.CanManage, cancellationToken);
        var l = review.Lock!;
        // Acquiring or renewing a lock changes rowVersion (S-004R §8). Returning the new value lets a client that read the workspace before locking
        // send a current rowVersion on its first draft save, instead of getting a 409 for a change it made itself.
        return new ReviewLockResponse(review.Id, l.LockedBy, null, l.AcquiredAt, l.ExpiresAt, review.ReviewStatus, ReviewRowVersion.Encode(review.RowVersion));
    }
}

public sealed class ReleaseReviewLockCommandHandler : IRequestHandler<ReleaseReviewLockCommand, Unit>
{
    private readonly ReviewLockService _service;

    public ReleaseReviewLockCommandHandler(ReviewLockService service) => _service = service;

    public async Task<Unit> Handle(ReleaseReviewLockCommand request, CancellationToken cancellationToken)
    {
        await _service.ReleaseAsync(request.TenantId, request.ReviewId, request.UserId, request.CanForceUnlock, cancellationToken);
        return Unit.Value;
    }
}
