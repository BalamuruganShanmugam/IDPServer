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
