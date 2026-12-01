# S-010-IMPL Server (bold-idp-server) — Part 4 of 8: Application services

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Part 4 creates the services: user administration, sign-in, password reset, the bootstrap administrator and the registration.

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/BoldIdp.Application/Identity/UserAdministrationService.cs` | CREATE | 461 |
| 2 | `src/BoldIdp.Application/Identity/AuthService.cs` | CREATE | 178 |
| 3 | `src/BoldIdp.Application/Identity/PasswordResetService.cs` | CREATE | 144 |
| 4 | `src/BoldIdp.Application/Identity/IdentityBootstrapHostedService.cs` | CREATE | 50 |
| 5 | `src/BoldIdp.Application/Identity/IdentityApplicationRegistration.cs` | CREATE | 21 |

---

### 1. CREATE `src/BoldIdp.Application/Identity/UserAdministrationService.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **461 lines**.

~~~~csharp
using BoldIdp.Domain.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Identity;

/// <summary>
/// Admin &gt; Users: invite, edit, disable, enable, delete and resend invitations for tenant users.
/// Every write runs inside <see cref="UserMutationGate"/> so the email-uniqueness and last-admin rules cannot race.
/// </summary>
public sealed class UserAdministrationService
{
    private readonly ITenantUserRepository _users;
    private readonly IAuthSessionStore _sessions;
    private readonly ISecureTokenService _tokens;
    private readonly IInvitationEmailSender _email;
    private readonly ISchemaOptionsSource _schemas;
    private readonly AdminAuditLog _audit;
    private readonly UserMutationGate _gate;
    private readonly ITenantProvider _tenant;
    private readonly IOptions<IdentitySettings> _settings;
    private readonly TimeProvider _clock;
    private readonly ILogger<UserAdministrationService> _logger;

    public UserAdministrationService(
        ITenantUserRepository users,
        IAuthSessionStore sessions,
        ISecureTokenService tokens,
        IInvitationEmailSender email,
        ISchemaOptionsSource schemas,
        AdminAuditLog audit,
        UserMutationGate gate,
        ITenantProvider tenant,
        IOptions<IdentitySettings> settings,
        TimeProvider clock,
        ILogger<UserAdministrationService> logger)
    {
        _users = users;
        _sessions = sessions;
        _tokens = tokens;
        _email = email;
        _schemas = schemas;
        _audit = audit;
        _gate = gate;
        _tenant = tenant;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    private Guid TenantId => _tenant.GetTenantId();

    public async Task<IReadOnlyList<UserDto>> ListAsync(AdminActor actor, CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        return (await _users.ListAsync(TenantId, cancellationToken))
            .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.Email, StringComparer.OrdinalIgnoreCase)
            .Select(u => UserDto.From(u, now, actor.UserId))
            .ToArray();
    }

    public async Task<UserDto> GetAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default) =>
        UserDto.From(await RequireAsync(id, cancellationToken), _clock.GetUtcNow(), actor.UserId);

    public Task<IReadOnlyList<SchemaOption>> GetSchemaOptionsAsync(CancellationToken cancellationToken = default) =>
        _schemas.ListAsync(cancellationToken);

    public async Task<UserDto> CreateAsync(CreateUserRequest request, AdminActor actor, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.EnterAsync(cancellationToken);
        var now = _clock.GetUtcNow();

        var errors = UserRules.ValidateProfile(request.Name, request.Email).ToList();
        if (errors.Count == 0 && await _users.FindByEmailAsync(TenantId, UserRules.NormalizeEmail(request.Email), cancellationToken) is not null)
        {
            errors.Add(new UserValidationError("email", UserMessages.EmailAlreadyExists));
        }

        var roles = await ParseRolesAsync(request.Roles, errors, cancellationToken);
        if (errors.Count > 0)
        {
            throw new UserValidationException(errors);
        }

        var user = TenantUser.CreateInvited(TenantId, request.Name, request.Email, roles, now);
        var token = _tokens.Create();
        user.IssueInvitation(token.Hash, now);
        await _users.SaveAsync(user, cancellationToken);

        await _audit.WriteAsync(AdminAuditActions.UserCreated, actor, AuditTarget.ForUser(user), null, cancellationToken);
        var names = await SchemaNamesAsync(cancellationToken);
        foreach (var role in user.Roles)
        {
            await AuditRoleAddedAsync(user, role, names, actor, cancellationToken);
        }

        var delivery = await SendInvitationAsync(user, token.Token, actor, cancellationToken);
        await _audit.WriteAsync(AdminAuditActions.UserInvited, actor, AuditTarget.ForUser(user), user.Email, cancellationToken);
        _logger.LogInformation("User {UserId} invited.", user.Id);
        return UserDto.From(user, now, actor.UserId) with { InvitationDelivery = delivery.ToString() };
    }

    public async Task<UserDto> UpdateAsync(Guid id, UpdateUserRequest request, AdminActor actor, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.EnterAsync(cancellationToken);
        var now = _clock.GetUtcNow();
        var user = await RequireAsync(id, cancellationToken);

        var errors = UserRules.ValidateProfile(request.Name, request.Email).ToList();
        var emailChanged = !string.Equals(user.NormalizedEmail, UserRules.NormalizeEmail(request.Email), StringComparison.Ordinal);
        if (errors.Count == 0 && emailChanged)
        {
            if (!user.IsAwaitingAcceptance(now))
            {
                errors.Add(new UserValidationError("email", UserMessages.EmailLockedAfterAcceptance));
            }
            else if (await _users.FindByEmailAsync(TenantId, UserRules.NormalizeEmail(request.Email), cancellationToken) is { } other && other.Id != user.Id)
            {
                errors.Add(new UserValidationError("email", UserMessages.EmailAlreadyExists));
            }
        }

        var roles = await ParseRolesAsync(request.Roles, errors, cancellationToken);
        if (errors.Count > 0)
        {
            throw new UserValidationException(errors);
        }

        var display = user.DisplayStatus(now);
        var canChangeStatus = display is UserDisplayStatus.Active or UserDisplayStatus.Disabled;
        var wantDisabled = canChangeStatus && request.Status == UserDisplayStatus.Disabled && user.Status == UserStatus.Active;
        var wantEnabled = canChangeStatus && request.Status == UserDisplayStatus.Active && user.Status == UserStatus.Disabled;

        if (wantDisabled && actor.UserId == user.Id)
        {
            throw new UserConflictException(UserMessages.CannotChangeOwnAccess);
        }

        var statusAfter = wantDisabled ? UserStatus.Disabled : wantEnabled ? UserStatus.Active : user.Status;
        var activeAdminAfter = statusAfter == UserStatus.Active && roles.Any(r => r.Role == UserRole.TenantAdmin);
        if (UserRules.WouldRemoveLastActiveTenantAdmin(await _users.ListAsync(TenantId, cancellationToken), user, activeAdminAfter))
        {
            throw new UserConflictException(UserMessages.LastActiveTenantAdmin);
        }

        var before = user.Roles;
        var change = user.UpdateProfile(request.Name, request.Email, now);
        var after = user.ReplaceRoles(roles, now);
        if (wantDisabled)
        {
            user.Disable(now);
        }

        if (wantEnabled)
        {
            user.Enable(now);
        }

        SecureToken? newToken = null;
        if (change.EmailChanged)
        {
            newToken = _tokens.Create();
            user.IssueInvitation(newToken.Hash, now);
        }

        await _users.SaveAsync(user, cancellationToken);
        if (wantDisabled)
        {
            await _sessions.RevokeAllForUserAsync(user.Id, cancellationToken);
        }

        var target = AuditTarget.ForUser(user);
        if (change.NameChanged || change.EmailChanged)
        {
            var details = change.NameChanged && change.EmailChanged ? "Changed: Name, Email" : change.NameChanged ? "Changed: Name" : "Changed: Email";
            await _audit.WriteAsync(AdminAuditActions.UserUpdated, actor, target, details, cancellationToken);
        }

        await AuditRoleChangesAsync(user, before, after, await SchemaNamesAsync(cancellationToken), actor, cancellationToken);
        if (wantEnabled)
        {
            await _audit.WriteAsync(AdminAuditActions.UserEnabled, actor, target, null, cancellationToken);
        }

        if (wantDisabled)
        {
            await _audit.WriteAsync(AdminAuditActions.UserDisabled, actor, target, null, cancellationToken);
        }

        InvitationDelivery? delivery = null;
        if (newToken is not null)
        {
            delivery = await SendInvitationAsync(user, newToken.Token, actor, cancellationToken);
            await _audit.WriteAsync(AdminAuditActions.InvitationResent, actor, target, user.Email, cancellationToken);
        }

        return UserDto.From(user, now, actor.UserId) with { InvitationDelivery = delivery?.ToString() };
    }

    public async Task<UserDto> DisableAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.EnterAsync(cancellationToken);
        var now = _clock.GetUtcNow();
        var user = await RequireAsync(id, cancellationToken);

        if (actor.UserId == user.Id)
        {
            throw new UserConflictException(UserMessages.CannotChangeOwnAccess);
        }

        if (user.Status != UserStatus.Active && user.Status != UserStatus.Accepted)
        {
            throw new UserConflictException(UserMessages.DisableOnlyActive);
        }

        if (UserRules.WouldRemoveLastActiveTenantAdmin(await _users.ListAsync(TenantId, cancellationToken), user, false))
        {
            throw new UserConflictException(UserMessages.LastActiveTenantAdmin);
        }

        user.Disable(now);
        await _users.SaveAsync(user, cancellationToken);
        await _sessions.RevokeAllForUserAsync(user.Id, cancellationToken);
        await _audit.WriteAsync(AdminAuditActions.UserDisabled, actor, AuditTarget.ForUser(user), null, cancellationToken);
        return UserDto.From(user, now, actor.UserId);
    }

    public async Task<UserDto> EnableAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.EnterAsync(cancellationToken);
        var now = _clock.GetUtcNow();
        var user = await RequireAsync(id, cancellationToken);

        user.Enable(now);
        await _users.SaveAsync(user, cancellationToken);
        await _audit.WriteAsync(AdminAuditActions.UserEnabled, actor, AuditTarget.ForUser(user), null, cancellationToken);
        return UserDto.From(user, now, actor.UserId);
    }

    public async Task<UserDto> ResendInvitationAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.EnterAsync(cancellationToken);
        var now = _clock.GetUtcNow();
        var user = await RequireAsync(id, cancellationToken);

        if (!user.IsAwaitingAcceptance(now))
        {
            throw new UserConflictException(UserMessages.ResendOnlyInvited);
        }

        var token = _tokens.Create();
        user.IssueInvitation(token.Hash, now);
        await _users.SaveAsync(user, cancellationToken);
        var delivery = await SendInvitationAsync(user, token.Token, actor, cancellationToken);
        await _audit.WriteAsync(AdminAuditActions.InvitationResent, actor, AuditTarget.ForUser(user), user.Email, cancellationToken);
        return UserDto.From(user, now, actor.UserId) with { InvitationDelivery = delivery.ToString() };
    }

    /// <summary>
    /// "Copy invite link": issues a new invitation token (older links stop working) and returns the link instead of emailing it.
    /// For sites without a mail server. Allowed only while the user is Invited or Expired.
    /// </summary>
    public async Task<InvitationLinkDto> CreateInvitationLinkAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.EnterAsync(cancellationToken);
        var now = _clock.GetUtcNow();
        var user = await RequireAsync(id, cancellationToken);

        if (!user.IsAwaitingAcceptance(now))
        {
            throw new UserConflictException(UserMessages.ResendOnlyInvited);
        }

        var token = _tokens.Create();
        user.IssueInvitation(token.Hash, now);
        await _users.SaveAsync(user, cancellationToken);
        await _audit.WriteAsync(AdminAuditActions.InvitationResent, actor, AuditTarget.ForUser(user), $"{user.Email} (link copied)", cancellationToken);
        return new InvitationLinkDto(InvitationEmailComposer.AcceptUrl(_settings.Value.EffectiveInvitationBaseUrl, token.Token), user.InvitationExpiresOn!.Value);
    }

    /// <summary>
    /// Admin "Reset password": emails the user a reset link valid for 24 hours (older reset links stop working).
    /// The current password keeps working until the user sets a new one. Only for users who have set a password.
    /// </summary>
    public async Task<PasswordResetSentDto> SendPasswordResetAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        InvitationEmail message;
        using (await _gate.EnterAsync(cancellationToken))
        {
            var (user, url) = await IssuePasswordResetAsync(id, actor, "email", cancellationToken);
            message = InvitationEmailComposer.ComposePasswordReset(user.Email, user.Name, url, user.PasswordResetExpiresOn!.Value, actor.Name);
        }

        var delivery = await _email.SendAsync(message, cancellationToken);
        return new PasswordResetSentDto(delivery.ToString(), message.ExpiresOn);
    }

    /// <summary>Admin "Copy reset link": a new 24-hour reset link returned instead of emailed (for sites without a mail server).</summary>
    public async Task<InvitationLinkDto> CreatePasswordResetLinkAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.EnterAsync(cancellationToken);
        var (user, url) = await IssuePasswordResetAsync(id, actor, "link copied", cancellationToken);
        return new InvitationLinkDto(url, user.PasswordResetExpiresOn!.Value);
    }

    private async Task<(TenantUser User, string Url)> IssuePasswordResetAsync(Guid id, AdminActor actor, string how, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var user = await RequireAsync(id, cancellationToken);
        if (!user.CanResetPassword)
        {
            throw new UserConflictException(UserMessages.ResetOnlyActive);
        }

        var token = _tokens.Create();
        user.IssuePasswordReset(token.Hash, now, UserRules.AdminPasswordResetLifetime);
        await _users.SaveAsync(user, cancellationToken);
        await _audit.WriteAsync(AdminAuditActions.PasswordResetByAdmin, actor, AuditTarget.ForUser(user), $"{user.Email} ({how})", cancellationToken);
        return (user, InvitationEmailComposer.PasswordResetUrl(_settings.Value.EffectiveInvitationBaseUrl, token.Token));
    }

    public async Task DeleteAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.EnterAsync(cancellationToken);
        var now = _clock.GetUtcNow();
        var user = await RequireAsync(id, cancellationToken);

        if (actor.UserId == user.Id)
        {
            throw new UserConflictException(UserMessages.CannotChangeOwnAccess);
        }

        if (UserRules.WouldRemoveLastActiveTenantAdmin(await _users.ListAsync(TenantId, cancellationToken), user, false))
        {
            throw new UserConflictException(UserMessages.LastActiveTenantAdmin);
        }

        // Written before the delete so the audit row keeps the user's name.
        await _audit.WriteAsync(AdminAuditActions.UserDeleted, actor, AuditTarget.ForUser(user), null, cancellationToken);
        user.MarkDeleted(now);
        await _users.SaveAsync(user, cancellationToken);
        await _sessions.RevokeAllForUserAsync(user.Id, cancellationToken);
    }

    private async Task<TenantUser> RequireAsync(Guid id, CancellationToken cancellationToken) =>
        await _users.GetAsync(TenantId, id, cancellationToken) ?? throw new UserNotFoundException();

    /// <summary>Adds errors to the list. Returns the normalized assignments (may be empty).</summary>
    private async Task<IReadOnlyList<RoleAssignment>> ParseRolesAsync(IReadOnlyList<RoleAssignmentDto>? input, List<UserValidationError> errors, CancellationToken ct)
    {
        var parsed = new List<RoleAssignment>();
        var unknownRole = false;
        foreach (var item in input ?? Array.Empty<RoleAssignmentDto>())
        {
            if (!UserRoles.TryParse(item.Role, out var role))
            {
                errors.Add(new UserValidationError("roles", UserMessages.UnknownRole(item.Role)));
                unknownRole = true;
                continue;
            }

            parsed.Add(new RoleAssignment(role, item.AllSchemas, item.SchemaIds ?? Array.Empty<string>()));
        }

        var normalized = RoleAssignment.NormalizeAll(parsed);
        if (!unknownRole)
        {
            errors.AddRange(UserRules.ValidateRoles(normalized));
        }

        var ids = normalized.Where(r => !r.AllSchemas).SelectMany(r => r.SchemaIds).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length > 0)
        {
            var known = (await _schemas.ListAsync(ct)).Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
            if (ids.Any(id => !known.Contains(id)))
            {
                errors.Add(new UserValidationError("roles", UserMessages.UnknownSchemas));
            }
        }

        return normalized;
    }

    private async Task<IReadOnlyDictionary<string, string>> SchemaNamesAsync(CancellationToken ct) =>
        (await _schemas.ListAsync(ct)).GroupBy(o => o.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);

    private static string SchemaName(IReadOnlyDictionary<string, string> names, string id) => names.TryGetValue(id, out var n) ? n : id;

    private async Task AuditRoleAddedAsync(TenantUser user, RoleAssignment added, IReadOnlyDictionary<string, string> names, AdminActor actor, CancellationToken ct)
    {
        var label = UserRoles.Label(added.Role);
        var target = AuditTarget.ForUser(user);
        await _audit.WriteAsync(AdminAuditActions.RoleAssigned, actor, target, label, ct);
        if (!UserRoles.IsSchemaScoped(added.Role))
        {
            return;
        }

        if (added.AllSchemas)
        {
            await _audit.WriteAsync(AdminAuditActions.AllowAllEnabled, actor, target, label, ct);
            return;
        }

        foreach (var id in added.SchemaIds)
        {
            await _audit.WriteAsync(AdminAuditActions.SchemaAssigned, actor, target, $"{label}: {SchemaName(names, id)}", ct);
        }
    }

    private async Task AuditRoleChangesAsync(TenantUser user, IReadOnlyList<RoleAssignment> before, IReadOnlyList<RoleAssignment> after, IReadOnlyDictionary<string, string> names, AdminActor actor, CancellationToken ct)
    {
        var target = AuditTarget.ForUser(user);
        foreach (var removed in before.Where(b => after.All(a => a.Role != b.Role)))
        {
            await _audit.WriteAsync(AdminAuditActions.RoleRemoved, actor, target, UserRoles.Label(removed.Role), ct);
        }

        foreach (var added in after.Where(a => before.All(b => b.Role != a.Role)))
        {
            await AuditRoleAddedAsync(user, added, names, actor, ct);
        }

        foreach (var current in after)
        {
            var old = before.FirstOrDefault(b => b.Role == current.Role);
            if (old is null || !UserRoles.IsSchemaScoped(current.Role))
            {
                continue;
            }

            var label = UserRoles.Label(current.Role);
            if (!old.AllSchemas && current.AllSchemas)
            {
                await _audit.WriteAsync(AdminAuditActions.AllowAllEnabled, actor, target, label, ct);
            }

            if (old.AllSchemas && !current.AllSchemas)
            {
                await _audit.WriteAsync(AdminAuditActions.AllowAllDisabled, actor, target, label, ct);
            }

            foreach (var id in old.SchemaIds.Where(id => !current.SchemaIds.Contains(id, StringComparer.Ordinal)))
            {
                await _audit.WriteAsync(AdminAuditActions.SchemaRemoved, actor, target, $"{label}: {SchemaName(names, id)}", ct);
            }

            foreach (var id in current.SchemaIds.Where(id => !old.SchemaIds.Contains(id, StringComparer.Ordinal)))
            {
                await _audit.WriteAsync(AdminAuditActions.SchemaAssigned, actor, target, $"{label}: {SchemaName(names, id)}", ct);
            }
        }
    }

    private Task<InvitationDelivery> SendInvitationAsync(TenantUser user, string token, AdminActor actor, CancellationToken ct)
    {
        var url = InvitationEmailComposer.AcceptUrl(_settings.Value.EffectiveInvitationBaseUrl, token);
        return _email.SendAsync(InvitationEmailComposer.Compose(user.Email, user.Name, actor.Name, url, user.InvitationExpiresOn!.Value), ct);
    }
}
~~~~

---

### 2. CREATE `src/BoldIdp.Application/Identity/AuthService.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **178 lines**.

~~~~csharp
using BoldIdp.Domain.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Identity;

/// <summary>
/// Built-in sign-in: email + password, opaque bearer sessions (only the token hash is stored), logout,
/// and the public invitation inspect/accept steps.
/// </summary>
public sealed class AuthService
{
    private readonly ITenantUserRepository _users;
    private readonly IAuthSessionStore _sessions;
    private readonly IUserPasswordHasher _hasher;
    private readonly ISecureTokenService _tokens;
    private readonly AdminAuditLog _audit;
    private readonly UserMutationGate _gate;
    private readonly ITenantProvider _tenant;
    private readonly IOptions<IdentitySettings> _settings;
    private readonly TimeProvider _clock;
    private readonly ILogger<AuthService> _logger;

    public AuthService(
        ITenantUserRepository users,
        IAuthSessionStore sessions,
        IUserPasswordHasher hasher,
        ISecureTokenService tokens,
        AdminAuditLog audit,
        UserMutationGate gate,
        ITenantProvider tenant,
        IOptions<IdentitySettings> settings,
        TimeProvider clock,
        ILogger<AuthService> logger)
    {
        _users = users;
        _sessions = sessions;
        _hasher = hasher;
        _tokens = tokens;
        _audit = audit;
        _gate = gate;
        _tenant = tenant;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    private Guid TenantId => _tenant.GetTenantId();

    private TenantDto Tenant => new(TenantId.ToString(), TenantDto.DefaultTenantName);

    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            throw new UserValidationException(new[] { new UserValidationError("general", UserMessages.LoginFailed) });
        }

        using var _ = await _gate.EnterAsync(cancellationToken);
        var now = _clock.GetUtcNow();
        var user = await _users.FindByEmailAsync(TenantId, UserRules.NormalizeEmail(request.Email), cancellationToken);
        if (user is null)
        {
            await _audit.WriteAsync(AdminAuditActions.LoginFailure, new AdminActor(null, "Unknown user"), AuditTarget.None, "Unknown email", cancellationToken);
            throw new LoginFailedException();
        }

        var actor = new AdminActor(user.Id, user.Name);
        if (!user.CanSignIn)
        {
            await _audit.WriteAsync(AdminAuditActions.LoginFailure, actor, AuditTarget.ForUser(user), "Account not active", cancellationToken);
            throw new LoginFailedException();
        }

        if (!_hasher.Verify(request.Password, user.PasswordHash!))
        {
            await _audit.WriteAsync(AdminAuditActions.LoginFailure, actor, AuditTarget.ForUser(user), "Incorrect password", cancellationToken);
            throw new LoginFailedException();
        }

        user.RecordSuccessfulLogin(now);
        await _users.SaveAsync(user, cancellationToken);

        var token = _tokens.Create();
        var session = new AuthSession(Guid.NewGuid(), TenantId, user.Id, token.Hash, now, now.AddHours(Math.Max(1, _settings.Value.SessionLifetimeHours)), false);
        await _sessions.SaveAsync(session, cancellationToken);
        await _audit.WriteAsync(AdminAuditActions.LoginSuccess, actor, AuditTarget.ForUser(user), null, cancellationToken);
        _logger.LogInformation("User {UserId} signed in.", user.Id);

        return new LoginResponse(token.Token, session.ExpiresOn, SessionUserDto.From(user), Tenant);
    }

    public Task LogoutAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        _sessions.RevokeAsync(sessionId, cancellationToken);

    public async Task<SessionResponse> GetSessionAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _users.GetAsync(TenantId, userId, cancellationToken) ?? throw new UserNotFoundException();
        return new SessionResponse(SessionUserDto.From(user), Tenant);
    }

    /// <summary>Called for every request that carries a bearer token. Null when the token, session or user is not valid.</summary>
    public async Task<(TenantUser User, AuthSession Session)?> AuthenticateAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var session = await _sessions.FindByTokenHashAsync(_tokens.Hash(token), cancellationToken);
        if (session is null || session.Revoked || _clock.GetUtcNow() > session.ExpiresOn)
        {
            return null;
        }

        var user = await _users.GetAsync(session.TenantId, session.UserId, cancellationToken);
        if (user is null || user.Status != UserStatus.Active)
        {
            return null;
        }

        return (user, session);
    }

    public async Task<InvitationInfoDto> InspectInvitationAsync(string? token, CancellationToken cancellationToken = default)
    {
        var invalid = new InvitationInfoDto("Invalid", null, null, null);
        if (string.IsNullOrWhiteSpace(token))
        {
            return invalid;
        }

        var user = await _users.FindByInvitationTokenHashAsync(_tokens.Hash(token), cancellationToken);
        if (user is null || user.Status != UserStatus.Invited)
        {
            return invalid;
        }

        return _clock.GetUtcNow() > user.InvitationExpiresOn
            ? new InvitationInfoDto("Expired", user.Name, user.Email, user.InvitationExpiresOn)
            : new InvitationInfoDto("Valid", user.Name, user.Email, user.InvitationExpiresOn);
    }

    public async Task<AcceptInvitationResponse> AcceptInvitationAsync(AcceptInvitationRequest request, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.EnterAsync(cancellationToken);
        var now = _clock.GetUtcNow();

        var user = string.IsNullOrWhiteSpace(request.Token)
            ? null
            : await _users.FindByInvitationTokenHashAsync(_tokens.Hash(request.Token), cancellationToken);
        if (user is null || user.Status != UserStatus.Invited || user.InvitationExpiresOn is null || now > user.InvitationExpiresOn.Value)
        {
            throw new UserValidationException(new[] { new UserValidationError("token", UserMessages.InvitationInvalid) });
        }

        var errors = new List<UserValidationError>();
        if (!UserRules.IsValidPassword(request.Password))
        {
            errors.Add(new UserValidationError("password", UserMessages.PasswordPolicy));
        }

        if (!string.Equals(request.ConfirmPassword, request.Password, StringComparison.Ordinal))
        {
            errors.Add(new UserValidationError("confirmPassword", UserMessages.PasswordsDoNotMatch));
        }

        if (errors.Count > 0)
        {
            throw new UserValidationException(errors);
        }

        user.AcceptInvitation(_hasher.Hash(request.Password), now);
        await _users.SaveAsync(user, cancellationToken);
        _logger.LogInformation("User {UserId} accepted the invitation.", user.Id);
        return new AcceptInvitationResponse(user.Email);
    }
}
~~~~

---

### 3. CREATE `src/BoldIdp.Application/Identity/PasswordResetService.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **144 lines**.

~~~~csharp
using BoldIdp.Domain.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Identity;

/// <summary>"Forgot password?": a user asks for a reset link by email, then sets a new password with it.</summary>
public sealed class PasswordResetService
{
    private readonly ITenantUserRepository _users;
    private readonly IAuthSessionStore _sessions;
    private readonly IUserPasswordHasher _hasher;
    private readonly ISecureTokenService _tokens;
    private readonly IInvitationEmailSender _email;
    private readonly AdminAuditLog _audit;
    private readonly UserMutationGate _gate;
    private readonly ITenantProvider _tenant;
    private readonly IOptions<IdentitySettings> _settings;
    private readonly TimeProvider _clock;
    private readonly ILogger<PasswordResetService> _logger;

    public PasswordResetService(
        ITenantUserRepository users,
        IAuthSessionStore sessions,
        IUserPasswordHasher hasher,
        ISecureTokenService tokens,
        IInvitationEmailSender email,
        AdminAuditLog audit,
        UserMutationGate gate,
        ITenantProvider tenant,
        IOptions<IdentitySettings> settings,
        TimeProvider clock,
        ILogger<PasswordResetService> logger)
    {
        _users = users;
        _sessions = sessions;
        _hasher = hasher;
        _tokens = tokens;
        _email = email;
        _audit = audit;
        _gate = gate;
        _tenant = tenant;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Sends a reset link when the email belongs to a user who may sign in. Always completes the same way, so the
    /// answer never reveals whether an account exists. Repeated requests within a minute send nothing more.
    /// </summary>
    public async Task RequestAsync(string? email, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return;
        }

        InvitationEmail? message = null;
        using (await _gate.EnterAsync(cancellationToken))
        {
            var now = _clock.GetUtcNow();
            var user = await _users.FindByEmailAsync(_tenant.GetTenantId(), UserRules.NormalizeEmail(email), cancellationToken);
            if (user is null || !user.CanResetPassword)
            {
                _logger.LogInformation("Password reset requested for an email without an active account.");
                return;
            }

            if (user.PasswordResetRecentlyIssued(now))
            {
                _logger.LogInformation("Password reset for user {UserId} ignored: requested again within the cooldown.", user.Id);
                return;
            }

            var token = _tokens.Create();
            user.IssuePasswordReset(token.Hash, now, UserRules.SelfServicePasswordResetLifetime);
            await _users.SaveAsync(user, cancellationToken);
            await _audit.WriteAsync(AdminAuditActions.PasswordResetRequested, new AdminActor(user.Id, user.Name), AuditTarget.ForUser(user), null, cancellationToken);
            var url = InvitationEmailComposer.PasswordResetUrl(_settings.Value.EffectiveInvitationBaseUrl, token.Token);
            message = InvitationEmailComposer.ComposePasswordReset(user.Email, user.Name, url, user.PasswordResetExpiresOn!.Value, null);
        }

        // Sent outside the gate: a slow mail server must not block other user changes.
        await _email.SendAsync(message!, cancellationToken);
    }

    /// <summary>Whether a reset link can still be used. Status "Valid", "Expired" or "Invalid"; email only when Valid or Expired.</summary>
    public async Task<PasswordResetInfoDto> InspectAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return PasswordResetInfoDto.Invalid;
        }

        var user = await _users.FindByPasswordResetTokenHashAsync(_tokens.Hash(token), cancellationToken);
        if (user is null || !user.CanResetPassword)
        {
            return PasswordResetInfoDto.Invalid;
        }

        return user.HasValidPasswordReset(_clock.GetUtcNow())
            ? new PasswordResetInfoDto("Valid", user.Email, user.PasswordResetExpiresOn)
            : new PasswordResetInfoDto("Expired", user.Email, user.PasswordResetExpiresOn);
    }

    /// <summary>Sets the new password, uses up the link and signs the user out everywhere.</summary>
    public async Task<ResetPasswordResponse> ResetAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.EnterAsync(cancellationToken);
        var now = _clock.GetUtcNow();

        var user = string.IsNullOrWhiteSpace(request.Token)
            ? null
            : await _users.FindByPasswordResetTokenHashAsync(_tokens.Hash(request.Token), cancellationToken);
        if (user is null || !user.HasValidPasswordReset(now))
        {
            throw new UserValidationException(new[] { new UserValidationError("token", UserMessages.PasswordResetInvalid) });
        }

        var errors = new List<UserValidationError>();
        if (!UserRules.IsValidPassword(request.Password))
        {
            errors.Add(new UserValidationError("password", UserMessages.PasswordPolicy));
        }

        if (!string.Equals(request.ConfirmPassword, request.Password, StringComparison.Ordinal))
        {
            errors.Add(new UserValidationError("confirmPassword", UserMessages.PasswordsDoNotMatch));
        }

        if (errors.Count > 0)
        {
            throw new UserValidationException(errors);
        }

        user.ResetPassword(_hasher.Hash(request.Password), now);
        await _users.SaveAsync(user, cancellationToken);
        await _sessions.RevokeAllForUserAsync(user.Id, cancellationToken);
        await _audit.WriteAsync(AdminAuditActions.PasswordResetCompleted, new AdminActor(user.Id, user.Name), AuditTarget.ForUser(user), null, cancellationToken);
        _logger.LogInformation("User {UserId} reset their password.", user.Id);
        return new ResetPasswordResponse(user.Email);
    }
}
~~~~

---

### 4. CREATE `src/BoldIdp.Application/Identity/IdentityBootstrapHostedService.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **50 lines**.

~~~~csharp
using BoldIdp.Domain.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Identity;

/// <summary>Master spec §11: creates the configured bootstrap administrator at startup when missing. No audit event.</summary>
public sealed class IdentityBootstrapHostedService : IHostedService
{
    private readonly ITenantUserRepository _users;
    private readonly IUserPasswordHasher _hasher;
    private readonly ITenantProvider _tenant;
    private readonly TimeProvider _clock;
    private readonly IOptions<IdentitySettings> _settings;
    private readonly ILogger<IdentityBootstrapHostedService> _logger;

    public IdentityBootstrapHostedService(ITenantUserRepository users, IUserPasswordHasher hasher, ITenantProvider tenant, TimeProvider clock, IOptions<IdentitySettings> settings, ILogger<IdentityBootstrapHostedService> logger)
    {
        _users = users;
        _hasher = hasher;
        _tenant = tenant;
        _clock = clock;
        _settings = settings;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var admin = _settings.Value.BootstrapAdmin;
        if (!admin.IsConfigured)
        {
            return;
        }

        var tenantId = _tenant.GetTenantId();
        if (await _users.FindByEmailAsync(tenantId, UserRules.NormalizeEmail(admin.Email), cancellationToken) is not null)
        {
            return;
        }

        var user = TenantUser.CreateActive(tenantId, admin.Name, admin.Email,
            new[] { new RoleAssignment(UserRole.TenantAdmin, true, Array.Empty<string>()) },
            _hasher.Hash(admin.Password), _clock.GetUtcNow());
        await _users.SaveAsync(user, cancellationToken);
        _logger.LogInformation("Bootstrap administrator {UserId} created.", user.Id);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
~~~~

---

### 5. CREATE `src/BoldIdp.Application/Identity/IdentityApplicationRegistration.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **21 lines**.

~~~~csharp
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Application.Identity;

/// <summary>Application services for built-in sign-in, users, roles and the admin audit log.</summary>
public static class IdentityApplicationRegistration
{
    public static IServiceCollection AddIdentityApplication(this IServiceCollection services)
    {
        services.AddOptions<IdentitySettings>().BindConfiguration(IdentitySettings.SectionName);
        services.AddSingleton<UserMutationGate>();
        services.AddScoped<ISchemaOptionsSource, MediatorSchemaOptionsSource>();
        services.AddScoped<AdminAuditLog>();
        services.AddScoped<AdminAuditQueryService>();
        services.AddScoped<UserAdministrationService>();
        services.AddScoped<AuthService>();
        services.AddScoped<PasswordResetService>();
        services.AddHostedService<IdentityBootstrapHostedService>();
        return services;
    }
}
~~~~

---

When every file above is done, continue with Part 5.
