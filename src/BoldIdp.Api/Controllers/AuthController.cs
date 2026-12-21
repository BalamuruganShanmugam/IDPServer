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

    /// <summary>Rate-limit policy for the endpoints anyone can call (see Program.cs).</summary>
    public const string RateLimitPolicy = "auth-anonymous";

    public AuthController(AuthService auth) => _auth = auth;

    [HttpPost("login", Name = "Login")]
    [AllowAnonymous]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimitPolicy)]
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
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimitPolicy)]
    [ProducesResponseType(typeof(InvitationInfoDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<InvitationInfoDto>> Inspect([FromBody] InspectInvitationRequest request, CancellationToken cancellationToken) =>
        Ok(await _auth.InspectInvitationAsync(request.Token, cancellationToken));

    [HttpPost("invitations/accept", Name = "AcceptInvitation")]
    [AllowAnonymous]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimitPolicy)]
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
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request, [FromServices] PasswordResetService resets, CancellationToken cancellationToken)
    {
        await resets.RequestAsync(request.Email, cancellationToken);
        return Accepted(new { message = "If an account exists for that email, a password reset link has been sent." });
    }

    [HttpPost("password-reset/inspect", Name = "InspectPasswordReset")]
    [AllowAnonymous]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimitPolicy)]
    [ProducesResponseType(typeof(PasswordResetInfoDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PasswordResetInfoDto>> InspectPasswordReset([FromBody] InspectPasswordResetRequest request, [FromServices] PasswordResetService resets, CancellationToken cancellationToken) =>
        Ok(await resets.InspectAsync(request.Token, cancellationToken));

    [HttpPost("reset-password", Name = "ResetPassword")]
    [AllowAnonymous]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimitPolicy)]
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
