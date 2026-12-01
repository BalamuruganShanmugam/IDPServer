using Asp.Versioning;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Domain.FolderIntake;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>Watched folders (S-009D §5): local server folders whose PDF, JPG and PNG files are imported. Single tenant (ST-001).</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/folder-sources")]
[Produces("application/json", "application/problem+json")]
public sealed class FolderSourcesController : ControllerBase
{
    private readonly FolderSourceService _service;

    public FolderSourcesController(FolderSourceService service) => _service = service;

    /// <summary>Whether watched folders are configured, the allowed roots, file types and size limit.</summary>
    [HttpGet("settings", Name = "GetFolderIntakeSettings")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(FolderIntakeSettingsDto), StatusCodes.Status200OK)]
    public ActionResult<FolderIntakeSettingsDto> Settings() => Ok(_service.GetSettings());

    [HttpGet(Name = "GetFolderSources")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<FolderSourceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<FolderSourceDto>>> List(CancellationToken cancellationToken) =>
        Ok(await _service.ListAsync(cancellationToken));

    [HttpGet("{id:guid}", Name = "GetFolderSource")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(FolderSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<FolderSourceDto>> Get([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.GetAsync(id, cancellationToken));

    [HttpPost(Name = "CreateFolderSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(FolderSourceDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<FolderSourceDto>> Create([FromBody] FolderSourceRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var created = await _service.CreateAsync(request, cancellationToken);
            return CreatedAtRoute("GetFolderSource", new { id = created.Id, version = "1.0" }, created);
        }
        catch (FolderSourceValidationException ex)
        {
            return Invalid(ex);
        }
    }

    [HttpPut("{id:guid}", Name = "UpdateFolderSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(FolderSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<FolderSourceDto>> Update([FromRoute] Guid id, [FromBody] FolderSourceRequest request, CancellationToken cancellationToken) =>
        Run(() => _service.UpdateAsync(id, request, cancellationToken));

    /// <summary>Stops watching. Files in the folder and imported documents are not changed.</summary>
    [HttpDelete("{id:guid}", Name = "DeleteFolderSource")]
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
        catch (FolderSourceNotFoundException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "FolderSourceNotFound");
        }
    }

    [HttpPost("{id:guid}/pause", Name = "PauseFolderSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(FolderSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<FolderSourceDto>> Pause([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.PauseAsync(id, cancellationToken));

    [HttpPost("{id:guid}/resume", Name = "ResumeFolderSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(FolderSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<FolderSourceDto>> Resume([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.ResumeAsync(id, cancellationToken));

    /// <summary>Clears "Needs attention"; the folder is scanned again within the next tick.</summary>
    [HttpPost("{id:guid}/check-again", Name = "CheckFolderSourceAgain")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(FolderSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<FolderSourceDto>> CheckAgain([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.CheckAgainAsync(id, cancellationToken));

    /// <summary>Checks a folder before saving. Never moves, reads or imports files.</summary>
    [HttpPost("test", Name = "TestFolderSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(FolderTestResultDto), StatusCodes.Status200OK)]
    public Task<ActionResult<FolderTestResultDto>> Test([FromBody] FolderSourceRequest request, CancellationToken cancellationToken) =>
        Run(() => _service.TestAsync(request, cancellationToken));

    /// <summary>Folder picker: subfolders of <paramref name="path"/>, or the allowed roots when no path is given.</summary>
    [HttpGet("browse", Name = "BrowseFolderSources")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(FolderBrowseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public Task<ActionResult<FolderBrowseDto>> Browse([FromQuery] string? path) =>
        Run(() => Task.FromResult(_service.Browse(path)));

    /// <summary>Source activity for email and folder sources, newest first. Page size is capped at 100.</summary>
    [HttpGet("~/api/v{version:apiVersion}/source-activity", Name = "GetSourceActivity")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(EmailActivityPageDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<EmailActivityPageDto>> Activity(
        [FromServices] EmailSourceService activity,
        [FromQuery] Guid? sourceId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default) =>
        Ok(await activity.ListActivityAsync(sourceId, page, pageSize, cancellationToken));

    private async Task<ActionResult<T>> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (FolderSourceNotFoundException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "FolderSourceNotFound");
        }
        catch (FolderSourceValidationException ex)
        {
            return Invalid(ex);
        }
    }

    /// <summary>400 problem+json with errors[{field,message}], the shape the client reads.</summary>
    private ObjectResult Invalid(FolderSourceValidationException ex)
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "FolderSourceInvalid",
            Detail = ex.Message,
            Instance = HttpContext?.Request.Path.Value
        };
        problem.Extensions["errors"] = ex.Errors.Select(e => new { field = e.Field, message = e.Message }).ToArray();
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest, ContentTypes = { "application/problem+json" } };
    }
}
