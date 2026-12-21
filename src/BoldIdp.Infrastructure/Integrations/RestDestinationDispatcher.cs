namespace BoldIdp.Infrastructure.Integrations;

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using BoldIdp.Application.Abstractions;

public sealed class RestDestinationDispatcher : IRestDestinationDispatcher
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ISecretResolver _secrets;

    public RestDestinationDispatcher(IHttpClientFactory httpClientFactory, ISecretResolver secrets)
    {
        _httpClientFactory = httpClientFactory;
        _secrets = secrets;
    }

    public async Task<RestDeliveryResult> SendAsync(Guid tenantId, RestDeliveryRequest request, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return new RestDeliveryResult(false, null, "The endpoint URL must be an absolute http or https URL.");
        }

        if (IsBlockedHost(uri))
        {
            return new RestDeliveryResult(false, null, "The endpoint host is a loopback or private address and is not allowed.");
        }

        if (await ResolvesToBlockedAddressAsync(uri, cancellationToken))
        {
            return new RestDeliveryResult(false, null, "The endpoint host resolves to a loopback or private address and is not allowed.");
        }

        var method = HttpMethod.Post;

        var isXml = string.Equals(request.Format, "XML", StringComparison.OrdinalIgnoreCase);
        using var message = new HttpRequestMessage(method, uri)
        {
            Content = new StringContent(isXml ? ToXml(request.Payload) : JsonSerializer.Serialize(request.Payload),
                Encoding.UTF8, isXml ? "application/xml" : "application/json"),
        };

        foreach (var (name, value) in request.Headers)
        {
            message.Headers.TryAddWithoutValidation(name, value);
        }

        try
        {
            var secret = await _secrets.ResolveSecretAsync(tenantId, request.SecretReference, cancellationToken);
            var client = _httpClientFactory.CreateClient(nameof(RestDestinationDispatcher));
            if (request.AuthType == OAuthClientCredentials)
            {
                var token = await FetchOAuthTokenAsync(client, request.TokenUrl, request.ClientId, secret, cancellationToken);
                if (token.Error is not null) return new RestDeliveryResult(false, null, token.Error);
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
            }
            else
            {
                ApplyAuth(message, request.AuthType, secret);
            }

            using var response = await client.SendAsync(message, cancellationToken);
            var code = (int)response.StatusCode;
            return new RestDeliveryResult(response.IsSuccessStatusCode, code,
                response.IsSuccessStatusCode ? $"Delivered. The endpoint answered {code}." : $"The endpoint answered {code}.");
        }
        catch (InvalidOperationException ex)
        {
            return new RestDeliveryResult(false, null, ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return new RestDeliveryResult(false, null, $"Could not reach the endpoint: {ex.Message}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new RestDeliveryResult(false, null, "The endpoint did not answer in time.");
        }
    }

    public async Task<RestDeliveryResult> TestAsync(Guid tenantId, RestTestRequest request, CancellationToken cancellationToken = default)
    {
        const string Unreachable = "Connection failed: The configured REST API endpoint is invalid or unreachable.";
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return new RestDeliveryResult(false, null, Unreachable + " The URL must be an absolute http or https URL.");
        if (IsBlockedHost(uri) || await ResolvesToBlockedAddressAsync(uri, cancellationToken))
            return new RestDeliveryResult(false, null, "The endpoint host is a loopback or private address and is not allowed.");

        try
        {
            var secret = await _secrets.ResolveSecretAsync(tenantId, request.SecretReference, cancellationToken);
            var client = _httpClientFactory.CreateClient(nameof(RestDestinationDispatcher));
            string? bearer = null;
            if (request.AuthType == OAuthClientCredentials)
            {
                var token = await FetchOAuthTokenAsync(client, request.TokenUrl, request.ClientId, secret, cancellationToken);
                if (token.Error is not null) return new RestDeliveryResult(false, null, token.Error);
                bearer = token.Value;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var status = await ProbeAsync(HttpMethod.Head);
            if (status is 405 or 501) status = await ProbeAsync(HttpMethod.Get);

            return status switch
            {
                < 400 => new RestDeliveryResult(true, status, $"Connected. The endpoint answered {status}."),
                405 or 501 => new RestDeliveryResult(true, status, $"Connected. The endpoint exists and accepts only other methods ({status})."),
                401 or 403 => new RestDeliveryResult(false, status, $"The endpoint is reachable, but authentication was rejected ({status})."),
                _ => new RestDeliveryResult(false, status, $"Connection failed: The endpoint answered {status}."),
            };

            async Task<int> ProbeAsync(HttpMethod method)
            {
                using var message = new HttpRequestMessage(method, uri);
                foreach (var (name, value) in request.Headers) message.Headers.TryAddWithoutValidation(name, value);
                if (bearer is not null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                else ApplyAuth(message, request.AuthType, secret);
                using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                return (int)response.StatusCode;
            }
        }
        catch (InvalidOperationException ex)
        {
            return new RestDeliveryResult(false, null, ex.Message);
        }
        catch (HttpRequestException)
        {
            return new RestDeliveryResult(false, null, Unreachable);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new RestDeliveryResult(false, null, "Connection failed: The endpoint did not answer in time.");
        }
    }

    public const string OAuthClientCredentials = "OAuth 2.0 Client Credentials";

    private static async Task<(string? Value, string? Error)> FetchOAuthTokenAsync(HttpClient client, string? tokenUrl, string? clientId, string clientSecret, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrEmpty(clientSecret))
            return (null, "OAuth needs a client ID and a client secret.");
        if (!Uri.TryCreate(tokenUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return (null, "The OAuth token URL must be an absolute https URL.");
        if (IsBlockedHost(uri) || await ResolvesToBlockedAddressAsync(uri, cancellationToken))
            return (null, "The OAuth token host is a loopback or private address and is not allowed.");

        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
            }),
        };
        using var response = await client.SendAsync(tokenRequest, cancellationToken);
        if (!response.IsSuccessStatusCode) return (null, $"The OAuth token request failed (HTTP {(int)response.StatusCode}).");
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var token = doc.RootElement.TryGetProperty("access_token", out var t) ? t.GetString() : null;
            return string.IsNullOrEmpty(token) ? (null, "The OAuth response had no access token.") : (token, null);
        }
        catch (JsonException)
        {
            return (null, "The OAuth response was not valid JSON.");
        }
    }

    private static void ApplyAuth(HttpRequestMessage message, string authType, string secret)
    {
        if (string.IsNullOrEmpty(secret)) return;
        switch (authType)
        {
            case "Bearer Token":
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                break;
            case "API Key (Header)":
                message.Headers.TryAddWithoutValidation("X-API-Key", secret);
                break;
            case "Basic Auth":
                message.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)));
                break;
        }
    }

    private static async Task<bool> ResolvesToBlockedAddressAsync(Uri uri, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(uri.Host, out _)) return false;
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(uri.Host, cancellationToken);
            return addresses.Any(a => IsBlockedHost(new Uri($"http://{(a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{a}]" : a.ToString())}")));
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    internal static bool IsBlockedHost(Uri uri)
    {
        if (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(uri.Host, out var ip)) return false;
        if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
               (b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254));
    }

    // FR-7D.5: tables, lists and groups keep their nesting in XML.
    private static string ToXml(IReadOnlyDictionary<string, object?> payload) =>
        new XDocument(new XDeclaration("1.0", "UTF-8", null), BoldIdp.Application.Exports.StructuredPayload.ToXml(payload)).ToString();

}
