using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Ai;
using BoldIdp.Domain.Integrations;

namespace BoldIdp.Application.Ai;

/// <summary>
/// Admin &gt; AI (requirements FR-1): read, save and test the tenant's AI connection. Settings live only here (UI and database);
/// nothing is read from appsettings or environment variables. AI can only be turned on, or kept on after a change to the
/// provider, URL, deployment, model or key, when the last connection test for exactly those values passed.
/// </summary>
public sealed class AiSettingsService
{
    /// <summary>The fixed request sent by Test connection: no customer data.</summary>
    public static readonly AiJsonRequest TestRequest = new(
        "You check that this connection works. Reply only with JSON that matches the schema, with ok set to true.",
        "Connection test.",
        "connection_test",
        """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"],"additionalProperties":false}""");

    private readonly IAiSettingsRepository _settings;
    private readonly IEnvironmentVariableRepository _variables;
    private readonly ISecretProtector _protector;
    private readonly ISecretResolver _resolver;
    private readonly IAiClient _client;
    private readonly AdminAuditLog _audit;
    private readonly ITenantProvider _tenant;
    private readonly TimeProvider _clock;

    public AiSettingsService(
        IAiSettingsRepository settings,
        IEnvironmentVariableRepository variables,
        ISecretProtector protector,
        ISecretResolver resolver,
        IAiClient client,
        AdminAuditLog audit,
        ITenantProvider tenant,
        TimeProvider clock)
    {
        _settings = settings;
        _variables = variables;
        _protector = protector;
        _resolver = resolver;
        _client = client;
        _audit = audit;
        _tenant = tenant;
        _clock = clock;
    }

    private Guid TenantId => _tenant.GetTenantId();

    public async Task<AiSettingsDto> GetAsync(CancellationToken cancellationToken = default)
    {
        var settings = await LoadAsync(cancellationToken);
        return ToDto(settings, CurrentFingerprint(settings));
    }

    public async Task<AiSettingsDto> SaveAsync(SaveAiSettingsRequest request, AdminActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var existing = await LoadAsync(cancellationToken);
        var candidate = await BuildAsync(request, existing, requireComplete: request.Enabled, cancellationToken);
        if (candidate.Errors.Count > 0)
        {
            throw new AiSettingsValidationException(candidate.Errors);
        }

        var fingerprint = Fingerprint(candidate.Settings, candidate.KeyIdentity!);
        if (request.Enabled && !(existing.LastTestSucceeded && existing.LastTestFingerprint == fingerprint))
        {
            throw new AiSettingsValidationException(new[] { new AiSettingsError("enabled", AiSettingsMessages.TestBeforeTurningOn) });
        }

        var (maskingMode, maskingErrors) = ReadMasking(request, existing);
        if (maskingErrors.Count > 0) throw new AiSettingsValidationException(maskingErrors);

        var keyChange = request.ClearApiKey ? "removed" : string.IsNullOrWhiteSpace(request.ApiKey) ? "unchanged" : "changed";
        var saved = candidate.Settings;
        saved.MaskingMode = maskingMode;
        saved.Enabled = request.Enabled;
        saved.LastTestedAtUtc = existing.LastTestedAtUtc;
        saved.LastTestSucceeded = existing.LastTestSucceeded;
        saved.LastTestMessage = existing.LastTestMessage;
        saved.LastTestFingerprint = existing.LastTestFingerprint;
        saved.UpdatedBy = actor.Name;
        saved.UpdatedAtUtc = _clock.GetUtcNow();
        await _settings.SaveAsync(saved, cancellationToken);

        await _audit.WriteAsync(AdminAuditActions.AiSettingsUpdated, actor, AiAuditTarget,
            $"AI: {(saved.Enabled ? "On" : "Off")}; Provider: {AiProviderPresets.For(saved.Provider).DisplayName}; Model: {saved.EffectiveModel}; API key: {keyChange}; Masking: {MaskingText(saved)}",
            cancellationToken);
        return ToDto(saved, fingerprint);
    }

    /// <summary>Tests the values in <paramref name="request"/> (saved or not). Validation problems throw; connection problems return a failed result.</summary>
    public async Task<AiConnectionTestResponse> TestAsync(SaveAiSettingsRequest request, AdminActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var existing = await LoadAsync(cancellationToken);
        var candidate = await BuildAsync(request, existing, requireComplete: true, cancellationToken);
        if (candidate.Errors.Count > 0)
        {
            throw new AiSettingsValidationException(candidate.Errors);
        }

        var response = await RunTestAsync(candidate, cancellationToken);
        existing.LastTestedAtUtc = _clock.GetUtcNow();
        existing.LastTestSucceeded = response.Success;
        existing.LastTestMessage = response.Message;
        existing.LastTestFingerprint = Fingerprint(candidate.Settings, candidate.KeyIdentity!);
        await _settings.SaveAsync(existing, cancellationToken);

        await _audit.WriteAsync(AdminAuditActions.AiConnectionTested, actor, AiAuditTarget,
            response.Success ? "Passed" : $"Failed: {response.Message}", cancellationToken);
        return response;
    }

    /// <summary>
    /// The models the provider offers, for the model dropdown, using the values in the request (saved or not) and the saved key when no
    /// new key is given. The model itself is not checked, and nothing is saved or audited: the list is read-only.
    /// </summary>
    public async Task<AiModelListResult> ListModelsAsync(SaveAiSettingsRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var existing = await LoadAsync(cancellationToken);
        var candidate = await BuildAsync(request, existing, requireComplete: true, cancellationToken);
        var errors = candidate.Errors.Where(e => e.Field != "model").ToList();
        if (errors.Count > 0)
        {
            throw new AiSettingsValidationException(errors);
        }

        if (candidate.Settings.Provider == AiProvider.AzureOpenAI)
        {
            return AiModelListResult.Fail("Azure uses your deployment name. Type it in Deployment; the model name is optional.");
        }

        var (connection, error) = await ResolveConnectionAsync(candidate.Settings, cancellationToken);
        if (connection is null)
        {
            return AiModelListResult.Fail(error!);
        }

        if (candidate.NewPlainKey is { } plain)
        {
            connection = connection with { ApiKey = plain };
        }

        return await _client.ListModelsAsync(connection, cancellationToken);
    }

    /// <summary>The connection to use for the tenant's saved settings, or null with the reason when the key cannot be read.</summary>
    public async Task<(AiConnection? Connection, string? Error)> ResolveConnectionAsync(TenantAiSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string key;
        try
        {
            key = settings.ApiKeyReference.Length > 0
                ? await _resolver.ResolveSecretAsync(settings.TenantId, settings.ApiKeyReference, cancellationToken)
                : settings.EncryptedApiKey.Length > 0 ? _protector.Unprotect(settings.EncryptedApiKey) : string.Empty;
        }
        catch (InvalidOperationException)
        {
            return (null, AiSettingsMessages.VariableNotFound(EnvironmentVariable.ParseReference(settings.ApiKeyReference) ?? settings.ApiKeyReference));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return (null, AiSettingsMessages.KeyNotReadable);
        }

        return (new AiConnection(settings.Provider, settings.BaseUrl, settings.DeploymentName, settings.EffectiveModel, key), null);
    }

    private static AuditTarget AiAuditTarget { get; } = new("AI Settings", null, "AI");

    /// <summary>The masking setting to save: the request's when given (On or Off), otherwise the saved one.</summary>
    private static (AiMaskingMode Mode, List<AiSettingsError> Errors) ReadMasking(SaveAiSettingsRequest request, TenantAiSettings existing)
    {
        var saved = existing.MaskingMode == AiMaskingMode.Off ? AiMaskingMode.Off : AiMaskingMode.On;
        if (request.Masking is null) return (saved, []);
        return request.Masking.Trim().ToLowerInvariant() switch
        {
            "on" => (AiMaskingMode.On, []),
            "off" => (AiMaskingMode.Off, []),
            _ => (saved, [new AiSettingsError("masking", AiSettingsMessages.InvalidMaskingMode)]),
        };
    }

    private static string MaskingText(TenantAiSettings s) => s.MaskingMode == AiMaskingMode.Off ? "Off" : "On (Sensitive fields)";

    private async Task<TenantAiSettings> LoadAsync(CancellationToken cancellationToken) =>
        await _settings.GetAsync(TenantId, cancellationToken) ?? TenantAiSettings.CreateDefault(TenantId);

    private async Task<AiConnectionTestResponse> RunTestAsync(Candidate candidate, CancellationToken cancellationToken)
    {
        var (connection, error) = await ResolveConnectionAsync(candidate.Settings, cancellationToken);
        if (connection is null)
        {
            return new AiConnectionTestResponse(false, error!);
        }

        if (candidate.NewPlainKey is { } plain)
        {
            connection = connection with { ApiKey = plain };
        }

        var result = await _client.CompleteJsonAsync(connection, TestRequest, cancellationToken);
        if (!result.Success)
        {
            return new AiConnectionTestResponse(false, result.Message);
        }

        return ReturnedOk(result.Json)
            ? new AiConnectionTestResponse(true, AiSettingsMessages.Connected(AiProviderPresets.For(connection.Provider).DisplayName, connection.Model))
            : new AiConnectionTestResponse(false, "The model did not return the expected JSON.");
    }

    private static bool ReturnedOk(string? json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json ?? string.Empty);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private sealed record Candidate(TenantAiSettings Settings, string? NewPlainKey, string? KeyIdentity, IReadOnlyList<AiSettingsError> Errors);

    /// <summary>Builds the settings the request describes, on top of the saved ones (for the key), and checks them.</summary>
    private async Task<Candidate> BuildAsync(SaveAiSettingsRequest request, TenantAiSettings existing, bool requireComplete, CancellationToken cancellationToken)
    {
        var errors = new List<AiSettingsError>();
        if (!AiProviderPresets.TryParse(request.Provider, out var provider))
        {
            errors.Add(new("provider", AiSettingsMessages.ChooseProvider));
            return new Candidate(existing, null, null, errors);
        }

        var preset = AiProviderPresets.For(provider);
        if (!preset.Available)
        {
            errors.Add(new("provider", AiSettingsMessages.ProviderNotAvailable));
        }

        var settings = new TenantAiSettings
        {
            TenantId = TenantId,
            Provider = provider,
            BaseUrl = preset.BaseUrlEditable ? (request.BaseUrl ?? string.Empty).Trim() : preset.DefaultBaseUrl,
            DeploymentName = preset.RequiresDeployment ? (request.DeploymentName ?? string.Empty).Trim() : string.Empty,
            Model = (request.Model ?? string.Empty).Trim(),
            EncryptedApiKey = request.ClearApiKey ? string.Empty : existing.EncryptedApiKey,
            ApiKeyReference = request.ClearApiKey ? string.Empty : existing.ApiKeyReference,
        };

        if (settings.Model.Length == 0)
        {
            // Azure routes by deployment, so its model name is optional (the deployment name is sent instead).
            if (requireComplete && !preset.RequiresDeployment) errors.Add(new("model", AiSettingsMessages.EnterModel));
        }
        else if (settings.Model.Length > TenantAiSettings.MaxModelLength || settings.Model.Any(char.IsWhiteSpace))
        {
            errors.Add(new("model", AiSettingsMessages.InvalidModel));
        }

        if (preset.BaseUrlEditable)
        {
            if (settings.BaseUrl.Length == 0)
            {
                if (requireComplete) errors.Add(new("baseUrl", AiSettingsMessages.EnterServerUrl));
            }
            else if (!IsValidBaseUrl(settings.BaseUrl, allowHttp: provider == AiProvider.Custom))
            {
                errors.Add(new("baseUrl", AiSettingsMessages.InvalidServerUrl));
            }
        }

        if (preset.RequiresDeployment && settings.DeploymentName.Length == 0 && requireComplete)
        {
            errors.Add(new("deploymentName", AiSettingsMessages.EnterDeployment));
        }
        else if (settings.DeploymentName.Length > TenantAiSettings.MaxDeploymentLength || settings.DeploymentName.Any(char.IsWhiteSpace))
        {
            errors.Add(new("deploymentName", AiSettingsMessages.EnterDeployment));
        }

        string? newPlainKey = null;
        var key = request.ClearApiKey ? null : request.ApiKey?.Trim();
        if (!string.IsNullOrEmpty(key))
        {
            if (key.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
            {
                var name = EnvironmentVariable.ParseReference(key);
                if (name is null)
                {
                    errors.Add(new("apiKey", AiSettingsMessages.InvalidKeyReference));
                }
                else
                {
                    settings.ApiKeyReference = key;
                    settings.EncryptedApiKey = string.Empty;
                }
            }
            else
            {
                newPlainKey = key;
                settings.EncryptedApiKey = _protector.Protect(key);
                settings.ApiKeyReference = string.Empty;
            }
        }

        if (settings.ApiKeyReference.Length > 0 && EnvironmentVariable.ParseReference(settings.ApiKeyReference) is { } variable
            && await _variables.GetByNameAsync(variable, TenantId, cancellationToken) is null)
        {
            errors.Add(new("apiKey", AiSettingsMessages.VariableNotFound(variable)));
        }

        if (preset.RequiresApiKey && !settings.HasApiKey && requireComplete)
        {
            errors.Add(new("apiKey", AiSettingsMessages.EnterApiKey));
        }

        string? keyIdentity = null;
        if (errors.Count == 0)
        {
            keyIdentity = KeyIdentity(settings, newPlainKey, out var unreadable);
            if (unreadable)
            {
                errors.Add(new("apiKey", AiSettingsMessages.KeyNotReadable));
            }
        }

        return new Candidate(settings, newPlainKey, keyIdentity, errors);
    }

    private static bool IsValidBaseUrl(string url, bool allowHttp) =>
        url.Length <= TenantAiSettings.MaxBaseUrlLength
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp))
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) && string.IsNullOrEmpty(uri.UserInfo);

    /// <summary>What identifies the key in the fingerprint: the reference text, or a hash of the key. Never the key itself.</summary>
    private string KeyIdentity(TenantAiSettings settings, string? newPlainKey, out bool unreadable)
    {
        unreadable = false;
        if (settings.ApiKeyReference.Length > 0) return "ref:" + settings.ApiKeyReference;
        if (newPlainKey is not null) return "key:" + Sha256(newPlainKey);
        if (settings.EncryptedApiKey.Length == 0) return "none";
        try
        {
            return "key:" + Sha256(_protector.Unprotect(settings.EncryptedApiKey));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            unreadable = true;
            return "unreadable";
        }
    }

    private string? CurrentFingerprint(TenantAiSettings settings)
    {
        var identity = KeyIdentity(settings, null, out var unreadable);
        return unreadable ? null : Fingerprint(settings, identity);
    }

    /// <summary>Hash of everything a connection test depends on. Two settings with the same fingerprint connect the same way.</summary>
    public static string Fingerprint(TenantAiSettings settings, string keyIdentity) =>
        Sha256(string.Join('\n', settings.Provider.ToString(), settings.BaseUrl, settings.DeploymentName, settings.Model, keyIdentity));

    private static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static AiSettingsDto ToDto(TenantAiSettings s, string? currentFingerprint) => new(
        s.Enabled,
        s.Provider.ToString(),
        s.BaseUrl,
        s.DeploymentName,
        s.Model,
        s.HasApiKey,
        s.ApiKeyReference.Length > 0 ? s.ApiKeyReference : null,
        s.LastTestedAtUtc is { } tested
            ? new AiTestStatusDto(tested, s.LastTestSucceeded, s.LastTestMessage, currentFingerprint is not null && currentFingerprint == s.LastTestFingerprint)
            : null,
        AiProviderPresets.All.Select(AiProviderDto.From).ToArray(),
        s.MaskingMode == AiMaskingMode.Off ? "Off" : "On");
}
