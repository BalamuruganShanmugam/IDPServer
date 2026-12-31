using System.Text.Json;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.Integrations;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Integrations;

public enum SourceRefusal
{
    NotFound,
    Invalid,
    Conflict,
    MailboxUnreachable
}

/// <summary>A source request that cannot be done. The message is meant for the user.</summary>
public sealed class SourceRequestException(SourceRefusal refusal, string message, string? field = null, IReadOnlyList<string>? errors = null, Exception? inner = null) : Exception(message, inner)
{
    public SourceRefusal Refusal { get; } = refusal;

    /// <summary>The wrong setting, when it is known.</summary>
    public string? Field { get; } = field;

    /// <summary>Everything that is wrong with the email settings.</summary>
    public IReadOnlyList<string>? Errors { get; } = errors;
}

/// <summary>
/// The sources of the earlier design (<c>/integrations/sources</c> and <c>/integrations/email</c>). Used by the server and by
/// BoldIdp.Hosting, so both apply the same rules. Every method throws <see cref="SourceRequestException"/> when it refuses.
/// </summary>
public sealed class IntegrationSourceService
{
    private static readonly Guid TenantId = EmailIntakeConstants.IntegrationTenantId;

    private readonly IIntegrationSourceRepository _repository;
    private readonly IMailboxReader _mailboxReader;
    private readonly IEmailIntakeRunStore _runs;
    private readonly ILogger _logger;
    private readonly ILogger _emailLogger;

    public IntegrationSourceService(IIntegrationSourceRepository repository, IMailboxReader mailboxReader, IEmailIntakeRunStore runs, ILoggerFactory loggers)
    {
        _repository = repository;
        _mailboxReader = mailboxReader;
        _runs = runs;
        // The names these messages always had: log settings and log searches use them.
        _logger = loggers.CreateLogger("BoldIdp.Api.Controllers.IntegrationSourcesController");
        _emailLogger = loggers.CreateLogger("BoldIdp.Api.Controllers.EmailIntakeController");
    }

    /// <summary>All sources.</summary>
    public async Task<IReadOnlyList<IntegrationSourceResponse>> ListAsync(CancellationToken ct = default) =>
        (await _repository.GetAllByTenantAsync(TenantId, ct)).Select(ToResponse).ToList();

    /// <summary>The sources of one type.</summary>
    public async Task<IReadOnlyList<IntegrationSourceResponse>> ListByTypeAsync(string sourceType, CancellationToken ct = default) =>
        Enum.TryParse<IntegrationSourceType>(sourceType, true, out var type)
            ? (await _repository.GetByTypeAsync(TenantId, type, ct)).Select(ToResponse).ToList()
            : throw Invalid("Invalid source type");

    /// <summary>One source.</summary>
    public async Task<IntegrationSourceResponse> GetAsync(Guid id, CancellationToken ct = default) => ToResponse(await FindAsync(id, ct));

    /// <summary>Adds a source. Its secret must be outside the configuration.</summary>
    public async Task<IntegrationSourceResponse> CreateAsync(CreateIntegrationSourceRequest request, string userName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) throw Invalid("Name is required");
        if (!Enum.TryParse<IntegrationSourceType>(request.SourceType, true, out var sourceType)) throw Invalid("Invalid source type");
        if (!Enum.TryParse<AuthenticationMethod>(request.AuthMethod, true, out var authMethod)) throw Invalid("Invalid authentication method");
        if (!Enum.TryParse<CredentialReference>(request.CredentialRef, true, out var credRef)) throw Invalid("Invalid credential reference");
        if (await _repository.NameExistsAsync(request.Name, TenantId, null, ct)) throw NameTaken();

        // Security: never allow inline credentials in production
        if (credRef == CredentialReference.Inline) throw Invalid("Inline credentials are not allowed. Use EnvironmentVariable or SecretStore.");
        CheckConfiguration(sourceType, request.ConfigurationJson);

        var source = new IntegrationSource
        {
            TenantId = TenantId,
            Name = request.Name,
            SourceType = sourceType,
            AuthMethod = authMethod,
            CredentialRef = credRef,
            CredentialPath = request.CredentialPath,
            ConfigurationJson = request.ConfigurationJson,
            Notes = request.Notes ?? string.Empty,
            Status = IntegrationConfigStatus.Draft,
            CreatedBy = userName,
            UpdatedBy = userName,
        };

        var created = await _repository.CreateAsync(source, ct);
        _logger.LogInformation("Created integration source {SourceId} ({Name}) for tenant {TenantId}", created.Id, created.Name, TenantId);
        return ToResponse(created);
    }

    /// <summary>Changes a source. What is not given stays.</summary>
    public async Task<IntegrationSourceResponse> UpdateAsync(Guid id, UpdateIntegrationSourceRequest request, string userName, CancellationToken ct = default)
    {
        var source = await FindAsync(id, ct);
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            if (request.Name != source.Name && await _repository.NameExistsAsync(request.Name, TenantId, id, ct)) throw NameTaken();
            source.Name = request.Name;
        }

        if (!string.IsNullOrWhiteSpace(request.ConfigurationJson))
        {
            CheckConfiguration(source.SourceType, request.ConfigurationJson);
            var (kept, again) = SavedSecrets.Keep(request.ConfigurationJson, source.ConfigurationJson, request.SecretsEnteredAgain);
            if (again is not null) throw Invalid(again);
            source.ConfigurationJson = kept;
        }

        if (!string.IsNullOrWhiteSpace(request.CredentialPath)) source.CredentialPath = request.CredentialPath;
        if (request.Notes != null) source.Notes = request.Notes;
        if (request.IsEnabled.HasValue) source.IsEnabled = request.IsEnabled.Value;
        source.UpdatedBy = userName;
        source.Version = request.Version;

        var updated = await _repository.UpdateAsync(source, ct);
        _logger.LogInformation("Updated integration source {SourceId}", updated.Id);
        return ToResponse(updated);
    }

    /// <summary>Deletes a source.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await FindAsync(id, ct);
        await _repository.DeleteAsync(id, TenantId, ct);
        _logger.LogInformation("Deleted integration source {SourceId}", id);
    }

    /// <summary>Tests an email source. Other types have no test yet and answer "NotTested".</summary>
    public async Task<TestIntegrationSourceResponse> TestAsync(Guid id, TestIntegrationSourceRequest? request, string userName, CancellationToken ct = default)
    {
        var source = await FindAsync(id, ct);
        _logger.LogInformation("Testing connection to source {SourceId} ({SourceType})", id, source.SourceType);

        if (source.SourceType == IntegrationSourceType.Email)
        {
            var (configJson, again) = string.IsNullOrWhiteSpace(request?.OverrideConfigurationJson) ? (source.ConfigurationJson, null) : SavedSecrets.Keep(request.OverrideConfigurationJson, source.ConfigurationJson);
            if (again is not null) throw Invalid(again);
            var credentialPath = string.IsNullOrWhiteSpace(request?.OverrideCredentialPath) ? source.CredentialPath : request.OverrideCredentialPath;
            var emailConfig = EmailSourceConfig.TryParse(configJson) ?? throw Invalid("Invalid email configuration JSON", "configurationJson");

            var emailResult = await _mailboxReader.TestAsync(emailConfig, credentialPath, ct);
            source.LastTestResult = Enum.TryParse<ConnectionTestResult>(emailResult.Result, out var parsed) ? parsed : ConnectionTestResult.FailedUnknown;
            source.LastTestedAtUtc = DateTimeOffset.UtcNow;
            if (emailResult.Success && source.Status is (IntegrationConfigStatus.Draft or IntegrationConfigStatus.Configured))
            {
                source.Status = IntegrationConfigStatus.Tested;
            }

            source.UpdatedBy = userName;
            await _repository.UpdateAsync(source, ct);

            return new TestIntegrationSourceResponse
            {
                Result = source.LastTestResult.ToString(),
                Message = emailResult.Message,
                ErrorDetails = emailResult.Success ? null : string.Join(" ", emailResult.Checks.Where(check => !check.Passed).Select(check => $"{check.Name}: {check.Detail}")),
                TestedAtUtc = source.LastTestedAtUtc.Value,
            };
        }

        // TODO: Implement real connection test for the remaining source types
        return new TestIntegrationSourceResponse
        {
            Result = ConnectionTestResult.NotTested.ToString(),
            Message = $"Connection test for {source.SourceType} is not yet implemented. Placeholder only.",
            ErrorDetails = null,
            TestedAtUtc = DateTimeOffset.UtcNow,
        };
    }

    /// <summary>Signs in, opens the folders and counts matching emails; imports nothing.</summary>
    public Task<MailboxTestResult> TestMailboxAsync(EmailSourceConfig config, CancellationToken ct = default)
    {
        CheckEmailSettings(config.ValidateConnection());
        return _mailboxReader.TestAsync(config, null, ct);
    }

    /// <summary>The folders of a mailbox.</summary>
    public async Task<IReadOnlyList<MailboxFolder>> ListMailboxFoldersAsync(EmailSourceConfig config, CancellationToken ct = default)
    {
        CheckEmailSettings(config.ValidateConnection());
        try
        {
            return await _mailboxReader.ListFoldersAsync(config, null, ct);
        }
        catch (InvalidOperationException ex)
        {
            throw new SourceRequestException(SourceRefusal.Invalid, ex.Message, inner: ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _emailLogger.LogWarning(ex, "Could not list folders for mailbox {Mailbox}.", config.Mailbox);
            throw new SourceRequestException(SourceRefusal.MailboxUnreachable, "Could not read the mailbox folders. Run Test connection for details.", inner: ex);
        }
    }

    /// <summary>Turns an email source on. Every setting is checked first; the worker picks it up on its next pass.</summary>
    public async Task<EmailSourceStateResponse> ActivateEmailAsync(Guid id, string userName, CancellationToken ct = default)
    {
        var source = await FindEmailAsync(id, ct);
        var config = EmailSourceConfig.TryParse(source.ConfigurationJson) ?? throw Invalid("The saved configuration is not valid email settings.");
        CheckEmailSettings(config.Validate(source.CredentialPath));

        source.IsEnabled = true;
        source.Status = IntegrationConfigStatus.Active;
        source.UpdatedBy = userName;
        await _repository.UpdateAsync(source, ct);
        _runs.RequestRun(source.Id);

        _emailLogger.LogInformation("Email source {SourceId} turned on for mailbox {Mailbox}.", source.Id, config.Mailbox);
        return EmailSourceStateResponse.From(source);
    }

    /// <summary>Pauses an email source. Settings and history are kept.</summary>
    public async Task<EmailSourceStateResponse> PauseEmailAsync(Guid id, string userName, CancellationToken ct = default)
    {
        var source = await FindEmailAsync(id, ct);
        source.IsEnabled = false;
        source.Status = IntegrationConfigStatus.Disabled;
        source.UpdatedBy = userName;
        await _repository.UpdateAsync(source, ct);

        _emailLogger.LogInformation("Email source {SourceId} paused.", source.Id);
        return EmailSourceStateResponse.From(source);
    }

    /// <summary>Asks the worker to check the mailbox now. The result appears in <see cref="ListEmailRunsAsync"/>.</summary>
    public async Task RequestEmailRunAsync(Guid id, CancellationToken ct = default) => _runs.RequestRun((await FindEmailAsync(id, ct)).Id);

    /// <summary>The newest runs, each with one row per email.</summary>
    public async Task<IReadOnlyList<EmailIntakeRunDto>> ListEmailRunsAsync(Guid id, int limit, CancellationToken ct = default)
    {
        var source = await FindEmailAsync(id, ct);
        return (await _runs.GetRunsAsync(source.Id, Math.Clamp(limit, 1, 100), ct)).Select(EmailIntakeRunDto.From).ToList();
    }

    private async Task<IntegrationSource> FindAsync(Guid id, CancellationToken ct) => await _repository.GetByIdAsync(id, TenantId, ct) ?? throw NoSource();

    private async Task<IntegrationSource> FindEmailAsync(Guid id, CancellationToken ct) =>
        await _repository.GetByIdAsync(id, TenantId, ct) is { SourceType: IntegrationSourceType.Email } source ? source : throw NoSource();

    private static SourceRequestException NoSource() => new(SourceRefusal.NotFound, "The source was not found.");

    private static SourceRequestException Invalid(string message, string? field = null) => new(SourceRefusal.Invalid, message, field);

    private static SourceRequestException NameTaken() => new(SourceRefusal.Conflict, "A source with this name already exists");

    private static void CheckEmailSettings(IReadOnlyList<string> errors)
    {
        if (errors.Count > 0) throw new SourceRequestException(SourceRefusal.Invalid, "Invalid email settings", errors: errors);
    }

    private static void CheckConfiguration(IntegrationSourceType sourceType, string configurationJson)
    {
        if (sourceType == IntegrationSourceType.Email)
        {
            if (EmailSourceConfig.TryParse(configurationJson) is null) throw Invalid("Invalid email configuration JSON", "configurationJson");
            return;
        }

        if (sourceType != IntegrationSourceType.OneDrive && sourceType != IntegrationSourceType.SharePoint) return;

        try
        {
            using var document = JsonDocument.Parse(configurationJson);
            var root = document.RootElement;
            if (root.TryGetProperty("accountType", out var accountType) &&
                string.Equals(accountType.GetString(), "Personal", StringComparison.OrdinalIgnoreCase))
            {
                throw Invalid("accountType=Personal is not available in Phase 1.", "configuration.accountType");
            }

            if (root.TryGetProperty("authMode", out var authMode) &&
                string.Equals(authMode.GetString(), "Delegated", StringComparison.OrdinalIgnoreCase))
            {
                throw Invalid("authMode=Delegated is not available in Phase 1.", "configuration.authMode");
            }
        }
        catch (JsonException)
        {
            throw Invalid("Invalid configuration JSON", "configurationJson");
        }
    }

    private static IntegrationSourceResponse ToResponse(IntegrationSource source)
    {
        var (configurationJson, savedSecrets) = SavedSecrets.Hide(source.ConfigurationJson);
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
