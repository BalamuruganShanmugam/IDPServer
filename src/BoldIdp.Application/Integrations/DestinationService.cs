using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.Exports;
using BoldIdp.Domain.Integrations;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Integrations;

public enum DestinationRefusal
{
    NotFound,
    Invalid,
    Conflict
}

/// <summary>The host key an SFTP server showed. Both are null when the check failed for another reason.</summary>
public sealed record SftpKeyFinding(string? HostKey, string? HostKeyStatus);

/// <summary>A destination request that cannot be done. The message is meant for the user.</summary>
public sealed class DestinationRequestException(DestinationRefusal refusal, string message, SftpKeyFinding? sftpKey = null) : Exception(message)
{
    public DestinationRefusal Refusal { get; } = refusal;

    /// <summary>Set when the check of an SFTP server failed.</summary>
    public SftpKeyFinding? SftpKey { get; } = sftpKey;
}

/// <summary>
/// Where approved documents go to: the rules for creating, changing, testing and deleting destinations. Used by the server and by
/// BoldIdp.Hosting, so both apply the same rules. Every method throws <see cref="DestinationRequestException"/> when it refuses.
/// </summary>
public sealed class DestinationService
{
    private const string ChangedByAnother = "Someone else changed this destination. Reload it, then make your change again.";

    /// <summary>The ID the organisation's destinations are stored under, never one named in the request.</summary>
    private static readonly Guid StorageTenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly IIntegrationDestinationRepository _repository;
    private readonly ISimpleIntegrationTrialService _trial;
    private readonly DestinationOperationsService _operations;
    private readonly DestinationRemovalService _removal;
    private readonly IExportJobRepository _exports;
    private readonly ILogger _logger;

    public DestinationService(
        IIntegrationDestinationRepository repository,
        ISimpleIntegrationTrialService trial,
        DestinationOperationsService operations,
        DestinationRemovalService removal,
        IExportJobRepository exports,
        ILoggerFactory loggers)
    {
        _repository = repository;
        _trial = trial;
        _operations = operations;
        _removal = removal;
        _exports = exports;
        // The name these messages, among them the "Audit:" ones, always had: log settings and log searches use it.
        _logger = loggers.CreateLogger("BoldIdp.Api.Controllers.IntegrationDestinationsController");
    }

    /// <summary>All destinations.</summary>
    public async Task<IReadOnlyList<IntegrationDestinationResponse>> ListAsync(CancellationToken ct = default)
    {
        var destinations = await _repository.GetAllByTenantAsync(StorageTenantId, ct);
        var responses = destinations.Select(ToResponse).ToList();

        return responses;
    }

    /// <summary>The destinations of one type.</summary>
    public async Task<IReadOnlyList<IntegrationDestinationResponse>> ListByTypeAsync(string destinationType, CancellationToken ct = default)
    {
        if (!Enum.TryParse<IntegrationDestinationType>(destinationType, true, out var type))
        {
            throw Invalid("Invalid destination type");
        }

        var destinations = await _repository.GetByTypeAsync(StorageTenantId, type, ct);
        var responses = destinations.Select(ToResponse).ToList();

        return responses;
    }

    /// <summary>One destination.</summary>
    public async Task<IntegrationDestinationResponse> GetAsync(Guid id, CancellationToken ct = default)
    {
        var destination = await _repository.GetByIdAsync(id, StorageTenantId, ct);

        if (destination == null)
        {
            throw NotFound();
        }

        return ToResponse(destination);
    }

    /// <summary>Checks the settings, tries the connection where the type needs it, and saves the destination.</summary>
    public async Task<IntegrationDestinationResponse> CreateAsync(CreateIntegrationDestinationRequest request, string user, CancellationToken ct = default)
    {
        // Validation
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw Invalid("Name is required");
        }

        if (!Enum.TryParse<IntegrationDestinationType>(request.DestinationType, true, out var destType))
        {
            throw Invalid("Invalid destination type");
        }

        if (!Enum.TryParse<AuthenticationMethod>(request.AuthMethod, true, out var authMethod))
        {
            throw Invalid("Invalid authentication method");
        }

        if (!Enum.TryParse<CredentialReference>(request.CredentialRef, true, out var credRef))
        {
            throw Invalid("Invalid credential reference");
        }

        if (!Enum.TryParse<DeliveryMode>(request.DeliveryMode, true, out var deliveryMode))
        {
            throw Invalid("Invalid delivery mode");
        }

        // Check for duplicate name
        if (await _repository.NameExistsAsync(request.Name, StorageTenantId, null, ct))
        {
            throw Conflict("A destination with this name already exists");
        }

        // Security: never allow inline credentials
        if (credRef == CredentialReference.Inline)
        {
            throw Invalid("Inline credentials are not allowed. Use EnvironmentVariable or SecretStore.");
        }

        if (destType == IntegrationDestinationType.SqlDatabase && await TableClashAsync(null, request.ConfigurationJson, ct) is { } createClash)
        {
            throw Conflict(createClash);
        }

        if (destType == IntegrationDestinationType.SqlDatabase && request.DatabaseChanges is { Count: > 0 } createChanges)
        {
            var applied = await _operations.ApplyDatabaseChangesAsync(DefaultTenant.IntegrationsId, request.ConfigurationJson, createChanges, ct);
            if (!applied.Success) throw Invalid(applied.Message);
        }

        if (destType == IntegrationDestinationType.RESTWebhook && !LocalInbox.IsConfigured(request.ConfigurationJson))
        {
            var reachable = await _operations.TestAsync(DefaultTenant.IntegrationsId, destType, request.ConfigurationJson, ct);
            if (!reachable.Success) throw Invalid(reachable.Message);
        }

        if (destType == IntegrationDestinationType.SFTP)
        {
            var folder = await _operations.EnsureSftpFolderAsync(DefaultTenant.IntegrationsId, request.ConfigurationJson, ct);
            if (!folder.Success) throw new DestinationRequestException(DestinationRefusal.Invalid, folder.Message, new SftpKeyFinding(folder.HostKey, folder.HostKeyProblem?.ToString()));
            if (folder.Message.Contains("was created", StringComparison.Ordinal))
                _logger.LogInformation("Audit: SFTP destination folder created for new destination {Name}: {Message}", request.Name, folder.Message);
        }

        var destination = new IntegrationDestination
        {
            TenantId = StorageTenantId,
            Name = request.Name,
            DestinationType = destType,
            AuthMethod = authMethod,
            CredentialRef = credRef,
            CredentialPath = request.CredentialPath,
            ConfigurationJson = request.ConfigurationJson,
            DeliveryMode = deliveryMode,
            Notes = request.Notes ?? string.Empty,
            Status = IntegrationConfigStatus.Draft,
            CreatedBy = user,
            UpdatedBy = user,
        };

        var created = await _repository.CreateAsync(destination, ct);
        _logger.LogInformation("Created integration destination {DestinationId} ({Name}) for tenant {TenantId}", created.Id, created.Name, StorageTenantId);

        return ToResponse(created);
    }

    /// <summary>Changes a destination. What is not given stays; a secret sent blank keeps its saved value.</summary>
    public async Task<IntegrationDestinationResponse> UpdateAsync(Guid id, UpdateIntegrationDestinationRequest request, string user, CancellationToken ct = default)
    {
        var destination = await _repository.GetByIdAsync(id, StorageTenantId, ct);

        if (destination == null)
        {
            throw NotFound();
        }

        // Checked before anything is changed: the save may rename columns in the customer's database.
        if (destination.Version != request.Version) throw Conflict(ChangedByAnother);

        var previousConfiguration = destination.ConfigurationJson;
        var sameSftpServer = false;

        // Apply updates
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            if (request.Name != destination.Name && await _repository.NameExistsAsync(request.Name, StorageTenantId, id, ct))
            {
                throw Conflict("A destination with this name already exists");
            }
            destination.Name = request.Name;
        }

        if (!string.IsNullOrWhiteSpace(request.ConfigurationJson))
        {
            var (kept, again) = SavedSecrets.Keep(request.ConfigurationJson, destination.ConfigurationJson, request.SecretsEnteredAgain);
            if (again is not null) throw Invalid(again);
            // The saved host key stays unless the server changed; then a person accepts the new server's key.
            (destination.ConfigurationJson, sameSftpServer) = destination.DestinationType == IntegrationDestinationType.SFTP
                ? SftpHostKeys.KeepSaved(kept, previousConfiguration) : (kept, false);
        }

        if (!string.IsNullOrWhiteSpace(request.CredentialPath))
        {
            destination.CredentialPath = request.CredentialPath;
        }

        if (!string.IsNullOrWhiteSpace(request.DeliveryMode))
        {
            if (!Enum.TryParse<DeliveryMode>(request.DeliveryMode, true, out var mode))
            {
                throw Invalid("Invalid delivery mode");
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
            && await TableClashAsync(destination.Id, destination.ConfigurationJson, ct) is { } clash)
        {
            throw Conflict(clash);
        }

        // Renames and "let Bold IDP manage this table" run against the connection being saved, before the new mapping is stored, so the
        // mapping never names a column the table does not have yet. They are safe to repeat if the save below fails.
        // No export writes to the tables meanwhile: from the rename until the exports on their way know the new names.
        var changes = destination.DestinationType == IntegrationDestinationType.SqlDatabase ? request.DatabaseChanges ?? [] : [];
        await using var tables = changes.Count > 0 ? await _operations.HoldTablesAsync(DefaultTenant.IntegrationsId, destination.ConfigurationJson, alone: true, ct) : null;
        if (tables?.Problem is { } problem) throw Invalid(problem);
        if (changes.Count > 0)
        {
            var applied = await _operations.ApplyDatabaseChangesAsync(DefaultTenant.IntegrationsId, destination.ConfigurationJson, changes, ct);
            if (!applied.Success) throw Invalid(applied.Message);
        }

        if (destination.DestinationType == IntegrationDestinationType.RESTWebhook && !string.IsNullOrWhiteSpace(request.ConfigurationJson)
            && !LocalInbox.IsConfigured(destination.ConfigurationJson))
        {
            var reachable = await _operations.TestAsync(DefaultTenant.IntegrationsId, destination.DestinationType, destination.ConfigurationJson, ct);
            if (!reachable.Success) throw Invalid(reachable.Message);
        }

        if (destination.DestinationType == IntegrationDestinationType.SFTP && !string.IsNullOrWhiteSpace(request.ConfigurationJson))
        {
            var folder = await _operations.EnsureSftpFolderAsync(DefaultTenant.IntegrationsId, destination.ConfigurationJson, ct, recordFirstHostKey: sameSftpServer);
            if (!folder.Success) throw new DestinationRequestException(DestinationRefusal.Invalid, folder.Message, new SftpKeyFinding(folder.HostKey, folder.HostKeyProblem?.ToString()));
            if (folder.HostKey is { } seen && !SftpHostKeys.HasKey(destination.ConfigurationJson))
                destination.ConfigurationJson = SftpHostKeys.Record(destination.ConfigurationJson, seen);
            if (folder.Message.Contains("was created", StringComparison.Ordinal))
                _logger.LogInformation("Audit: SFTP destination folder created for destination {DestinationId}: {Message}", destination.Id, folder.Message);
        }

        destination.UpdatedBy = user;
        destination.Version = request.Version;

        IntegrationDestination updated;
        try
        {
            updated = await _repository.UpdateAsync(destination, ct);
        }
        catch (DestinationChangedException)
        {
            throw Conflict(ChangedByAnother);
        }

        _logger.LogInformation("Updated integration destination {DestinationId}", updated.Id);
        if (updated.DestinationType == IntegrationDestinationType.SFTP && SftpHostKeys.Describe(previousConfiguration, updated.ConfigurationJson) is { } keyChange)
            _logger.LogInformation("Audit: {UserName} saved SFTP destination {DestinationId}: {HostKeyChange}", updated.UpdatedBy, updated.Id, keyChange);
        await ExportMappingSnapshot.FollowRenamesAsync(_exports, updated.Id.ToString(), updated.DestinationType, previousConfiguration, changes, ct);
        // A mapping corrected by hand reaches the exports that failed for good, so Retry can deliver them.
        await ExportMappingSnapshot.CorrectFailedAsync(_exports, updated.Id.ToString(), updated.DestinationType, previousConfiguration, updated.ConfigurationJson, ct);

        return ToResponse(updated);
    }

    /// <summary>How many exports wait for this destination and would stop if it were deleted.</summary>
    public async Task<int> CountWaitingExportsAsync(Guid id, CancellationToken ct = default)
    {
        if (await _repository.GetByIdAsync(id, StorageTenantId, ct) is null)
        {
            throw NotFound();
        }

        return await _removal.CountWaitingAsync(id, ct);
    }

    /// <summary>Deletes the destination. Exports that wait for it stop.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var destination = await _repository.GetByIdAsync(id, StorageTenantId, ct);

        if (destination == null)
        {
            throw NotFound();
        }

        var stopped = await _removal.DeleteAsync(id, ct);
        _logger.LogInformation("Deleted integration destination {DestinationId}; {StoppedExports} waiting exports stopped", id, stopped);
    }

    /// <summary>Tests the connection of a saved destination.</summary>
    public async Task<TestIntegrationDestinationResponse> TestAsync(Guid id, TestIntegrationDestinationRequest? request, CancellationToken ct = default)
    {
        var destination = await _repository.GetByIdAsync(id, StorageTenantId, ct);

        if (destination == null)
        {
            throw NotFound();
        }

        if (LocalInbox.IsConfigured(destination.ConfigurationJson))
        {
            var result = await _trial.TestLocalInboxAsync(id, ct);
            return new TestIntegrationDestinationResponse
            {
                Result = result.Success ? ConnectionTestResult.Success.ToString() : ConnectionTestResult.FailedUnknown.ToString(),
                Message = result.Message,
                ErrorDetails = null,
                TestedAtUtc = DateTimeOffset.UtcNow,
            };
        }

        _logger.LogInformation("Testing connection to destination {DestinationId} ({DestinationType})", id, destination.DestinationType);
        var (configJson, again) = string.IsNullOrWhiteSpace(request?.OverrideConfigurationJson) ? (destination.ConfigurationJson, null) : SavedSecrets.Keep(request.OverrideConfigurationJson, destination.ConfigurationJson);
        if (again is not null) throw Invalid(again);
        var asSaved = string.IsNullOrWhiteSpace(request?.OverrideConfigurationJson);
        var outcome = await _operations.TestAsync(DefaultTenant.IntegrationsId, destination.DestinationType, configJson, ct, recordFirstHostKey: asSaved);
        if (asSaved && outcome is { HostKey: { } hostKey, HostKeyProblem: null })
            await ExportExecutor.RecordHostKeyAsync(_repository, id, StorageTenantId, hostKey, _logger, ct);
        return ToResponse(outcome);
    }

    /// <summary>Tests an unsaved destination configuration.</summary>
    public async Task<TestIntegrationDestinationResponse> TestUnsavedAsync(AdHocDestinationRequest request, CancellationToken ct = default)
    {
        if (!TryParseType(request.DestinationType, out var type)) throw Invalid("Unknown destination type.");
        var (config, again) = await WithSavedSecretsAsync(request, ct);
        if (again is not null) throw Invalid(again);
        return ToResponse(await _operations.TestAsync(DefaultTenant.IntegrationsId, type, config, ct));
    }

    /// <summary>Sends one sample document to an unsaved destination configuration.</summary>
    public async Task<TestIntegrationDestinationResponse> SendSampleAsync(AdHocDestinationRequest request, CancellationToken ct = default)
    {
        if (!TryParseType(request.DestinationType, out var type)) throw Invalid("Unknown destination type.");
        var (config, again) = await WithSavedSecretsAsync(request, ct);
        if (again is not null) throw Invalid(again);
        return ToResponse(await _operations.SampleAsync(DefaultTenant.IntegrationsId, type, config, ct, request.SamplePayloadJson, request.SchemaName));
    }

    /// <summary>The columns of an existing database table.</summary>
    public async Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(AdHocDestinationRequest request, CancellationToken ct = default)
    {
        var (config, again) = await WithSavedSecretsAsync(request, ct);
        if (again is not null) throw Invalid(again);
        try
        {
            var columns = await _operations.DiscoverColumnsAsync(DefaultTenant.IntegrationsId, config, ct);
            return columns;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Column discovery failed");
            throw Invalid(ex is ArgumentException or InvalidOperationException ? ex.Message : "Could not read the table. Check the connection and table name.");
        }
    }

    /// <summary>The tables of the connection's database schema, with whether Bold IDP manages each.</summary>
    public async Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(AdHocDestinationRequest request, CancellationToken ct = default)
    {
        var (config, again) = await WithSavedSecretsAsync(request, ct);
        if (again is not null) throw Invalid(again);
        try
        {
            return await _operations.ListTablesAsync(DefaultTenant.IntegrationsId, config, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Listing tables failed");
            throw Invalid(ex is ArgumentException ? ex.Message : "Could not list the tables. Check the connection.");
        }
    }

    /// <summary>The state of one schema's tables: whether each exists, whether Bold IDP manages it, and its columns.</summary>
    public async Task<DestinationOperationsService.DatabaseInspection> InspectTablesAsync(AdHocDestinationRequest request, CancellationToken ct = default)
    {
        var (config, again) = await WithSavedSecretsAsync(request, ct);
        if (again is not null) throw Invalid(again);
        try
        {
            return await _operations.InspectAsync(DefaultTenant.IntegrationsId, config, request.SchemaName, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Table inspection failed");
            throw Invalid(ex is ArgumentException or InvalidOperationException ? ex.Message : "Could not read the table. Check the connection and table name.");
        }
    }

    /// <summary>What the local webhook inbox received.</summary>
    public async Task<IReadOnlyList<LocalInboxDelivery>> ListInboxAsync(Guid id, CancellationToken ct = default)
    {
        var destination = await _repository.GetByIdAsync(id, StorageTenantId, ct);
        if (destination == null)
        {
            throw NotFound();
        }

        if (!LocalInbox.IsConfigured(destination.ConfigurationJson))
        {
            throw Invalid("Inbox listing is only available when configuration.mode is local-inbox.");
        }

        return await _trial.ListInboxAsync(id, ct);
    }

    /// <summary>Delivers documents to a local webhook inbox now.</summary>
    public async Task<ManualDeliveryResponse> DeliverAsync(Guid id, ManualDeliveryRequest request, CancellationToken ct = default)
    {
        var destination = await _repository.GetByIdAsync(id, StorageTenantId, ct);

        if (destination == null)
        {
            throw NotFound();
        }

        if (LocalInbox.IsConfigured(destination.ConfigurationJson))
        {
            var delivered = await _trial.DeliverToLocalInboxAsync(id, request.DocumentIds.ToArray(), ct);
            return new ManualDeliveryResponse
            {
                DeliveryJobId = delivered.DeliveryJobId,
                Status = "Delivered",
                DocumentCount = delivered.DeliveredCount,
                Message = $"Wrote {delivered.DeliveredCount} envelope(s) to the local webhook inbox. No outbound call was made.",
            };
        }

        _logger.LogInformation("Manual delivery triggered for destination {DestinationId} with {DocumentCount} documents",
            id, request.DocumentIds.Count());

        return new ManualDeliveryResponse
        {
            DeliveryJobId = Guid.NewGuid(),
            Status = "NotImplemented",
            DocumentCount = request.DocumentIds.Count(),
            Message = "External delivery is not enabled. Create the destination with {\"mode\":\"local-inbox\"} to try delivery without a network change.",
        };
    }

    /// <summary>Another database destination that already writes one of the tables of this configuration, as a message; or null.</summary>
    private async Task<string?> TableClashAsync(Guid? self, string configurationJson, CancellationToken ct)
    {
        var others = (await _repository.GetAllByTenantAsync(StorageTenantId, ct))
            .Where(d => d.DestinationType == IntegrationDestinationType.SqlDatabase && d.Id != self)
            .Select(d => (d.Name, d.ConfigurationJson));
        return DestinationOperationsService.TableClash(configurationJson, others);
    }

    /// <summary>The configuration to try: for a saved destination, the secrets left blank are the saved ones, unless its address changed.</summary>
    private async Task<(string ConfigurationJson, string? Error)> WithSavedSecretsAsync(AdHocDestinationRequest request, CancellationToken ct)
    {
        if (request.DestinationId is not { } id) return (request.ConfigurationJson, null);
        var saved = await _repository.GetByIdAsync(id, StorageTenantId, ct);
        return SavedSecrets.Keep(request.ConfigurationJson, saved?.ConfigurationJson, request.SecretsEnteredAgain);
    }

    private static bool TryParseType(string value, out IntegrationDestinationType type) =>
        Enum.TryParse(value, true, out type) && Enum.IsDefined(type);

    private static TestIntegrationDestinationResponse ToResponse(DestinationOperationResult r) => new()
    {
        Result = r.Success ? ConnectionTestResult.Success.ToString() : ConnectionTestResult.FailedConnectivity.ToString(),
        Message = r.Message,
        HostKey = r.HostKey,
        HostKeyStatus = r.HostKeyProblem?.ToString(),
        TestedAtUtc = DateTimeOffset.UtcNow,
    };

    private static IntegrationDestinationResponse ToResponse(IntegrationDestination destination)
    {
        var (configurationJson, savedSecrets) = SavedSecrets.Hide(destination.ConfigurationJson);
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

    private static DestinationRequestException Invalid(string message) => new(DestinationRefusal.Invalid, message);

    private static DestinationRequestException Conflict(string message) => new(DestinationRefusal.Conflict, message);

    private static DestinationRequestException NotFound() => new(DestinationRefusal.NotFound, "The destination was not found.");
}
