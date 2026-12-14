using BoldIdp.Application.Ai;

namespace BoldIdp.Infrastructure.Ai;

/// <summary>
/// What differs for Azure OpenAI: the URL names the deployment and an API version, the key goes in the <c>api-key</c> header,
/// and a few errors have their own wording. The body, retries and answer parsing are shared with every other provider
/// (<see cref="OpenAiCompatibleClient"/>).
/// </summary>
public static class AzureOpenAiAdapter
{
    /// <summary>The first generally available API version with strict JSON-schema output.</summary>
    public const string ApiVersion = "2024-10-21";

    /// <summary>
    /// <c>{endpoint}/openai/deployments/{deployment}/chat/completions?api-version=...</c>. The endpoint is the resource URL
    /// (for example https://contoso.openai.azure.com); a pasted <c>/openai</c> or <c>/openai/v1</c> suffix is removed.
    /// Returns null when the endpoint or deployment cannot make a valid URL.
    /// </summary>
    public static Uri? ChatUrl(string endpoint, string deployment)
    {
        var dep = (deployment ?? string.Empty).Trim();
        if (dep.Length == 0) return null;
        var root = (endpoint ?? string.Empty).Trim().TrimEnd('/');
        foreach (var suffix in new[] { "/openai/v1", "/openai" })
        {
            if (root.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                root = root[..^suffix.Length];
                break;
            }
        }

        var text = $"{root}/openai/deployments/{Uri.EscapeDataString(dep)}/chat/completions?api-version={ApiVersion}";
        return Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? url : null;
    }

    public static void Authorize(HttpRequestMessage message, string apiKey)
    {
        if (apiKey.Length > 0) message.Headers.TryAddWithoutValidation("api-key", apiKey);
    }

    /// <summary>The model sent in the body. Azure routes by deployment, so an empty model name falls back to it.</summary>
    public static string ModelFor(AiConnection connection) =>
        connection.Model.Trim().Length > 0 ? connection.Model.Trim() : connection.DeploymentName.Trim();

    /// <summary>Azure-specific wording for errors the shared mapping would describe less clearly; null to use the shared one.</summary>
    public static string? ErrorMessage(System.Net.HttpStatusCode status, string? providerMessage)
    {
        var lower = providerMessage?.ToLowerInvariant() ?? string.Empty;
        if (lower.Contains("content_filter") || lower.Contains("content management policy"))
            return "Azure's content filter blocked the request.";
        if (status == System.Net.HttpStatusCode.NotFound || lower.Contains("deploymentnotfound"))
            return "Deployment not found, or the endpoint is wrong.";
        return null;
    }
}
