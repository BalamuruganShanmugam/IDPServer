using BoldIdp.Application;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Integrations;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Environment Variables API — manage write-only encrypted secrets for integration destinations
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Read)]
[Route("api/v1/integrations/environment-variables")]
public sealed class EnvironmentVariablesController : ControllerBase
{
    private readonly EnvironmentVariableService _service;
    private readonly IEnvironmentVariableRepository _repository;
    private readonly ILogger<EnvironmentVariablesController> _logger;
    private readonly ITenantProvider _tenant;

    public EnvironmentVariablesController(
        EnvironmentVariableService service,
        IEnvironmentVariableRepository repository,
        ILogger<EnvironmentVariablesController> logger,
        ITenantProvider tenant)
    {
        _tenant = tenant;
        _service = service;
        _repository = repository;
        _logger = logger;
    }

    /// <summary>
    /// List all environment variables for the current tenant (values are omitted for security)
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<EnvironmentVariableDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var tenantId = ResolveTenantId();
        var variables = await _service.ListAsync(tenantId, ct);
        var response = variables.Select(MapToDto).ToList();
        return Ok(response);
    }

    /// <summary>
    /// Create or update an environment variable
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost]
    [ProducesResponseType(typeof(EnvironmentVariableDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateOrUpdate([FromBody] CreateEnvironmentVariableRequest request, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            return BadRequest(new { error = "Variable name is required." });
        }

        if (string.IsNullOrEmpty(request.Value))
        {
            return BadRequest(new { error = "Variable value is required." });
        }

        var tenantId = ResolveTenantId();
        var user = User?.Identity?.Name ?? "system";

        try
        {
            var saved = await _service.UpsertAsync(tenantId, request.Name, request.Value, request.Description, user, ct);
            return StatusCode(StatusCodes.Status201Created, MapToDto(saved));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Update an existing environment variable's value or description
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(EnvironmentVariableDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateEnvironmentVariableRequest request, CancellationToken ct)
    {
        var tenantId = ResolveTenantId();
        var existing = await _repository.GetByIdAsync(id, tenantId, ct);
        if (existing is null)
        {
            return NotFound(new { error = $"Environment variable with ID '{id}' not found." });
        }

        var user = User?.Identity?.Name ?? "system";

        try
        {
            if (!string.IsNullOrEmpty(request.Value))
            {
                var updated = await _service.UpsertAsync(
                    tenantId, existing.Name, request.Value, request.Description ?? existing.Description, user, ct);
                return Ok(MapToDto(updated));
            }

            if (request.Description is not null)
            {
                existing.Description = request.Description;
                existing.UpdatedBy = user;
                var updated = await _repository.UpdateAsync(existing, ct);
                return Ok(MapToDto(updated));
            }

            return Ok(MapToDto(existing));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Delete an environment variable. Blocked while a destination, a source or the AI settings use it.
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        var tenantId = ResolveTenantId();
        var result = await _service.DeleteAsync(tenantId, id, ct);
        var usedBy = string.Join(", ", result.ReferencedBy);

        return result.Outcome switch
        {
            EnvironmentVariableDeleteOutcome.NotFound => NotFound(new { error = $"Environment variable with ID '{id}' not found." }),
            EnvironmentVariableDeleteOutcome.InUse => Conflict(new
            {
                error = $"Cannot delete this variable because it is used by: {usedBy}. Choose another secret there first.",
                referencedBy = result.ReferencedBy,
            }),
            EnvironmentVariableDeleteOutcome.Deleted => NoContent(),
            _ => NoContent(),
        };
    }

    /// <summary>The signed-in user's organisation, never one named in the request.</summary>
    private Guid ResolveTenantId() => _tenant.GetTenantId();

    private static EnvironmentVariableDto MapToDto(EnvironmentVariable v) => new()
    {
        Id = v.Id,
        Name = v.Name,
        Description = v.Description,
        CreatedBy = v.CreatedBy,
        CreatedAtUtc = v.CreatedAtUtc,
        UpdatedBy = v.UpdatedBy,
        UpdatedAtUtc = v.UpdatedAtUtc,
    };
}
