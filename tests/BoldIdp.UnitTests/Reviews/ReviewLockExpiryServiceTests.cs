using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>Heartbeat and the expiry sweep through the lock service (SV-005, SV-006, SV-007).</summary>
public sealed class ReviewLockExpiryServiceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private static (ReviewLockService Service, InMemoryReviewRepository Repo, ReviewLockExpiryService Sweep) Create(ReviewLockOptions options)
    {
        var repo = new InMemoryReviewRepository();
        var drain = new ReviewEventDrain(new InMemoryReviewAuditRepository(), new InMemoryReviewEventPublisher(), BoldIdp.UnitTests.Reviews.Audit.TestIntegrity.Service);
        var service = new ReviewLockService(new ReviewTenantGuard(repo, new PlaceholderReviewerRoleLookup()), repo, options, drain);
        var services = new ServiceCollection();
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IReviewRepository>(repo);
        services.AddSingleton(service);
        var sweep = new ReviewLockExpiryService(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), options, NullLogger<ReviewLockExpiryService>.Instance);
        return (service, repo, sweep);
    }

    private static async Task<Review> SeedAsync(InMemoryReviewRepository repo)
    {
        var f = new BoldIdp.Domain.DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var r = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { f }, DateTime.UtcNow);
        await repo.SaveAsync(r);
        return r;
    }

    [Fact]
    public async Task Sweep_releases_an_expired_lock_and_returns_review_to_needs_review()
    {
        var (service, repo, sweep) = Create(new ReviewLockOptions { LeaseSeconds = 90 });
        var r = await SeedAsync(repo);
        var user = Guid.NewGuid();
        await service.AcquireAsync(Tenant, r.Id, user, false, default);
        Assert.Equal(0, await sweep.RunOnceAsync(default));

        // The lease is 90 s; a lock whose lease ended is released by the sweep.
        var stored = (await repo.GetAsync(Tenant, r.Id))!;
        stored.GetType().GetProperty(nameof(Review.Lock))!.SetValue(stored, stored.Lock! with { ExpiresAt = DateTime.UtcNow.AddSeconds(-1) });
        Assert.Equal(1, await sweep.RunOnceAsync(default));

        var after = (await repo.GetAsync(Tenant, r.Id))!;
        Assert.Null(after.Lock);
        Assert.Equal(ReviewStatus.NeedsReview, after.ReviewStatus);
    }

    [Fact]
    public async Task Heartbeat_extends_the_lease_only_for_the_owning_session()
    {
        var (service, repo, _) = Create(new ReviewLockOptions());
        var r = await SeedAsync(repo);
        var user = Guid.NewGuid();
        var locked = await service.AcquireAsync(Tenant, r.Id, user, false, default);
        var claim = new ReviewSessionClaim(locked.Lock!.SessionId, locked.Lock.Generation, true);

        var (_, l) = await service.HeartbeatAsync(Tenant, r.Id, user, claim, true, default);
        Assert.True(l.ExpiresAt >= locked.Lock.ExpiresAt);

        await Assert.ThrowsAsync<ReviewDomainException>(() =>
            service.HeartbeatAsync(Tenant, r.Id, user, new ReviewSessionClaim(Guid.NewGuid(), locked.Lock.Generation, true), true, default));
    }
}
