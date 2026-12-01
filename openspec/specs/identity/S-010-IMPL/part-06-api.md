# S-010-IMPL Server (bold-idp-server) — Part 6 of 8: API

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Part 6 creates the bearer session handler and the three controllers. After this part the solution builds.

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/BoldIdp.Api/Authentication/SessionAuthenticationHandler.cs` | CREATE | 59 |
| 2 | `src/BoldIdp.Api/Controllers/AuthController.cs` | CREATE | 147 |
| 3 | `src/BoldIdp.Api/Controllers/UsersController.cs` | CREATE | 155 |
| 4 | `src/BoldIdp.Api/Controllers/AdminAuditLogsController.cs` | CREATE | 27 |

---

### 1. CREATE `src/BoldIdp.Api/Authentication/SessionAuthenticationHandler.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **59 lines**.

~~~~csharp
using System.Security.Claims;
using System.Text.Encodings.Web;
using BoldIdp.Application.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace BoldIdp.Api.Authentication;

public static class SessionAuthenticationDefaults
{
    /// <summary>The default scheme. It forwards to Session or Placeholder per request.</summary>
    public const string PolicyScheme = "BoldIdp";
    public const string Scheme = "Session";
    public const string PlaceholderScheme = "Placeholder";
    public const string SessionIdClaim = "session_id";
}

/// <summary>Bearer session tokens (R19). Re-reads the user on every request, so disable and role changes apply at once.</summary>
internal sealed class SessionAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly AuthService _auth;

    public SessionAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AuthService auth)
        : base(options, logger, encoder)
    {
        _auth = auth;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var token = header["Bearer ".Length..].Trim();
        var result = await _auth.AuthenticateAsync(token, Context.RequestAborted);
        if (result is null)
        {
            return AuthenticateResult.Fail("The session is invalid or has expired.");
        }

        var (user, session) = result.Value;
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new("sub", user.Id.ToString()),
            new(ClaimTypes.Name, user.Name),
            new(ClaimTypes.Email, user.Email),
            new(SessionAuthenticationDefaults.SessionIdClaim, session.Id.ToString())
        };
        claims.AddRange(user.Roles.Select(r => new Claim(ClaimTypes.Role, r.Role.ToString())));
        claims.AddRange(RolePermissionMap.ClaimsFor(user.Roles.Select(r => r.Role)).Select(c => new Claim(c.ClaimType, c.Permission)));

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }
}
~~~~

---

### 2. CREATE `src/BoldIdp.Api/Controllers/AuthController.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **147 lines**.

~~~~csharp
using System.Security.Claims;
using Asp.Versioning;
using BoldIdp.Api.Authentication;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>Sign-in, session, sign-out, invitation acceptance and "Forgot password?" (master spec §10.2).</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly AuthService _auth;

    public AuthController(AuthService auth) => _auth = auth;

    [HttpPost("login", Name = "Login")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<LoginResponse>> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _auth.LoginAsync(request, cancellationToken));
        }
        catch (UserValidationException ex)
        {
            return ProblemResult(StatusCodes.Status400BadRequest, "LoginInvalid", ex.Errors);
        }
        catch (LoginFailedException ex)
        {
            return ProblemResult(StatusCodes.Status401Unauthorized, "LoginFailed", ex.Message);
        }
    }

    [HttpPost("logout", Name = "Logout")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        if (Guid.TryParse(User.FindFirstValue(SessionAuthenticationDefaults.SessionIdClaim), out var sessionId))
        {
            await _auth.LogoutAsync(sessionId, cancellationToken);
        }

        return NoContent();
    }

    [HttpGet("session", Name = "GetSession")]
    [Authorize]
    [ProducesResponseType(typeof(SessionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<SessionResponse>> Session(CancellationToken cancellationToken)
    {
        if (User.FindFirstValue(SessionAuthenticationDefaults.SessionIdClaim) is null
            || !Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            return ProblemResult(StatusCodes.Status401Unauthorized, "NotSignedIn", "Sign in to continue.");
        }

        try
        {
            return Ok(await _auth.GetSessionAsync(userId, cancellationToken));
        }
        catch (UserNotFoundException)
        {
            return ProblemResult(StatusCodes.Status401Unauthorized, "NotSignedIn", "Sign in to continue.");
        }
    }

    [HttpPost("invitations/inspect", Name = "InspectInvitation")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(InvitationInfoDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<InvitationInfoDto>> Inspect([FromBody] InspectInvitationRequest request, CancellationToken cancellationToken) =>
        Ok(await _auth.InspectInvitationAsync(request.Token, cancellationToken));

    [HttpPost("invitations/accept", Name = "AcceptInvitation")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AcceptInvitationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AcceptInvitationResponse>> Accept([FromBody] AcceptInvitationRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _auth.AcceptInvitationAsync(request, cancellationToken));
        }
        catch (UserValidationException ex)
        {
            return ProblemResult(StatusCodes.Status400BadRequest, "InvitationInvalid", ex.Errors);
        }
    }

    /// <summary>
    /// "Forgot password?": emails a one-hour reset link when the account exists and may sign in.
    /// Always answers 202 with the same body, so it never reveals whether an email has an account.
    /// </summary>
    [HttpPost("forgot-password", Name = "ForgotPassword")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request, [FromServices] PasswordResetService resets, CancellationToken cancellationToken)
    {
        await resets.RequestAsync(request.Email, cancellationToken);
        return Accepted(new { message = "If an account exists for that email, a password reset link has been sent." });
    }

    [HttpPost("password-reset/inspect", Name = "InspectPasswordReset")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(PasswordResetInfoDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PasswordResetInfoDto>> InspectPasswordReset([FromBody] InspectPasswordResetRequest request, [FromServices] PasswordResetService resets, CancellationToken cancellationToken) =>
        Ok(await resets.InspectAsync(request.Token, cancellationToken));

    [HttpPost("reset-password", Name = "ResetPassword")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ResetPasswordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ResetPasswordResponse>> ResetPassword([FromBody] ResetPasswordRequest request, [FromServices] PasswordResetService resets, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await resets.ResetAsync(request, cancellationToken));
        }
        catch (UserValidationException ex)
        {
            return ProblemResult(StatusCodes.Status400BadRequest, "PasswordResetInvalid", ex.Errors);
        }
    }

    private ObjectResult ProblemResult(int status, string title, IReadOnlyList<UserValidationError> errors)
    {
        var result = ProblemResult(status, title, errors.Count > 0 ? errors[0].Message : "The request is invalid.");
        ((ProblemDetails)result.Value!).Extensions["errors"] = errors.Select(e => new { field = e.Field, message = e.Message }).ToArray();
        return result;
    }

    private ObjectResult ProblemResult(int status, string title, string detail) =>
        new(new ProblemDetails { Status = status, Title = title, Detail = detail, Instance = HttpContext?.Request.Path.Value })
        {
            StatusCode = status,
            ContentTypes = { "application/problem+json" }
        };
}
~~~~

---

### 3. CREATE `src/BoldIdp.Api/Controllers/UsersController.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **155 lines**.

~~~~csharp
using System.Security.Claims;
using Asp.Versioning;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>Admin > Users (master spec §10.3). Tenant Administrators only.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin/users")]
[Authorize(Policy = AdminPermissions.UsersManage)]
public sealed class UsersController : ControllerBase
{
    private readonly UserAdministrationService _service;

    public UsersController(UserAdministrationService service) => _service = service;

    [HttpGet(Name = "GetUsers")]
    [ProducesResponseType(typeof(IReadOnlyList<UserDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<UserDto>>> List(CancellationToken cancellationToken) =>
        Ok(await _service.ListAsync(Actor(), cancellationToken));

    [HttpGet("schema-options", Name = "GetUserSchemaOptions")]
    [ProducesResponseType(typeof(IReadOnlyList<SchemaOption>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SchemaOption>>> SchemaOptions(CancellationToken cancellationToken) =>
        Ok(await _service.GetSchemaOptionsAsync(cancellationToken));

    [HttpGet("{id:guid}", Name = "GetUser")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<UserDto>> Get([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.GetAsync(id, Actor(), cancellationToken));

    [HttpPost(Name = "CreateUser")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<UserDto>> Create([FromBody] CreateUserRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var created = await _service.CreateAsync(request, Actor(), cancellationToken);
            return CreatedAtRoute("GetUser", new { id = created.Id, version = "1.0" }, created);
        }
        catch (UserValidationException ex)
        {
            return Invalid(ex.Errors);
        }
    }

    [HttpPut("{id:guid}", Name = "UpdateUser")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<ActionResult<UserDto>> Update([FromRoute] Guid id, [FromBody] UpdateUserRequest request, CancellationToken cancellationToken) =>
        Run(() => _service.UpdateAsync(id, request, Actor(), cancellationToken));

    [HttpPost("{id:guid}/disable", Name = "DisableUser")]
    public Task<ActionResult<UserDto>> Disable([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.DisableAsync(id, Actor(), cancellationToken));

    [HttpPost("{id:guid}/enable", Name = "EnableUser")]
    public Task<ActionResult<UserDto>> Enable([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.EnableAsync(id, Actor(), cancellationToken));

    [HttpPost("{id:guid}/resend-invitation", Name = "ResendUserInvitation")]
    public Task<ActionResult<UserDto>> Resend([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.ResendInvitationAsync(id, Actor(), cancellationToken));

    /// <summary>Copy invite link: a new link for an Invited or Expired user, returned instead of emailed (older links stop working).</summary>
    [HttpPost("{id:guid}/invitation-link", Name = "CreateUserInvitationLink")]
    [ProducesResponseType(typeof(InvitationLinkDto), StatusCodes.Status200OK)]
    public Task<ActionResult<InvitationLinkDto>> InvitationLink([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.CreateInvitationLinkAsync(id, Actor(), cancellationToken));

    /// <summary>Reset password: emails the user a 24-hour reset link. Their current password works until they set a new one.</summary>
    [HttpPost("{id:guid}/reset-password", Name = "SendUserPasswordReset")]
    [ProducesResponseType(typeof(PasswordResetSentDto), StatusCodes.Status200OK)]
    public Task<ActionResult<PasswordResetSentDto>> SendPasswordReset([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.SendPasswordResetAsync(id, Actor(), cancellationToken));

    /// <summary>Copy reset link: a new 24-hour reset link returned instead of emailed (older reset links stop working).</summary>
    [HttpPost("{id:guid}/password-reset-link", Name = "CreateUserPasswordResetLink")]
    [ProducesResponseType(typeof(InvitationLinkDto), StatusCodes.Status200OK)]
    public Task<ActionResult<InvitationLinkDto>> PasswordResetLink([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.CreatePasswordResetLinkAsync(id, Actor(), cancellationToken));

    [HttpDelete("{id:guid}", Name = "DeleteUser")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await _service.DeleteAsync(id, Actor(), cancellationToken);
            return NoContent();
        }
        catch (UserNotFoundException)
        {
            return NotFoundProblem();
        }
        catch (UserConflictException ex)
        {
            return ConflictProblem(ex.Message);
        }
    }

    private async Task<ActionResult<T>> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (UserNotFoundException)
        {
            return NotFoundProblem();
        }
        catch (UserValidationException ex)
        {
            return Invalid(ex.Errors);
        }
        catch (UserConflictException ex)
        {
            return ConflictProblem(ex.Message);
        }
    }

    private AdminActor Actor()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return new AdminActor(Guid.TryParse(id, out var g) && g != Guid.Empty ? g : null, User.FindFirstValue(ClaimTypes.Name) ?? "Unknown user");
    }

    private ObjectResult NotFoundProblem() => ProblemResult(StatusCodes.Status404NotFound, "UserNotFound", UserMessages.UserNotFound, null);

    private ObjectResult ConflictProblem(string message) =>
        ProblemResult(StatusCodes.Status409Conflict, "UserConflict", message, new[] { new { field = string.Empty, message } });

    private ObjectResult Invalid(IReadOnlyList<UserValidationError> errors) =>
        ProblemResult(StatusCodes.Status400BadRequest, "UserInvalid", errors.Count > 0 ? errors[0].Message : "The request is invalid.",
            errors.Select(e => new { field = e.Field, message = e.Message }).ToArray());

    private ObjectResult ProblemResult(int status, string title, string detail, object? errors)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Detail = detail, Instance = HttpContext?.Request.Path.Value };
        if (errors is not null)
        {
            problem.Extensions["errors"] = errors;
        }

        return new ObjectResult(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
~~~~

---

### 4. CREATE `src/BoldIdp.Api/Controllers/AdminAuditLogsController.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **27 lines**.

~~~~csharp
using Asp.Versioning;
using BoldIdp.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>Admin > Audit Logs (master spec §9, §10.4). Newest first.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin/audit-logs")]
public sealed class AdminAuditLogsController : ControllerBase
{
    private readonly AdminAuditQueryService _query;

    public AdminAuditLogsController(AdminAuditQueryService query) => _query = query;

    [HttpGet(Name = "GetAdminAuditLogs")]
    [Authorize(Policy = AdminPermissions.AuditRead)]
    [ProducesResponseType(typeof(AuditEventPageDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AuditEventPageDto>> List(
        [FromQuery] string? category,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = AdminAuditQueryService.DefaultPageSize,
        CancellationToken cancellationToken = default) =>
        Ok(await _query.ListAsync(category, page, pageSize, cancellationToken));
}
~~~~

---

When every file above is done, continue with Part 7.
