using Asp.Versioning;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.SftpIntake;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>SFTP sources (S-009F): folders on customer SFTP servers whose PDF, JPG and PNG files are imported. Credentials are never returned.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/sftp-sources")]
[Produces("application/json", "application/problem+json")]
public sealed class SftpSourcesController : ControllerBase
{
    private readonly SftpSourceService _service;

    public SftpSourcesController(SftpSourceService service) => _service = service;

    [HttpGet("settings", Name = "GetSftpIntakeSettings")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(SftpIntakeSettingsDto), StatusCodes.Status200OK)]
    public ActionResult<SftpIntakeSettingsDto> Settings() => Ok(_service.GetSettings());

    [HttpGet(Name = "GetSftpSources")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<SftpSourceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SftpSourceDto>>> List(CancellationToken cancellationToken) =>
        Ok(await _service.ListAsync(cancellationToken));

    [HttpGet("{id:guid}", Name = "GetSftpSource")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(SftpSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<SftpSourceDto>> Get([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.GetAsync(id, cancellationToken));

    [HttpPost(Name = "CreateSftpSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(SftpSourceDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SftpSourceDto>> Create([FromBody] SftpSourceRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var created = await _service.CreateAsync(request, cancellationToken);
            return CreatedAtRoute("GetSftpSource", new { id = created.Id, version = "1.0" }, created);
        }
        catch (SftpSourceValidationException ex)
        {
            return Invalid(ex);
        }
    }

    [HttpPut("{id:guid}", Name = "UpdateSftpSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(SftpSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<SftpSourceDto>> Update([FromRoute] Guid id, [FromBody] SftpSourceRequest request, CancellationToken cancellationToken) =>
        Run(() => _service.UpdateAsync(id, request, cancellationToken));

    /// <summary>Stops polling and deletes saved credentials. Files on the SFTP server and imported documents are not changed.</summary>
    [HttpDelete("{id:guid}", Name = "DeleteSftpSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await _service.DeleteAsync(id, cancellationToken);
            return NoContent();
        }
        catch (SftpSourceNotFoundException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "SftpSourceNotFound");
        }
    }

    [HttpPost("{id:guid}/pause", Name = "PauseSftpSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(SftpSourceDto), StatusCodes.Status200OK)]
    public Task<ActionResult<SftpSourceDto>> Pause([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.PauseAsync(id, cancellationToken));

    /// <summary>Starts a Draft source, resumes a Paused one, or restarts one in Error.</summary>
    [HttpPost("{id:guid}/resume", Name = "ResumeSftpSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(SftpSourceDto), StatusCodes.Status200OK)]
    public Task<ActionResult<SftpSourceDto>> Resume([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.ResumeAsync(id, cancellationToken));

    [HttpPost("{id:guid}/poll-now", Name = "PollSftpSourceNow")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(SftpSourceDto), StatusCodes.Status200OK)]
    public Task<ActionResult<SftpSourceDto>> PollNow([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.PollNowAsync(id, cancellationToken));

    /// <summary>Runs every connection and permission check. Writes and removes one probe file; never imports documents.</summary>
    [HttpPost("test", Name = "TestSftpSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(SftpTestResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public Task<ActionResult<SftpTestResultDto>> Test([FromBody] SftpSourceRequest request, CancellationToken cancellationToken) =>
        Run(() => _service.TestAsync(request, cancellationToken));

    private async Task<ActionResult<T>> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (SftpSourceNotFoundException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "SftpSourceNotFound");
        }
        catch (SftpSourceValidationException ex)
        {
            return Invalid(ex);
        }
    }

    /// <summary>400 problem+json with errors[{field,message}], the shape the client reads.</summary>
    private ObjectResult Invalid(SftpSourceValidationException ex)
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "SftpSourceInvalid",
            Detail = ex.Message,
            Instance = HttpContext?.Request.Path.Value
        };
        problem.Extensions["errors"] = ex.Errors.Select(e => new { field = e.Field, message = e.Message }).ToArray();
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest, ContentTypes = { "application/problem+json" } };
    }
}
