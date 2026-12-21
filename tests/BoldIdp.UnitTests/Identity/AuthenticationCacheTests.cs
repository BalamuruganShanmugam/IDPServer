using System.Runtime.CompilerServices;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using Xunit;

namespace BoldIdp.UnitTests.Identity;

/// <summary>The sign-in cache saves two database reads per API call without keeping a revoked or expired sign-in alive.</summary>
public sealed class AuthenticationCacheTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // The cache only stores the user object; its contents do not matter here.
    private static readonly TenantUser User = (TenantUser)RuntimeHelpers.GetUninitializedObject(typeof(TenantUser));

    private static AuthSession Session(Clock clock, TimeSpan validFor) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "hash", clock.Now, clock.Now + validFor, false);

    [Fact]
    public void A_cached_sign_in_is_returned_until_the_lifetime_ends()
    {
        var clock = new Clock();
        var cache = new AuthenticationCache(clock);
        var session = Session(clock, TimeSpan.FromHours(8));
        cache.Set("hash", User, session);

        Assert.True(cache.TryGet("hash", out var hit));
        Assert.Same(session, hit.Session);

        clock.Now += AuthenticationCache.Lifetime;
        Assert.False(cache.TryGet("hash", out _));
    }

    [Fact]
    public void An_entry_never_outlives_its_session()
    {
        var clock = new Clock();
        var cache = new AuthenticationCache(clock);
        cache.Set("hash", User, Session(clock, TimeSpan.FromSeconds(3)));

        clock.Now += TimeSpan.FromSeconds(3);
        Assert.False(cache.TryGet("hash", out _));
    }

    [Fact]
    public void An_already_expired_session_is_not_cached()
    {
        var clock = new Clock();
        var cache = new AuthenticationCache(clock);
        cache.Set("hash", User, Session(clock, TimeSpan.FromSeconds(-1)));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Clear_forgets_every_sign_in_at_once()
    {
        var clock = new Clock();
        var cache = new AuthenticationCache(clock);
        cache.Set("a", User, Session(clock, TimeSpan.FromHours(1)));
        cache.Set("b", User, Session(clock, TimeSpan.FromHours(1)));

        cache.Clear();

        Assert.False(cache.TryGet("a", out _));
        Assert.False(cache.TryGet("b", out _));
    }

    [Fact]
    public void The_cache_never_grows_past_its_limit()
    {
        var clock = new Clock();
        var cache = new AuthenticationCache(clock);
        for (var i = 0; i <= AuthenticationCache.MaxEntries; i++) cache.Set("t" + i, User, Session(clock, TimeSpan.FromHours(1)));
        Assert.True(cache.Count <= AuthenticationCache.MaxEntries);
    }
}
