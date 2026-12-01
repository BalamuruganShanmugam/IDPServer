using BoldIdp.Application.ApiIntake;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.ApiIntake;

public sealed class ApiIntakeThrottlingTests
{
    private static readonly DateTimeOffset Minute = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    private sealed class Monitor : IOptionsMonitor<ApiIntakeOptions>
    {
        public Monitor(ApiIntakeOptions value) => CurrentValue = value;
        public ApiIntakeOptions CurrentValue { get; }
        public ApiIntakeOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<ApiIntakeOptions, string?> listener) => null;
    }

    private static Monitor Options(int perMinute = 2, int perDay = 100, int tenantPerMinute = 100, int threshold = 3) => new(new ApiIntakeOptions
    {
        RateLimits = new ApiRateLimitOptions
        {
            PerSourcePerMinute = perMinute,
            PerSourcePerDay = perDay,
            PerTenantPerMinute = tenantPerMinute,
            FailedAuthThreshold = threshold,
            FailedAuthWindowMinutes = 5,
            BlockMinutes = 15
        }
    });

    [Fact]
    public void Source_limit_per_minute_then_resets()
    {
        var limiter = new ApiRateLimiter(Options(perMinute: 2));
        var tenant = Guid.NewGuid();
        var source = Guid.NewGuid();
        Assert.Null(limiter.TryAcquire(tenant, source, Minute.AddSeconds(1)));
        Assert.Null(limiter.TryAcquire(tenant, source, Minute.AddSeconds(2)));
        Assert.Equal(57, limiter.TryAcquire(tenant, source, Minute.AddSeconds(3)));
        Assert.Null(limiter.TryAcquire(tenant, source, Minute.AddSeconds(61)));
        Assert.Null(limiter.TryAcquire(tenant, Guid.NewGuid(), Minute.AddSeconds(4)));
    }

    [Fact]
    public void Tenant_limit_covers_all_sources()
    {
        var limiter = new ApiRateLimiter(Options(perMinute: 10, tenantPerMinute: 2));
        var tenant = Guid.NewGuid();
        Assert.Null(limiter.TryAcquire(tenant, Guid.NewGuid(), Minute));
        Assert.Null(limiter.TryAcquire(tenant, Guid.NewGuid(), Minute));
        Assert.NotNull(limiter.TryAcquire(tenant, Guid.NewGuid(), Minute));
    }

    [Fact]
    public void Failed_authentications_block_the_ip_for_15_minutes()
    {
        var tracker = new ApiFailedAuthTracker(Options(threshold: 3));
        tracker.RecordFailure("203.0.113.9", Minute);
        tracker.RecordFailure("203.0.113.9", Minute.AddMinutes(1));
        Assert.Null(tracker.BlockedFor("203.0.113.9", Minute.AddMinutes(1)));
        tracker.RecordFailure("203.0.113.9", Minute.AddMinutes(2));
        Assert.Equal(900, tracker.BlockedFor("203.0.113.9", Minute.AddMinutes(2)));
        Assert.Null(tracker.BlockedFor("198.51.100.1", Minute.AddMinutes(2)));
        Assert.Null(tracker.BlockedFor("203.0.113.9", Minute.AddMinutes(17)));
    }

    [Fact]
    public void Failures_outside_the_window_do_not_count()
    {
        var tracker = new ApiFailedAuthTracker(Options(threshold: 3));
        tracker.RecordFailure("203.0.113.9", Minute);
        tracker.RecordFailure("203.0.113.9", Minute.AddMinutes(1));
        tracker.RecordFailure("203.0.113.9", Minute.AddMinutes(7));
        Assert.Null(tracker.BlockedFor("203.0.113.9", Minute.AddMinutes(7)));
    }
}
