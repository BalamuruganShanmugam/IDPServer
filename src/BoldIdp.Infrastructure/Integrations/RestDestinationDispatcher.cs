namespace BoldIdp.Infrastructure.Integrations;

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Integrations;

public sealed class RestDestinationDispatcher : IRestDestinationDispatcher
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ISecretResolver _secrets;
    private readonly RestHostPolicy _hosts;

    public RestDestinationDispatcher(IHttpClientFactory httpClientFactory, ISecretResolver secrets, RestHostPolicy hosts)
    {
        _hosts = hosts;
        _httpClientFactory = httpClientFactory;
        _secrets = secrets;
    }

    public async Task<RestDeliveryResult> SendAsync(Guid tenantId, RestDeliveryRequest request, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return new RestDeliveryResult(false, null, "The endpoint URL must be an absolute http or https URL.");
        }

        // Checked again when the connection is made; here so that no secret is read for a refused server.
        if (await _hosts.RefusalAsync(uri, cancellationToken) is { } refused) return new RestDeliveryResult(false, null, refused);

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
            EnsureReadable(request.Url, request.Headers);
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
            if (RedirectProblem(response, "The endpoint") is { } redirect) return new RestDeliveryResult(false, code, redirect);
            return new RestDeliveryResult(response.IsSuccessStatusCode, code,
                response.IsSuccessStatusCode ? $"Delivered. The endpoint answered {code}." : $"The endpoint answered {code}.");
        }
        catch (InvalidOperationException ex)
        {
            return new RestDeliveryResult(false, null, ex.Message);
        }
        catch (HttpRequestException ex) when (ex.InnerException is SftpHostNotAllowedException refusal)
        {
            return new RestDeliveryResult(false, null, refusal.Message);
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
        if (await _hosts.RefusalAsync(uri, cancellationToken) is { } refused) return new RestDeliveryResult(false, null, refused);

        try
        {
            EnsureReadable(request.Url, request.Headers);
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
            string? redirect = null;
            var status = await ProbeAsync(HttpMethod.Head);
            if (status is 405 or 501) status = await ProbeAsync(HttpMethod.Get);

            if (redirect is not null) return new RestDeliveryResult(false, status, redirect);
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
                redirect = RedirectProblem(response, "The endpoint");
                return (int)response.StatusCode;
            }
        }
        catch (InvalidOperationException ex)
        {
            return new RestDeliveryResult(false, null, ex.Message);
        }
        catch (HttpRequestException ex) when (ex.InnerException is SftpHostNotAllowedException refusal)
        {
            return new RestDeliveryResult(false, null, refusal.Message);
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

    /// <summary>A header or URL that could not be decrypted is never sent.</summary>
    private static void EnsureReadable(string? url, IReadOnlyDictionary<string, string>? headers)
    {
        if (BoldIdp.Application.Integrations.SavedSecrets.IsEncrypted(url) || headers?.Values.Any(BoldIdp.Application.Integrations.SavedSecrets.IsEncrypted) == true)
        {
            throw new InvalidOperationException(BoldIdp.Application.Integrations.SavedSecrets.Unreadable);
        }
    }

    private async Task<(string? Value, string? Error)> FetchOAuthTokenAsync(HttpClient client, string? tokenUrl, string? clientId, string clientSecret, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrEmpty(clientSecret))
            return (null, "OAuth needs a client ID and a client secret.");
        if (!Uri.TryCreate(tokenUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return (null, "The OAuth token URL must be an absolute https URL.");
        if (await _hosts.RefusalAsync(uri, cancellationToken) is { } refused) return (null, $"The OAuth token URL: {refused}");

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
        if (RedirectProblem(response, "The OAuth token URL") is { } redirect) return (null, redirect);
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

    /// <summary>
    /// The error for an answer that redirects, or null. Redirects are never followed (the client is set up without them): the document
    /// and the secret would go to an address nobody chose or checked. Only the site is named; the full address may hold a key.
    /// </summary>
    private static string? RedirectProblem(HttpResponseMessage response, string what)
    {
        var code = (int)response.StatusCode;
        if (code is < 300 or > 399) return null;
        var to = response.Headers.Location is { } location && (location.IsAbsoluteUri || response.RequestMessage?.RequestUri is not null)
            ? $": it redirects to {(location.IsAbsoluteUri ? location : new Uri(response.RequestMessage!.RequestUri!, location)).GetLeftPart(UriPartial.Authority)}"
            : string.Empty;
        return $"{what} answered {code}{to}. Redirects are not followed. Enter the final address as the URL.";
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

    // FR-7D.5: tables, lists and groups keep their nesting in XML.
    private static string ToXml(IReadOnlyDictionary<string, object?> payload) =>
        new XDocument(new XDeclaration("1.0", "UTF-8", null), BoldIdp.Application.Exports.StructuredPayload.ToXml(payload)).ToString();

}
