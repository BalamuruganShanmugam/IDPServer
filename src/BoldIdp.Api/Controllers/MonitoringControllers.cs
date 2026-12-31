using System.Text;
using Asp.Versioning;
using BoldIdp.Api.Services;
using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Monitoring;
using BoldIdp.Contracts.Monitoring;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>Read-only Monitor and Analytics endpoints share these rules (ST-011): the caller's tenant and 422 for bad values. Summary and pipeline (Home) need sign-in; the rest need Analytics.Read.</summary>
public abstract class MonitoringControllerBase : ControllerBase
{
    private readonly IViewerContextResolver _viewer;

    protected MonitoringControllerBase(IMediator mediator, IViewerContextResolver viewer)
    {
        Mediator = mediator;
        _viewer = viewer;
    }

    protected IMediator Mediator { get; }

    protected Guid TenantId => TenantGuard.EnsureTenant(_viewer.Resolve(User).TenantId);

    protected async Task<ActionResult> Run<T>(Func<Task<T>> query)
    {
        try
        {
            return Ok(await query());
        }
        catch (MonitoringRequestException ex)
        {
            return InvalidRequest(ex);
        }
    }

    protected ContentResult InvalidRequest(MonitoringRequestException ex)
    {
        var problem = new ValidationProblemDetails(new Dictionary<string, string[]> { ["query"] = ex.Errors.ToArray() })
        {
            Status = StatusCodes.Status422UnprocessableEntity,
            Title = "The query values are not valid.",
            Detail = string.Join(" ", ex.Errors),
            Instance = HttpContext.Request.Path
        };
        return new ContentResult
        {
            StatusCode = StatusCodes.Status422UnprocessableEntity,
            ContentType = "application/problem+json",
            Content = System.Text.Json.JsonSerializer.Serialize(problem, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
        };
    }
}

/// <summary>Home and Analytics metrics (ST-011): KPIs, time series, most corrected fields, documents by source.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/analytics")]
[Authorize]
[Produces("application/json", "application/problem+json")]
public sealed class AnalyticsController : MonitoringControllerBase
{
    public AnalyticsController(IMediator mediator, IViewerContextResolver viewer) : base(mediator, viewer)
    {
    }

    /// <summary>KPIs for Home and Analytics. <paramref name="range"/>: 7d (default) or 30d. Any signed-in user: Home shows it to every role.</summary>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(AnalyticsSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<ActionResult> Summary([FromQuery] string? range, CancellationToken cancellationToken) =>
        Run(() => Mediator.Send(new GetAnalyticsSummaryQuery(TenantId, range), cancellationToken));

    /// <summary>One value per bucket, every bucket present. metric: documents, stp, throughput, queue, duration. range: 6h, 7d, 30d. interval: hour or day.</summary>
    [HttpGet("timeseries")]
    [Authorize(Policy = AnalyticsPermissions.Read)]
    [ProducesResponseType(typeof(TimeseriesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<ActionResult> Timeseries([FromQuery] string? metric, [FromQuery] string? range, [FromQuery] string? interval, CancellationToken cancellationToken) =>
        Run(() => Mediator.Send(new GetTimeseriesQuery(TenantId, metric, range, interval), cancellationToken));

    /// <summary>The most corrected fields in approved reviews, with the share of reviews that corrected each.</summary>
    [HttpGet("corrections")]
    [Authorize(Policy = AnalyticsPermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<FieldCorrectionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<ActionResult> Corrections([FromQuery] string? range, [FromQuery] int? top, CancellationToken cancellationToken) =>
        Run(() => Mediator.Send(new GetCorrectionsQuery(TenantId, range, top), cancellationToken));

    /// <summary>Documents received in the range by intake source.</summary>
    [HttpGet("sources")]
    [Authorize(Policy = AnalyticsPermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<SourceShareDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<ActionResult> Sources([FromQuery] string? range, CancellationToken cancellationToken) =>
        Run(() => Mediator.Send(new GetSourcesQuery(TenantId, range), cancellationToken));
}

/// <summary>Live pipeline, per-schema health and the error log (ST-011).</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/monitor")]
[Authorize]
[Produces("application/json", "application/problem+json", "text/csv")]
public sealed class MonitorController : MonitoringControllerBase
{
    public MonitorController(IMediator mediator, IViewerContextResolver viewer) : base(mediator, viewer)
    {
    }

    /// <summary>Documents in each stage right now: Ingest, OCR, Classify, Extract, Validate, Review, Export. Any signed-in user: Home shows it to every role.</summary>
    [HttpGet("pipeline")]
    [ProducesResponseType(typeof(IReadOnlyList<PipelineStageCountDto>), StatusCodes.Status200OK)]
    public Task<ActionResult> Pipeline(CancellationToken cancellationToken) =>
        Run(() => Mediator.Send(new GetPipelineQuery(TenantId), cancellationToken));

    /// <summary>One row per enabled schema plus the document type classifier: queue, throughput per hour, STP, accuracy and health.</summary>
    [HttpGet("overview")]
    [Authorize(Policy = AnalyticsPermissions.Read)]
    [ProducesResponseType(typeof(MonitorOverviewDto), StatusCodes.Status200OK)]
    public Task<ActionResult> Overview(CancellationToken cancellationToken) =>
        Run(() => Mediator.Send(new GetMonitorOverviewQuery(TenantId), cancellationToken));

    /// <summary>Extraction accuracy, reviewed document count and health label (Healthy, NeedsAttention, Unhealthy, InsufficientData) per schema package, from approved reviews.</summary>
    [HttpGet("schema-health")]
    [Authorize(Policy = AnalyticsPermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<SchemaHealthDto>), StatusCodes.Status200OK)]
    public Task<ActionResult> SchemaHealth(CancellationToken cancellationToken) =>
        Run(() => Mediator.Send(new GetSchemaHealthQuery(TenantId), cancellationToken));

    /// <summary>Processing errors and warnings, newest first. <c>format=csv</c> downloads up to 10,000 rows (<c>X-Truncated: true</c> when cut).</summary>
    [HttpGet("errors")]
    [Authorize(Policy = AnalyticsPermissions.Read)]
    [ProducesResponseType(typeof(ErrorLogPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult> Errors(
        [FromQuery] string? q,
        [FromQuery] string? level,
        [FromQuery] string? schema,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] string? format,
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25)
    {
        var csv = string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase);
        if (!csv && !string.IsNullOrWhiteSpace(format) && !string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            return InvalidRequest(new MonitoringRequestException([$"format '{format}' is not supported. Use json or csv."]));
        }

        try
        {
            var result = await Mediator.Send(new GetErrorLogQuery(TenantId, q, level, schema, from, to, page, pageSize, csv), cancellationToken);
            if (!csv)
            {
                return Ok(result.Page);
            }

            Response.Headers["X-Truncated"] = result.Truncated ? "true" : "false";
            Response.Headers["X-Total-Count"] = result.Page.Total.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return File(Encoding.UTF8.GetBytes(result.Csv!), "text/csv; charset=utf-8", "error-log.csv");
        }
        catch (MonitoringRequestException ex)
        {
            return InvalidRequest(ex);
        }
    }
}
