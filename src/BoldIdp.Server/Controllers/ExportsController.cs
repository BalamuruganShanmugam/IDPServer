using Asp.Versioning;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Domain.Exports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>Export operations (S-009A §13): list, details, history, attempts, document export status, monitoring and manual retry. Single tenant.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/exports")]
[Produces("application/json", "application/problem+json")]
public sealed class ExportsController : ControllerBase
{
    private readonly ManualRetryService _retry;
    private readonly ExportQueryService _queries;
    private readonly ExportMonitor _monitor;
    private readonly IReviewPrincipalResolver _principal;

    public ExportsController(ManualRetryService retry, ExportQueryService queries, ExportMonitor monitor, IReviewPrincipalResolver principal)
    {
        _retry = retry;
        _queries = queries;
        _monitor = monitor;
        _principal = principal;
    }

    /// <summary>Lists exports, newest first. Filters: status, documentId. Page size is capped at 100.</summary>
    [HttpGet(Name = "GetExports")]
    [Authorize(Policy = ReviewPermissions.Read)]
    [ProducesResponseType(typeof(ExportListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ExportListResponse>> List([FromQuery] int page = 1, [FromQuery] int pageSize = 10, [FromQuery] string? status = null, [FromQuery] Guid? documentId = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await _queries.ListAsync(page, pageSize, status, documentId, cancellationToken));
        }
        catch (ArgumentException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "InvalidExportFilter");
        }
    }

    [HttpGet("{id:guid}", Name = "GetExport")]
    [Authorize(Policy = ReviewPermissions.Read)]
    [ProducesResponseType(typeof(ExportDetails), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<ExportDetails>> Get([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _queries.GetAsync(id, cancellationToken));

    /// <summary>Lifecycle events of one export in chronological order (Export History).</summary>
    [HttpGet("{id:guid}/history", Name = "GetExportHistory")]
    [Authorize(Policy = ReviewPermissions.Read)]
    [ProducesResponseType(typeof(ExportHistoryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<ExportHistoryResponse>> History([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _queries.GetHistoryAsync(id, cancellationToken));

    /// <summary>Every delivery attempt in chronological order, with the stored payload snapshot.</summary>
    [HttpGet("{id:guid}/attempts", Name = "GetExportAttempts")]
    [Authorize(Policy = ReviewPermissions.Read)]
    [ProducesResponseType(typeof(ExportAttemptsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<ExportAttemptsResponse>> Attempts([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _queries.GetAttemptsAsync(id, cancellationToken));

    /// <summary>Document status next to its latest export status; the export never changes the document status.</summary>
    [HttpGet("~/api/v{version:apiVersion}/documents/{documentId:guid}/export-status", Name = "GetDocumentExportStatus")]
    [Authorize(Policy = ReviewPermissions.Read)]
    [ProducesResponseType(typeof(DocumentExportStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<DocumentExportStatusResponse>> DocumentExportStatus([FromRoute] Guid documentId, CancellationToken cancellationToken) =>
        Run(() => _queries.GetDocumentExportStatusAsync(documentId, cancellationToken));

    /// <summary>Connector health and export metrics.</summary>
    [HttpGet("monitoring", Name = "GetExportMonitoring")]
    [Authorize(Policy = ReviewPermissions.Read)]
    [ProducesResponseType(typeof(ExportMonitoringSnapshot), StatusCodes.Status200OK)]
    public async Task<ActionResult<ExportMonitoringSnapshot>> Monitoring(CancellationToken cancellationToken) =>
        Ok(await _monitor.GetAsync(cancellationToken));

    private async Task<ActionResult<T>> Run<T>(Func<Task<T>> query)
    {
        try
        {
            return Ok(await query());
        }
        catch (Exception ex) when (ex is ExportNotFoundException or DocumentNotFoundForExportException)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: ex is ExportNotFoundException ? "ExportNotFound" : "DocumentNotFound");
        }
    }

    public sealed record ExportDocumentResponse(Guid ExportId, string Status);

    /// <summary>
    /// Exports an approved document to every destination that does not have it yet, for example a document approved before the first
    /// destination was set up. Rejected with 409 when the document is not approved or there is nothing new to export.
    /// </summary>
    [HttpPost("~/api/v{version:apiVersion}/documents/{documentId:guid}/export", Name = "ExportDocument")]
    [Authorize(Policy = ReviewPermissions.Manage)]
    [ProducesResponseType(typeof(ExportDocumentResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ExportDocumentResponse>> ExportDocument([FromRoute] Guid documentId, CancellationToken cancellationToken)
    {
        try
        {
            // Also answers 404 for a document outside the caller's schemas.
            _ = await _queries.GetDocumentExportStatusAsync(documentId, cancellationToken);
            var job = await _retry.ExportDocumentAsync(documentId, _principal.Resolve(User).UserId?.ToString(), cancellationToken);
            return Accepted(new ExportDocumentResponse(job.Id, job.Status.ToString()));
        }
        catch (DocumentNotFoundForExportException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "DocumentNotFound");
        }
        catch (ExportStateException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status409Conflict, title: "NothingToExport");
        }
    }

    public sealed record ManualRetryResponse(string Status, int Attempt);

    /// <summary>Requeues a FailedPermanent export. Any other status is rejected with 409.</summary>
    [HttpPost("{id:guid}/retry", Name = "RetryExport")]
    [Authorize(Policy = ReviewPermissions.Manage)]
    [ProducesResponseType(typeof(ManualRetryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ManualRetryResponse>> Retry([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var caller = _principal.Resolve(User);
        try
        {
            var result = await _retry.RetryAsync(id, caller.UserId?.ToString(), cancellationToken);
            return Ok(new ManualRetryResponse(result.Status.ToString(), result.Attempt));
        }
        catch (ExportNotFoundException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "ExportNotFound");
        }
        catch (ExportStateException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status409Conflict, title: "ExportNotRetryable");
        }
    }
}
