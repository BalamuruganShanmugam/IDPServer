using System.Text.Json;

namespace BoldIdp.Application.Abstractions;

/// <summary>A webhook destination that writes into Bold IDP's own inbox, for trying deliveries without a call to another system.</summary>
public static class LocalInbox
{
    public static bool IsConfigured(string? configurationJson)
    {
        if (string.IsNullOrWhiteSpace(configurationJson))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(configurationJson);
            return document.RootElement.TryGetProperty("mode", out var mode)
                && string.Equals(mode.GetString(), "local-inbox", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
