using BoldIdp.Domain.Ai;

namespace BoldIdp.Application.Ai;

/// <summary>
/// Body of PUT /api/v1/ai/settings and POST /api/v1/ai/settings/test.
/// <see cref="ApiKey"/>: null or empty keeps the saved key; <c>env:NAME</c> points at a tenant Environment Variable; any other
/// text is the key itself and is stored encrypted. <see cref="ClearApiKey"/> removes the saved key.
/// <see cref="Enabled"/> is ignored by the test endpoint, and so are the masking settings: they do not change the connection.
/// Masking: <see cref="Masking"/> is Off, All or Selected; null keeps the saved settings (as do null categories and keep-last-four).
/// </summary>
public sealed record SaveAiSettingsRequest(
    bool Enabled,
    string? Provider,
    string? BaseUrl,
    string? DeploymentName,
    string? Model,
    string? ApiKey,
    bool ClearApiKey = false,
    string? Masking = null,
    IReadOnlyList<string>? MaskingCategories = null,
    bool? KeepLastFourDigits = null);

/// <summary>What the AI tab shows. The key itself is never returned; <see cref="ApiKeyReference"/> is the <c>env:NAME</c> text when one is used.</summary>
public sealed record AiSettingsDto(
    bool Enabled,
    string Provider,
    string BaseUrl,
    string DeploymentName,
    string Model,
    bool HasApiKey,
    string? ApiKeyReference,
    AiTestStatusDto? LastTest,
    IReadOnlyList<AiProviderDto> Providers,
    string Masking,
    IReadOnlyList<string> MaskingCategories,
    bool KeepLastFourDigits,
    IReadOnlyList<string> AvailableMaskingCategories);

/// <param name="MatchesCurrentSettings">True when the last test was for exactly the saved provider, URL, deployment, model and key.</param>
public sealed record AiTestStatusDto(DateTimeOffset TestedAtUtc, bool Success, string Message, bool MatchesCurrentSettings);

public sealed record AiProviderDto(
    string Id,
    string Name,
    string DefaultBaseUrl,
    bool BaseUrlEditable,
    bool RequiresDeployment,
    bool RequiresApiKey,
    string RecommendedModel,
    bool Available)
{
    public static AiProviderDto From(AiProviderPreset preset) => new(
        preset.Provider.ToString(), preset.DisplayName, preset.DefaultBaseUrl, preset.BaseUrlEditable,
        preset.RequiresDeployment, preset.RequiresApiKey, preset.RecommendedModel, preset.Available);
}

/// <summary>Same shape as the SQL destination test: passed or failed, with one message.</summary>
public sealed record AiConnectionTestResponse(bool Success, string Message);

public sealed record AiUsageDto(DateOnly Day, string Provider, string Model, long Calls, long InputTokens, long OutputTokens, long Failures);

public sealed record AiSettingsError(string Field, string Message);

public sealed class AiSettingsValidationException : Exception
{
    public AiSettingsValidationException(IReadOnlyList<AiSettingsError> errors)
        : base(errors.Count > 0 ? errors[0].Message : "The AI settings are not valid.") => Errors = errors;

    public IReadOnlyList<AiSettingsError> Errors { get; }
}

/// <summary>Messages shown in the AI tab (requirements FR-1). Copy exactly.</summary>
public static class AiSettingsMessages
{
    public const string ChooseProvider = "Choose an AI provider.";
    public const string ProviderNotAvailable = "Azure OpenAI support is coming in a later update.";
    public const string EnterServerUrl = "Enter the server URL.";
    public const string InvalidServerUrl = "Enter a valid URL starting with https://.";
    public const string EnterDeployment = "Enter the Azure deployment name.";
    public const string EnterModel = "Enter the model name.";
    public const string InvalidModel = "The model name must not contain spaces and must be at most 100 characters.";
    public const string EnterApiKey = "Enter an API key.";
    public const string InvalidKeyReference = "Use env:NAME, where NAME is upper-case letters, digits and underscores.";
    public const string TestBeforeTurningOn = "Test the connection before turning AI on.";
    public const string KeyNotReadable = "The saved API key could not be read. Enter it again.";
    public const string AiOff = "AI is off.";
    public const string InvalidMaskingMode = "Masking must be Off, All or Selected.";
    public const string ChooseMaskingCategory = "Choose at least one kind of value to mask.";

    public static string UnknownMaskingCategory(string name) => $"Unknown kind of value to mask: {name}.";

    public static string VariableNotFound(string name) => $"Environment variable {name} was not found.";

    public static string Connected(string provider, string model) => $"Connected to {provider} ({model}).";
}
