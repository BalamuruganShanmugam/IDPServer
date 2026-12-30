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

/// <summary>
/// Phase 1 lock settings (config section "Review:Lock"): a short lease renewed by a heartbeat, plus a separate inactivity timer.
/// The former 5–60 minute duration setting is retired.
/// </summary>
public sealed class ReviewLockOptions
{
    public int LeaseSeconds { get; set; } = 90;
    public int HeartbeatSeconds { get; set; } = 30;
    public int InactivityWarningSeconds { get; set; } = 900;
    public int InactivityTimeoutSeconds { get; set; } = 1200;
    public int CleanupIntervalSeconds { get; set; } = 30;

    /// <summary>When true (default), lock calls and saves without a session id keep working as before (user-level ownership).</summary>
    public bool AllowLegacyLockCalls { get; set; } = true;

    public TimeSpan Duration => TimeSpan.FromSeconds(LeaseSeconds);
    public TimeSpan InactivityTimeout => TimeSpan.FromSeconds(InactivityTimeoutSeconds);

    /// <summary>Returns the problems that would make the lease unusable; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (HeartbeatSeconds <= 0) problems.Add("HeartbeatSeconds must be positive.");
        if (LeaseSeconds < HeartbeatSeconds * 2) problems.Add("LeaseSeconds must be at least twice HeartbeatSeconds.");
        if (InactivityWarningSeconds <= 0 || InactivityWarningSeconds >= InactivityTimeoutSeconds) problems.Add("InactivityWarningSeconds must be positive and lower than InactivityTimeoutSeconds.");
        if (InactivityTimeoutSeconds <= LeaseSeconds) problems.Add("InactivityTimeoutSeconds must be greater than LeaseSeconds.");
        if (CleanupIntervalSeconds <= 0) problems.Add("CleanupIntervalSeconds must be positive.");
        return problems;
    }
}

/// <summary>Optional body of POST /lock (S-004R §2.4).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AcquireReviewLockRequest(Guid? CorrelationId = null, Guid? SessionId = null, long? LockGeneration = null, bool NewSession = false);

/// <summary>Body of POST /lock/heartbeat.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HeartbeatReviewLockRequest(Guid SessionId, long LockGeneration, bool UserActive);

/// <summary>Optional body of POST /unlock. <c>Reason</c> is one of exit, logout, pageClose, admin.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseReviewLockRequest(Guid? SessionId = null, string? Reason = null);

public sealed record HeartbeatReviewLockResponse(DateTime ExpiresAt, DateTime InactivityDeadline);

public sealed record ReviewLockResponse(
    Guid ReviewId,
    Guid LockedBy,
    string? LockedByName,
    DateTime AcquiredAt,
    DateTime ExpiresAt,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ReviewStatus ReviewStatus,
    string? RowVersion = null,
    Guid? SessionId = null,
    long? LockGeneration = null,
    int? LeaseSeconds = null,
    int? HeartbeatSeconds = null,
    int? InactivityWarningSeconds = null,
    int? InactivityTimeoutSeconds = null);

public static class ReviewUnlockReasons
{
    public static readonly string[] Allowed = ["exit", "logout", "pageClose", "admin"];
}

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
    private readonly BoldIdp.Application.Identity.ITenantUserRepository? _users;

    public ReviewLockService(ReviewTenantGuard guard, IReviewRepository reviews, ReviewLockOptions options, ReviewEventDrain drain,
        BoldIdp.Application.Identity.ITenantUserRepository? users = null)
    {
        _guard = guard;
        _reviews = reviews;
        _options = options;
        _drain = drain;
        _users = users;
    }

    public ReviewLockOptions Options => _options;

    /// <summary>The claim a write must carry. Required when legacy (session-less) calls are switched off.</summary>
    public ReviewSessionClaim? ClaimFor(Guid? sessionId, long? generation) =>
        sessionId is null && generation is null && _options.AllowLegacyLockCalls
            ? null
            : new ReviewSessionClaim(sessionId, generation, Required: !_options.AllowLegacyLockCalls);

    public async Task<string?> NameOfAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        if (_users is null) return null;
        try
        {
            var user = await _users.GetAsync(tenantId, userId, ct);
            return user is { IsDeleted: false } ? user.Name : null;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // The name is display-only. A directory failure must not fail a lock that was already granted.
            return null;
        }
    }

    /// <summary>
    /// Takes the lock. Two servers racing on one review are separated by the repository's conditional update: the loser reloads, sees the
    /// winner's lock and gets "held by other" instead of a version conflict.
    /// </summary>
    public async Task<Review> AcquireAsync(Guid tenantId, Guid reviewId, Guid userId, bool canManage, CancellationToken ct, bool isolateSession = false, Guid? sessionId = null, long? generation = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await WithGateAsync(tenantId, reviewId, ct, (review, now) =>
                    review.AcquireLock(userId, _options.Duration, now, canManage, sessionId, generation, inactivityTimeout: _options.InactivityTimeout, allowLegacyRenewal: !isolateSession && _options.AllowLegacyLockCalls));
            }
            catch (ReviewConcurrencyException) when (attempt < 2)
            {
            }
        }
    }

    public async Task<Review> ReleaseAsync(Guid tenantId, Guid reviewId, Guid userId, bool force, CancellationToken ct, Guid? sessionId = null, string? reason = null)
    {
        return await WithGateAsync(tenantId, reviewId, ct, (review, now) => review.ReleaseLock(userId, force, now, sessionId, reason, _options.InactivityTimeout));
    }

    public async Task<(Review Review, ReviewLock Lock)> HeartbeatAsync(Guid tenantId, Guid reviewId, Guid userId, ReviewSessionClaim claim, bool userActive, CancellationToken ct)
    {
        // Another server may save the review between this load and save. That says nothing about the lock, so reload and check again
        // instead of answering 409, which would cost the owner a heartbeat.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                ReviewLock? result = null;
                var review = await WithGateAsync(tenantId, reviewId, ct, (r, now) => result = r.Heartbeat(userId, claim, userActive, _options.Duration, now, _options.InactivityTimeout));
                return (review, result!);
            }
            catch (ReviewConcurrencyException) when (attempt < 2)
            {
            }
        }
    }

    /// <summary>Releases one lock whose lease ended or whose holder was inactive. Returns false when nothing was released.</summary>
    public async Task<bool> ReleaseExpiredAsync(Guid tenantId, Guid reviewId, CancellationToken ct)
    {
        var released = false;
        await WithGateAsync(tenantId, reviewId, ct, (review, now) => released = review.ReleaseExpiredLock(Guid.Empty, now, _options.InactivityTimeout));
        return released;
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
        catch (ReviewDomainException e) when (e.Kind == ReviewFailureKind.LockNotHeld && e.LockedBy is { } holder && e.LockedByName is null)
        {
            e.LockedByName = await NameOfAsync(tenantId, holder, ct);
            throw;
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

public sealed record AcquireReviewLockCommand(Guid TenantId, Guid UserId, Guid ReviewId, bool CanManage, Guid? CorrelationId = null, Guid? SessionId = null, long? LockGeneration = null, bool NewSession = false) : IRequest<ReviewLockResponse>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Work;
}

public sealed record ReleaseReviewLockCommand(Guid TenantId, Guid UserId, Guid ReviewId, bool CanForceUnlock, Guid? SessionId = null, string? Reason = null) : IRequest<Unit>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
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
        var review = await _service.AcquireAsync(request.TenantId, request.ReviewId, request.UserId, request.CanManage, cancellationToken, request.NewSession, request.SessionId, request.LockGeneration);
        var l = review.Lock!;
        // Acquiring or renewing a lock changes rowVersion (S-004R §8). Returning the new value lets a client that read the workspace before locking
        // send a current rowVersion on its first draft save, instead of getting a 409 for a change it made itself.
        var o = _service.Options;
        return new ReviewLockResponse(review.Id, l.LockedBy, await _service.NameOfAsync(request.TenantId, l.LockedBy, cancellationToken), l.AcquiredAt, l.ExpiresAt, review.ReviewStatus, ReviewRowVersion.Encode(review.RowVersion),
            l.SessionId, l.Generation, o.LeaseSeconds, o.HeartbeatSeconds, o.InactivityWarningSeconds, o.InactivityTimeoutSeconds);
    }
}

public sealed class ReleaseReviewLockCommandHandler : IRequestHandler<ReleaseReviewLockCommand, Unit>
{
    private readonly ReviewLockService _service;

    public ReleaseReviewLockCommandHandler(ReviewLockService service) => _service = service;

    public async Task<Unit> Handle(ReleaseReviewLockCommand request, CancellationToken cancellationToken)
    {
        if (request.Reason == "admin" && !request.CanForceUnlock)
        {
            throw new ReviewDomainException(ReviewFailureKind.Forbidden, "Releasing a review lock as an administrator requires the force-unlock permission.");
        }

        await _service.ReleaseAsync(request.TenantId, request.ReviewId, request.UserId, request.CanForceUnlock, cancellationToken, request.SessionId, request.Reason);
        return Unit.Value;
    }
}

public sealed record HeartbeatReviewLockCommand(Guid TenantId, Guid UserId, Guid ReviewId, Guid SessionId, long LockGeneration, bool UserActive) : IRequest<HeartbeatReviewLockResponse>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Work;
}

public sealed class HeartbeatReviewLockCommandHandler : IRequestHandler<HeartbeatReviewLockCommand, HeartbeatReviewLockResponse>
{
    private readonly ReviewLockService _service;

    public HeartbeatReviewLockCommandHandler(ReviewLockService service) => _service = service;

    public async Task<HeartbeatReviewLockResponse> Handle(HeartbeatReviewLockCommand request, CancellationToken cancellationToken)
    {
        var (_, l) = await _service.HeartbeatAsync(request.TenantId, request.ReviewId, request.UserId, new ReviewSessionClaim(request.SessionId, request.LockGeneration, true), request.UserActive, cancellationToken);
        return new HeartbeatReviewLockResponse(DateTime.SpecifyKind(l.ExpiresAt, DateTimeKind.Utc), DateTime.SpecifyKind((l.LastActivityAt ?? l.AcquiredAt).Add(_service.Options.InactivityTimeout), DateTimeKind.Utc));
    }
}
