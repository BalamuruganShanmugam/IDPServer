namespace BoldIdp.Domain.Ai;

/// <summary>
/// One tenant's AI connection, edited only in Admin &gt; AI. AI is off until a tenant admin turns it on, and it can only be
/// turned on when the last connection test for exactly these settings passed (see <see cref="LastTestFingerprint"/>).
/// The API key is write-only: it is stored encrypted (<see cref="EncryptedApiKey"/>) or as an <c>env:NAME</c> reference to a
/// tenant Environment Variable (<see cref="ApiKeyReference"/>), never both, and is never returned by read APIs.
/// </summary>
public sealed class TenantAiSettings
{
    public const int MaxModelLength = 100;
    public const int MaxBaseUrlLength = 500;
    public const int MaxDeploymentLength = 100;

    public Guid TenantId { get; set; }

    public bool Enabled { get; set; }

    public AiProvider Provider { get; set; } = AiProvider.OpenRouter;

    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>Azure OpenAI only.</summary>
    public string DeploymentName { get; set; } = string.Empty;

    /// <summary>Pinned model id; never changed by the server.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>The model name shown in usage and messages. Azure routes by deployment, so an empty model falls back to it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveModel => Model.Length > 0 ? Model : DeploymentName;

    /// <summary>Output of the secret protector, or empty.</summary>
    public string EncryptedApiKey { get; set; } = string.Empty;

    /// <summary><c>env:NAME</c>, or empty.</summary>
    public string ApiKeyReference { get; set; } = string.Empty;

    public DateTimeOffset? LastTestedAtUtc { get; set; }

    public bool LastTestSucceeded { get; set; }

    public string LastTestMessage { get; set; } = string.Empty;

    /// <summary>Hash of the provider, base URL, deployment, model and key that were tested. Not reversible.</summary>
    public string LastTestFingerprint { get; set; } = string.Empty;

    /// <summary>Masking of sensitive values before text is sent to AI (requirements FR-7). Off by default.</summary>
    public AiMaskingMode MaskingMode { get; set; } = AiMaskingMode.Off;

    /// <summary>With <see cref="AiMaskingMode.Selected"/>: the categories to mask (names from <see cref="AiMaskingCategories"/>).</summary>
    public List<string> MaskingCategories { get; set; } = new();

    /// <summary>Placeholders show the last four digits of masked numbers ("ends 3456").</summary>
    public bool KeepLastFourDigits { get; set; }

    public string UpdatedBy { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public bool HasApiKey => EncryptedApiKey.Length > 0 || ApiKeyReference.Length > 0;

    /// <summary>Settings for a tenant that has never saved any: AI off, OpenRouter preset.</summary>
    public static TenantAiSettings CreateDefault(Guid tenantId) => new()
    {
        TenantId = tenantId,
        Enabled = false,
        Provider = AiProvider.OpenRouter,
        BaseUrl = AiProviderPresets.For(AiProvider.OpenRouter).DefaultBaseUrl,
        Model = AiProviderPresets.For(AiProvider.OpenRouter).RecommendedModel,
    };
}

/// <summary>AI calls of one tenant on one UTC day, per provider and model (for billing and the AI tab).</summary>
public sealed class AiUsageDay
{
    public Guid TenantId { get; set; }

    public DateOnly Day { get; set; }

    public AiProvider Provider { get; set; }

    public string Model { get; set; } = string.Empty;

    public long Calls { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long Failures { get; set; }
}

public enum AiMaskingMode
{
    Off = 0,
    All = 1,
    Selected = 2,
}

/// <summary>What masking can find (requirements FR-7). Names are stored; never rename.</summary>
public static class AiMaskingCategories
{
    public const string CardNumber = nameof(CardNumber);
    public const string Iban = nameof(Iban);
    public const string AccountNumber = nameof(AccountNumber);
    public const string Ifsc = nameof(Ifsc);
    public const string SwiftBic = nameof(SwiftBic);
    public const string Aadhaar = nameof(Aadhaar);
    public const string Pan = nameof(Pan);
    public const string Ssn = nameof(Ssn);
    public const string Email = nameof(Email);
    public const string Phone = nameof(Phone);

    /// <summary>Values of schema fields marked Sensitive.</summary>
    public const string SensitiveFields = nameof(SensitiveFields);

    public static IReadOnlyList<string> All { get; } =
        [CardNumber, Iban, AccountNumber, Ifsc, SwiftBic, Aadhaar, Pan, Ssn, Email, Phone, SensitiveFields];
}

