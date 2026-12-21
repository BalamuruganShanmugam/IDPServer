using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.Integrations;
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
    private readonly IMailboxReader _reader;
    private readonly IEmailIntakeRunStore _runs;
    private readonly IIntegrationSourceRepository _sources;
    private readonly ILogger<EmailIntakeController> _logger;

    public EmailIntakeController(
        IMailboxReader reader,
        IEmailIntakeRunStore runs,
        IIntegrationSourceRepository sources,
        ILogger<EmailIntakeController> logger)
    {
        _reader = reader;
        _runs = runs;
        _sources = sources;
        _logger = logger;
    }

    /// <summary>
    /// Tests mailbox settings before or after they are saved. Signs in, opens the folders and counts matching emails; imports nothing.
    /// </summary>
    [HttpPost("test")]
    [ProducesResponseType(typeof(MailboxTestResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Test([FromBody] EmailSourceConfig config, CancellationToken cancellationToken)
    {
        var errors = config.ValidateConnection();
        if (errors.Count > 0)
        {
            return BadRequest(new { error = "Invalid email settings", errors });
        }

        var result = await _reader.TestAsync(config, null, cancellationToken);
        return Ok(result);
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
        var errors = config.ValidateConnection();
        if (errors.Count > 0)
        {
            return BadRequest(new { error = "Invalid email settings", errors });
        }

        try
        {
            var folders = await _reader.ListFoldersAsync(config, null, cancellationToken);
            return Ok(folders);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not list folders for mailbox {Mailbox}.", config.Mailbox);
            return StatusCode(StatusCodes.Status502BadGateway, new { error = "Could not read the mailbox folders. Run Test connection for details." });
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
        var source = await GetEmailSourceAsync(id, cancellationToken);
        if (source is null)
        {
            return NotFound();
        }

        var config = EmailSourceConfig.TryParse(source.ConfigurationJson);
        if (config is null)
        {
            return BadRequest(new { error = "The saved configuration is not valid email settings." });
        }

        var errors = config.Validate(source.CredentialPath);
        if (errors.Count > 0)
        {
            return BadRequest(new { error = "Invalid email settings", errors });
        }

        source.IsEnabled = true;
        source.Status = IntegrationConfigStatus.Active;
        source.UpdatedBy = User?.Identity?.Name ?? "system";
        await _sources.UpdateAsync(source, cancellationToken);
        _runs.RequestRun(source.Id);

        _logger.LogInformation("Email source {SourceId} turned on for mailbox {Mailbox}.", source.Id, config.Mailbox);
        return Ok(EmailSourceStateResponse.From(source));
    }

    /// <summary>
    /// Pauses the source. Settings and history are kept.
    /// </summary>
    [HttpPost("sources/{id:guid}/pause")]
    [ProducesResponseType(typeof(EmailSourceStateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Pause([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var source = await GetEmailSourceAsync(id, cancellationToken);
        if (source is null)
        {
            return NotFound();
        }

        source.IsEnabled = false;
        source.Status = IntegrationConfigStatus.Disabled;
        source.UpdatedBy = User?.Identity?.Name ?? "system";
        await _sources.UpdateAsync(source, cancellationToken);

        _logger.LogInformation("Email source {SourceId} paused.", source.Id);
        return Ok(EmailSourceStateResponse.From(source));
    }

    /// <summary>
    /// Asks the worker to check the mailbox now. Returns at once; the run shows up under /runs.
    /// </summary>
    [HttpPost("sources/{id:guid}/run")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RunNow([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var source = await GetEmailSourceAsync(id, cancellationToken);
        if (source is null)
        {
            return NotFound();
        }

        _runs.RequestRun(source.Id);
        return Accepted(new { message = "Check requested. Results appear in the activity list within a minute." });
    }

    /// <summary>
    /// Recent runs, newest first, with one row per email.
    /// </summary>
    [HttpGet("sources/{id:guid}/runs")]
    [ProducesResponseType(typeof(IEnumerable<EmailIntakeRunDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Runs([FromRoute] Guid id, [FromQuery] int limit = 20, CancellationToken cancellationToken = default)
    {
        var source = await GetEmailSourceAsync(id, cancellationToken);
        if (source is null)
        {
            return NotFound();
        }

        var runs = await _runs.GetRunsAsync(source.Id, Math.Clamp(limit, 1, 100), cancellationToken);
        return Ok(runs.Select(EmailIntakeRunDto.From).ToList());
    }

    private async Task<IntegrationSource?> GetEmailSourceAsync(Guid id, CancellationToken cancellationToken)
    {
        var source = await _sources.GetByIdAsync(id, EmailIntakeConstants.IntegrationTenantId, cancellationToken);
        return source is { SourceType: IntegrationSourceType.Email } ? source : null;
    }
}

public sealed record EmailSourceStateResponse
{
    public required Guid Id { get; init; }
    public required string Status { get; init; }
    public required bool IsEnabled { get; init; }
    public DateTimeOffset? LastSyncAtUtc { get; init; }
    public required long TotalDocumentsIngested { get; init; }
    public required int Version { get; init; }

    public static EmailSourceStateResponse From(IntegrationSource source) => new()
    {
        Id = source.Id,
        Status = source.Status.ToString(),
        IsEnabled = source.IsEnabled,
        LastSyncAtUtc = source.LastSyncAtUtc,
        TotalDocumentsIngested = source.TotalDocumentsIngested,
        Version = source.Version,
    };
}
