using Asp.Versioning;
using BoldIdp.Application.DTOs;
using BoldIdp.Application.StatusTracking;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Exposes document status tracking endpoints.
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/documents")]
public sealed class DocumentStatusController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ILogger<DocumentStatusController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DocumentStatusController"/> class.
    /// </summary>
    /// <param name="mediator">The mediator used to dispatch status queries.</param>
    /// <param name="logger">The logger used for request tracing.</param>
    public DocumentStatusController(IMediator mediator, ILogger<DocumentStatusController> logger)
    {
        _mediator = mediator;
        _logger = logger;
    }

    /// <summary>
    /// Gets the current processing status for a document.
    /// </summary>
    [HttpGet("{documentId}/status")]
    [ProducesResponseType(typeof(BoldIdp.Contracts.Documents.DocumentStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<object>> GetStatus([FromRoute] Guid documentId, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Status requested for DocumentId={DocumentId}", documentId);

        var response = await _mediator.Send(new GetDocumentStatusTrackingQuery(documentId), cancellationToken);
        if (response is not null) return Ok(response);

        // Documents registered through the upload and repository pipeline live in the document-context store, which the
        // tracking query does not read. Fall back to its status query, which returns the full flat status.
        var contextStatus = await _mediator.Send(new BoldIdp.Application.Documents.GetDocumentStatusQuery(documentId), cancellationToken);
        if (contextStatus is not null) return Ok(contextStatus);

        _logger.LogWarning("Document not found for DocumentId={DocumentId}", documentId);
        return NotFound();
    }
}
