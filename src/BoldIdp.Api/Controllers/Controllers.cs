using Asp.Versioning;
using BoldIdp.Application.MappingProfiles;
using BoldIdp.Application.Documents;
using BoldIdp.Contracts.Common;
using BoldIdp.Contracts.Documents;
using BoldIdp.Api.Services;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Exposes document repository, content, and review-related endpoints.
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/documents")]
public sealed class DocumentsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IViewerContextResolver _viewerContextResolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="DocumentsController"/> class.
    /// </summary>
    /// <param name="mediator">The mediator used to dispatch queries and commands.</param>
    /// <param name="viewerContextResolver">The viewer context resolver.</param>
    public DocumentsController(IMediator mediator, IViewerContextResolver viewerContextResolver)
    {
        _mediator = mediator;
        _viewerContextResolver = viewerContextResolver;
    }

    /// <summary>
    /// Gets the current inbox view for the active tenant. The X-Total-Count header holds the number of all documents that match the filters.
    /// </summary>
    /// <param name="status">Optional status filter.</param>
    /// <param name="documentType">Optional document type filter.</param>
    /// <param name="assignedTo">Optional assignee filter.</param>
    /// <param name="confidence">Optional confidence filter.</param>
    /// <param name="source">Optional source filter.</param>
    /// <param name="search">Optional search term.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="schema">Optional schema filter.</param>
    /// <param name="page">Optional page number.</param>
    /// <param name="pageSize">Optional page size.</param>
    /// <param name="stage">Optional pipeline stage: Ingest, OCR, Classify, Extract, Validate or Review.</param>
    /// <param name="from">Optional earliest upload time.</param>
    /// <param name="to">Optional latest upload time.</param>
    /// <returns>The current inbox view.</returns>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyCollection<DocumentInboxItemDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<DocumentInboxItemDto>>>> GetDocuments(
        [FromQuery] string? status,
        [FromQuery(Name = "type")] string? documentType,
        [FromQuery] string? assignedTo,
        [FromQuery] double? confidence,
        [FromQuery] string? source,
        [FromQuery] string? search,
        CancellationToken cancellationToken,
        [FromQuery] string? schema = null,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null,
        [FromQuery] string? stage = null,
        [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentsQuery(status, documentType, assignedTo, confidence, source, search, viewerContext.TenantId, schema, page, pageSize, stage, from, to), cancellationToken);
        if (response.TotalCount is { } total)
        {
            Response.Headers["X-Total-Count"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return Ok(response);
    }

    /// <summary>
    /// Gets the repository detail for a document.
    /// </summary>
    /// <param name="documentId">The document identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The document repository detail.</returns>
    [HttpGet("{documentId}")]
    [ProducesResponseType(typeof(ApiResponse<DocumentRepositoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DocumentRepositoryDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<DocumentRepositoryDto>>> GetDocumentDetail([FromRoute] Guid documentId, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentDetailQuery(documentId, viewerContext.TenantId), cancellationToken);
        return response.Succeeded ? Ok(response) : NotFound(response);
    }

    /// <summary>
    /// Gets the document repository view: one page with its counts when <paramref name="page"/> is given, otherwise every document.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="page">The page, starting at 1.</param>
    /// <param name="pageSize">Documents per page, at most 200.</param>
    /// <param name="status">Processing, ReviewRequired, InReview, Completed, Rejected or Failed.</param>
    /// <param name="searchText">Part of the name, id, type, schema or uploader.</param>
    /// <param name="documentType">The document type.</param>
    /// <param name="schemaName">The schema name.</param>
    /// <param name="source">The source.</param>
    /// <param name="approval">auto or reviewed: only documents approved that way.</param>
    /// <returns>The current document repository view.</returns>
    [HttpGet("repository")]
    [ProducesResponseType(typeof(ApiResponse<DocumentRepositoryViewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DocumentRepositoryViewDto>>> GetRepository(
        CancellationToken cancellationToken,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null,
        [FromQuery] string? status = null,
        [FromQuery] string? searchText = null,
        [FromQuery] string? documentType = null,
        [FromQuery] string? schemaName = null,
        [FromQuery] string? source = null,
        [FromQuery] string? approval = null)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var wanted = page is null ? null : new DocumentPageRequest(Math.Clamp(page.Value, 1, 1_000_000), Math.Clamp(pageSize ?? 10, 1, DocumentPageRequest.MaxPageSize), status, searchText, documentType, schemaName, source, approval);
        var response = await _mediator.Send(new GetDocumentRepositoryQuery(viewerContext.TenantId, wanted), cancellationToken);
        return Ok(response);
    }

    /// <summary>
    /// Gets the documents of the home page: the newest that need review, failed or are being processed, and how many arrived per day.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="firstDay">The start of the first day to count, in the caller's time zone.</param>
    /// <param name="days">How many days to count.</param>
    /// <returns>The documents and the counts, oldest day first.</returns>
    [HttpGet("home")]
    [ProducesResponseType(typeof(ApiResponse<HomeDocumentsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HomeDocumentsDto>>> GetHome(CancellationToken cancellationToken, [FromQuery] DateTimeOffset? firstDay = null, [FromQuery] int days = 7) =>
        Ok(await _mediator.Send(new GetHomeDocumentsQuery(firstDay, days), cancellationToken));

    /// <summary>
    /// Gets the confidence of some documents, at most 100.
    /// </summary>
    /// <param name="ids">The document ids, separated by commas.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The documents the caller may see.</returns>
    [HttpGet("confidences")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DocumentConfidenceDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DocumentConfidenceDto>>>> GetConfidences([FromQuery] string? ids, CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new GetDocumentConfidencesQuery((ids ?? string.Empty).Split(',').Select(id => Guid.TryParse(id, out var value) ? value : Guid.Empty).Where(id => id != Guid.Empty).ToList()), cancellationToken));

    /// <summary>
    /// Gets the recent documents view.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The recent documents view.</returns>
    [HttpGet("recent")]
    [ProducesResponseType(typeof(ApiResponse<DocumentRepositoryViewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DocumentRepositoryViewDto>>> GetRecent(CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetRecentDocumentsQuery(viewerContext.TenantId), cancellationToken);
        return Ok(response);
    }

    /// <summary>
    /// Uploads a new document for processing.
    /// </summary>
    /// <param name="form">The upload form payload.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The upload response.</returns>
    [HttpPost("upload")]
    [Authorize(Policy = BoldIdp.Application.Identity.DocumentPermissions.Upload)]
    [Consumes("multipart/form-data")]
    // The Upload page allows 50 MB per file; the server default (30 MB) rejected larger files. The extra MB covers the form fields.
    [RequestSizeLimit(MaxUploadBytes + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes + 1024 * 1024)]
    [ProducesResponseType(typeof(UploadDocumentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<UploadDocumentResponse>> Upload([FromForm] UploadDocumentForm form, CancellationToken cancellationToken)
    {
        if (form.Document is null || form.Document.Length == 0)
        {
            return BadRequest("A document file is required.");
        }

        if (form.Document.Length > MaxUploadBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, "The file is larger than 50 MB.");
        }

        // Read once into an array of the exact size (a MemoryStream plus ToArray held the file twice).
        var content = new byte[form.Document.Length];
        await using (var stream = form.Document.OpenReadStream())
        {
            await stream.ReadExactlyAsync(content, cancellationToken);
        }

        var request = new UploadDocumentRequest
        {
            // TEMPORARY: incoming tenant ignored, the upload handler assigns the default tenant. Remove when SDK-015 Multi-Tenant Framework is implemented.
            TenantId = BoldIdp.Application.DefaultTenant.Id,
            // Always the signed-in user; the form has no user field, so one sent by a client is ignored.
            UserId = Guid.TryParse(_viewerContextResolver.Resolve(User).ViewerId, out var signedInUser) ? signedInUser : null,
            FileName = form.Document.FileName,
            ContentType = string.IsNullOrWhiteSpace(form.Document.ContentType)
                ? "application/octet-stream"
                : form.Document.ContentType,
            ContentBytes = content,
            SourceSystem = form.SourceSystem,
            SourceDocumentType = form.SourceDocumentType
        };

        var response = await _mediator.Send(new UploadDocumentCommand(request), cancellationToken);
        return Ok(response);
    }

    /// <summary>
    /// Gets the document classification.
    /// </summary>
    /// <param name="documentId">The document identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The document classification.</returns>
    [HttpGet("{documentId}/classification")]
    [ProducesResponseType(typeof(DocumentClassificationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentClassificationDto>> GetClassification([FromRoute] Guid documentId, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentClassificationQuery(documentId, viewerContext.TenantId), cancellationToken);

        if (response is null)
        {
            return NotFound();
        }

        return Ok(response);
    }

    /// <summary>
    /// Overrides the classification for a document.
    /// </summary>
    /// <param name="documentId">The document identifier.</param>
    /// <param name="request">The override request payload.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The updated document classification.</returns>
    [HttpPost("{documentId}/classification/override")]
    [Authorize(Policy = BoldIdp.Application.Identity.DocumentPermissions.Classify)]
    [ProducesResponseType(typeof(DocumentClassificationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status423Locked)]
    public async Task<ActionResult<DocumentClassificationDto>> OverrideClassification(
        [FromRoute] Guid documentId,
        [FromBody] DocumentClassificationOverrideRequest request,
        CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        DocumentClassificationDto? response;
        try
        {
            response = await _mediator.Send(new OverrideDocumentClassificationCommand(documentId, request.DocumentType, request.Reason, viewerContext.TenantId, viewerContext.ViewerId), cancellationToken);
        }
        catch (BoldIdp.Domain.DocumentLifecycleException ex)
        {
            return Conflict(ApiResponse<string>.Failure(ex.Message));
        }
        catch (BoldIdp.Domain.Reviews.ReviewDomainException ex) when (ex.Kind == BoldIdp.Domain.Reviews.ReviewFailureKind.LockNotHeld)
        {
            // Another person is reviewing the document: the same 423 answer as the /reviews addresses.
            return StatusCode(StatusCodes.Status423Locked, BoldIdp.Application.Reviews.Errors.ReviewProblemMapper.Map(ex, Request.Path, BoldIdp.SharedKernel.CorrelationContext.Current));
        }

        if (response is null)
        {
            return NotFound();
        }

        return Ok(response);
    }

    /// <summary>
    /// Gets the OCR text that processing saved for a document. Succeeded is false when there is none, for example for a PDF that already contains text.
    /// </summary>
    /// <param name="id">The document identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The OCR result.</returns>
    [HttpGet("{id:guid}/ocr")]
    [ProducesResponseType(typeof(ApiResponse<OcrResultResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OcrResultResponse>>> GetOcr([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentOcrQuery(id, viewerContext.TenantId), cancellationToken);
        return Ok(response);
    }

    /// <summary>
    /// Gets the extraction result for a document.
    /// </summary>
    /// <param name="id">The document identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The extraction result.</returns>
    [HttpGet("{id:guid}/extraction")]
    [ProducesResponseType(typeof(DocumentExtractionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentExtractionDto>> GetExtraction([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);

        var response = await _mediator.Send(new GetDocumentExtractionQuery(id, viewerContext.ViewerId, viewerContext.TenantId), cancellationToken);

        if (response is null)
        {
            return NotFound();
        }

        return Ok(response);
    }

    /// <summary>
    /// Gets the document content metadata for viewing.
    /// </summary>
    /// <param name="id">The document identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The document content metadata.</returns>
    [HttpGet("{id:guid}/content")]
    [ProducesResponseType(typeof(DocumentContentInfoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentContentInfoDto>> GetContent([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);

        var response = await _mediator.Send(new GetDocumentContentInfoQuery(id, viewerContext.ViewerId, viewerContext.TenantId, viewerContext.CanDownload), cancellationToken);

        if (response is null || !response.Found)
        {
            return NotFound();
        }

        if (response.Forbidden)
        {
            return Forbid();
        }

        return Ok(response.Data);
    }

    /// <summary>
    /// Streams the document file.
    /// </summary>
    /// <param name="id">The document identifier.</param>
    /// <param name="download">A value indicating whether the file is requested as a download.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The streamed document file or viewable content.</returns>
    [HttpGet("{id:guid}/file")]
    [HttpGet("{id:guid}/download", Name = "DownloadDocument")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetFile([FromRoute] Guid id, [FromQuery] bool download, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);

        // The /download address is always a download, also without ?download=true.
        download |= Request.Path.Value?.EndsWith("/download", StringComparison.OrdinalIgnoreCase) == true;
        if (download && !viewerContext.CanDownload)
        {
            return Forbid();
        }

        DocumentViewerContentResult? response;
        try
        {
            response = await _mediator.Send(new GetDocumentContentQuery(id, viewerContext.ViewerId, viewerContext.TenantId, download), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client (viewer) aborted the request; it is not a server fault.
            return new StatusCodeResult(499);
        }

        if (response is null || !response.Found)
        {
            return NotFound();
        }

        if (response.Forbidden)
        {
            return Forbid();
        }

        return download
            ? File(response.ContentStream, response.ContentType, response.FileName, enableRangeProcessing: true)
            : File(response.ContentStream, response.ContentType, enableRangeProcessing: true);
    }

    /// <summary>Gets the aggregated Repository investigation payload (document, summary, lifecycle, permissions, review info).</summary>
    [HttpGet("{id:guid}/details")]
    [ProducesResponseType(typeof(DocumentInvestigationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentInvestigationDto>> GetInvestigationDetails([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentInvestigationQuery(id, viewerContext.CanDownload, viewerContext.TenantId), cancellationToken);
        return response is null ? NotFound() : Ok(response);
    }

    /// <summary>Gets extraction summary metrics.</summary>
    [HttpGet("{id:guid}/summary")]
    [ProducesResponseType(typeof(RepositorySummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RepositorySummaryDto>> GetSummary([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentSummaryQuery(id, viewerContext.TenantId), cancellationToken);
        return response is null ? NotFound() : Ok(response);
    }

    /// <summary>Gets extracted fields with page numbers and bounding boxes.</summary>
    [HttpGet("{id:guid}/fields")]
    [ProducesResponseType(typeof(IReadOnlyList<RepositoryFieldDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<RepositoryFieldDto>>> GetFields([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentFieldsQuery(id, viewerContext.TenantId), cancellationToken);
        return response is null ? NotFound() : Ok(response);
    }

    /// <summary>Gets the document history, newest first.</summary>
    [HttpGet("{id:guid}/history")]
    [ProducesResponseType(typeof(IReadOnlyList<DocumentHistoryEventDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<DocumentHistoryEventDto>>> GetHistory(
        [FromRoute] Guid id,
        [FromQuery] string? category,
        [FromQuery] string? performedBy,
        [FromQuery] string? eventType,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentHistoryQuery(id, viewerContext.TenantId, category, performedBy, eventType, from, to), cancellationToken);
        return response is null ? NotFound() : Ok(response);
    }

    /// <summary>
    /// Reprocesses one document in review or whose processing failed, for example after a schema was added or deleted.
    /// By default it is classified again from the saved extraction (no OCR); <paramref name="reextract"/> also runs OCR and extraction.
    /// An open review is replaced by a fresh one; a reviewer's saved edits in it are not carried over.
    /// Refused with 409 while another person is reviewing the document.
    /// </summary>
    [HttpPost("{id:guid}/reprocess")]
    [Authorize(Policy = BoldIdp.Application.Identity.DocumentPermissions.Classify)]
    [ProducesResponseType(typeof(BoldIdp.Application.Processing.ReprocessResult), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reprocess([FromRoute] Guid id, [FromQuery] bool reextract, [FromServices] BoldIdp.Application.Processing.DocumentReprocessService reprocess, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var result = await reprocess.RequestAsync(BoldIdp.Application.TenantGuard.EnsureTenant(viewerContext.TenantId), [id], reextract, User.Identity?.Name, cancellationToken, viewerContext.ViewerId);
        if (result.Queued.Count == 1) return Accepted(result);
        var reason = result.Skipped.FirstOrDefault()?.Reason ?? BoldIdp.Application.Processing.DocumentReprocessService.NotAllowedReason;
        return reason == BoldIdp.Application.Processing.DocumentReprocessService.NotFoundReason ? NotFound(new { error = reason }) : Conflict(new { error = reason });
    }

    /// <summary>
    /// Reprocesses several documents (at most 500). Documents that cannot be reprocessed (approved, archived, already processing) are
    /// skipped and listed with the reason (approved, archived, rejected, already processing, being reviewed by another person); the others are queued and processed in
    /// parallel by the processing workers.
    /// </summary>
    [HttpPost("reprocess")]
    [Authorize(Policy = BoldIdp.Application.Identity.DocumentPermissions.Classify)]
    [ProducesResponseType(typeof(BoldIdp.Application.Processing.ReprocessResult), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReprocessMany([FromBody] ReprocessDocumentsRequest request, [FromServices] BoldIdp.Application.Processing.DocumentReprocessService reprocess, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var tenantId = BoldIdp.Application.TenantGuard.EnsureTenant(viewerContext.TenantId);
        IReadOnlyList<Guid> ids;
        if (!string.IsNullOrWhiteSpace(request?.Scope))
        {
            // A group from the Documents list's Reprocess menu, across all pages.
            if (!BoldIdp.Application.Processing.ReprocessScopes.IsKnown(request.Scope))
                return BadRequest(new { error = $"Scope must be one of: {string.Join(", ", BoldIdp.Application.Processing.ReprocessScopes.All)}." });
            ids = await reprocess.CandidatesAsync(tenantId, request.Scope, cancellationToken);
        }
        else
        {
            ids = request?.DocumentIds ?? [];
            if (ids.Count == 0) return BadRequest(new { error = "Select at least one document." });
            if (ids.Count > BoldIdp.Application.Processing.DocumentReprocessService.MaxDocumentsPerRequest)
                return BadRequest(new { error = $"At most {BoldIdp.Application.Processing.DocumentReprocessService.MaxDocumentsPerRequest} documents can be reprocessed at once." });
        }

        return Accepted(await reprocess.RequestAsync(tenantId, ids, request!.Reextract, User.Identity?.Name, cancellationToken, viewerContext.ViewerId));
    }

    /// <summary>Largest file the web upload accepts (matches the Upload page: 50 MB each).</summary>
    public const long MaxUploadBytes = 50L * 1024 * 1024;

    /// <summary>
    /// Permanently deletes one document: its data in Bold IDP (record, extraction, reviews) and its stored file. Review audit entries
    /// and export history are kept. A document still processing or being reviewed is not deleted (409).
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = BoldIdp.Application.Identity.DocumentPermissions.Upload)]
    [ProducesResponseType(typeof(BoldIdp.Application.Processing.DocumentDeleteResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, [FromServices] BoldIdp.Application.Processing.DocumentDeleteService delete, CancellationToken cancellationToken)
    {
        var tenantId = BoldIdp.Application.TenantGuard.EnsureTenant(_viewerContextResolver.Resolve(User).TenantId);
        var result = await delete.DeleteAsync(tenantId, [id], DeleteActor(), cancellationToken);
        if (result.Deleted.Count == 1) return Ok(result);
        var reason = result.Skipped.FirstOrDefault()?.Reason ?? BoldIdp.Application.Processing.DocumentDeleteService.FailedReason;
        return reason == BoldIdp.Application.Processing.DocumentDeleteService.NotFoundReason ? NotFound(new { error = reason }) : Conflict(new { error = reason });
    }

    /// <summary>Permanently deletes several documents (at most 500). Documents that cannot be deleted are skipped and listed with the reason.</summary>
    [HttpPost("delete")]
    [Authorize(Policy = BoldIdp.Application.Identity.DocumentPermissions.Upload)]
    [ProducesResponseType(typeof(BoldIdp.Application.Processing.DocumentDeleteResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DeleteMany([FromBody] DeleteDocumentsRequest request, [FromServices] BoldIdp.Application.Processing.DocumentDeleteService delete, CancellationToken cancellationToken)
    {
        var ids = request?.DocumentIds ?? [];
        if (ids.Count == 0) return BadRequest(new { error = "Select at least one document." });
        if (ids.Count > BoldIdp.Application.Processing.DocumentDeleteService.MaxDocumentsPerRequest)
            return BadRequest(new { error = $"At most {BoldIdp.Application.Processing.DocumentDeleteService.MaxDocumentsPerRequest} documents can be deleted at once." });
        var tenantId = BoldIdp.Application.TenantGuard.EnsureTenant(_viewerContextResolver.Resolve(User).TenantId);
        return Ok(await delete.DeleteAsync(tenantId, ids, DeleteActor(), cancellationToken));
    }

    private BoldIdp.Application.Identity.AdminActor DeleteActor()
    {
        var id = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return new BoldIdp.Application.Identity.AdminActor(Guid.TryParse(id, out var g) && g != Guid.Empty ? g : null,
            User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value ?? User.Identity?.Name ?? "Unknown user");
    }

    /// <summary>How many documents a Reprocess menu group would reprocess now (unclassified, failed, notApproved).</summary>
    [HttpGet("reprocess/candidates")]
    [Authorize(Policy = BoldIdp.Application.Identity.DocumentPermissions.Classify)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReprocessCandidates([FromQuery] string scope, [FromServices] BoldIdp.Application.Processing.DocumentReprocessService reprocess, CancellationToken cancellationToken)
    {
        if (!BoldIdp.Application.Processing.ReprocessScopes.IsKnown(scope))
            return BadRequest(new { error = $"Scope must be one of: {string.Join(", ", BoldIdp.Application.Processing.ReprocessScopes.All)}." });
        var tenantId = BoldIdp.Application.TenantGuard.EnsureTenant(_viewerContextResolver.Resolve(User).TenantId);
        return Ok(new { scope, count = (await reprocess.CandidatesAsync(tenantId, scope, cancellationToken)).Count });
    }

    /// <summary>
    /// "Export Data": the document's data shaped like its schema, as json, xml, csv or xlsx. Destination field mappings are not applied.
    /// Approved values once approved; before that the current review values, or the extracted values.
    /// </summary>
    [HttpGet("{id:guid}/export/{format}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExportData([FromRoute] Guid id, [FromRoute] string format, [FromServices] BoldIdp.Application.Exports.DocumentDataExport exporter, CancellationToken cancellationToken)
    {
        if (!BoldIdp.Application.Exports.DocumentDataExport.Formats.Contains(format.ToLowerInvariant()))
            return BadRequest(new { error = "Format must be json, xml, csv or xlsx." });
        var viewerContext = _viewerContextResolver.Resolve(User);
        var file = await exporter.ExportAsync(BoldIdp.Application.TenantGuard.EnsureTenant(viewerContext.TenantId), id, format, cancellationToken);
        return file is null ? NotFound(new { error = "This document has no data to export yet." }) : File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>Exports the document history as CSV or JSON.</summary>
    [HttpGet("{id:guid}/history/export/{format}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExportHistory(
        [FromRoute] Guid id,
        [FromRoute] string format,
        [FromQuery] string? category,
        [FromQuery] string? performedBy,
        [FromQuery] string? eventType,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        if (!viewerContext.CanDownload)
        {
            return Forbid();
        }

        var isCsv = string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase);
        if (!isCsv && !string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            return NotFound();
        }

        var events = await _mediator.Send(new GetDocumentHistoryQuery(id, viewerContext.TenantId, category, performedBy, eventType, from, to), cancellationToken);
        if (events is null)
        {
            return NotFound();
        }

        // The file content above is the history as it was requested; the export itself is recorded afterwards, so it never appears inside its own file.
        await _mediator.Send(new RecordExportGeneratedCommand(id, viewerContext.TenantId, ExportAuditRecorder.DocumentHistoryExport, isCsv ? "csv" : "json", viewerContext.ViewerId), cancellationToken);

        if (!isCsv)
        {
            return File(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(events, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), "application/json", $"document-{id}-history.json");
        }

        static string Csv(string? v)
        {
            v ??= string.Empty;
            if (v.Length > 0 && "=+-@\t\r".Contains(v[0]))
            {
                v = "'" + v;
            }

            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }

        var sb = new System.Text.StringBuilder("Timestamp,Category,Source,EventType,Description,PerformedBy,CorrelationId,DocumentId,ReviewId,Metadata\n");
        foreach (var e in events)
        {
            sb.Append(string.Join(',', Csv(e.Timestamp.ToString("o")), Csv(e.Category), Csv(e.Source), Csv(e.EventType), Csv(e.Description), Csv(e.User), Csv(e.CorrelationId), Csv(e.DocumentId.ToString()), Csv(e.ReviewId?.ToString()), Csv(System.Text.Json.JsonSerializer.Serialize(e.AdditionalMetadata)))).Append('\n');
        }

        return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"document-{id}-history.csv");
    }

    /// <summary>
    /// Gets metadata required by the document viewer.
    /// </summary>
    /// <param name="id">The document identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The viewer metadata.</returns>
    [HttpGet("{id:guid}/viewer-metadata")]
    [ProducesResponseType(typeof(DocumentViewerMetadataDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentViewerMetadataDto>> GetViewerMetadata([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentViewerMetadataQuery(id, viewerContext.ViewerId, viewerContext.TenantId, viewerContext.CanDownload), cancellationToken);

        if (response.Forbidden)
        {
            return Forbid();
        }

        if (!response.Found || response.Data is null)
        {
            return NotFound();
        }

        return Ok(response.Data);
    }

    /// <summary>
    /// Gets the document viewer workspace.
    /// </summary>
    /// <param name="id">The document identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The viewer workspace.</returns>
    [HttpGet("{id:guid}/workspace")]
    [ProducesResponseType(typeof(DocumentViewerWorkspaceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentViewerWorkspaceDto>> GetWorkspace([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentViewerWorkspaceQuery(id, viewerContext.ViewerId, viewerContext.TenantId, viewerContext.CanDownload), cancellationToken);

        if (response.Forbidden)
        {
            return Forbid();
        }

        if (!response.Found || response.Data is null)
        {
            return NotFound();
        }

        return Ok(response.Data);
    }

    /// <summary>
    /// Gets the document review workspace.
    /// </summary>
    /// <param name="id">The document identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The review workspace.</returns>
    [HttpGet("{id:guid}/review-workspace")]
    [ProducesResponseType(typeof(DocumentReviewWorkspaceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentReviewWorkspaceDto>> GetReviewWorkspace([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentReviewWorkspaceQuery(
            id,
            viewerContext.ViewerId,
            viewerContext.TenantId,
            viewerContext.CanViewReviewWorkspace,
            viewerContext.CanDownload,
            viewerContext.CanReview,
            viewerContext.CanApprove,
            viewerContext.CanReject,
            viewerContext.CanEditFields), cancellationToken);

        if (response.Forbidden)
        {
            return Forbid();
        }

        if (response.Conflict)
        {
            return Conflict();
        }

        if (!response.Found || response.Data is null)
        {
            return NotFound();
        }

        return Ok(response.Data);
    }

    /// <summary>
    /// Gets the dashboard summary for the active tenant.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The dashboard summary.</returns>
    [HttpGet("dashboard-summary")]
    [ProducesResponseType(typeof(ApiResponse<DocumentDashboardSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DocumentDashboardSummaryDto>>> GetDashboardSummary(CancellationToken cancellationToken)
    {
        var viewerContext = _viewerContextResolver.Resolve(User);
        var response = await _mediator.Send(new GetDocumentDashboardSummaryQuery(viewerContext.TenantId), cancellationToken);
        return Ok(response);
    }
}

/// <summary>
/// Exposes dashboard summary endpoints.
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/dashboard")]
public sealed class DashboardController : ControllerBase
{
    private readonly IMediator _mediator;

    /// <summary>
    /// Initializes a new instance of the <see cref="DashboardController"/> class.
    /// </summary>
    /// <param name="mediator">The mediator used to dispatch dashboard queries.</param>
    public DashboardController(IMediator mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Gets the top-level dashboard summary.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The dashboard summary.</returns>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<DashboardResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DashboardResponse>>> GetDashboard(CancellationToken cancellationToken)
    {
        var response = await _mediator.Send(new GetDashboardQuery(), cancellationToken);
        return Ok(response);
    }
}

/// <summary>
/// Documents to reprocess, by id or by <see cref="Scope"/> (unclassified, failed, notApproved; across all pages).
/// <see cref="Reextract"/> also runs OCR and extraction again.
/// </summary>
public sealed record ReprocessDocumentsRequest(IReadOnlyList<Guid>? DocumentIds, bool Reextract = false, string? Scope = null);

public sealed record DeleteDocumentsRequest(IReadOnlyList<Guid>? DocumentIds);
