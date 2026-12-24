using BoldIdp.Application.Identity;
using BoldIdp.Domain.ApiIntake;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.ApiIntake;

/// <summary>Admin commands and queries for REST API sources (S-009E FR-01..FR-07). Tenant from ITenantProvider.</summary>
public sealed class ApiSourceService
{
    private readonly IApiSourceRepository _sources;
    private readonly IApiRequestLog _log;
    private readonly IApiSecretProtector _protector;
    private readonly ISecureTokenService _tokens;
    private readonly AdminAuditLog _audit;
    private readonly ITenantProvider _tenant;
    private readonly IOptionsMonitor<ApiIntakeOptions> _options;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _clock;
    private readonly ILogger<ApiSourceService> _logger;

    public ApiSourceService(
        IApiSourceRepository sources,
        IApiRequestLog log,
        IApiSecretProtector protector,
        ISecureTokenService tokens,
        AdminAuditLog audit,
        ITenantProvider tenant,
        IOptionsMonitor<ApiIntakeOptions> options,
        IConfiguration configuration,
        TimeProvider clock,
        ILogger<ApiSourceService> logger)
    {
        _sources = sources;
        _log = log;
        _protector = protector;
        _tokens = tokens;
        _audit = audit;
        _tenant = tenant;
        _options = options;
        _configuration = configuration;
        _clock = clock;
        _logger = logger;
    }

    private Guid TenantId => _tenant.GetTenantId();

    public ApiIntakeSettingsDto GetSettings()
    {
        var options = _options.CurrentValue;
        return new ApiIntakeSettingsDto(
            // Empty: the web app shows its own address.
            PublicUrl.Get(_configuration) ?? string.Empty,
            InboundFileSniffer.FileTypeNames,
            options.EffectiveMaxPages,
            ApiIntakeRules.MaxFileSizeMb,
            ApiIntakeRules.MaxIpRanges,
            ApiIntakeRules.SignatureWindowSeconds,
            ApiIntakeRules.IdempotencyDays);
    }

    public async Task<IReadOnlyList<ApiSourceDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<ApiSourceDto>();
        foreach (var source in await _sources.ListAsync(TenantId, cancellationToken))
        {
            result.Add(await ToDtoAsync(source, cancellationToken));
        }

        return result;
    }

    public async Task<ApiSourceDto> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await ToDtoAsync(await RequireAsync(id, cancellationToken), cancellationToken);

    public async Task<ApiSourceCreatedDto> CreateAsync(CreateApiSourceRequest request, AdminActor actor, CancellationToken cancellationToken = default)
    {
        var settings = await ValidateAsync(request.Name, request.Description, request.MaxFileSizeMb, request.AllowedIpRanges, null, cancellationToken);
        var now = _clock.GetUtcNow();
        var apiKey = ApiCredentialGenerator.NewApiKey();
        var secret = request.SigningEnabled ? ApiCredentialGenerator.NewHmacSecret() : null;
        var source = ApiSource.Create(
            TenantId,
            await NewPublicIdAsync(cancellationToken),
            settings,
            _tokens.Hash(apiKey),
            ApiCredentialGenerator.Last4(apiKey),
            secret is null ? null : _protector.Protect(secret),
            secret is null ? null : ApiCredentialGenerator.Last4(secret),
            now);
        await _sources.SaveAsync(source, cancellationToken);
        await _audit.WriteAsync(ApiIntakeAudit.SourceCreated, actor, Target(source), request.SigningEnabled ? "Signing on" : "Signing off", cancellationToken);
        _logger.LogInformation("REST API source {SourceId} created.", source.Id);
        return new ApiSourceCreatedDto(await ToDtoAsync(source, cancellationToken), apiKey, secret);
    }

    public async Task<ApiSourceDto> UpdateAsync(Guid id, UpdateApiSourceRequest request, AdminActor actor, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        var settings = await ValidateAsync(request.Name, request.Description, request.MaxFileSizeMb, request.AllowedIpRanges, id, cancellationToken);
        source.Update(settings, _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        await _audit.WriteAsync(ApiIntakeAudit.SourceUpdated, actor, Target(source), null, cancellationToken);
        return await ToDtoAsync(source, cancellationToken);
    }

    public async Task<ApiCredentialDto> EnableSigningAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        if (source.SigningEnabled)
        {
            throw new ApiSourceValidationException("signing", "Signing is already on. Regenerate the HMAC secret instead.");
        }

        var secret = ApiCredentialGenerator.NewHmacSecret();
        source.EnableSigning(_protector.Protect(secret), ApiCredentialGenerator.Last4(secret), _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        await _audit.WriteAsync(ApiIntakeAudit.SigningEnabled, actor, Target(source), null, cancellationToken);
        return new ApiCredentialDto(await ToDtoAsync(source, cancellationToken), secret);
    }

    public async Task<ApiSourceDto> DisableSigningAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        if (source.SigningEnabled)
        {
            source.DisableSigning(_clock.GetUtcNow());
            await _sources.SaveAsync(source, cancellationToken);
            await _audit.WriteAsync(ApiIntakeAudit.SigningDisabled, actor, Target(source), null, cancellationToken);
        }

        return await ToDtoAsync(source, cancellationToken);
    }

    public async Task<ApiCredentialDto> RegenerateApiKeyAsync(Guid id, RegenerateCredentialRequest request, AdminActor actor, CancellationToken cancellationToken = default)
    {
        var grace = ParseGrace(request.GracePeriod);
        var source = await RequireAsync(id, cancellationToken);
        var apiKey = ApiCredentialGenerator.NewApiKey();
        source.RotateApiKey(_tokens.Hash(apiKey), ApiCredentialGenerator.Last4(apiKey), grace, _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        await _audit.WriteAsync(ApiIntakeAudit.KeyRegenerated, actor, Target(source), $"Grace period: {grace}", cancellationToken);
        return new ApiCredentialDto(await ToDtoAsync(source, cancellationToken), apiKey);
    }

    public async Task<ApiCredentialDto> RegenerateHmacSecretAsync(Guid id, RegenerateCredentialRequest request, AdminActor actor, CancellationToken cancellationToken = default)
    {
        var grace = ParseGrace(request.GracePeriod);
        var source = await RequireAsync(id, cancellationToken);
        if (!source.SigningEnabled)
        {
            throw new ApiSourceValidationException("signing", "Signing is off. Turn it on to create an HMAC secret.");
        }

        var secret = ApiCredentialGenerator.NewHmacSecret();
        source.RotateHmacSecret(_protector.Protect(secret), ApiCredentialGenerator.Last4(secret), grace, _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        await _audit.WriteAsync(ApiIntakeAudit.SecretRegenerated, actor, Target(source), $"Grace period: {grace}", cancellationToken);
        return new ApiCredentialDto(await ToDtoAsync(source, cancellationToken), secret);
    }

    public Task<ApiSourceDto> RevokePreviousApiKeyAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, actor, ApiIntakeAudit.KeyRevoked, (s, now) => s.RevokePreviousApiKey(now), cancellationToken);

    public Task<ApiSourceDto> RevokePreviousHmacSecretAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, actor, ApiIntakeAudit.SecretRevoked, (s, now) => s.RevokePreviousHmacSecret(now), cancellationToken);

    public Task<ApiSourceDto> EnableAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, actor, ApiIntakeAudit.SourceEnabled, (s, now) => s.Enable(now), cancellationToken);

    public Task<ApiSourceDto> DisableAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, actor, ApiIntakeAudit.SourceDisabled, (s, now) => s.Disable(now), cancellationToken);

    /// <summary>Credentials stop working at once. Documents already received are kept.</summary>
    public async Task DeleteAsync(Guid id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        if (!await _sources.DeleteAsync(TenantId, id, cancellationToken))
        {
            throw new ApiSourceNotFoundException(id);
        }

        await _audit.WriteAsync(ApiIntakeAudit.SourceDeleted, actor, Target(source), null, cancellationToken);
        _logger.LogInformation("REST API source {SourceId} deleted.", id);
    }

    public async Task<IReadOnlyList<ApiRequestDto>> ListRequestsAsync(Guid id, int limit, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        return (await _log.ListAsync(source.Id, limit, cancellationToken)).Select(ApiRequestDto.From).ToArray();
    }

    private async Task<ApiSourceDto> ChangeAsync(Guid id, AdminActor actor, string auditAction, Action<ApiSource, DateTimeOffset> change, CancellationToken cancellationToken)
    {
        var source = await RequireAsync(id, cancellationToken);
        change(source, _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        await _audit.WriteAsync(auditAction, actor, Target(source), null, cancellationToken);
        return await ToDtoAsync(source, cancellationToken);
    }

    private async Task<ApiSource> RequireAsync(Guid id, CancellationToken cancellationToken) =>
        await _sources.GetAsync(TenantId, id, cancellationToken) ?? throw new ApiSourceNotFoundException(id);

    private async Task<ApiSourceDto> ToDtoAsync(ApiSource source, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var counts = await _log.CountAsync(source.Id, now, cancellationToken);
        var lastError = await _log.LastRejectedAsync(source.Id, cancellationToken);
        return ApiSourceDto.From(source, now, counts, lastError);
    }

    private async Task<string> NewPublicIdAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var publicId = ApiCredentialGenerator.NewPublicId();
            if (await _sources.FindByPublicIdAsync(publicId, cancellationToken) is null)
            {
                return publicId;
            }
        }

        throw new InvalidOperationException("Could not create a unique source id.");
    }

    private async Task<ApiSourceSettings> ValidateAsync(
        string? name, string? description, int maxFileSizeMb, IReadOnlyList<string>? ranges, Guid? excludeId, CancellationToken cancellationToken)
    {
        var errors = new List<ApiSourceFieldError>();
        var trimmedName = (name ?? string.Empty).Trim();
        if (trimmedName.Length < ApiIntakeRules.NameMinLength || trimmedName.Length > ApiIntakeRules.NameMaxLength)
        {
            errors.Add(new ApiSourceFieldError("name", "Enter 3 to 100 characters."));
        }
        else
        {
            var existing = await _sources.ListAsync(TenantId, cancellationToken);
            if (existing.Any(s => s.Id != excludeId && string.Equals(s.Name, trimmedName, StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add(new ApiSourceFieldError("name", "Another source already uses this name."));
            }
        }

        var trimmedDescription = (description ?? string.Empty).Trim();
        if (trimmedDescription.Length > ApiIntakeRules.DescriptionMaxLength)
        {
            errors.Add(new ApiSourceFieldError("description", "Use 500 characters or fewer."));
        }

        if (maxFileSizeMb < ApiIntakeRules.MinFileSizeMb || maxFileSizeMb > ApiIntakeRules.MaxFileSizeMb)
        {
            errors.Add(new ApiSourceFieldError("maxFileSizeMb", "Enter a whole number from 1 to 100."));
        }

        var normalized = new List<string>();
        var entries = (ranges ?? Array.Empty<string>()).Select(r => (r ?? string.Empty).Trim()).Where(r => r.Length > 0).ToArray();
        if (entries.Length > ApiIntakeRules.MaxIpRanges)
        {
            errors.Add(new ApiSourceFieldError("allowedIpRanges", "Use 100 entries or fewer."));
        }
        else
        {
            var invalid = new List<string>();
            foreach (var entry in entries)
            {
                var canonical = IpAllowList.Normalize(entry);
                if (canonical is null)
                {
                    invalid.Add(entry);
                }
                else if (!normalized.Contains(canonical, StringComparer.OrdinalIgnoreCase))
                {
                    normalized.Add(canonical);
                }
            }

            if (invalid.Count > 0)
            {
                errors.Add(new ApiSourceFieldError("allowedIpRanges", $"Not a valid address or range: {string.Join(", ", invalid.Take(3))}"));
            }
        }

        if (errors.Count > 0)
        {
            throw new ApiSourceValidationException(errors);
        }

        return new ApiSourceSettings(trimmedName, trimmedDescription, maxFileSizeMb, normalized);
    }

    private static ApiGracePeriod ParseGrace(string? value) =>
        Enum.TryParse<ApiGracePeriod>(value, ignoreCase: true, out var grace) && Enum.IsDefined(grace)
            ? grace
            : throw new ApiSourceValidationException("gracePeriod", "Choose None, OneHour, OneDay or SevenDays.");

    private static AuditTarget Target(ApiSource source) => new("ApiSource", source.Id.ToString(), source.Name);
}
