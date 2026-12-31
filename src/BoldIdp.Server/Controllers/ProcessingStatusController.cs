using Asp.Versioning;
using BoldIdp.Application.DTOs;
using BoldIdp.Application.StatusTracking;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Exposes processing-job progress endpoints.
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/processing/jobs")]
public sealed class ProcessingStatusController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ILogger<ProcessingStatusController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessingStatusController"/> class.
    /// </summary>
    /// <param name="mediator">The mediator used to dispatch progress queries.</param>
    /// <param name="logger">The logger used for request tracing.</param>
    public ProcessingStatusController(IMediator mediator, ILogger<ProcessingStatusController> logger)
    {
        _mediator = mediator;
        _logger = logger;
    }

    /// <summary>
    /// Gets the progress for a processing job.
    /// </summary>
    [HttpGet("{jobId}/progress")]
    [ProducesResponseType(typeof(ProcessingJobProgressDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ProcessingJobProgressDto>> GetProgress([FromRoute] Guid jobId, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Progress requested for JobId={JobId}", jobId);

        var response = await _mediator.Send(new GetProcessingJobProgressQuery(jobId), cancellationToken);
        if (response is null)
        {
            _logger.LogWarning("Job not found for JobId={JobId}", jobId);
            return NotFound();
        }

        return Ok(response);
    }
}
