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

    /// <summary>Output of the secret protector, or empty.</summary>
    public string EncryptedApiKey { get; set; } = string.Empty;

    /// <summary><c>env:NAME</c>, or empty.</summary>
    public string ApiKeyReference { get; set; } = string.Empty;

    public DateTimeOffset? LastTestedAtUtc { get; set; }

    public bool LastTestSucceeded { get; set; }

    public string LastTestMessage { get; set; } = string.Empty;

    /// <summary>Hash of the provider, base URL, deployment, model and key that were tested. Not reversible.</summary>
    public string LastTestFingerprint { get; set; } = string.Empty;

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
