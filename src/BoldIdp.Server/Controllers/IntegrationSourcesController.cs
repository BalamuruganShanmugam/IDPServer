using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Integrations;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Integration Sources API — manage where documents come FROM
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Read)]
[Route("api/v1/integrations/sources")]
public sealed class IntegrationSourcesController : ControllerBase
{
    private readonly IntegrationSourceService _service;

    public IntegrationSourcesController(IntegrationSourceService service) => _service = service;

    /// <summary>
    /// Get all integration sources for the current tenant
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<IntegrationSourceResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListSources(CancellationToken ct)
    {
        return Ok(await _service.ListAsync(ct));
    }

    /// <summary>
    /// Get sources by type
    /// </summary>
    [HttpGet("by-type/{sourceType}")]
    [ProducesResponseType(typeof(IEnumerable<IntegrationSourceResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByType([FromRoute] string sourceType, CancellationToken ct)
    {
        try
        {
            return Ok(await _service.ListByTypeAsync(sourceType, ct));
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Get a specific source by ID
    /// </summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(IntegrationSourceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSource([FromRoute] Guid id, CancellationToken ct)
    {
        try
        {
            return Ok(await _service.GetAsync(id, ct));
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Create a new integration source
    /// Configuration and credentials must be externalized (env vars or vault, never inline).
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost]
    [ProducesResponseType(typeof(IntegrationSourceResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateSource(
        [FromBody] CreateIntegrationSourceRequest request,
        CancellationToken ct)
    {
        try
        {
            var created = await _service.CreateAsync(request, User?.Identity?.Name ?? "system", ct);
            return CreatedAtAction(nameof(GetSource), new { id = created.Id }, created);
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Update an existing integration source
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(IntegrationSourceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateSource(
        [FromRoute] Guid id,
        [FromBody] UpdateIntegrationSourceRequest request,
        CancellationToken ct)
    {
        try
        {
            return Ok(await _service.UpdateAsync(id, request, User?.Identity?.Name ?? "system", ct));
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Delete an integration source
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpDelete("{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteSource([FromRoute] Guid id, CancellationToken ct)
    {
        try
        {
            await _service.DeleteAsync(id, ct);
            return NoContent();
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Test connection to a source (without enabling)
    /// This validates credentials, connectivity, and permissions.
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("{id}/test-connection")]
    [ProducesResponseType(typeof(TestIntegrationSourceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> TestConnection(
        [FromRoute] Guid id,
        [FromBody] TestIntegrationSourceRequest? request,
        CancellationToken ct)
    {
        try
        {
            return Ok(await _service.TestAsync(id, request, User?.Identity?.Name ?? "system", ct));
        }
        catch (SourceRequestException ex)
        {
            return SourceAnswers.Refused(ex);
        }
    }

    /// <summary>
    /// Get supported source types (for UI dropdown)
    /// </summary>
    [HttpGet("supported-types", Name = "SupportedSourceTypes")]
    [ProducesResponseType(typeof(IEnumerable<object>), StatusCodes.Status200OK)]
    public IActionResult GetSupportedTypes()
    {
        var types = Enum.GetValues(typeof(IntegrationSourceType))
            .Cast<IntegrationSourceType>()
            .Select(t => new { id = (int)t, name = t.ToString() })
            .ToList();

        return Ok(types);
    }

    /// <summary>
    /// Get supported authentication methods
    /// </summary>
    [HttpGet("supported-auth-methods")]
    [ProducesResponseType(typeof(IEnumerable<object>), StatusCodes.Status200OK)]
    public IActionResult GetSupportedAuthMethods()
    {
        var methods = Enum.GetValues(typeof(AuthenticationMethod))
            .Cast<AuthenticationMethod>()
            .Select(m => new { id = (int)m, name = m.ToString() })
            .ToList();

        return Ok(methods);
    }
}

/// <summary>The answers of the older source routes when a request is refused.</summary>
internal static class SourceAnswers
{
    public static IActionResult Refused(SourceRequestException ex)
    {
        object answer = ex switch
        {
            { Field: { } field } => new { error = ex.Message, field },
            { Errors: { } errors } => new { error = ex.Message, errors },
            _ => new { error = ex.Message }
        };
        return ex.Refusal switch
        {
            SourceRefusal.NotFound => new NotFoundResult(),
            SourceRefusal.Conflict => new ConflictObjectResult(answer),
            SourceRefusal.MailboxUnreachable => new ObjectResult(answer) { StatusCode = StatusCodes.Status502BadGateway },
            _ => new BadRequestObjectResult(answer)
        };
    }
}
