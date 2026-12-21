using System.Collections.Concurrent;

using BoldIdp.Domain.Identity;

namespace BoldIdp.Application.Identity;

/// <summary>
/// Remembers a validated sign-in for a few seconds, so the many API calls a page makes do not each read the session and the
/// user from the database (two reads per call before). Keyed by the token hash, never the token itself.
/// <para>
/// Safety: an entry lives at most <see cref="Lifetime"/> and never past the session's own expiry. Any user change (role, status,
/// password) or session revocation on this server clears the whole cache at once; another server instance sees such a change
/// within <see cref="Lifetime"/>. The cache holds at most <see cref="MaxEntries"/> entries.
/// </para>
/// </summary>
public sealed class AuthenticationCache
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(15);
    public const int MaxEntries = 10_000;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;

    public AuthenticationCache(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    private sealed record Entry(TenantUser User, AuthSession Session, DateTimeOffset ExpiresAt);

    public int Count => _entries.Count;

    public bool TryGet(string tokenHash, out (TenantUser User, AuthSession Session) value)
    {
        value = default;
        if (!_entries.TryGetValue(tokenHash, out var entry)) return false;
        if (_clock.GetUtcNow() >= entry.ExpiresAt)
        {
            _entries.TryRemove(tokenHash, out _);
            return false;
        }

        value = (entry.User, entry.Session);
        return true;
    }

    public void Set(string tokenHash, TenantUser user, AuthSession session)
    {
        var now = _clock.GetUtcNow();
        var expires = now + Lifetime;
        if (session.ExpiresOn < expires) expires = session.ExpiresOn;
        if (expires <= now) return;

        if (_entries.Count >= MaxEntries)
        {
            foreach (var stale in _entries.Where(e => now >= e.Value.ExpiresAt).Select(e => e.Key).ToList()) _entries.TryRemove(stale, out _);
            if (_entries.Count >= MaxEntries) _entries.Clear();
        }

        _entries[tokenHash] = new Entry(user, session, expires);
    }

    /// <summary>Forgets every cached sign-in. Called after any user change or session revocation.</summary>
    public void Clear() => _entries.Clear();
}
