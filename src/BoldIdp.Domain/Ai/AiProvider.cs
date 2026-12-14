namespace BoldIdp.Domain.Ai;

/// <summary>The AI services a tenant can connect to. Stored by name; never renumber.</summary>
public enum AiProvider
{
    OpenRouter = 0,
    OpenAI = 1,
    AzureOpenAI = 2,
    Gemini = 3,
    Custom = 4,
}

/// <summary>
/// Fixed facts about one provider: its display name, the base URL the UI fills in, and which fields it needs.
/// <see cref="Available"/> is false for a provider whose adapter is not built yet; it is listed but cannot be chosen.
/// </summary>
public sealed record AiProviderPreset(
    AiProvider Provider,
    string DisplayName,
    string DefaultBaseUrl,
    bool BaseUrlEditable,
    bool RequiresDeployment,
    bool RequiresApiKey,
    string RecommendedModel,
    bool Available);

public static class AiProviderPresets
{
    // Recommended models stay empty until the first live test picks them (requirements D14); the admin types the model.
    public static IReadOnlyList<AiProviderPreset> All { get; } = new[]
    {
        new AiProviderPreset(AiProvider.OpenRouter, "OpenRouter", "https://openrouter.ai/api/v1", false, false, true, string.Empty, true),
        new AiProviderPreset(AiProvider.OpenAI, "OpenAI", "https://api.openai.com/v1", false, false, true, string.Empty, true),
        new AiProviderPreset(AiProvider.AzureOpenAI, "Azure OpenAI", string.Empty, true, true, true, string.Empty, false),
        new AiProviderPreset(AiProvider.Gemini, "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", false, false, true, string.Empty, true),
        new AiProviderPreset(AiProvider.Custom, "Custom (OpenAI-compatible)", string.Empty, true, false, false, string.Empty, true),
    };

    public static AiProviderPreset For(AiProvider provider) => All.First(p => p.Provider == provider);

    /// <summary>Parses a provider name (case-insensitive). Numbers are not accepted.</summary>
    public static bool TryParse(string? text, out AiProvider provider)
    {
        provider = default;
        return !string.IsNullOrWhiteSpace(text) && !int.TryParse(text, out _)
            && Enum.TryParse(text.Trim(), ignoreCase: true, out provider) && Enum.IsDefined(provider);
    }
}
