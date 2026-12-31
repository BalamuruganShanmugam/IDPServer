using BoldIdp.Domain.Identity;

namespace BoldIdp.Application.Identity;

/// <summary>The signed-in user performing an action. UserId is null for system or unknown actors.</summary>
public sealed record AdminActor(Guid? UserId, string Name)
{
    public static AdminActor System { get; } = new(null, "System");
}

/// <summary>Users of a tenant. Deleted users are NEVER returned by any method.</summary>
public interface ITenantUserRepository
{
    Task SaveAsync(TenantUser user, CancellationToken cancellationToken = default);

    Task<TenantUser?> GetAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Match on <see cref="TenantUser.NormalizedEmail"/>. Pass an already normalized email.</summary>
    Task<TenantUser?> FindByEmailAsync(Guid tenantId, string normalizedEmail, CancellationToken cancellationToken = default);

    Task<TenantUser?> FindByInvitationTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    Task<TenantUser?> FindByPasswordResetTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TenantUser>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);
}

/// <summary>A signed-in session. Only the SHA-256 hex of the token is stored (R19).</summary>
public sealed record AuthSession(Guid Id, Guid TenantId, Guid UserId, string TokenHash, DateTimeOffset CreatedOn, DateTimeOffset ExpiresOn, bool Revoked);

public interface IAuthSessionStore
{
    Task SaveAsync(AuthSession session, CancellationToken cancellationToken = default);

    /// <summary>Returns the session even if revoked or expired; the caller checks.</summary>
    Task<AuthSession?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    Task RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken = default);
}

public interface IUserPasswordHasher
{
    string Hash(string password);

    /// <summary>False for a wrong password or a malformed hash. Never throws.</summary>
    bool Verify(string password, string passwordHash);
}

/// <summary>A random token and the SHA-256 hex of it.</summary>
public sealed record SecureToken(string Token, string Hash);

public interface ISecureTokenService
{
    /// <summary>32 random bytes, base64url without padding.</summary>
    SecureToken Create();

    /// <summary>Lower-case hex SHA-256 of the UTF-8 bytes of the token.</summary>
    string Hash(string token);
}

/// <summary>One invitation email. Subject and body are already composed by the caller.</summary>
public sealed record InvitationEmail(string ToEmail, string ToName, string Subject, string Body, string AcceptUrl, DateTimeOffset ExpiresOn)
{
    /// <summary>HTML version of <see cref="Body"/> for mail clients that show HTML. Null means plain text only.</summary>
    public string? HtmlBody { get; init; }
}

/// <summary>What happened to an invitation email. Shown to the administrator after invite or resend.</summary>
public enum InvitationDelivery
{
    /// <summary>The mail server accepted the email.</summary>
    Sent,

    /// <summary>No mail server is configured (Email section empty); an administrator copies the link in Admin > Users.</summary>
    NotConfigured,

    /// <summary>A mail server is configured but sending failed; the user and the link still exist.</summary>
    Failed,
}

public interface IInvitationEmailSender
{
    /// <summary>Sends the email. Never throws for delivery problems; the result says what happened.</summary>
    Task<InvitationDelivery> SendAsync(InvitationEmail email, CancellationToken cancellationToken = default);
}

/// <summary>A schema the administrator can assign to a scoped role.</summary>
public sealed record SchemaOption(string Id, string Name);

public interface ISchemaOptionsSource
{
    /// <summary>All non-archived schema packages, ordered by name (ordinal ignore case).</summary>
    Task<IReadOnlyList<SchemaOption>> ListAsync(CancellationToken cancellationToken = default);
}
