using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using BoldIdp.Application.Exports.Connectors;
using BoldIdp.Application.Integrations;

namespace BoldIdp.Infrastructure.Connectors;

/// <summary>
/// REST connector (S-009A §7, priority 1): POST or PUT of a JSON payload with optional Bearer or Basic authentication and custom headers.
/// Every request carries Idempotency-Key (the ExportJobId) and X-Correlation-Id. Only absolute https endpoints are accepted.
/// </summary>
public sealed class RestDestinationConnector : IDestinationConnector
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string CorrelationIdHeader = "X-Correlation-Id";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", IdempotencyKeyHeader, CorrelationIdHeader, "Content-Type", "Content-Length", "Host"
    };

    private readonly HttpClient _client;

    public RestDestinationConnector(HttpClient client) => _client = client;

    public IReadOnlyList<string> ValidateConfiguration(ConnectorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var errors = new List<string>();
        if (!Uri.TryCreate(context.EndpointUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
            errors.Add("Endpoint URL must be an absolute https URL without credentials.");
        if (!string.Equals(context.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase) && !string.Equals(context.HttpMethod, "PUT", StringComparison.OrdinalIgnoreCase))
            errors.Add("HTTP method must be POST or PUT.");
        if (string.IsNullOrWhiteSpace(context.Payload))
            errors.Add("Payload is required.");
        if (string.IsNullOrWhiteSpace(context.CorrelationId))
            errors.Add("CorrelationId is required.");
        if (context.Headers is not null)
        {
            foreach (var name in context.Headers.Keys.Where(ReservedHeaders.Contains))
                errors.Add($"Header '{name}' is reserved.");
        }

        var c = context.Credentials;
        if (c?.Scheme == ConnectorAuthentication.Bearer && string.IsNullOrWhiteSpace(c.Token))
            errors.Add("Bearer authentication requires a token.");
        if (c?.Scheme == ConnectorAuthentication.Basic && (string.IsNullOrEmpty(c.Username) || c.Password is null))
            errors.Add("Basic authentication requires a username and password.");
        return errors;
    }

    public ConnectorRequest BuildRequest(ConnectorContext context)
    {
        var errors = ValidateConfiguration(context);
        if (errors.Count > 0) throw new ArgumentException(string.Join(" ", errors), nameof(context));

        var headers = new Dictionary<string, string>(context.Headers ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase)
        {
            [IdempotencyKeyHeader] = context.ExportJobId.ToString(),
            [CorrelationIdHeader] = context.CorrelationId
        };

        var c = context.Credentials;
        if (c?.Scheme == ConnectorAuthentication.Bearer)
            headers["Authorization"] = $"Bearer {c.Token}";
        else if (c?.Scheme == ConnectorAuthentication.Basic)
            headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{c.Username}:{c.Password}"));

        return new ConnectorRequest(context.HttpMethod.ToUpperInvariant(), new Uri(context.EndpointUrl), headers, context.Payload, "application/json", context.ExportJobId, context.CorrelationId, context.Timeout ?? DefaultTimeout);
    }

    public async Task<ConnectorResponse> ExecuteAsync(ConnectorRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var watch = Stopwatch.StartNew();
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url)
        {
            Content = new StringContent(request.Body, Encoding.UTF8, new MediaTypeHeaderValue(request.ContentType))
        };
        foreach (var (name, value) in request.Headers)
        {
            if (string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase))
                message.Headers.TryAddWithoutValidation(name, value);
            else if (!message.Headers.TryAddWithoutValidation(name, value))
                message.Content.Headers.TryAddWithoutValidation(name, value);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(request.Timeout);
        try
        {
            using var response = await _client.SendAsync(message, timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);
            return new ConnectorResponse((int)response.StatusCode, body, false, watch.Elapsed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ConnectorResponse(null, string.Empty, true, watch.Elapsed, "Request timed out.");
        }
        catch (HttpRequestException ex)
        {
            return new ConnectorResponse(null, string.Empty, false, watch.Elapsed, (ex.InnerException as SftpHostNotAllowedException)?.Message ?? ex.GetType().Name);
        }
    }

    public ConnectorResult ParseResponse(ConnectorResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.TimedOut)
            return new(false, null, ConnectorFailureCodes.Timeout, "Request timed out.", true, string.Empty, response.Duration);
        if (response.StatusCode is not { } code)
            return new(false, null, ConnectorFailureCodes.DestinationUnavailable, response.Error ?? "Destination unavailable.", true, string.Empty, response.Duration);

        return code switch
        {
            200 or 201 => ConnectorResult.Ok(code, response.Body, response.Duration),
            >= 300 and < 400 => new(false, code, ConnectorFailureCodes.ConnectorFailure, $"Destination answered with a redirect (HTTP {code}). Redirects are not followed. Enter the final address as the endpoint URL.", false, response.Body, response.Duration),
            401 or 403 => new(false, code, ConnectorFailureCodes.AuthenticationFailure, $"Destination rejected credentials (HTTP {code}).", false, response.Body, response.Duration),
            429 => new(false, code, ConnectorFailureCodes.ConnectorFailure, "Destination rate limit reached (HTTP 429).", true, response.Body, response.Duration),
            >= 500 => new(false, code, ConnectorFailureCodes.ConnectorFailure, $"Destination error (HTTP {code}).", true, response.Body, response.Duration),
            _ => new(false, code, ConnectorFailureCodes.ConnectorFailure, $"Destination rejected the request (HTTP {code}).", false, response.Body, response.Duration)
        };
    }
}
