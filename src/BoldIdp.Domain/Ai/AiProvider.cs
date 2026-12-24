namespace BoldIdp.Domain.Ai;

/// <summary>The AI services a tenant can connect to: the providers of the Syncfusion AI SDK. Stored by name; never renumber (0 and 4 were removed).</summary>
public enum AiProvider
{
    OpenAI = 1,
    AzureOpenAI = 2,
    Gemini = 3,
    Anthropic = 5,
    Ollama = 6,
    FoundryLocal = 7,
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
    // OpenAI, Gemini and Anthropic use the SDK's own address, so their base URL is not editable.
    public static IReadOnlyList<AiProviderPreset> All { get; } = new[]
    {
        new AiProviderPreset(AiProvider.AzureOpenAI, "Azure OpenAI", string.Empty, true, true, true, string.Empty, true),
        new AiProviderPreset(AiProvider.OpenAI, "OpenAI", string.Empty, false, false, true, string.Empty, true),
        new AiProviderPreset(AiProvider.Gemini, "Google Gemini", string.Empty, false, false, true, string.Empty, true),
        new AiProviderPreset(AiProvider.Anthropic, "Anthropic", string.Empty, false, false, true, string.Empty, true),
        new AiProviderPreset(AiProvider.Ollama, "Ollama", "http://localhost:11434", true, false, false, string.Empty, true),
        new AiProviderPreset(AiProvider.FoundryLocal, "Foundry Local", string.Empty, true, false, false, string.Empty, true),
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
