using BoldIdp.Domain.Ai;

namespace BoldIdp.Application.Ai;

/// <summary>Where and how to call the AI service. Built from <see cref="TenantAiSettings"/> with the key already decrypted.</summary>
public sealed record AiConnection(AiProvider Provider, string BaseUrl, string DeploymentName, string Model, string ApiKey);

/// <summary>
/// One request that must be answered with JSON matching <see cref="JsonSchema"/>.
/// <see cref="Instructions"/> are fixed by the product; <see cref="Input"/> is the document text (or a fixed sample).
/// </summary>
/// <param name="SchemaName">Name sent with the schema; letters, digits, '_' and '-'.</param>
/// <param name="JsonSchema">A JSON Schema object, as JSON text.</param>
public sealed record AiJsonRequest(string Instructions, string Input, string SchemaName, string JsonSchema);

public enum AiFailure
{
    None = 0,
    NotConfigured,
    Auth,
    ModelNotFound,
    UnsupportedJson,
    RateLimited,
    Timeout,
    Network,
    ServerError,
    InvalidResponse,
}

/// <summary>Result of one AI call. <see cref="Json"/> is set only on success. <see cref="Message"/> is short and safe to show.</summary>
public sealed record AiCompletionResult(bool Success, string? Json, AiFailure Failure, string Message, int InputTokens, int OutputTokens)
{
    /// <summary>The provider and pinned model that answered; set by <see cref="AiInvoker"/> for the record kept with each AI result.</summary>
    public AiProvider? Provider { get; init; }

    public string? Model { get; init; }

    public static AiCompletionResult Ok(string json, int inputTokens, int outputTokens) =>
        new(true, json, AiFailure.None, string.Empty, inputTokens, outputTokens);

    public static AiCompletionResult Fail(AiFailure failure, string message, int inputTokens = 0, int outputTokens = 0) =>
        new(false, null, failure, message, inputTokens, outputTokens);
}

/// <summary>
/// The only way the product talks to an AI service (requirements FR-2). Implementations differ only in how they connect;
/// prompts, grounding, checks and usage counting never depend on the provider. Implementations never throw for provider
/// errors: they return a failed result. They never log requests, responses, document text or keys.
/// </summary>
public interface IAiClient
{
    Task<AiCompletionResult> CompleteJsonAsync(AiConnection connection, AiJsonRequest request, CancellationToken cancellationToken = default);

    /// <summary>The models the provider offers this key, for the model dropdown. Never throws; a failure carries one message.</summary>
    Task<AiModelListResult> ListModelsAsync(AiConnection connection, CancellationToken cancellationToken = default) =>
        Task.FromResult(AiModelListResult.Fail("This provider cannot list its models. Type the model name."));
}

/// <summary>One model for the dropdown: the id sent in requests, and a readable name when the provider gives one.</summary>
public sealed record AiModelOption(string Id, string Name);

/// <summary>The model list, or why it could not be loaded (the admin can still type a model name).</summary>
public sealed record AiModelListResult(bool Success, string Message, IReadOnlyList<AiModelOption> Models)
{
    public static AiModelListResult Ok(IReadOnlyList<AiModelOption> models) =>
        new(true, models.Count == 1 ? "1 model found." : $"{models.Count} models found.", models);

    public static AiModelListResult Fail(string message) => new(false, message, []);
}

public interface IAiSettingsRepository
{
    /// <summary>The tenant's saved settings, or null when it has never saved any.</summary>
    Task<TenantAiSettings?> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task SaveAsync(TenantAiSettings settings, CancellationToken cancellationToken = default);
}

public interface IAiUsageRepository
{
    /// <summary>Adds one call to the tenant's row for that day, provider and model (creating it when missing).</summary>
    Task AddAsync(Guid tenantId, DateOnly day, AiProvider provider, string model, int inputTokens, int outputTokens, bool failed, CancellationToken cancellationToken = default);

    /// <summary>Rows with <paramref name="from"/> &lt;= day &lt;= <paramref name="to"/>, oldest first.</summary>
    Task<IReadOnlyList<AiUsageDay>> ListAsync(Guid tenantId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}
