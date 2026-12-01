using BoldIdp.Domain.ApiIntake;

namespace BoldIdp.Application.ApiIntake;

/// <summary>Admin audit actions (SR-06). All start with "API " so CategoryOf files them under Security.</summary>
public static class ApiIntakeAudit
{
    public const string Prefix = "API ";
    public const string SourceCreated = "API Source Created";
    public const string SourceUpdated = "API Source Updated";
    public const string SourceEnabled = "API Source Enabled";
    public const string SourceDisabled = "API Source Disabled";
    public const string SourceDeleted = "API Source Deleted";
    public const string SigningEnabled = "API Signing Enabled";
    public const string SigningDisabled = "API Signing Disabled";
    public const string KeyRegenerated = "API Key Regenerated";
    public const string KeyRevoked = "API Key Revoked";
    public const string SecretRegenerated = "API HMAC Secret Regenerated";
    public const string SecretRevoked = "API HMAC Secret Revoked";
    public const string RequestRejected = "API Request Rejected";
    public const string UsageWarning = "API Usage Warning";
    public const string UsageLimitReached = "API Usage Limit Reached";
}

public sealed record CreateApiSourceRequest
{
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public int MaxFileSizeMb { get; init; } = ApiIntakeRules.DefaultFileSizeMb;
    public IReadOnlyList<string>? AllowedIpRanges { get; init; }
    public bool SigningEnabled { get; init; }
}

public sealed record UpdateApiSourceRequest
{
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public int MaxFileSizeMb { get; init; } = ApiIntakeRules.DefaultFileSizeMb;
    public IReadOnlyList<string>? AllowedIpRanges { get; init; }
}

/// <summary>GracePeriod: "None", "OneHour", "OneDay" or "SevenDays".</summary>
public sealed record RegenerateCredentialRequest
{
    public string GracePeriod { get; init; } = nameof(ApiGracePeriod.OneDay);
}

/// <summary>
/// One source for the screens. EndpointPath is "/api/v1/inbound/{publicId}"; the client prefixes the public base URL.
/// Previous*ExpiresOn is set only while the previous credential still works.
/// </summary>
public sealed record ApiSourceDto(
    Guid Id,
    string PublicId,
    string Name,
    string Description,
    string EndpointPath,
    bool Enabled,
    bool SigningEnabled,
    int MaxFileSizeMb,
    IReadOnlyList<string> AllowedIpRanges,
    string ApiKeyLast4,
    DateTimeOffset? PreviousApiKeyExpiresOn,
    string? HmacSecretLast4,
    DateTimeOffset? PreviousHmacSecretExpiresOn,
    DateTimeOffset CreatedOn,
    DateTimeOffset UpdatedOn,
    DateTimeOffset? LastReceivedOn,
    int Accepted24h,
    int Rejected24h,
    int Accepted7d,
    ApiRequestDto? LastError)
{
    public static string PathFor(string publicId) => $"/api/v1/inbound/{publicId}";

    public static ApiSourceDto From(ApiSource s, DateTimeOffset now, ApiSourceCounts counts, ApiRequestRecord? lastError) => new(
        s.Id,
        s.PublicId,
        s.Name,
        s.Description,
        PathFor(s.PublicId),
        s.Enabled,
        s.SigningEnabled,
        s.MaxFileSizeMb,
        s.AllowedIpRanges,
        s.ApiKeyLast4,
        s.IsPreviousApiKeyActive(now) ? s.PreviousApiKeyExpiresOn : null,
        s.HmacSecretLast4,
        s.IsPreviousHmacSecretActive(now) ? s.PreviousHmacSecretExpiresOn : null,
        s.CreatedOn,
        s.UpdatedOn,
        counts.LastReceivedOn,
        counts.Accepted24h,
        counts.Rejected24h,
        counts.Accepted7d,
        lastError is null ? null : ApiRequestDto.From(lastError));
}

/// <summary>Returned once by create. ApiKey and HmacSecret are never returned again.</summary>
public sealed record ApiSourceCreatedDto(ApiSourceDto Source, string ApiKey, string? HmacSecret);

/// <summary>Returned once by a regenerate or by turning signing on. Value is never returned again.</summary>
public sealed record ApiCredentialDto(ApiSourceDto Source, string Value);

public sealed record ApiRequestDto(
    Guid Id,
    DateTimeOffset OccurredOn,
    string Result,
    int HttpStatus,
    string? FileName,
    string? ExternalReference,
    Guid? DocumentId,
    int Pages,
    string CallerIp)
{
    public static ApiRequestDto From(ApiRequestRecord r) =>
        new(r.Id, r.OccurredOn, r.ResultCode, r.HttpStatus, r.FileName, r.ExternalReference, r.DocumentId, r.Pages, r.CallerIp);
}

/// <summary>What the screens need to draw forms and samples.</summary>
public sealed record ApiIntakeSettingsDto(
    string PublicBaseUrl,
    IReadOnlyList<string> FileTypes,
    int MaxPagesPerDocument,
    int MaxFileSizeMbCeiling,
    int MaxIpRanges,
    int SignatureWindowSeconds,
    int IdempotencyDays);

public sealed record ApiSourceFieldError(string Field, string Message);

public sealed class ApiSourceValidationException : Exception
{
    public ApiSourceValidationException(IReadOnlyList<ApiSourceFieldError> errors)
        : base(errors.Count > 0 ? errors[0].Message : "The request is invalid.") => Errors = errors;

    public ApiSourceValidationException(string field, string message)
        : this(new[] { new ApiSourceFieldError(field, message) })
    {
    }

    public IReadOnlyList<ApiSourceFieldError> Errors { get; }
}

public sealed class ApiSourceNotFoundException : Exception
{
    public ApiSourceNotFoundException(Guid id)
        : base($"REST API source {id} was not found.")
    {
    }
}
