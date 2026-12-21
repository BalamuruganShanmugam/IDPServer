using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests.Reviews.Locking;

[Collection("ReviewLocking")]
public sealed class ReviewLockingTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private static (ReviewLockService Service, InMemoryReviewRepository Repo) Create(int leaseSeconds = 90)
    {
        var repo = new InMemoryReviewRepository();
        return (new ReviewLockService(new ReviewTenantGuard(repo, new PlaceholderReviewerRoleLookup()), repo, new ReviewLockOptions { LeaseSeconds = leaseSeconds }, new BoldIdp.Application.Reviews.Audit.ReviewEventDrain(new InMemoryReviewAuditRepository(), new InMemoryReviewEventPublisher(), BoldIdp.UnitTests.Reviews.Audit.TestIntegrity.Service)), repo);
    }

    private static async Task<Review> SeedAsync(InMemoryReviewRepository repo, Guid? tenant = null)
    {
        var f = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var r = Review.Create(tenant ?? Tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { f }, DateTime.UtcNow);
        await repo.SaveAsync(r);
        return r;
    }

    [Fact]
    public void Default_lease_is_90_seconds() => Assert.Equal(TimeSpan.FromSeconds(90), new ReviewLockOptions().Duration);

    [Fact]
    public void Validate_rejects_short_lease_or_inactivity()
    {
        Assert.Empty(new ReviewLockOptions().Validate());
        Assert.NotEmpty(new ReviewLockOptions { LeaseSeconds = 10, HeartbeatSeconds = 30 }.Validate());
    }

    [Fact]
    public async Task Acquire_starts_review_and_changes_row_version()
    {
        var (svc, repo) = Create();
        var r = await SeedAsync(repo);
        var before = r.RowVersion.ToArray();
        var user = Guid.NewGuid();
        await svc.AcquireAsync(Tenant, r.Id, user, false, default);
        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.InReview, r.ReviewStatus);
        Assert.Equal(user, r.Lock!.LockedBy);
        Assert.NotEqual(before, r.RowVersion);
    }

    [Fact]
    public async Task Owner_renews_and_keeps_acquired_at()
    {
        var (svc, repo) = Create();
        var r = await SeedAsync(repo);
        var user = Guid.NewGuid();
        await svc.AcquireAsync(Tenant, r.Id, user, false, default);
        var first = r.Lock!;
        await svc.AcquireAsync(Tenant, r.Id, user, false, default);
        Assert.Equal(first.AcquiredAt, r.Lock!.AcquiredAt);
        Assert.True(r.Lock.ExpiresAt >= first.ExpiresAt);
    }

    [Fact]
    public async Task Other_user_gets_lock_not_held_with_owner_and_expiry()
    {
        var (svc, repo) = Create();
        var r = await SeedAsync(repo);
        var owner = Guid.NewGuid();
        await svc.AcquireAsync(Tenant, r.Id, owner, false, default);
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => svc.AcquireAsync(Tenant, r.Id, Guid.NewGuid(), true, default));
        Assert.Equal(ReviewFailureKind.LockNotHeld, ex.Kind);
        Assert.Equal(owner, ex.LockedBy);
        Assert.NotNull(ex.LockExpiresAt);
    }

    [Fact]
    public async Task Parallel_acquire_has_exactly_one_winner()
    {
        var (svc, repo) = Create();
        var r = await SeedAsync(repo);
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            try { await svc.AcquireAsync(Tenant, r.Id, Guid.NewGuid(), true, default); return true; }
            catch (ReviewDomainException) { return false; }
        }));
        Assert.Single(results, ok => ok);
    }

    [Fact]
    public async Task Expired_lock_can_be_taken_over_and_previous_owner_write_gets_423()
    {
        var (svc, repo) = Create();
        var r = await SeedAsync(repo);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var t0 = DateTime.UtcNow.AddHours(-1);
        r.AcquireLock(a, TimeSpan.FromMinutes(15), t0, true); // expired long ago
        await svc.AcquireAsync(Tenant, r.Id, b, true, default);
        Assert.Equal(b, r.Lock!.LockedBy);
        var ex = Assert.Throws<ReviewDomainException>(() =>
            r.SaveDraft(a, Array.Empty<FieldChange>(), null, TimeSpan.FromMinutes(15), DateTime.UtcNow));
        Assert.Equal(ReviewFailureKind.LockNotHeld, ex.Kind);
    }

    [Fact]
    public async Task Assigned_to_other_without_manage_is_forbidden_and_not_locked()
    {
        var (svc, repo) = Create();
        var r = await SeedAsync(repo);
        r.Assign(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow);
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => svc.AcquireAsync(Tenant, r.Id, Guid.NewGuid(), false, default));
        Assert.Equal(ReviewFailureKind.Forbidden, ex.Kind);
        Assert.Null(r.Lock);
    }

    [Fact]
    public async Task Terminal_review_gives_conflict()
    {
        var (svc, repo) = Create();
        var r = await SeedAsync(repo);
        var u = Guid.NewGuid();
        r.AcquireLock(u, TimeSpan.FromMinutes(15), DateTime.UtcNow);
        r.Reject(u, "reason", "notes", DateTime.UtcNow);
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => svc.AcquireAsync(Tenant, r.Id, u, false, default));
        Assert.Equal(ReviewFailureKind.InvalidTransition, ex.Kind);
    }

    [Fact]
    public async Task Other_tenant_is_not_found()
    {
        var (svc, repo) = Create();
        var r = await SeedAsync(repo);
        await Assert.ThrowsAsync<ReviewNotFoundException>(() => svc.AcquireAsync(Guid.NewGuid(), r.Id, Guid.NewGuid(), false, default));
    }

    [Fact]
    public async Task Release_is_idempotent_keeps_status_and_draft()
    {
        var (svc, repo) = Create();
        var r = await SeedAsync(repo);
        var u = Guid.NewGuid();
        await svc.AcquireAsync(Tenant, r.Id, u, false, default);
        await svc.ReleaseAsync(Tenant, r.Id, u, false, default);
        await svc.ReleaseAsync(Tenant, r.Id, u, false, default);
        Assert.Null(r.Lock);
        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview, r.ReviewStatus); // D1: a released lock returns the review to Needs Review
    }

    [Fact]
    public async Task Release_by_non_owner_is_forbidden_unless_forced_and_force_is_flagged()
    {
        var repo = new InMemoryReviewRepository();
        var audit = new InMemoryReviewAuditRepository();
        var svc = new ReviewLockService(new ReviewTenantGuard(repo, new PlaceholderReviewerRoleLookup()), repo, new ReviewLockOptions(), new BoldIdp.Application.Reviews.Audit.ReviewEventDrain(audit, new InMemoryReviewEventPublisher(), BoldIdp.UnitTests.Reviews.Audit.TestIntegrity.Service));
        var r = await SeedAsync(repo);
        var owner = Guid.NewGuid();
        await svc.AcquireAsync(Tenant, r.Id, owner, false, default);
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => svc.ReleaseAsync(Tenant, r.Id, Guid.NewGuid(), false, default));
        Assert.Equal(ReviewFailureKind.Forbidden, ex.Kind);
        await svc.ReleaseAsync(Tenant, r.Id, Guid.NewGuid(), true, default);
        Assert.Null(r.Lock);
        var unlocked = (await audit.GetAuditHistoryAsync(Tenant, r.Id)).Last(a => a.EventType == nameof(ReviewUnlocked));
        Assert.Equal("True", unlocked.Metadata["forced"]);
    }

    [Fact]
    public async Task Row_version_check_mismatch_is_concurrency_error_and_match_passes()
    {
        var (_, repo) = Create();
        var r = await SeedAsync(repo);
        r.AcquireLock(Guid.NewGuid(), TimeSpan.FromMinutes(15), DateTime.UtcNow);
        ReviewConcurrencyGuard.EnsureRowVersion(r, ReviewRowVersion.Encode(r.RowVersion));
        var stale = ReviewRowVersion.Encode(BitConverter.GetBytes(0L));
        Assert.Throws<ReviewConcurrencyException>(() => ReviewConcurrencyGuard.EnsureRowVersion(r, stale));
        Assert.Throws<ReviewConcurrencyException>(() => ReviewConcurrencyGuard.EnsureRowVersion(r, null));
    }

    [Fact]
    public async Task Resume_from_draft_after_unlock_and_reacquire()
    {
        var (svc, repo) = Create();
        var r = await SeedAsync(repo);
        var u = Guid.NewGuid();
        await svc.AcquireAsync(Tenant, r.Id, u, false, default);
        var fid = r.GetEffectiveFields()[0].Id;
        r.SaveDraft(u, new[] { new FieldChange(fid, "changed") }, "n", TimeSpan.FromMinutes(15), DateTime.UtcNow);
        await svc.ReleaseAsync(Tenant, r.Id, u, false, default);
        await svc.AcquireAsync(Tenant, r.Id, u, false, default);
        Assert.Equal("changed", r.GetEffectiveFields()[0].FieldValue);
    }
}

[Collection("ReviewLocking")]
public sealed class ReviewLockingStabilizationTests
{
    [Fact]
    public async Task Gate_map_is_empty_again_after_operations_complete()
    {
        var repo = new InMemoryReviewRepository();
        var service = new ReviewLockService(new ReviewTenantGuard(repo, new PlaceholderReviewerRoleLookup()), repo, new ReviewLockOptions(), new BoldIdp.Application.Reviews.Audit.ReviewEventDrain(new InMemoryReviewAuditRepository(), new InMemoryReviewEventPublisher(), BoldIdp.UnitTests.Reviews.Audit.TestIntegrity.Service));
        var tenant = Guid.NewGuid();
        var ids = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            var f = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
            var r = Review.Create(tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { f }, DateTime.UtcNow);
            await repo.SaveAsync(r);
            ids.Add(r.Id);
        }

        var user = Guid.NewGuid();
        await Task.WhenAll(ids.SelectMany(id => new[] { service.AcquireAsync(tenant, id, user, false, default), service.AcquireAsync(tenant, id, user, false, default) }));
        await Task.WhenAll(ids.Select(id => service.ReleaseAsync(tenant, id, user, false, default)));
        Assert.Equal(0, ReviewLockService.ActiveGateCount);
    }

    [Fact]
    public async Task Failed_operation_does_not_leave_a_gate_behind()
    {
        var repo = new InMemoryReviewRepository();
        var service = new ReviewLockService(new ReviewTenantGuard(repo, new PlaceholderReviewerRoleLookup()), repo, new ReviewLockOptions(), new BoldIdp.Application.Reviews.Audit.ReviewEventDrain(new InMemoryReviewAuditRepository(), new InMemoryReviewEventPublisher(), BoldIdp.UnitTests.Reviews.Audit.TestIntegrity.Service));
        await Assert.ThrowsAsync<ReviewNotFoundException>(() => service.AcquireAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), false, default));
        Assert.Equal(0, ReviewLockService.ActiveGateCount);
    }

    [Fact]
    public void Unauthenticated_principal_is_401()
    {
        var resolver = new ReviewPrincipalResolver(new BoldIdp.Application.DefaultTenantProvider());
        Assert.Throws<ReviewUnauthorizedException>(() => resolver.Resolve(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())));
    }

    [Fact]
    public void Non_guid_subject_cannot_act_as_a_user_401()
    {
        var identity = new System.Security.Claims.ClaimsIdentity(new[]
        {
            new System.Security.Claims.Claim("tenant_id", Guid.NewGuid().ToString()),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, "not-a-guid")
        }, "test");
        var context = new ReviewPrincipalResolver(new BoldIdp.Application.DefaultTenantProvider()).Resolve(new System.Security.Claims.ClaimsPrincipal(identity));
        Assert.Null(context.UserId);
        Assert.Throws<ReviewUnauthorizedException>(() => context.RequireUserId());
    }
}
