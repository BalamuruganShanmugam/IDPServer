namespace BoldIdp.Domain.ApiIntake;

/// <summary>Fixed values for REST API sources (S-009E). Change only together with the spec.</summary>
public static class ApiIntakeRules
{
    public const int NameMinLength = 3;
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 500;
    public const int MinFileSizeMb = 1;
    public const int MaxFileSizeMb = 100;
    public const int DefaultFileSizeMb = 50;
    public const int MaxIpRanges = 100;
    public const int MaxExternalReferenceLength = 200;
    public const int MaxIdempotencyKeyLength = 100;
    public const int IdempotencyDays = 7;
    public const int SignatureWindowSeconds = 300;
    public const int RequestLogDays = 90;
    public const int MaxActivityRows = 100;
    public const int MaxBatchFiles = 20;
    public const int MinPagesPerDocument = 1;
    public const int MaxPagesPerDocumentCeiling = 2000;
    public const long MaxRequestBytes = 105_906_176;
    public const string PublicIdPrefix = "src_";
    public const int PublicIdRandomLength = 24;
    public const string ApiKeyPrefix = "bdi_";
    public const int ApiKeyRandomLength = 40;
    public const string HmacSecretPrefix = "bdi_hs_";
    public const int HmacSecretRandomLength = 40;
    public const string SourceSystem = "RestApi";
}

/// <summary>How long the old credential keeps working after a regenerate (FR-05).</summary>
public enum ApiGracePeriod
{
    None = 0,
    OneHour = 1,
    OneDay = 2,
    SevenDays = 3
}

public static class ApiGracePeriods
{
    public static TimeSpan Length(ApiGracePeriod period) => period switch
    {
        ApiGracePeriod.OneHour => TimeSpan.FromHours(1),
        ApiGracePeriod.OneDay => TimeSpan.FromDays(1),
        ApiGracePeriod.SevenDays => TimeSpan.FromDays(7),
        _ => TimeSpan.Zero
    };
}

/// <summary>The fields an admin edits. Values are already validated and normalized by the application layer.</summary>
public sealed record ApiSourceSettings(string Name, string Description, int MaxFileSizeMb, IReadOnlyList<string> AllowedIpRanges);

/// <summary>Plain copy of every field, used by repositories to store and load a source.</summary>
public sealed record ApiSourceSnapshot(
    Guid Id,
    Guid TenantId,
    string PublicId,
    string Name,
    string Description,
    bool Enabled,
    bool SigningEnabled,
    int MaxFileSizeMb,
    IReadOnlyList<string> AllowedIpRanges,
    string ApiKeyHash,
    string ApiKeyLast4,
    string? PreviousApiKeyHash,
    DateTimeOffset? PreviousApiKeyExpiresOn,
    string? HmacSecretProtected,
    string? HmacSecretLast4,
    string? PreviousHmacSecretProtected,
    DateTimeOffset? PreviousHmacSecretExpiresOn,
    DateTimeOffset CreatedOn,
    DateTimeOffset UpdatedOn);

/// <summary>
/// One REST API source (S-009E). Holds at most two API keys (current + previous during a grace period) and, when signing is on,
/// at most two HMAC secrets. Keys are stored as SHA-256 hashes; secrets as Data Protection ciphertext.
/// </summary>
public sealed class ApiSource
{
    private ApiSource()
    {
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string PublicId { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public bool Enabled { get; private set; }
    public bool SigningEnabled { get; private set; }
    public int MaxFileSizeMb { get; private set; }
    public IReadOnlyList<string> AllowedIpRanges { get; private set; } = Array.Empty<string>();
    public string ApiKeyHash { get; private set; } = string.Empty;
    public string ApiKeyLast4 { get; private set; } = string.Empty;
    public string? PreviousApiKeyHash { get; private set; }
    public DateTimeOffset? PreviousApiKeyExpiresOn { get; private set; }
    public string? HmacSecretProtected { get; private set; }
    public string? HmacSecretLast4 { get; private set; }
    public string? PreviousHmacSecretProtected { get; private set; }
    public DateTimeOffset? PreviousHmacSecretExpiresOn { get; private set; }
    public DateTimeOffset CreatedOn { get; private set; }
    public DateTimeOffset UpdatedOn { get; private set; }

    public static ApiSource Create(
        Guid tenantId,
        string publicId,
        ApiSourceSettings settings,
        string apiKeyHash,
        string apiKeyLast4,
        string? hmacSecretProtected,
        string? hmacSecretLast4,
        DateTimeOffset now)
    {
        var source = new ApiSource
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PublicId = publicId,
            Enabled = true,
            SigningEnabled = hmacSecretProtected is not null,
            ApiKeyHash = apiKeyHash,
            ApiKeyLast4 = apiKeyLast4,
            HmacSecretProtected = hmacSecretProtected,
            HmacSecretLast4 = hmacSecretLast4,
            CreatedOn = now,
            UpdatedOn = now
        };
        source.ApplySettings(settings);
        return source;
    }

    public void Update(ApiSourceSettings settings, DateTimeOffset now)
    {
        ApplySettings(settings);
        UpdatedOn = now;
    }

    public void EnableSigning(string hmacSecretProtected, string hmacSecretLast4, DateTimeOffset now)
    {
        SigningEnabled = true;
        HmacSecretProtected = hmacSecretProtected;
        HmacSecretLast4 = hmacSecretLast4;
        PreviousHmacSecretProtected = null;
        PreviousHmacSecretExpiresOn = null;
        UpdatedOn = now;
    }

    /// <summary>Deletes the secret(s). Turning signing on later creates a new secret.</summary>
    public void DisableSigning(DateTimeOffset now)
    {
        SigningEnabled = false;
        HmacSecretProtected = null;
        HmacSecretLast4 = null;
        PreviousHmacSecretProtected = null;
        PreviousHmacSecretExpiresOn = null;
        UpdatedOn = now;
    }

    /// <summary>The new key becomes current. With a grace period the old key stays valid until it ends; a later rotate ends any earlier grace period.</summary>
    public void RotateApiKey(string newHash, string newLast4, ApiGracePeriod grace, DateTimeOffset now)
    {
        var length = ApiGracePeriods.Length(grace);
        PreviousApiKeyHash = length > TimeSpan.Zero ? ApiKeyHash : null;
        PreviousApiKeyExpiresOn = length > TimeSpan.Zero ? now + length : null;
        ApiKeyHash = newHash;
        ApiKeyLast4 = newLast4;
        UpdatedOn = now;
    }

    public void RotateHmacSecret(string newProtected, string newLast4, ApiGracePeriod grace, DateTimeOffset now)
    {
        if (!SigningEnabled)
        {
            throw new InvalidOperationException("Signing is off for this source.");
        }

        var length = ApiGracePeriods.Length(grace);
        PreviousHmacSecretProtected = length > TimeSpan.Zero ? HmacSecretProtected : null;
        PreviousHmacSecretExpiresOn = length > TimeSpan.Zero ? now + length : null;
        HmacSecretProtected = newProtected;
        HmacSecretLast4 = newLast4;
        UpdatedOn = now;
    }

    public void RevokePreviousApiKey(DateTimeOffset now)
    {
        PreviousApiKeyHash = null;
        PreviousApiKeyExpiresOn = null;
        UpdatedOn = now;
    }

    public void RevokePreviousHmacSecret(DateTimeOffset now)
    {
        PreviousHmacSecretProtected = null;
        PreviousHmacSecretExpiresOn = null;
        UpdatedOn = now;
    }

    public void Enable(DateTimeOffset now)
    {
        Enabled = true;
        UpdatedOn = now;
    }

    public void Disable(DateTimeOffset now)
    {
        Enabled = false;
        UpdatedOn = now;
    }

    public bool IsPreviousApiKeyActive(DateTimeOffset now) =>
        PreviousApiKeyHash is not null && PreviousApiKeyExpiresOn is { } until && until > now;

    public bool IsPreviousHmacSecretActive(DateTimeOffset now) =>
        PreviousHmacSecretProtected is not null && PreviousHmacSecretExpiresOn is { } until && until > now;

    public ApiSourceSnapshot ToSnapshot() => new(
        Id, TenantId, PublicId, Name, Description, Enabled, SigningEnabled, MaxFileSizeMb, AllowedIpRanges.ToArray(),
        ApiKeyHash, ApiKeyLast4, PreviousApiKeyHash, PreviousApiKeyExpiresOn,
        HmacSecretProtected, HmacSecretLast4, PreviousHmacSecretProtected, PreviousHmacSecretExpiresOn,
        CreatedOn, UpdatedOn);

    public static ApiSource FromSnapshot(ApiSourceSnapshot s) => new()
    {
        Id = s.Id,
        TenantId = s.TenantId,
        PublicId = s.PublicId,
        Name = s.Name,
        Description = s.Description,
        Enabled = s.Enabled,
        SigningEnabled = s.SigningEnabled,
        MaxFileSizeMb = s.MaxFileSizeMb,
        AllowedIpRanges = (s.AllowedIpRanges ?? Array.Empty<string>()).ToArray(),
        ApiKeyHash = s.ApiKeyHash,
        ApiKeyLast4 = s.ApiKeyLast4,
        PreviousApiKeyHash = s.PreviousApiKeyHash,
        PreviousApiKeyExpiresOn = s.PreviousApiKeyExpiresOn,
        HmacSecretProtected = s.HmacSecretProtected,
        HmacSecretLast4 = s.HmacSecretLast4,
        PreviousHmacSecretProtected = s.PreviousHmacSecretProtected,
        PreviousHmacSecretExpiresOn = s.PreviousHmacSecretExpiresOn,
        CreatedOn = s.CreatedOn,
        UpdatedOn = s.UpdatedOn
    };

    private void ApplySettings(ApiSourceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Name = settings.Name.Trim();
        Description = (settings.Description ?? string.Empty).Trim();
        MaxFileSizeMb = settings.MaxFileSizeMb;
        AllowedIpRanges = (settings.AllowedIpRanges ?? Array.Empty<string>()).ToArray();
    }
}
