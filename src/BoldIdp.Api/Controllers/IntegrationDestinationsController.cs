using BoldIdp.Application;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.Abstractions;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Integrations;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Integration Destinations API — manage where approved documents go TO
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Read)]
[Route("api/v1/integrations/destinations")]
public sealed class IntegrationDestinationsController : ControllerBase
{
    private const string ChangedByAnother = "Someone else changed this destination. Reload it, then make your change again.";

    private readonly IIntegrationDestinationRepository _repository;
    private readonly ISimpleIntegrationTrialService _trial;
    private readonly ILogger<IntegrationDestinationsController> _logger;
    private readonly BoldIdp.Application.Integrations.DestinationOperationsService _operations;

    public IntegrationDestinationsController(
        IIntegrationDestinationRepository repository,
        ISimpleIntegrationTrialService trial,
        ILogger<IntegrationDestinationsController> logger,
        BoldIdp.Application.Integrations.DestinationOperationsService operations)
    {
        _operations = operations;
        _repository = repository;
        _trial = trial;
        _logger = logger;
    }

    /// <summary>
    /// Get all integration destinations for the current tenant
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<IntegrationDestinationResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListDestinations(CancellationToken ct)
    {
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");

        var destinations = await _repository.GetAllByTenantAsync(tenantId, ct);
        var responses = destinations.Select(MapToResponse).ToList();

        return Ok(responses);
    }

    /// <summary>
    /// Get destinations by type
    /// </summary>
    [HttpGet("by-type/{destinationType}")]
    [ProducesResponseType(typeof(IEnumerable<IntegrationDestinationResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByType([FromRoute] string destinationType, CancellationToken ct)
    {
        if (!Enum.TryParse<IntegrationDestinationType>(destinationType, true, out var type))
        {
            return BadRequest(new { error = "Invalid destination type" });
        }

        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var destinations = await _repository.GetByTypeAsync(tenantId, type, ct);
        var responses = destinations.Select(MapToResponse).ToList();

        return Ok(responses);
    }

    /// <summary>
    /// Get a specific destination by ID
    /// </summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(IntegrationDestinationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDestination([FromRoute] Guid id, CancellationToken ct)
    {
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var destination = await _repository.GetByIdAsync(id, tenantId, ct);

        if (destination == null)
        {
            return NotFound();
        }

        return Ok(MapToResponse(destination));
    }

    /// <summary>
    /// Create a new integration destination
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost]
    [ProducesResponseType(typeof(IntegrationDestinationResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateDestination(
        [FromBody] CreateIntegrationDestinationRequest request,
        CancellationToken ct)
    {
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");

        // Validation
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return BadRequest(new { error = "Name is required" });
        }

        if (!Enum.TryParse<IntegrationDestinationType>(request.DestinationType, true, out var destType))
        {
            return BadRequest(new { error = "Invalid destination type" });
        }

        if (!Enum.TryParse<AuthenticationMethod>(request.AuthMethod, true, out var authMethod))
        {
            return BadRequest(new { error = "Invalid authentication method" });
        }

        if (!Enum.TryParse<CredentialReference>(request.CredentialRef, true, out var credRef))
        {
            return BadRequest(new { error = "Invalid credential reference" });
        }

        if (!Enum.TryParse<DeliveryMode>(request.DeliveryMode, true, out var deliveryMode))
        {
            return BadRequest(new { error = "Invalid delivery mode" });
        }

        // Check for duplicate name
        if (await _repository.NameExistsAsync(request.Name, tenantId, null, ct))
        {
            return Conflict(new { error = "A destination with this name already exists" });
        }

        // Security: never allow inline credentials
        if (credRef == CredentialReference.Inline)
        {
            return BadRequest(new { error = "Inline credentials are not allowed. Use EnvironmentVariable or SecretStore." });
        }

        if (destType == IntegrationDestinationType.SqlDatabase && await TableClashAsync(tenantId, null, request.ConfigurationJson, ct) is { } createClash)
        {
            return Conflict(new { error = createClash });
        }

        if (destType == IntegrationDestinationType.SqlDatabase && request.DatabaseChanges is { Count: > 0 } createChanges)
        {
            var applied = await _operations.ApplyDatabaseChangesAsync(ResolveTenantId(), request.ConfigurationJson, createChanges, ct);
            if (!applied.Success) return BadRequest(new { error = applied.Message });
        }

        if (destType == IntegrationDestinationType.RESTWebhook && !SimpleIntegrationTrialService.IsLocalInbox(request.ConfigurationJson))
        {
            var reachable = await _operations.TestAsync(ResolveTenantId(), destType, request.ConfigurationJson, ct);
            if (!reachable.Success) return BadRequest(new { error = reachable.Message });
        }

        if (destType == IntegrationDestinationType.SFTP)
        {
            var folder = await _operations.EnsureSftpFolderAsync(ResolveTenantId(), request.ConfigurationJson, ct);
            if (!folder.Success) return BadRequest(new { error = folder.Message, hostKey = folder.HostKey, hostKeyStatus = folder.HostKeyProblem?.ToString() });
            if (folder.Message.Contains("was created", StringComparison.Ordinal))
                _logger.LogInformation("Audit: SFTP destination folder created for new destination {Name}: {Message}", request.Name, folder.Message);
        }

        var destination = new IntegrationDestination
        {
            TenantId = tenantId,
            Name = request.Name,
            DestinationType = destType,
            AuthMethod = authMethod,
            CredentialRef = credRef,
            CredentialPath = request.CredentialPath,
            ConfigurationJson = request.ConfigurationJson,
            DeliveryMode = deliveryMode,
            Notes = request.Notes ?? string.Empty,
            Status = IntegrationConfigStatus.Draft,
            CreatedBy = User?.Identity?.Name ?? "system",
            UpdatedBy = User?.Identity?.Name ?? "system",
        };

        var created = await _repository.CreateAsync(destination, ct);
        _logger.LogInformation("Created integration destination {DestinationId} ({Name}) for tenant {TenantId}", created.Id, created.Name, tenantId);

        return CreatedAtAction(nameof(GetDestination), new { id = created.Id }, MapToResponse(created));
    }

    /// <summary>
    /// Update an existing integration destination
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(IntegrationDestinationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateDestination(
        [FromRoute] Guid id,
        [FromBody] UpdateIntegrationDestinationRequest request,
        [FromServices] BoldIdp.Application.Abstractions.Repositories.IExportJobRepository exports,
        CancellationToken ct)
    {
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var destination = await _repository.GetByIdAsync(id, tenantId, ct);

        if (destination == null)
        {
            return NotFound();
        }

        // Checked before anything is changed: the save may rename columns in the customer's database.
        if (destination.Version != request.Version) return Conflict(new { error = ChangedByAnother });

        var previousConfiguration = destination.ConfigurationJson;
        var sameSftpServer = false;

        // Apply updates
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            if (request.Name != destination.Name && await _repository.NameExistsAsync(request.Name, tenantId, id, ct))
            {
                return Conflict(new { error = "A destination with this name already exists" });
            }
            destination.Name = request.Name;
        }

        if (!string.IsNullOrWhiteSpace(request.ConfigurationJson))
        {
            var (kept, again) = BoldIdp.Application.Integrations.SavedSecrets.Keep(request.ConfigurationJson, destination.ConfigurationJson, request.SecretsEnteredAgain);
            if (again is not null) return BadRequest(new { error = again });
            // The saved host key stays unless the server changed; then a person accepts the new server's key.
            (destination.ConfigurationJson, sameSftpServer) = destination.DestinationType == IntegrationDestinationType.SFTP
                ? BoldIdp.Application.Integrations.SftpHostKeys.KeepSaved(kept, previousConfiguration) : (kept, false);
        }

        if (!string.IsNullOrWhiteSpace(request.CredentialPath))
        {
            destination.CredentialPath = request.CredentialPath;
        }

        if (!string.IsNullOrWhiteSpace(request.DeliveryMode))
        {
            if (!Enum.TryParse<DeliveryMode>(request.DeliveryMode, true, out var mode))
            {
                return BadRequest(new { error = "Invalid delivery mode" });
            }
            destination.DeliveryMode = mode;
        }

        if (request.Notes != null)
        {
            destination.Notes = request.Notes;
        }

        if (request.IsEnabled.HasValue)
        {
            destination.IsEnabled = request.IsEnabled.Value;
        }

        if (destination.DestinationType == IntegrationDestinationType.SqlDatabase && !string.IsNullOrWhiteSpace(request.ConfigurationJson)
            && await TableClashAsync(tenantId, destination.Id, destination.ConfigurationJson, ct) is { } clash)
        {
            return Conflict(new { error = clash });
        }

        // Renames and "let Bold IDP manage this table" run against the connection being saved, before the new mapping is stored, so the
        // mapping never names a column the table does not have yet. They are safe to repeat if the save below fails.
        // No export writes to the tables meanwhile: from the rename until the exports on their way know the new names.
        var changes = destination.DestinationType == IntegrationDestinationType.SqlDatabase ? request.DatabaseChanges ?? [] : [];
        await using var tables = changes.Count > 0 ? await _operations.HoldTablesAsync(ResolveTenantId(), destination.ConfigurationJson, alone: true, ct) : null;
        if (tables?.Problem is { } problem) return BadRequest(new { error = problem });
        if (changes.Count > 0)
        {
            var applied = await _operations.ApplyDatabaseChangesAsync(ResolveTenantId(), destination.ConfigurationJson, changes, ct);
            if (!applied.Success) return BadRequest(new { error = applied.Message });
        }

        if (destination.DestinationType == IntegrationDestinationType.RESTWebhook && !string.IsNullOrWhiteSpace(request.ConfigurationJson)
            && !SimpleIntegrationTrialService.IsLocalInbox(destination.ConfigurationJson))
        {
            var reachable = await _operations.TestAsync(ResolveTenantId(), destination.DestinationType, destination.ConfigurationJson, ct);
            if (!reachable.Success) return BadRequest(new { error = reachable.Message });
        }

        if (destination.DestinationType == IntegrationDestinationType.SFTP && !string.IsNullOrWhiteSpace(request.ConfigurationJson))
        {
            var folder = await _operations.EnsureSftpFolderAsync(ResolveTenantId(), destination.ConfigurationJson, ct, recordFirstHostKey: sameSftpServer);
            if (!folder.Success) return BadRequest(new { error = folder.Message, hostKey = folder.HostKey, hostKeyStatus = folder.HostKeyProblem?.ToString() });
            if (folder.HostKey is { } seen && !BoldIdp.Application.Integrations.SftpHostKeys.HasKey(destination.ConfigurationJson))
                destination.ConfigurationJson = BoldIdp.Application.Integrations.SftpHostKeys.Record(destination.ConfigurationJson, seen);
            if (folder.Message.Contains("was created", StringComparison.Ordinal))
                _logger.LogInformation("Audit: SFTP destination folder created for destination {DestinationId}: {Message}", destination.Id, folder.Message);
        }

        destination.UpdatedBy = User?.Identity?.Name ?? "system";
        destination.Version = request.Version;

        IntegrationDestination updated;
        try
        {
            updated = await _repository.UpdateAsync(destination, ct);
        }
        catch (DestinationChangedException)
        {
            return Conflict(new { error = ChangedByAnother });
        }

        _logger.LogInformation("Updated integration destination {DestinationId}", updated.Id);
        if (updated.DestinationType == IntegrationDestinationType.SFTP && BoldIdp.Application.Integrations.SftpHostKeys.Describe(previousConfiguration, updated.ConfigurationJson) is { } keyChange)
            _logger.LogInformation("Audit: {UserName} saved SFTP destination {DestinationId}: {HostKeyChange}", updated.UpdatedBy, updated.Id, keyChange);
        await BoldIdp.Application.Integrations.ExportMappingSnapshot.FollowRenamesAsync(exports, updated.Id.ToString(), updated.DestinationType, previousConfiguration, changes, ct);
        // A mapping corrected by hand reaches the exports that failed for good, so Retry can deliver them.
        await BoldIdp.Application.Integrations.ExportMappingSnapshot.CorrectFailedAsync(exports, updated.Id.ToString(), updated.DestinationType, previousConfiguration, updated.ConfigurationJson, ct);

        return Ok(MapToResponse(updated));
    }

    /// <summary>
    /// How many exports wait for this destination and would stop if it were deleted.
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpGet("{id}/waiting-exports")]
    [ProducesResponseType(typeof(WaitingExportsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WaitingExportsResponse>> GetWaitingExports([FromRoute] Guid id, [FromServices] BoldIdp.Application.Exports.DestinationRemovalService removal, CancellationToken ct)
    {
        if (await _repository.GetByIdAsync(id, Guid.Parse("00000000-0000-0000-0000-000000000001"), ct) is null)
        {
            return NotFound();
        }

        return Ok(new WaitingExportsResponse(await removal.CountWaitingAsync(id, ct)));
    }

    public sealed record WaitingExportsResponse(int Count);

    /// <summary>
    /// Delete an integration destination. Exports that wait for it stop with the reason "Destination was deleted".
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpDelete("{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteDestination([FromRoute] Guid id, [FromServices] BoldIdp.Application.Exports.DestinationRemovalService removal, CancellationToken ct)
    {
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var destination = await _repository.GetByIdAsync(id, tenantId, ct);

        if (destination == null)
        {
            return NotFound();
        }

        var stopped = await removal.DeleteAsync(id, ct);
        _logger.LogInformation("Deleted integration destination {DestinationId}; {StoppedExports} waiting exports stopped", id, stopped);

        return NoContent();
    }

    /// <summary>
    /// Test connection to a destination
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("{id}/test-connection")]
    [ProducesResponseType(typeof(TestIntegrationDestinationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> TestConnection(
        [FromRoute] Guid id,
        [FromBody] TestIntegrationDestinationRequest? request,
        CancellationToken ct)
    {
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var destination = await _repository.GetByIdAsync(id, tenantId, ct);

        if (destination == null)
        {
            return NotFound();
        }

        if (SimpleIntegrationTrialService.IsLocalInbox(destination.ConfigurationJson))
        {
            var result = await _trial.TestLocalInboxAsync(id, ct);
            return Ok(new TestIntegrationDestinationResponse
            {
                Result = result.Success ? ConnectionTestResult.Success.ToString() : ConnectionTestResult.FailedUnknown.ToString(),
                Message = result.Message,
                ErrorDetails = null,
                TestedAtUtc = DateTimeOffset.UtcNow,
            });
        }

        _logger.LogInformation("Testing connection to destination {DestinationId} ({DestinationType})", id, destination.DestinationType);
        var (configJson, again) = string.IsNullOrWhiteSpace(request?.OverrideConfigurationJson) ? (destination.ConfigurationJson, null) : BoldIdp.Application.Integrations.SavedSecrets.Keep(request.OverrideConfigurationJson, destination.ConfigurationJson);
        if (again is not null) return BadRequest(new { error = again });
        var asSaved = string.IsNullOrWhiteSpace(request?.OverrideConfigurationJson);
        var outcome = await _operations.TestAsync(ResolveTenantId(), destination.DestinationType, configJson, ct, recordFirstHostKey: asSaved);
        if (asSaved && outcome is { HostKey: { } hostKey, HostKeyProblem: null })
            await BoldIdp.Application.Exports.ExportExecutor.RecordHostKeyAsync(_repository, id, tenantId, hostKey, _logger, ct);
        return Ok(ToResponse(outcome));
    }

    /// <summary>Tests an unsaved destination configuration (used by the wizard).</summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("test")]
    public async Task<IActionResult> TestUnsaved([FromBody] AdHocDestinationRequest request, CancellationToken ct)
    {
        if (!TryParseType(request.DestinationType, out var type)) return BadRequest(new { error = "Unknown destination type." });
        var (config, again) = await WithSavedSecretsAsync(request, ct);
        if (again is not null) return BadRequest(new { error = again });
        return Ok(ToResponse(await _operations.TestAsync(ResolveTenantId(), type, config, ct)));
    }

    /// <summary>Sends one sample document to an unsaved destination configuration.</summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("sample")]
    public async Task<IActionResult> SendSample([FromBody] AdHocDestinationRequest request, CancellationToken ct)
    {
        if (!TryParseType(request.DestinationType, out var type)) return BadRequest(new { error = "Unknown destination type." });
        var (config, again) = await WithSavedSecretsAsync(request, ct);
        if (again is not null) return BadRequest(new { error = again });
        return Ok(ToResponse(await _operations.SampleAsync(ResolveTenantId(), type, config, ct, request.SamplePayloadJson, request.SchemaName)));
    }

    /// <summary>Approved documents, by a person or automatically, newest first, for the wizard preview picker: up to 20 of each schema.</summary>
    [HttpGet("preview-documents")]
    public async Task<IActionResult> PreviewDocuments([FromServices] BoldIdp.Application.Exports.ApprovedDocuments approved, CancellationToken ct) =>
        Ok(await approved.ListAsync(ct));

    /// <summary>
    /// The approved field values of one document, used to build the wizard preview. Read-only. "payload" is the schema-shaped
    /// payload the export sends (FR-7D.5), before any destination field mapping; null when the document's schema package is gone.
    /// </summary>
    [HttpGet("preview-documents/{documentId:guid}")]
    public async Task<IActionResult> PreviewDocument(Guid documentId, [FromServices] BoldIdp.Application.Exports.ApprovedDocuments approved, CancellationToken ct) =>
        await approved.GetAsync(documentId, ct) is { } values ? Ok(values) : NotFound(new { error = "No approved document was found." });

    /// <summary>Lists the columns of an existing database table.</summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("database/discover-columns")]
    public async Task<IActionResult> DiscoverColumns([FromBody] AdHocDestinationRequest request, CancellationToken ct)
    {
        var (config, again) = await WithSavedSecretsAsync(request, ct);
        if (again is not null) return BadRequest(new { error = again });
        try
        {
            var columns = await _operations.DiscoverColumnsAsync(ResolveTenantId(), config, ct);
            return Ok(columns);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Column discovery failed");
            return BadRequest(new { error = ex is ArgumentException or InvalidOperationException ? ex.Message : "Could not read the table. Check the connection and table name." });
        }
    }

    /// <summary>Another database destination that already writes one of the tables of this configuration, as a message; or null.</summary>
    private async Task<string?> TableClashAsync(Guid tenantId, Guid? self, string configurationJson, CancellationToken ct)
    {
        var others = (await _repository.GetAllByTenantAsync(tenantId, ct))
            .Where(d => d.DestinationType == IntegrationDestinationType.SqlDatabase && d.Id != self)
            .Select(d => (d.Name, d.ConfigurationJson));
        return BoldIdp.Application.Integrations.DestinationOperationsService.TableClash(configurationJson, others);
    }

    /// <summary>The tables of the connection's database schema, with whether Bold IDP manages each, for the table-name dropdown.</summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("database/tables")]
    public async Task<IActionResult> ListTables([FromBody] AdHocDestinationRequest request, CancellationToken ct)
    {
        var (config, again) = await WithSavedSecretsAsync(request, ct);
        if (again is not null) return BadRequest(new { error = again });
        try
        {
            return Ok(await _operations.ListTablesAsync(ResolveTenantId(), config, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Listing tables failed");
            return BadRequest(new { error = ex is ArgumentException ? ex.Message : "Could not list the tables. Check the connection." });
        }
    }

    /// <summary>
    /// The state of one schema's tables (main and child tables): whether each exists, whether Bold IDP manages it, and its columns with
    /// what a delivery needs to know (nullable, default, filled by the database).
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("database/inspect")]
    public async Task<IActionResult> InspectTables([FromBody] AdHocDestinationRequest request, CancellationToken ct)
    {
        var (config, again) = await WithSavedSecretsAsync(request, ct);
        if (again is not null) return BadRequest(new { error = again });
        try
        {
            return Ok(await _operations.InspectAsync(ResolveTenantId(), config, request.SchemaName, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Table inspection failed");
            return BadRequest(new { error = ex is ArgumentException or InvalidOperationException ? ex.Message : "Could not read the table. Check the connection and table name." });
        }
    }

    /// <summary>The configuration to try: for a saved destination, the secrets left blank are the saved ones, unless its address changed.</summary>
    private async Task<(string ConfigurationJson, string? Error)> WithSavedSecretsAsync(AdHocDestinationRequest request, CancellationToken ct)
    {
        if (request.DestinationId is not { } id) return (request.ConfigurationJson, null);
        var saved = await _repository.GetByIdAsync(id, Guid.Parse("00000000-0000-0000-0000-000000000001"), ct);
        return BoldIdp.Application.Integrations.SavedSecrets.Keep(request.ConfigurationJson, saved?.ConfigurationJson, request.SecretsEnteredAgain);
    }

    private static bool TryParseType(string value, out IntegrationDestinationType type) =>
        Enum.TryParse(value, true, out type) && Enum.IsDefined(type);

    private static TestIntegrationDestinationResponse ToResponse(BoldIdp.Application.Integrations.DestinationOperationResult r) => new()
    {
        Result = r.Success ? ConnectionTestResult.Success.ToString() : ConnectionTestResult.FailedConnectivity.ToString(),
        Message = r.Message,
        HostKey = r.HostKey,
        HostKeyStatus = r.HostKeyProblem?.ToString(),
        TestedAtUtc = DateTimeOffset.UtcNow,
    };

    /// <summary>The ID the organisation's destinations are stored under, never one named in the request.</summary>
    private static Guid ResolveTenantId() => DefaultTenant.IntegrationsId;

    /// <summary>
    /// Lists JSON envelopes written by the local webhook inbox. No outbound call.
    /// </summary>
    [HttpGet("{id}/inbox")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListInbox([FromRoute] Guid id, CancellationToken ct)
    {
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var destination = await _repository.GetByIdAsync(id, tenantId, ct);
        if (destination == null)
        {
            return NotFound();
        }

        if (!SimpleIntegrationTrialService.IsLocalInbox(destination.ConfigurationJson))
        {
            return BadRequest(new { error = "Inbox listing is only available when configuration.mode is local-inbox." });
        }

        var deliveries = await _trial.ListInboxAsync(id, ct);
        return Ok(deliveries.Select(delivery => new
        {
            delivery.DeliveryId,
            delivery.RelativePath,
            delivery.WrittenAtUtc,
            delivery.PayloadJson,
        }));
    }

    /// <summary>
    /// Manually trigger delivery of documents to this destination
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("{id}/deliver")]
    [ProducesResponseType(typeof(ManualDeliveryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ManualDelivery(
        [FromRoute] Guid id,
        [FromBody] ManualDeliveryRequest request,
        CancellationToken ct)
    {
        var tenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var destination = await _repository.GetByIdAsync(id, tenantId, ct);

        if (destination == null)
        {
            return NotFound();
        }

        if (SimpleIntegrationTrialService.IsLocalInbox(destination.ConfigurationJson))
        {
            var delivered = await _trial.DeliverToLocalInboxAsync(id, request.DocumentIds.ToArray(), ct);
            return Ok(new ManualDeliveryResponse
            {
                DeliveryJobId = delivered.DeliveryJobId,
                Status = "Delivered",
                DocumentCount = delivered.DeliveredCount,
                Message = $"Wrote {delivered.DeliveredCount} envelope(s) to the local webhook inbox. No outbound call was made.",
            });
        }

        _logger.LogInformation("Manual delivery triggered for destination {DestinationId} with {DocumentCount} documents",
            id, request.DocumentIds.Count());

        return Ok(new ManualDeliveryResponse
        {
            DeliveryJobId = Guid.NewGuid(),
            Status = "NotImplemented",
            DocumentCount = request.DocumentIds.Count(),
            Message = "External delivery is not enabled. Create the destination with {\"mode\":\"local-inbox\"} to try delivery without a network change.",
        });
    }

    /// <summary>
    /// Get supported destination types
    /// </summary>
    [HttpGet("supported-types")]
    [ProducesResponseType(typeof(IEnumerable<object>), StatusCodes.Status200OK)]
    public IActionResult GetSupportedTypes()
    {
        var types = Enum.GetValues(typeof(IntegrationDestinationType))
            .Cast<IntegrationDestinationType>()
            .Select(t => new { id = (int)t, name = t.ToString() })
            .ToList();

        return Ok(types);
    }

    /// <summary>
    /// Get supported delivery modes
    /// </summary>
    [HttpGet("supported-delivery-modes")]
    [ProducesResponseType(typeof(IEnumerable<object>), StatusCodes.Status200OK)]
    public IActionResult GetSupportedDeliveryModes()
    {
        var modes = Enum.GetValues(typeof(DeliveryMode))
            .Cast<DeliveryMode>()
            .Select(m => new { id = (int)m, name = m.ToString() })
            .ToList();

        return Ok(modes);
    }

    private static IntegrationDestinationResponse MapToResponse(IntegrationDestination destination)
    {
        var (configurationJson, savedSecrets) = BoldIdp.Application.Integrations.SavedSecrets.Hide(destination.ConfigurationJson);
        return new IntegrationDestinationResponse
        {
            Id = destination.Id,
            Name = destination.Name,
            DestinationType = destination.DestinationType.ToString(),
            Status = destination.Status.ToString(),
            AuthMethod = destination.AuthMethod.ToString(),
            CredentialRef = destination.CredentialRef.ToString(),
            ConfigurationJson = configurationJson,
            SavedSecrets = savedSecrets,
            DeliveryMode = destination.DeliveryMode.ToString(),
            LastTestResult = destination.LastTestResult.ToString(),
            LastTestedAtUtc = destination.LastTestedAtUtc,
            LastDeliveryAtUtc = destination.LastDeliveryAtUtc,
            TotalDocumentsDelivered = destination.TotalDocumentsDelivered,
            TotalDeliveryFailures = destination.TotalDeliveryFailures,
            IsEnabled = destination.IsEnabled,
            CreatedAtUtc = destination.CreatedAtUtc,
            UpdatedAtUtc = destination.UpdatedAtUtc,
            Version = destination.Version,
        };
    }
}
