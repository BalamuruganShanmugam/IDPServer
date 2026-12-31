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
    /// <summary>How often one client address may try to sign in within a minute. Applied by the server's web layer and by the library.</summary>
    public const int AttemptsPerMinute = 20;

    private readonly ITenantUserRepository _users;
    private readonly IAuthSessionStore _sessions;
    private readonly IUserPasswordHasher _hasher;
    private readonly ISecureTokenService _tokens;
    private readonly AdminAuditLog _audit;
    private readonly UserMutationGate _gate;
    private readonly ITenantProvider _tenant;
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);
    private readonly TimeProvider _clock;
    private readonly ILogger<AuthService> _logger;
    private readonly AuthenticationCache? _authenticationCache;

    public AuthService(
        ITenantUserRepository users,
        IAuthSessionStore sessions,
        IUserPasswordHasher hasher,
        ISecureTokenService tokens,
        AdminAuditLog audit,
        UserMutationGate gate,
        ITenantProvider tenant,
        TimeProvider clock,
        ILogger<AuthService> logger,
        AuthenticationCache? authenticationCache = null)
    {
        _authenticationCache = authenticationCache;
        _users = users;
        _sessions = sessions;
        _hasher = hasher;
        _tokens = tokens;
        _audit = audit;
        _gate = gate;
        _tenant = tenant;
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
            // D-02: the disabled message is shown only to someone who knows the password, so it reveals nothing about which emails exist.
            if (user.Status == UserStatus.Disabled && user.PasswordHash is not null && _hasher.Verify(request.Password, user.PasswordHash))
            {
                await _audit.WriteAsync(AdminAuditActions.LoginFailure, actor, AuditTarget.ForUser(user), "Account disabled", cancellationToken);
                throw new LoginFailedException(UserMessages.AccountDisabled);
            }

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
        _authenticationCache?.Clear();

        var token = _tokens.Create();
        var session = new AuthSession(Guid.NewGuid(), TenantId, user.Id, token.Hash, now, now.Add(SessionLifetime), false);
        await _sessions.SaveAsync(session, cancellationToken);
        await _audit.WriteAsync(AdminAuditActions.LoginSuccess, actor, AuditTarget.ForUser(user), null, cancellationToken);
        _logger.LogInformation("User {UserId} signed in.", user.Id);

        return new LoginResponse(token.Token, session.ExpiresOn, SessionUserDto.From(user), Tenant);
    }

    public async Task LogoutAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        await _sessions.RevokeAsync(sessionId, cancellationToken);
        _authenticationCache?.Clear();
    }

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

        var tokenHash = _tokens.Hash(token);
        if (_authenticationCache is not null && _authenticationCache.TryGet(tokenHash, out var cached) && _clock.GetUtcNow() <= cached.Session.ExpiresOn)
        {
            return cached;
        }

        var session = await _sessions.FindByTokenHashAsync(tokenHash, cancellationToken);
        if (session is null || session.Revoked || _clock.GetUtcNow() > session.ExpiresOn)
        {
            return null;
        }

        var user = await _users.GetAsync(session.TenantId, session.UserId, cancellationToken);
        if (user is null || user.Status != UserStatus.Active)
        {
            return null;
        }

        _authenticationCache?.Set(tokenHash, user, session);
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
        _authenticationCache?.Clear();
        _logger.LogInformation("User {UserId} accepted the invitation.", user.Id);
        return new AcceptInvitationResponse(user.Email);
    }
}
