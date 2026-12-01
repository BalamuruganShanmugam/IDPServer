using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Persistence;

public sealed class ReviewLockRepositoryTests
{
    private readonly IReviewLockRepository _locks = new InMemoryReviewLockRepository();
    private readonly Guid _review = Guid.NewGuid();

    [Fact]
    public async Task Acquire_Succeeds_And_Is_Active()
    {
        var l = await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        Assert.Equal(UserA, l!.LockedBy);
        Assert.Equal(Now.Add(LockDuration), l.ExpiresAt);
        Assert.True(await _locks.IsLockedAsync(_review, Now));
        Assert.Equal(UserA, (await _locks.GetActiveLockAsync(_review, Now))!.LockedBy);
    }

    [Fact]
    public async Task Second_User_Is_Rejected()
    {
        await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        Assert.Null(await _locks.AcquireLockAsync(_review, UserB, LockDuration, Now.AddMinutes(1)));
        Assert.Equal(UserA, (await _locks.GetActiveLockAsync(_review, Now))!.LockedBy);
    }

    [Fact]
    public async Task Owner_Reacquire_Keeps_AcquiredAt_And_Extends()
    {
        await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        var l = await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now.AddMinutes(5));
        Assert.Equal(Now, l!.AcquiredAt);
        Assert.Equal(Now.AddMinutes(20), l.ExpiresAt);
    }

    [Fact]
    public async Task Renew_Extends_For_Owner_Only()
    {
        await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        Assert.Null(await _locks.RenewLockAsync(_review, UserB, LockDuration, Now.AddMinutes(1)));
        var l = await _locks.RenewLockAsync(_review, UserA, LockDuration, Now.AddMinutes(10));
        Assert.Equal(Now, l!.AcquiredAt);
        Assert.Equal(Now.AddMinutes(25), l.ExpiresAt);
    }

    [Fact]
    public async Task Renew_Without_Lock_Or_After_Expiry_Returns_Null()
    {
        Assert.Null(await _locks.RenewLockAsync(_review, UserA, LockDuration, Now));
        await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        Assert.Null(await _locks.RenewLockAsync(_review, UserA, LockDuration, Now.Add(LockDuration)));
    }

    [Fact]
    public async Task Expired_Lock_Is_Absent_And_Can_Be_Taken()
    {
        await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        var later = Now.Add(LockDuration);
        Assert.False(await _locks.IsLockedAsync(_review, later));
        Assert.Null(await _locks.GetActiveLockAsync(_review, later));
        var l = await _locks.AcquireLockAsync(_review, UserB, LockDuration, later);
        Assert.Equal(UserB, l!.LockedBy);
        Assert.Equal(later, l.AcquiredAt);
    }

    [Fact]
    public async Task Expired_Lock_Can_Be_Taken_Without_Prior_Read()
    {
        await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        Assert.NotNull(await _locks.AcquireLockAsync(_review, UserB, LockDuration, Now.AddHours(1)));
    }

    [Fact]
    public async Task Release_Enforces_Ownership_Unless_Forced()
    {
        await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        Assert.False(await _locks.ReleaseLockAsync(_review, UserB, force: false));
        Assert.True(await _locks.IsLockedAsync(_review, Now));
        Assert.True(await _locks.ReleaseLockAsync(_review, UserB, force: true));
        Assert.False(await _locks.IsLockedAsync(_review, Now));
        Assert.False(await _locks.ReleaseLockAsync(_review, UserA, force: false));
    }

    [Fact]
    public async Task Owner_Release_Allows_Others()
    {
        await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        Assert.True(await _locks.ReleaseLockAsync(_review, UserA, false));
        Assert.NotNull(await _locks.AcquireLockAsync(_review, UserB, LockDuration, Now));
    }

    [Fact]
    public async Task Locks_Are_Per_Review()
    {
        await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        Assert.NotNull(await _locks.AcquireLockAsync(Guid.NewGuid(), UserB, LockDuration, Now));
    }

    [Fact]
    public async Task Concurrent_Acquire_Has_Exactly_One_Winner()
    {
        for (var round = 0; round < 20; round++)
        {
            var id = Guid.NewGuid();
            var users = Enumerable.Range(0, 32).Select(_ => Guid.NewGuid()).ToList();
            var results = await Task.WhenAll(users.Select(u => Task.Run(() => _locks.AcquireLockAsync(id, u, LockDuration, Now))));
            var winners = results.Where(r => r is not null).ToList();
            Assert.Single(winners);
            Assert.Equal(winners[0]!.LockedBy, (await _locks.GetActiveLockAsync(id, Now))!.LockedBy);
        }
    }

    [Fact]
    public async Task Concurrent_Takeover_Of_Expired_Lock_Has_One_Winner()
    {
        await _locks.AcquireLockAsync(_review, UserA, LockDuration, Now);
        var later = Now.AddHours(1);
        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => _locks.AcquireLockAsync(_review, Guid.NewGuid(), LockDuration, later))));
        Assert.Single(results.Where(r => r is not null));
    }
}
