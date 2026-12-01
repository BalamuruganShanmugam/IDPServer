using System.Collections.Concurrent;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;

namespace BoldIdp.Infrastructure.Identity;

public sealed class InMemoryTenantUserRepository : ITenantUserRepository
{
    private readonly ConcurrentDictionary<Guid, TenantUser> _users = new();

    public Task SaveAsync(TenantUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        _users[user.Id] = user;
        return Task.CompletedTask;
    }

    public Task<TenantUser?> GetAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_users.TryGetValue(userId, out var u) && u.TenantId == tenantId && !u.IsDeleted ? u : null);

    public Task<TenantUser?> FindByEmailAsync(Guid tenantId, string normalizedEmail, CancellationToken cancellationToken = default) =>
        Task.FromResult(_users.Values.FirstOrDefault(u => u.TenantId == tenantId && !u.IsDeleted && string.Equals(u.NormalizedEmail, normalizedEmail, StringComparison.Ordinal)));

    public Task<TenantUser?> FindByInvitationTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.IsNullOrEmpty(tokenHash)
            ? null
            : _users.Values.FirstOrDefault(u => !u.IsDeleted && string.Equals(u.InvitationTokenHash, tokenHash, StringComparison.Ordinal)));

    public Task<TenantUser?> FindByPasswordResetTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.IsNullOrEmpty(tokenHash)
            ? null
            : _users.Values.FirstOrDefault(u => !u.IsDeleted && string.Equals(u.PasswordResetTokenHash, tokenHash, StringComparison.Ordinal)));

    public Task<IReadOnlyList<TenantUser>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TenantUser>>(_users.Values.Where(u => u.TenantId == tenantId && !u.IsDeleted).ToArray());
}

public sealed class InMemoryAuthSessionStore : IAuthSessionStore
{
    private readonly ConcurrentDictionary<Guid, AuthSession> _sessions = new();

    public Task SaveAsync(AuthSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        _sessions[session.Id] = session;
        return Task.CompletedTask;
    }

    public Task<AuthSession?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sessions.Values.FirstOrDefault(s => string.Equals(s.TokenHash, tokenHash, StringComparison.Ordinal)));

    public Task RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        if (_sessions.TryGetValue(sessionId, out var s))
        {
            _sessions[sessionId] = s with { Revoked = true };
        }

        return Task.CompletedTask;
    }

    public Task RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        foreach (var s in _sessions.Values.Where(s => s.UserId == userId).ToArray())
        {
            _sessions[s.Id] = s with { Revoked = true };
        }

        return Task.CompletedTask;
    }
}
