# S-010-IMPL Server (bold-idp-server) — Part 3 of 8: Application contracts

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Part 3 creates the application abstractions, settings, permissions, audit log, request/response contracts and email text.

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/BoldIdp.Application/Identity/IdentityAbstractions.cs` | CREATE | 96 |
| 2 | `src/BoldIdp.Application/Identity/IdentitySettings.cs` | CREATE | 34 |
| 3 | `src/BoldIdp.Application/Identity/UserMutationGate.cs` | CREATE | 29 |
| 4 | `src/BoldIdp.Application/Identity/AdminPermissions.cs` | CREATE | 24 |
| 5 | `src/BoldIdp.Application/Identity/RolePermissionMap.cs` | CREATE | 65 |
| 6 | `src/BoldIdp.Application/Identity/AdminAudit.cs` | CREATE | 159 |
| 7 | `src/BoldIdp.Application/Identity/UserContracts.cs` | CREATE | 68 |
| 8 | `src/BoldIdp.Application/Identity/AuthContracts.cs` | CREATE | 97 |
| 9 | `src/BoldIdp.Application/Identity/InvitationEmailComposer.cs` | CREATE | 90 |
| 10 | `src/BoldIdp.Application/Identity/MediatorSchemaOptionsSource.cs` | CREATE | 21 |

---

### 1. CREATE `src/BoldIdp.Application/Identity/IdentityAbstractions.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **96 lines**.

~~~~csharp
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

    /// <summary>No mail server is configured (Email section empty); the link was only written to the log.</summary>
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
~~~~

---

### 2. CREATE `src/BoldIdp.Application/Identity/IdentitySettings.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **34 lines**.

~~~~csharp
namespace BoldIdp.Application.Identity;

/// <summary>Configuration section "Identity" (master spec §11).</summary>
public sealed class IdentitySettings
{
    public const string SectionName = "Identity";
    public const string DefaultInvitationBaseUrl = "http://localhost:5173";

    public bool AllowPlaceholderAuthentication { get; set; }

    public string InvitationBaseUrl { get; set; } = string.Empty;

    public int SessionLifetimeHours { get; set; } = 8;

    public int PasswordIterations { get; set; } = 310_000;

    public BootstrapAdminSettings BootstrapAdmin { get; set; } = new();

    /// <summary>The base URL without a trailing slash; the default when empty.</summary>
    public string EffectiveInvitationBaseUrl =>
        string.IsNullOrWhiteSpace(InvitationBaseUrl) ? DefaultInvitationBaseUrl : InvitationBaseUrl.Trim().TrimEnd('/');
}

public sealed class BootstrapAdminSettings
{
    public string Name { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrWhiteSpace(Password);
}
~~~~

---

### 3. CREATE `src/BoldIdp.Application/Identity/UserMutationGate.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **29 lines**.

~~~~csharp
namespace BoldIdp.Application.Identity;

/// <summary>R9: one process-wide lock around every user write, so uniqueness and last-admin checks cannot race.</summary>
public sealed class UserMutationGate
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken = default)
    {
        await _semaphore.WaitAsync(cancellationToken);
        return new Releaser(_semaphore);
    }

    private sealed class Releaser : IDisposable
    {
        private readonly SemaphoreSlim _semaphore;
        private int _released;

        public Releaser(SemaphoreSlim semaphore) => _semaphore = semaphore;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _semaphore.Release();
            }
        }
    }
}
~~~~

---

### 4. CREATE `src/BoldIdp.Application/Identity/AdminPermissions.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **24 lines**.

~~~~csharp
using Microsoft.AspNetCore.Authorization;

namespace BoldIdp.Application.Identity;

/// <summary>Administration permissions. Carried in the "admin_permission" claim; policy name equals the permission.</summary>
public static class AdminPermissions
{
    public const string ClaimType = "admin_permission";

    public const string UsersManage = "Admin.Users.Manage";
    public const string AuditRead = "Admin.Audit.Read";

    public static IReadOnlyList<string> All { get; } = new[] { UsersManage, AuditRead };

    public static AuthorizationOptions AddAdminPolicies(this AuthorizationOptions options)
    {
        foreach (var permission in All)
        {
            options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimType, permission));
        }

        return options;
    }
}
~~~~

---

### 5. CREATE `src/BoldIdp.Application/Identity/RolePermissionMap.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **65 lines**.

~~~~csharp
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.Identity;

namespace BoldIdp.Application.Identity;

/// <summary>
/// Which permission claims each role grants. The union over all of a user's roles is used, sorted by permission (ordinal).
/// TenantAdmin: everything. SchemaDesigner: schemas. ManualReviewOperator / ProcessingSupervisor: review. DocumentProcessor: none
/// (document endpoints are not permission-gated today).
/// </summary>
public static class RolePermissionMap
{
    public static IReadOnlyList<(string ClaimType, string Permission)> ClaimsFor(IEnumerable<UserRole> roles)
    {
        var set = new HashSet<(string, string)>();
        foreach (var role in roles)
        {
            switch (role)
            {
                case UserRole.TenantAdmin:
                    foreach (var p in ReviewPermissions.All)
                    {
                        set.Add((ReviewPermissions.ClaimType, p));
                    }

                    foreach (var p in SchemaPermissions.All)
                    {
                        set.Add((SchemaPermissions.ClaimType, p));
                    }

                    foreach (var p in AdminPermissions.All)
                    {
                        set.Add((AdminPermissions.ClaimType, p));
                    }

                    break;
                case UserRole.SchemaDesigner:
                    foreach (var p in SchemaPermissions.All)
                    {
                        set.Add((SchemaPermissions.ClaimType, p));
                    }

                    break;
                case UserRole.ManualReviewOperator:
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Read));
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Work));
                    break;
                case UserRole.ProcessingSupervisor:
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Read));
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Work));
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Assign));
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.AuditRead));
                    break;
                case UserRole.DocumentProcessor:
                    break;
            }
        }

        return set.OrderBy(c => c.Item2, StringComparer.Ordinal).ToArray();
    }

    public static IReadOnlyList<string> PermissionsFor(IEnumerable<UserRole> roles) =>
        ClaimsFor(roles).Select(c => c.Permission).Distinct(StringComparer.Ordinal).ToArray();
}
~~~~

---

### 6. CREATE `src/BoldIdp.Application/Identity/AdminAudit.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **159 lines**.

~~~~csharp
using BoldIdp.Domain.Identity;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Identity;

public static class AdminAuditCategories
{
    public const string User = "User";
    public const string Security = "Security";
    public const string Schema = "Schema";
    public const string Permission = "Permission";

    public static IReadOnlyList<string> All { get; } = new[] { User, Security, Schema, Permission };
}

/// <summary>Action texts (master spec §9.2). Copy exactly.</summary>
public static class AdminAuditActions
{
    public const string UserCreated = "User Created";
    public const string UserInvited = "User Invited";
    public const string InvitationResent = "Invitation Resent";
    public const string UserUpdated = "User Updated";
    public const string UserEnabled = "User Enabled";
    public const string UserDisabled = "User Disabled";
    public const string UserDeleted = "User Deleted";
    public const string RoleAssigned = "Role Assigned";
    public const string RoleRemoved = "Role Removed";
    public const string SchemaAssigned = "Schema Assigned";
    public const string SchemaRemoved = "Schema Removed";
    public const string AllowAllEnabled = "Allow All Current and Future Skills Enabled";
    public const string AllowAllDisabled = "Allow All Current and Future Skills Disabled";
    public const string LoginSuccess = "Login Success";
    public const string LoginFailure = "Login Failure";
    public const string PasswordResetRequested = "Password Reset Requested";
    public const string PasswordResetByAdmin = "Password Reset By Admin";
    public const string PasswordResetCompleted = "Password Reset Completed";
    public const string SchemaCreated = "Schema Created";
    public const string SchemaUpdated = "Schema Updated";
    public const string SchemaDeleted = "Schema Deleted";
    public const string SchemaCloned = "Schema Cloned";
    public const string SchemaPublished = "Schema Published";

    /// <summary>The category of an action (master spec §9.2). Unknown actions return "User".</summary>
    public static string CategoryOf(string action) => action switch
    {
        SchemaAssigned or SchemaRemoved or AllowAllEnabled or AllowAllDisabled => AdminAuditCategories.Permission,
        LoginSuccess or LoginFailure or PasswordResetRequested or PasswordResetByAdmin or PasswordResetCompleted => AdminAuditCategories.Security,
        SchemaCreated or SchemaUpdated or SchemaDeleted or SchemaCloned or SchemaPublished => AdminAuditCategories.Schema,
        _ => AdminAuditCategories.User
    };
}

/// <summary>What an event is about. Name is a snapshot taken when the event is written.</summary>
public sealed record AuditTarget(string Type, string? Id, string Name)
{
    public static AuditTarget None { get; } = new(string.Empty, null, string.Empty);

    public static AuditTarget ForUser(TenantUser user) => new("User", user.Id.ToString(), user.Name);

    public static AuditTarget ForSchema(string schemaId, string schemaName) => new("Schema", schemaId, schemaName);
}

/// <summary>One admin audit event (master spec §9.1).</summary>
public sealed record AdminAuditEvent(
    Guid Id,
    Guid TenantId,
    DateTimeOffset OccurredOn,
    string Category,
    string Action,
    Guid? ActorUserId,
    string ActorName,
    string TargetType,
    string? TargetId,
    string TargetName,
    string? Details);

public interface IAdminAuditEventRepository
{
    Task AddAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default);

    /// <summary>Newest first. category null = all categories. page is 1-based.</summary>
    Task<(IReadOnlyList<AdminAuditEvent> Items, int Total)> ListAsync(Guid tenantId, string? category, int page, int pageSize, CancellationToken cancellationToken = default);
}

/// <summary>The single writer of admin audit events. Other services call WriteAsync; they never touch the repository.</summary>
public sealed class AdminAuditLog
{
    private readonly IAdminAuditEventRepository _events;
    private readonly ITenantProvider _tenant;
    private readonly TimeProvider _clock;
    private readonly ILogger<AdminAuditLog> _logger;

    public AdminAuditLog(IAdminAuditEventRepository events, ITenantProvider tenant, TimeProvider clock, ILogger<AdminAuditLog> logger)
    {
        _events = events;
        _tenant = tenant;
        _clock = clock;
        _logger = logger;
    }

    public async Task WriteAsync(string action, AdminActor actor, AuditTarget target, string? details = null, CancellationToken cancellationToken = default)
    {
        var auditEvent = new AdminAuditEvent(
            Guid.NewGuid(),
            _tenant.GetTenantId(),
            _clock.GetUtcNow(),
            AdminAuditActions.CategoryOf(action),
            action,
            actor.UserId,
            string.IsNullOrWhiteSpace(actor.Name) ? "Unknown user" : actor.Name,
            target.Type,
            target.Id,
            target.Name,
            string.IsNullOrWhiteSpace(details) ? null : details);
        await _events.AddAsync(auditEvent, cancellationToken);
        _logger.LogInformation("Admin audit: {Action} by {Actor} on {TargetType} {TargetId}", action, auditEvent.ActorName, target.Type, target.Id);
    }
}

public sealed record AuditEventDto(
    Guid Id,
    DateTimeOffset OccurredOn,
    string Category,
    string Action,
    string ActorName,
    string TargetType,
    string TargetName,
    string? Details)
{
    public static AuditEventDto From(AdminAuditEvent e) =>
        new(e.Id, e.OccurredOn, e.Category, e.Action, e.ActorName, e.TargetType, e.TargetName, e.Details);
}

public sealed record AuditEventPageDto(IReadOnlyList<AuditEventDto> Items, int Page, int PageSize, int Total);

public sealed class AdminAuditQueryService
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    private readonly IAdminAuditEventRepository _events;
    private readonly ITenantProvider _tenant;

    public AdminAuditQueryService(IAdminAuditEventRepository events, ITenantProvider tenant)
    {
        _events = events;
        _tenant = tenant;
    }

    /// <summary>category: one of AdminAuditCategories.All (exact match); anything else means all. page min 1; pageSize clamped 1–100.</summary>
    public async Task<AuditEventPageDto> ListAsync(string? category, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var filter = AdminAuditCategories.All.Contains(category ?? string.Empty, StringComparer.Ordinal) ? category : null;
        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var (items, total) = await _events.ListAsync(_tenant.GetTenantId(), filter, safePage, safeSize, cancellationToken);
        return new AuditEventPageDto(items.Select(AuditEventDto.From).ToArray(), safePage, safeSize, total);
    }
}
~~~~

---

### 7. CREATE `src/BoldIdp.Application/Identity/UserContracts.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **68 lines**.

~~~~csharp
using BoldIdp.Domain.Identity;

namespace BoldIdp.Application.Identity;

/// <summary>JSON: { "role": "ProcessingSupervisor", "allSchemas": false, "schemaIds": ["pkg_invoice"] }</summary>
public sealed record RoleAssignmentDto(string Role, bool AllSchemas, IReadOnlyList<string>? SchemaIds)
{
    public static RoleAssignmentDto From(RoleAssignment r) => new(r.Role.ToString(), r.AllSchemas, r.SchemaIds.ToArray());
}

public sealed record CreateUserRequest
{
    public string Name { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public IReadOnlyList<RoleAssignmentDto>? Roles { get; init; }
}

public sealed record UpdateUserRequest
{
    public string Name { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public IReadOnlyList<RoleAssignmentDto>? Roles { get; init; }

    /// <summary>"Active" or "Disabled". Applied only when the user is Active or Disabled (R14). Any other value is ignored.</summary>
    public string? Status { get; init; }
}

public sealed record UserDto(
    Guid Id,
    string Name,
    string Email,
    string Status,
    IReadOnlyList<RoleAssignmentDto> Roles,
    DateTimeOffset? InvitationExpiresOn,
    DateTimeOffset CreatedOn,
    DateTimeOffset? LastLoginOn,
    IReadOnlyList<string> AllowedActions)
{
    public static UserDto From(TenantUser user, DateTimeOffset now, Guid? callerId) => new(
        user.Id,
        user.Name,
        user.Email,
        user.DisplayStatus(now),
        user.Roles.Select(RoleAssignmentDto.From).ToArray(),
        user.Status == UserStatus.Invited ? user.InvitationExpiresOn : null,
        user.CreatedOn,
        user.LastLoginOn,
        user.AllowedActions(now, callerId is { } id && id == user.Id));

    /// <summary>
    /// Set only on the response of a call that sent an invitation (invite, resend, email change):
    /// "Sent", "NotConfigured" or "Failed". Null otherwise.
    /// </summary>
    public string? InvitationDelivery { get; init; }
}

public sealed class UserNotFoundException : Exception
{
    public UserNotFoundException() : base(UserMessages.UserNotFound)
    {
    }
}

/// <summary>Result of "Copy invite link": the accept URL (contains a fresh token) and when it expires.</summary>
public sealed record InvitationLinkDto(string AcceptUrl, DateTimeOffset ExpiresOn);

/// <summary>Result of the admin "Reset password" action. Delivery: "Sent", "NotConfigured" or "Failed".</summary>
public sealed record PasswordResetSentDto(string Delivery, DateTimeOffset ExpiresOn);
~~~~

---

### 8. CREATE `src/BoldIdp.Application/Identity/AuthContracts.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **97 lines**.

~~~~csharp
using BoldIdp.Domain.Identity;

namespace BoldIdp.Application.Identity;

public sealed record LoginRequest
{
    public string Email { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
}

public sealed record TenantDto(string TenantId, string TenantName)
{
    public const string DefaultTenantName = "Default tenant";
}

/// <summary>Master spec §10.5 SessionUser. Ids are strings to match the client type.</summary>
public sealed record SessionUserDto(
    string UserId,
    string UserName,
    string Email,
    string Role,
    IReadOnlyList<string> Roles,
    IReadOnlyList<RoleAssignmentDto> RoleAssignments,
    IReadOnlyList<string> Permissions,
    string TenantId,
    string TenantName)
{
    public static SessionUserDto From(TenantUser user)
    {
        var roles = user.Roles.Select(r => r.Role).ToArray();
        var primary = roles.OrderBy(UserRoles.Priority).First();
        return new SessionUserDto(
            user.Id.ToString(),
            user.Name,
            user.Email,
            primary.ToString(),
            roles.Select(r => r.ToString()).ToArray(),
            user.Roles.Select(RoleAssignmentDto.From).ToArray(),
            RolePermissionMap.PermissionsFor(roles),
            user.TenantId.ToString(),
            TenantDto.DefaultTenantName);
    }
}

public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresOn, SessionUserDto User, TenantDto Tenant);

public sealed record SessionResponse(SessionUserDto User, TenantDto Tenant);

public sealed record InspectInvitationRequest
{
    public string Token { get; init; } = string.Empty;
}

/// <summary>Status: "Valid", "Expired" or "Invalid". Name, Email and ExpiresOn are null when Invalid.</summary>
public sealed record InvitationInfoDto(string Status, string? Name, string? Email, DateTimeOffset? ExpiresOn);

public sealed record AcceptInvitationRequest
{
    public string Token { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public string ConfirmPassword { get; init; } = string.Empty;
}

public sealed record AcceptInvitationResponse(string Email);

/// <summary>Any login failure (R18, D-20). Always carries M16.</summary>
public sealed class LoginFailedException : Exception
{
    public LoginFailedException() : base(UserMessages.LoginFailed)
    {
    }
}

public sealed record ForgotPasswordRequest
{
    public string Email { get; init; } = string.Empty;
}

public sealed record InspectPasswordResetRequest
{
    public string Token { get; init; } = string.Empty;
}

/// <summary>Status: "Valid", "Expired" or "Invalid". Email and ExpiresOn are null when Invalid.</summary>
public sealed record PasswordResetInfoDto(string Status, string? Email, DateTimeOffset? ExpiresOn)
{
    public static PasswordResetInfoDto Invalid { get; } = new("Invalid", null, null);
}

public sealed record ResetPasswordRequest
{
    public string Token { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public string ConfirmPassword { get; init; } = string.Empty;
}

public sealed record ResetPasswordResponse(string Email);
~~~~

---

### 9. CREATE `src/BoldIdp.Application/Identity/InvitationEmailComposer.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **90 lines**.

~~~~csharp
using System.Globalization;
using System.Net;

namespace BoldIdp.Application.Identity;

public static class InvitationEmailComposer
{
    public const string Subject = "You're invited to Bold IDP";

    public static string AcceptUrl(string baseUrl, string token) =>
        $"{baseUrl}/accept-invitation?token={Uri.EscapeDataString(token)}";

    private static string Html(string toName, string invitedByName, string acceptUrl, DateTimeOffset expiresOn)
    {
        string E(string value) => WebUtility.HtmlEncode(value);
        var expires = expiresOn.ToUniversalTime().ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture);
        return $$"""
            <!DOCTYPE html>
            <html><body style="margin:0;padding:24px;background:#f4f6fa;font-family:Segoe UI,Arial,sans-serif;color:#1f2937">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr><td align="center">
            <table role="presentation" width="520" cellpadding="0" cellspacing="0" style="background:#ffffff;border-radius:12px;padding:32px">
            <tr><td style="font-size:20px;font-weight:600;padding-bottom:16px">Bold IDP</td></tr>
            <tr><td style="font-size:15px;line-height:1.6">
            <p>Hello {{E(toName)}},</p>
            <p>{{E(invitedByName)}} invited you to Bold IDP.</p>
            <p style="padding:12px 0"><a href="{{E(acceptUrl)}}" style="background:#0b63f6;color:#ffffff;text-decoration:none;padding:12px 20px;border-radius:8px;display:inline-block">Set your password</a></p>
            <p style="font-size:13px;color:#6b7280">This link expires on {{expires}} UTC. If the button does not work, copy this link into your browser:<br><a href="{{E(acceptUrl)}}" style="color:#0b63f6;word-break:break-all">{{E(acceptUrl)}}</a></p>
            <p style="font-size:13px;color:#6b7280">If you did not expect this invitation, you can ignore this email.</p>
            </td></tr></table></td></tr></table>
            </body></html>
            """;
    }

    public const string PasswordResetSubject = "Reset your Bold IDP password";

    public static string PasswordResetUrl(string baseUrl, string token) =>
        $"{baseUrl}/reset-password?token={Uri.EscapeDataString(token)}";

    /// <summary>The password reset email. Same delivery path as invitations.</summary>
    public static InvitationEmail ComposePasswordReset(string toEmail, string toName, string resetUrl, DateTimeOffset expiresOn, string? requestedByAdmin)
    {
        var expires = expiresOn.ToUniversalTime().ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture);
        var reason = requestedByAdmin is null
            ? "We received a request to reset your Bold IDP password."
            : $"{requestedByAdmin} started a password reset for your Bold IDP account.";
        var body = string.Join("\n",
            $"Hello {toName},",
            string.Empty,
            reason,
            string.Empty,
            $"Set a new password here: {resetUrl}",
            string.Empty,
            $"This link expires on {expires} UTC and works once.",
            "If you did not ask for this, ignore this email; your password stays the same.");

        string E(string value) => WebUtility.HtmlEncode(value);
        var html = $$"""
            <!DOCTYPE html>
            <html><body style="margin:0;padding:24px;background:#f4f6fa;font-family:Segoe UI,Arial,sans-serif;color:#1f2937">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr><td align="center">
            <table role="presentation" width="520" cellpadding="0" cellspacing="0" style="background:#ffffff;border-radius:12px;padding:32px">
            <tr><td style="font-size:20px;font-weight:600;padding-bottom:16px">Bold IDP</td></tr>
            <tr><td style="font-size:15px;line-height:1.6">
            <p>Hello {{E(toName)}},</p>
            <p>{{E(reason)}}</p>
            <p style="padding:12px 0"><a href="{{E(resetUrl)}}" style="background:#0b63f6;color:#ffffff;text-decoration:none;padding:12px 20px;border-radius:8px;display:inline-block">Set a new password</a></p>
            <p style="font-size:13px;color:#6b7280">This link expires on {{expires}} UTC and works once. If the button does not work, copy this link into your browser:<br><a href="{{E(resetUrl)}}" style="color:#0b63f6;word-break:break-all">{{E(resetUrl)}}</a></p>
            <p style="font-size:13px;color:#6b7280">If you did not ask for this, ignore this email; your password stays the same.</p>
            </td></tr></table></td></tr></table>
            </body></html>
            """;
        return new InvitationEmail(toEmail, toName, PasswordResetSubject, body, resetUrl, expiresOn) { HtmlBody = html };
    }

    public static InvitationEmail Compose(string toEmail, string toName, string invitedByName, string acceptUrl, DateTimeOffset expiresOn)
    {
        var body = string.Join("\n",
            $"Hello {toName},",
            string.Empty,
            $"{invitedByName} invited you to Bold IDP.",
            string.Empty,
            $"Set your password here: {acceptUrl}",
            string.Empty,
            $"This link expires on {expiresOn.ToUniversalTime().ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture)} UTC.");
        return new InvitationEmail(toEmail, toName, Subject, body, acceptUrl, expiresOn)
        {
            HtmlBody = Html(toName, invitedByName, acceptUrl, expiresOn),
        };
    }
}
~~~~

---

### 10. CREATE `src/BoldIdp.Application/Identity/MediatorSchemaOptionsSource.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **21 lines**.

~~~~csharp
using BoldIdp.Application.SchemaPackages.Catalog;
using MediatR;

namespace BoldIdp.Application.Identity;

/// <summary>Reads the existing schema catalog (GetSchemaCatalogQuery). Archived packages are excluded.</summary>
public sealed class MediatorSchemaOptionsSource : ISchemaOptionsSource
{
    private readonly IMediator _mediator;

    public MediatorSchemaOptionsSource(IMediator mediator) => _mediator = mediator;

    public async Task<IReadOnlyList<SchemaOption>> ListAsync(CancellationToken cancellationToken = default)
    {
        var catalog = await _mediator.Send(new GetSchemaCatalogQuery(false, false), cancellationToken);
        return catalog.Items
            .Select(i => new SchemaOption(i.Id, i.SchemaName))
            .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
~~~~

---

When every file above is done, continue with Part 4.
