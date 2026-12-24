using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.Integrations;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Integration Sources API — manage where documents come FROM
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Read)]
[Route("api/v1/integrations/sources")]
public sealed class IntegrationSourcesController : ControllerBase
{
    private readonly IIntegrationSourceRepository _repository;
    private readonly IMailboxReader _mailboxReader;
    private readonly ILogger<IntegrationSourcesController> _logger;

    public IntegrationSourcesController(
        IIntegrationSourceRepository repository,
        IMailboxReader mailboxReader,
        ILogger<IntegrationSourcesController> logger)
    {
        _repository = repository;
        _mailboxReader = mailboxReader;
        _logger = logger;
    }

    /// <summary>
    /// Get all integration sources for the current tenant
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<IntegrationSourceResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListSources(CancellationToken ct)
    {
        // TODO: Extract tenant from user context (currently hardcoded to default tenant)
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");

        var sources = await _repository.GetAllByTenantAsync(tenantId, ct);
        var responses = sources.Select(MapToResponse).ToList();

        return Ok(responses);
    }

    /// <summary>
    /// Get sources by type
    /// </summary>
    [HttpGet("by-type/{sourceType}")]
    [ProducesResponseType(typeof(IEnumerable<IntegrationSourceResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByType([FromRoute] string sourceType, CancellationToken ct)
    {
        if (!Enum.TryParse<IntegrationSourceType>(sourceType, true, out var type))
        {
            return BadRequest(new { error = "Invalid source type" });
        }

        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var sources = await _repository.GetByTypeAsync(tenantId, type, ct);
        var responses = sources.Select(MapToResponse).ToList();

        return Ok(responses);
    }

    /// <summary>
    /// Get a specific source by ID
    /// </summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(IntegrationSourceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSource([FromRoute] Guid id, CancellationToken ct)
    {
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var source = await _repository.GetByIdAsync(id, tenantId, ct);

        if (source == null)
        {
            return NotFound();
        }

        return Ok(MapToResponse(source));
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
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");

        // Validation
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return BadRequest(new { error = "Name is required" });
        }

        if (!Enum.TryParse<IntegrationSourceType>(request.SourceType, true, out var sourceType))
        {
            return BadRequest(new { error = "Invalid source type" });
        }

        if (!Enum.TryParse<AuthenticationMethod>(request.AuthMethod, true, out var authMethod))
        {
            return BadRequest(new { error = "Invalid authentication method" });
        }

        if (!Enum.TryParse<CredentialReference>(request.CredentialRef, true, out var credRef))
        {
            return BadRequest(new { error = "Invalid credential reference" });
        }

        // Check for duplicate name
        if (await _repository.NameExistsAsync(request.Name, tenantId, null, ct))
        {
            return Conflict(new { error = "A source with this name already exists" });
        }

        // Security: never allow inline credentials in production
        if (credRef == CredentialReference.Inline)
        {
            return BadRequest(new { error = "Inline credentials are not allowed. Use EnvironmentVariable or SecretStore." });
        }

        if (!TryValidateOneDriveConfiguration(sourceType, request.ConfigurationJson, out var validationError))
        {
            return BadRequest(validationError);
        }

        var source = new IntegrationSource
        {
            TenantId = tenantId,
            Name = request.Name,
            SourceType = sourceType,
            AuthMethod = authMethod,
            CredentialRef = credRef,
            CredentialPath = request.CredentialPath,
            ConfigurationJson = request.ConfigurationJson,
            Notes = request.Notes ?? string.Empty,
            Status = IntegrationConfigStatus.Draft,
            CreatedBy = User?.Identity?.Name ?? "system",
            UpdatedBy = User?.Identity?.Name ?? "system",
        };

        var created = await _repository.CreateAsync(source, ct);
        _logger.LogInformation("Created integration source {SourceId} ({Name}) for tenant {TenantId}", created.Id, created.Name, tenantId);

        return CreatedAtAction(nameof(GetSource), new { id = created.Id }, MapToResponse(created));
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
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var source = await _repository.GetByIdAsync(id, tenantId, ct);

        if (source == null)
        {
            return NotFound();
        }

        // Apply updates
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            // Check for duplicate name
            if (request.Name != source.Name && await _repository.NameExistsAsync(request.Name, tenantId, id, ct))
            {
                return Conflict(new { error = "A source with this name already exists" });
            }
            source.Name = request.Name;
        }

        if (!string.IsNullOrWhiteSpace(request.ConfigurationJson))
        {
            if (!TryValidateOneDriveConfiguration(source.SourceType, request.ConfigurationJson, out var validationError))
            {
                return BadRequest(validationError);
            }

            var (kept, again) = BoldIdp.Application.Integrations.SavedSecrets.Keep(request.ConfigurationJson, source.ConfigurationJson, request.SecretsEnteredAgain);
            if (again is not null) return BadRequest(new { error = again });
            source.ConfigurationJson = kept;
        }

        if (!string.IsNullOrWhiteSpace(request.CredentialPath))
        {
            source.CredentialPath = request.CredentialPath;
        }

        if (request.Notes != null)
        {
            source.Notes = request.Notes;
        }

        if (request.IsEnabled.HasValue)
        {
            source.IsEnabled = request.IsEnabled.Value;
        }

        source.UpdatedBy = User?.Identity?.Name ?? "system";
        source.Version = request.Version;

        var updated = await _repository.UpdateAsync(source, ct);
        _logger.LogInformation("Updated integration source {SourceId}", updated.Id);

        return Ok(MapToResponse(updated));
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
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var source = await _repository.GetByIdAsync(id, tenantId, ct);

        if (source == null)
        {
            return NotFound();
        }

        await _repository.DeleteAsync(id, tenantId, ct);
        _logger.LogInformation("Deleted integration source {SourceId}", id);

        return NoContent();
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
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var source = await _repository.GetByIdAsync(id, tenantId, ct);

        if (source == null)
        {
            return NotFound();
        }

        _logger.LogInformation("Testing connection to source {SourceId} ({SourceType})", id, source.SourceType);

        if (source.SourceType == IntegrationSourceType.Email)
        {
            var (configJson, again) = string.IsNullOrWhiteSpace(request?.OverrideConfigurationJson) ? (source.ConfigurationJson, null) : BoldIdp.Application.Integrations.SavedSecrets.Keep(request.OverrideConfigurationJson, source.ConfigurationJson);
            if (again is not null) return BadRequest(new { error = again });
            var credentialPath = string.IsNullOrWhiteSpace(request?.OverrideCredentialPath) ? source.CredentialPath : request.OverrideCredentialPath;
            var emailConfig = EmailSourceConfig.TryParse(configJson);
            if (emailConfig is null)
            {
                return BadRequest(new { error = "Invalid email configuration JSON", field = "configurationJson" });
            }

            var emailResult = await _mailboxReader.TestAsync(emailConfig, credentialPath, ct);
            source.LastTestResult = Enum.TryParse<ConnectionTestResult>(emailResult.Result, out var parsed) ? parsed : ConnectionTestResult.FailedUnknown;
            source.LastTestedAtUtc = DateTimeOffset.UtcNow;
            if (emailResult.Success && source.Status is (IntegrationConfigStatus.Draft or IntegrationConfigStatus.Configured))
            {
                source.Status = IntegrationConfigStatus.Tested;
            }

            source.UpdatedBy = User?.Identity?.Name ?? "system";
            await _repository.UpdateAsync(source, ct);

            return Ok(new TestIntegrationSourceResponse
            {
                Result = source.LastTestResult.ToString(),
                Message = emailResult.Message,
                ErrorDetails = emailResult.Success ? null : string.Join(" ", emailResult.Checks.Where(check => !check.Passed).Select(check => $"{check.Name}: {check.Detail}")),
                TestedAtUtc = source.LastTestedAtUtc.Value,
            });
        }

        // TODO: Implement real connection test for the remaining source types

        var response = new TestIntegrationSourceResponse
        {
            Result = ConnectionTestResult.NotTested.ToString(),
            Message = $"Connection test for {source.SourceType} is not yet implemented. Placeholder only.",
            ErrorDetails = null,
            TestedAtUtc = DateTimeOffset.UtcNow,
        };

        return Ok(response);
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

    private static bool TryValidateOneDriveConfiguration(IntegrationSourceType sourceType, string configurationJson, out object? error)
    {
        error = null;

        if (sourceType == IntegrationSourceType.Email)
        {
            if (EmailSourceConfig.TryParse(configurationJson) is null)
            {
                error = new { error = "Invalid email configuration JSON", field = "configurationJson" };
                return false;
            }

            return true;
        }

        if (sourceType != IntegrationSourceType.OneDrive && sourceType != IntegrationSourceType.SharePoint)
        {
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(configurationJson);
            var root = document.RootElement;

            if (root.TryGetProperty("accountType", out var accountType) &&
                string.Equals(accountType.GetString(), "Personal", StringComparison.OrdinalIgnoreCase))
            {
                error = new { error = "accountType=Personal is not available in Phase 1.", field = "configuration.accountType" };
                return false;
            }

            if (root.TryGetProperty("authMode", out var authMode) &&
                string.Equals(authMode.GetString(), "Delegated", StringComparison.OrdinalIgnoreCase))
            {
                error = new { error = "authMode=Delegated is not available in Phase 1.", field = "configuration.authMode" };
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            error = new { error = "Invalid configuration JSON", field = "configurationJson" };
            return false;
        }
    }

    private static IntegrationSourceResponse MapToResponse(IntegrationSource source)
    {
        var (configurationJson, savedSecrets) = BoldIdp.Application.Integrations.SavedSecrets.Hide(source.ConfigurationJson);
        return new IntegrationSourceResponse
        {
            Id = source.Id,
            Name = source.Name,
            SourceType = source.SourceType.ToString(),
            Status = source.Status.ToString(),
            AuthMethod = source.AuthMethod.ToString(),
            CredentialRef = source.CredentialRef.ToString(),
            ConfigurationJson = configurationJson,
            SavedSecrets = savedSecrets,
            LastTestResult = source.LastTestResult.ToString(),
            LastTestedAtUtc = source.LastTestedAtUtc,
            LastSyncAtUtc = source.LastSyncAtUtc,
            TotalDocumentsIngested = source.TotalDocumentsIngested,
            IsEnabled = source.IsEnabled,
            CreatedAtUtc = source.CreatedAtUtc,
            UpdatedAtUtc = source.UpdatedAtUtc,
            Version = source.Version,
        };
    }
}

