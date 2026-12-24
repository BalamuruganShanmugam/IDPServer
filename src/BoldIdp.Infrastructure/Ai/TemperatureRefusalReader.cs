using System.Net;

namespace BoldIdp.Infrastructure.Ai;

/// <summary>
/// Notices a 400 answer that is about the temperature. The SDK's error has only the status, not the provider's reason.
/// The text is looked at and forgotten: it is never kept, logged or returned.
/// </summary>
internal sealed class TemperatureRefusalReader(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private static readonly AsyncLocal<Refusal?> Current = new();

    /// <summary>Set when a call made after this, in the same flow, is refused because of the temperature.</summary>
    internal sealed class Refusal
    {
        public bool Seen { get; set; }
    }

    public static Refusal Watch() => Current.Value = new Refusal();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.BadRequest && Current.Value is { } refusal)
        {
            // Buffered first, so the SDK can still read it.
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            refusal.Seen = (await response.Content.ReadAsStringAsync(cancellationToken)).Contains("temperature", StringComparison.OrdinalIgnoreCase);
        }

        return response;
    }
}
