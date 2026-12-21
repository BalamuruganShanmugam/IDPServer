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
    private readonly AuthenticationCache? _authenticationCache;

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
        ILogger<PasswordResetService> logger,
        AuthenticationCache? authenticationCache = null)
    {
        _authenticationCache = authenticationCache;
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
            _authenticationCache?.Clear();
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
        _authenticationCache?.Clear();
        await _sessions.RevokeAllForUserAsync(user.Id, cancellationToken);
        _authenticationCache?.Clear();
        await _audit.WriteAsync(AdminAuditActions.PasswordResetCompleted, new AdminActor(user.Id, user.Name), AuditTarget.ForUser(user), null, cancellationToken);
        _logger.LogInformation("User {UserId} reset their password.", user.Id);
        return new ResetPasswordResponse(user.Email);
    }
}
