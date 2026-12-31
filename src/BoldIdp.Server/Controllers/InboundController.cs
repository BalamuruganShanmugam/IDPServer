using Asp.Versioning;
using BoldIdp.Application.ApiIntake;
using BoldIdp.Domain.ApiIntake;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Net;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// S-009E public endpoints for callers. Not signed in: the caller is identified by the source id in the URL and X-Api-Key.
/// All checks are in InboundUploadService; this controller only reads and writes HTTP.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/inbound")]
[AllowAnonymous]
[Produces("application/json", "application/problem+json")]
public sealed class InboundController : ControllerBase
{
    private readonly InboundUploadService _service;
    private readonly IOptionsMonitor<ApiIntakeOptions> _options;

    public InboundController(InboundUploadService service, IOptionsMonitor<ApiIntakeOptions> options)
    {
        _service = service;
        _options = options;
    }

    [HttpPost("{sourceId}", Name = "InboundUpload")]
    [RequestSizeLimit(ApiIntakeRules.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ApiIntakeRules.MaxRequestBytes)]
    [ProducesResponseType(typeof(InboundAcceptedDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [EnableRequestBuffering]
    public async Task<IActionResult> Upload([FromRoute] string sourceId, CancellationToken cancellationToken)
    {
        // The signature covers the raw bytes, so read them first, then parse the same bytes as a form.
        Request.EnableBuffering();
        byte[] body;
        using (var buffer = new MemoryStream())
        {
            await Request.Body.CopyToAsync(buffer, cancellationToken);
            body = buffer.ToArray();
        }

        Request.Body.Position = 0;

        var files = new List<InboundFile>();
        string? externalReference = null;
        var isMultipart = Request.HasFormContentType
            && (Request.ContentType ?? string.Empty).StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase);
        if (isMultipart)
        {
            try
            {
                var form = await Request.ReadFormAsync(cancellationToken);
                foreach (var file in form.Files.Where(f => string.Equals(f.Name, "file", StringComparison.OrdinalIgnoreCase)))
                {
                    using var copy = new MemoryStream();
                    await file.CopyToAsync(copy, cancellationToken);
                    files.Add(new InboundFile(file.FileName, copy.ToArray()));
                }

                var reference = form["externalReference"].ToString();
                externalReference = string.IsNullOrEmpty(reference) ? null : reference;
            }
            catch (InvalidDataException)
            {
                isMultipart = false;
            }
        }

        var result = await _service.UploadAsync(new InboundUploadRequest(
            sourceId,
            CallerIp(),
            Header("X-Api-Key"),
            Header("X-Timestamp"),
            Header("X-Signature"),
            Header("Idempotency-Key"),
            body,
            isMultipart,
            files,
            externalReference), cancellationToken);
        return Write(result);
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public sealed class EnableRequestBufferingAttribute : Attribute, IAsyncResourceFilter
    {
        public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
        {
            context.HttpContext.Request.EnableBuffering();
            await next();
        }
    }

    [HttpGet("{sourceId}/documents/{documentId:guid}", Name = "InboundDocumentStatus")]
    [ProducesResponseType(typeof(InboundStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Status([FromRoute] string sourceId, [FromRoute] Guid documentId, CancellationToken cancellationToken) =>
        Write(await _service.GetStatusAsync(new InboundStatusRequest(sourceId, CallerIp(), Header("X-Api-Key"), documentId), cancellationToken));

    private IPAddress? CallerIp() =>
        CallerIpResolver.Resolve(HttpContext.Connection.RemoteIpAddress, Request.Headers["X-Forwarded-For"].ToString(), _options.CurrentValue.TrustedProxies);

    private string? Header(string name)
    {
        var value = Request.Headers[name].ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private IActionResult Write(InboundResult result)
    {
        if (result.RetryAfterSeconds is { } wait)
        {
            Response.Headers.RetryAfter = wait.ToString(CultureInfo.InvariantCulture);
        }

        if (result.Code is not null)
        {
            var problem = new ProblemDetails
            {
                Status = result.StatusCode,
                Title = result.Code,
                Detail = result.Detail,
                Instance = Request.Path.Value
            };
            problem.Extensions["code"] = result.Code;
            problem.Extensions["correlationId"] = BoldIdp.SharedKernel.CorrelationContext.Current;
            return new ObjectResult(problem) { StatusCode = result.StatusCode, ContentTypes = { "application/problem+json" } };
        }

        if (result.Location is not null)
        {
            Response.Headers.Location = result.Location;
        }

        if (result.Replay)
        {
            Response.Headers["Idempotent-Replay"] = "true";
        }

        return new ContentResult { StatusCode = result.StatusCode, ContentType = "application/json", Content = result.RawJson };
    }
}
