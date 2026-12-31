using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Integrations;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Email inbox intake: test a mailbox, list its folders, turn a source on or off, run it now and read its activity.
/// Sources themselves are created and updated through <c>/api/v1/integrations/sources</c> with sourceType "Email".
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
[Route("api/v1/integrations/email")]
public sealed class EmailIntakeController : ControllerBase
{
    private readonly IntegrationSourceService _service;

    public EmailIntakeController(IntegrationSourceService service) => _service = service;

    /// <summary>
    /// Tests mailbox settings before or after they are saved. Signs in, opens the folders and counts matching emails; imports nothing.
    /// </summary>
    [HttpPost("test")]
    [ProducesResponseType(typeof(MailboxTestResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Test([FromBody] EmailSourceConfig config, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _service.TestMailboxAsync(config, cancellationToken));
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Lists the mailbox folders so the UI can offer them in dropdowns.
    /// </summary>
    [HttpPost("folders")]
    [ProducesResponseType(typeof(IEnumerable<MailboxFolder>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Folders([FromBody] EmailSourceConfig config, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _service.ListMailboxFoldersAsync(config, cancellationToken));
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Turns the source on. Every setting is validated first; the worker picks it up on its next pass.
    /// </summary>
    [HttpPost("sources/{id:guid}/activate")]
    [ProducesResponseType(typeof(EmailSourceStateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Activate([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _service.ActivateEmailAsync(id, User?.Identity?.Name ?? "system", cancellationToken));
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Pauses the source. Settings and history are kept.
    /// </summary>
    [HttpPost("sources/{id:guid}/pause")]
    [ProducesResponseType(typeof(EmailSourceStateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Pause([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _service.PauseEmailAsync(id, User?.Identity?.Name ?? "system", cancellationToken));
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Asks the worker to check the mailbox now. Returns at once; the run shows up under /runs.
    /// </summary>
    [HttpPost("sources/{id:guid}/run")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RunNow([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await _service.RequestEmailRunAsync(id, cancellationToken);
            return Accepted(new { message = "Check requested. Results appear in the activity list within a minute." });
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Recent runs, newest first, with one row per email.
    /// </summary>
    [HttpGet("sources/{id:guid}/runs")]
    [ProducesResponseType(typeof(IEnumerable<EmailIntakeRunDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Runs([FromRoute] Guid id, [FromQuery] int limit = 20, CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await _service.ListEmailRunsAsync(id, limit, cancellationToken));
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }
}
