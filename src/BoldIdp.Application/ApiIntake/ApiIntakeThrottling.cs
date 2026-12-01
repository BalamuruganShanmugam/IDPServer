using Microsoft.Extensions.Options;

namespace BoldIdp.Application.ApiIntake;

/// <summary>SR-05 fixed-window counters: per source per minute and per day, per tenant per minute.</summary>
public sealed class ApiRateLimiter
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (long Window, int Count)> _counters = new();
    private readonly IOptionsMonitor<ApiIntakeOptions> _options;

    public ApiRateLimiter(IOptionsMonitor<ApiIntakeOptions> options) => _options = options;

    /// <summary>Counts one request. Returns null when allowed, otherwise the seconds until the window ends (Retry-After).</summary>
    public int? TryAcquire(Guid tenantId, Guid sourceId, DateTimeOffset now)
    {
        var limits = _options.CurrentValue.RateLimits;
        var seconds = now.ToUnixTimeSeconds();
        var minute = seconds / 60;
        var day = seconds / 86_400;
        var sourceMinute = $"s:{sourceId}:m";
        var sourceDay = $"s:{sourceId}:d";
        var tenantMinute = $"t:{tenantId}:m";

        lock (_gate)
        {
            if (Count(sourceMinute, minute) >= limits.PerSourcePerMinute)
            {
                return (int)(60 - seconds % 60);
            }

            if (Count(sourceDay, day) >= limits.PerSourcePerDay)
            {
                return (int)(86_400 - seconds % 86_400);
            }

            if (Count(tenantMinute, minute) >= limits.PerTenantPerMinute)
            {
                return (int)(60 - seconds % 60);
            }

            Increment(sourceMinute, minute);
            Increment(sourceDay, day);
            Increment(tenantMinute, minute);
            return null;
        }
    }

    private int Count(string key, long window) =>
        _counters.TryGetValue(key, out var entry) && entry.Window == window ? entry.Count : 0;

    private void Increment(string key, long window) => _counters[key] = (window, Count(key, window) + 1);
}

/// <summary>SR-05: 20 failed authentications from one IP within 5 minutes block that IP for 15 minutes (configurable).</summary>
public sealed class ApiFailedAuthTracker
{
    private const int PruneAbove = 10_000;

    private readonly object _gate = new();
    private readonly Dictionary<string, List<DateTimeOffset>> _failures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _blockedUntil = new(StringComparer.Ordinal);
    private readonly IOptionsMonitor<ApiIntakeOptions> _options;

    public ApiFailedAuthTracker(IOptionsMonitor<ApiIntakeOptions> options) => _options = options;

    /// <summary>Seconds the IP is still blocked, or null.</summary>
    public int? BlockedFor(string ip, DateTimeOffset now)
    {
        lock (_gate)
        {
            return _blockedUntil.TryGetValue(ip, out var until) && until > now
                ? (int)Math.Ceiling((until - now).TotalSeconds)
                : null;
        }
    }

    public void RecordFailure(string ip, DateTimeOffset now)
    {
        var limits = _options.CurrentValue.RateLimits;
        var windowStart = now - TimeSpan.FromMinutes(limits.FailedAuthWindowMinutes);
        lock (_gate)
        {
            if (!_failures.TryGetValue(ip, out var list))
            {
                list = new List<DateTimeOffset>();
                _failures[ip] = list;
            }

            list.Add(now);
            list.RemoveAll(t => t <= windowStart);
            if (list.Count >= limits.FailedAuthThreshold)
            {
                _blockedUntil[ip] = now + TimeSpan.FromMinutes(limits.BlockMinutes);
                list.Clear();
            }

            if (_failures.Count > PruneAbove)
            {
                foreach (var key in _failures.Where(p => p.Value.Count == 0 || p.Value[^1] <= windowStart).Select(p => p.Key).ToList())
                {
                    _failures.Remove(key);
                }

                foreach (var key in _blockedUntil.Where(p => p.Value <= now).Select(p => p.Key).ToList())
                {
                    _blockedUntil.Remove(key);
                }
            }
        }
    }
}
