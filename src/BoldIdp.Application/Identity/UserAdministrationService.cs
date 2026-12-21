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
    private readonly AuthenticationCache? _authenticationCache;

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
        ILogger<UserAdministrationService> logger,
        AuthenticationCache? authenticationCache = null)
    {
        _authenticationCache = authenticationCache;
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
        _authenticationCache?.Clear();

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

        _authenticationCache?.Clear();
        if (wantDisabled)
        {
            await _sessions.RevokeAllForUserAsync(user.Id, cancellationToken);
            _authenticationCache?.Clear();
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
        _authenticationCache?.Clear();
        await _sessions.RevokeAllForUserAsync(user.Id, cancellationToken);
        _authenticationCache?.Clear();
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
        _authenticationCache?.Clear();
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
        _authenticationCache?.Clear();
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
        _authenticationCache?.Clear();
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
        _authenticationCache?.Clear();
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
        _authenticationCache?.Clear();
        await _sessions.RevokeAllForUserAsync(user.Id, cancellationToken);
        _authenticationCache?.Clear();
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
