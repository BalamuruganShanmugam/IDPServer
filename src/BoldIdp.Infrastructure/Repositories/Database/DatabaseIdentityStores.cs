using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Users in <c>bold_users</c>. Deleted users stay as rows but are never returned.</summary>
public sealed class DatabaseTenantUserRepository : ITenantUserRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseTenantUserRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task SaveAsync(TenantUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        await using var db = await OpenAsync(cancellationToken);
        var stored = await db.Users.FirstOrDefaultAsync(x => x.Id == user.Id, cancellationToken);
        if (stored is null)
        {
            db.Users.Add(user);
        }
        else
        {
            db.Entry(stored).CurrentValues.SetValues(user);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<TenantUser?> GetAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId && x.TenantId == tenantId && !x.IsDeleted, cancellationToken);
    }

    public async Task<TenantUser?> FindByEmailAsync(Guid tenantId, string normalizedEmail, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.NormalizedEmail == normalizedEmail, cancellationToken);
    }

    public async Task<TenantUser?> FindByInvitationTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(tokenHash))
        {
            return null;
        }

        await using var db = await OpenAsync(cancellationToken);
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(x => !x.IsDeleted && x.InvitationTokenHash == tokenHash, cancellationToken);
    }

    public async Task<TenantUser?> FindByPasswordResetTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(tokenHash))
        {
            return null;
        }

        await using var db = await OpenAsync(cancellationToken);
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(x => !x.IsDeleted && x.PasswordResetTokenHash == tokenHash, cancellationToken);
    }

    public async Task<IReadOnlyList<TenantUser>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Users.AsNoTracking().Where(x => x.TenantId == tenantId && !x.IsDeleted).OrderBy(x => x.CreatedOn).ToListAsync(cancellationToken);
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken ct)
    {
        await _store.EnsureDatabaseReadyAsync(ct);
        return await _contexts.CreateDbContextAsync(ct);
    }
}

/// <summary>Sign-in sessions in <c>bold_auth_sessions</c> (token hash only).</summary>
public sealed class DatabaseAuthSessionStore : IAuthSessionStore
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseAuthSessionStore(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task SaveAsync(AuthSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        await using var db = await OpenAsync(cancellationToken);
        var stored = await db.AuthSessions.FirstOrDefaultAsync(x => x.Id == session.Id, cancellationToken);
        if (stored is null)
        {
            db.AuthSessions.Add(session);
        }
        else
        {
            db.Entry(stored).CurrentValues.SetValues(session);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<AuthSession?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.AuthSessions.AsNoTracking().FirstOrDefaultAsync(x => x.TokenHash == tokenHash, cancellationToken);
    }

    public async Task RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await db.AuthSessions.Where(x => x.Id == sessionId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Revoked, true), cancellationToken);
    }

    public async Task RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await db.AuthSessions.Where(x => x.UserId == userId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Revoked, true), cancellationToken);
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken ct)
    {
        await _store.EnsureDatabaseReadyAsync(ct);
        return await _contexts.CreateDbContextAsync(ct);
    }
}

/// <summary>Admin audit events in <c>bold_admin_audit_events</c>, append-only, newest first.</summary>
public sealed class DatabaseAdminAuditEventRepository : IAdminAuditEventRepository
{
    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseAdminAuditEventRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task AddAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        await using var db = await OpenAsync(cancellationToken);
        db.AdminAuditEvents.Add(new AdminAuditEventRow
        {
            Id = auditEvent.Id,
            TenantId = auditEvent.TenantId,
            OccurredOn = auditEvent.OccurredOn,
            Category = auditEvent.Category,
            Action = auditEvent.Action,
            ActorUserId = auditEvent.ActorUserId,
            ActorName = auditEvent.ActorName,
            TargetType = auditEvent.TargetType,
            TargetId = auditEvent.TargetId,
            TargetName = auditEvent.TargetName,
            Details = auditEvent.Details
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<AdminAuditEvent> Items, int Total)> ListAsync(Guid tenantId, string? category, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var query = db.AdminAuditEvents.AsNoTracking().Where(x => x.TenantId == tenantId && (category == null || x.Category == category));
        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(x => x.OccurredOn)
            .ThenByDescending(x => x.Sequence)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        IReadOnlyList<AdminAuditEvent> items = rows
            .Select(x => new AdminAuditEvent(x.Id, x.TenantId, x.OccurredOn, x.Category, x.Action, x.ActorUserId, x.ActorName, x.TargetType, x.TargetId, x.TargetName, x.Details))
            .ToArray();
        return (items, total);
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken ct)
    {
        await _store.EnsureDatabaseReadyAsync(ct);
        return await _contexts.CreateDbContextAsync(ct);
    }
}
