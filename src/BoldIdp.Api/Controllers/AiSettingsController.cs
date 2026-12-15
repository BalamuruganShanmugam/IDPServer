using System.Security.Claims;
using Asp.Versioning;
using BoldIdp.Application.Ai;
using BoldIdp.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>Admin &gt; AI (requirements FR-1, FR-6). Tenant Administrators only. The API key is accepted but never returned.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/ai")]
[Authorize(Policy = AdminPermissions.AiManage)]
public sealed class AiSettingsController : ControllerBase
{
    private readonly AiSettingsService _settings;
    private readonly AiUsageService _usage;

    public AiSettingsController(AiSettingsService settings, AiUsageService usage)
    {
        _settings = settings;
        _usage = usage;
    }

    [HttpGet("settings", Name = "GetAiSettings")]
    [ProducesResponseType(typeof(AiSettingsDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AiSettingsDto>> Get(CancellationToken cancellationToken) =>
        Ok(await _settings.GetAsync(cancellationToken));

    [HttpPut("settings", Name = "SaveAiSettings")]
    [ProducesResponseType(typeof(AiSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public Task<ActionResult<AiSettingsDto>> Save([FromBody] SaveAiSettingsRequest request, CancellationToken cancellationToken) =>
        Run(() => _settings.SaveAsync(request, Actor(), cancellationToken));

    /// <summary>Tests the values in the body (saved or not). Returns passed or failed with one message, like the SQL destination test.</summary>
    [HttpPost("settings/test", Name = "TestAiConnection")]
    [ProducesResponseType(typeof(AiConnectionTestResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public Task<ActionResult<AiConnectionTestResponse>> Test([FromBody] SaveAiSettingsRequest request, CancellationToken cancellationToken) =>
        Run(() => _settings.TestAsync(request, Actor(), cancellationToken));

    /// <summary>
    /// The provider's models for the model dropdown, for the values in the body (saved or not). A POST because the body may carry a key.
    /// Failure is not an error: it returns one message and the admin types the model name instead.
    /// </summary>
    [HttpPost("settings/models", Name = "ListAiModels")]
    [ProducesResponseType(typeof(AiModelListResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public Task<ActionResult<AiModelListResult>> Models([FromBody] SaveAiSettingsRequest request, CancellationToken cancellationToken) =>
        Run(() => _settings.ListModelsAsync(request, cancellationToken));

    /// <summary>Usage per day, provider and model. Default: the last 30 days.</summary>
    [HttpGet("usage", Name = "GetAiUsage")]
    [ProducesResponseType(typeof(IReadOnlyList<AiUsageDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public Task<ActionResult<IReadOnlyList<AiUsageDto>>> Usage([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken) =>
        Run(() => _usage.ListAsync(from, to, cancellationToken));

    private async Task<ActionResult<T>> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (AiSettingsValidationException ex)
        {
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "AiSettingsInvalid",
                Detail = ex.Message,
                Instance = HttpContext?.Request.Path.Value,
            };
            problem.Extensions["errors"] = ex.Errors.Select(e => new { field = e.Field, message = e.Message }).ToArray();
            return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest, ContentTypes = { "application/problem+json" } };
        }
    }

    private AdminActor Actor()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return new AdminActor(Guid.TryParse(id, out var g) && g != Guid.Empty ? g : null, User.FindFirstValue(ClaimTypes.Name) ?? "Unknown user");
    }
}
