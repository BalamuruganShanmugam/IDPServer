namespace BoldIdp.Application.Exports.Connectors;

public enum ConnectorAuthentication
{
    None = 0,
    Bearer = 1,
    Basic = 2
}

/// <summary>Secrets for a destination. Never logged and never stored on the ExportJob or its snapshot.</summary>
public sealed record ConnectorCredentials(ConnectorAuthentication Scheme, string? Token = null, string? Username = null, string? Password = null)
{
    public static readonly ConnectorCredentials None = new(ConnectorAuthentication.None);

    public override string ToString() => $"ConnectorCredentials({Scheme})";
}

/// <summary>Supplies credentials by destination id; Sprint 1 keeps them out of the schema package.</summary>
public interface IConnectorCredentialProvider
{
    Task<ConnectorCredentials> GetAsync(string destinationId, CancellationToken cancellationToken = default);
}

/// <summary>Everything a connector needs for one delivery. <see cref="ExportJobId"/> is the idempotency key; <see cref="CorrelationId"/> matches the ExportJob.</summary>
public sealed record ConnectorContext(
    Guid ExportJobId,
    string CorrelationId,
    string EndpointUrl,
    string HttpMethod,
    string Payload,
    IReadOnlyDictionary<string, string>? Headers = null,
    ConnectorCredentials? Credentials = null,
    TimeSpan? Timeout = null);

/// <summary>A prepared outbound request, ready to send.</summary>
public sealed record ConnectorRequest(string Method, Uri Url, IReadOnlyDictionary<string, string> Headers, string Body, string ContentType, Guid ExportJobId, string CorrelationId, TimeSpan Timeout);

/// <summary>Raw response. <see cref="StatusCode"/> is null when the call timed out or could not be made.</summary>
public sealed record ConnectorResponse(int? StatusCode, string Body, bool TimedOut, TimeSpan Duration, string? Error = null);

/// <summary>Parsed delivery outcome with the DeliveryRecord failure codes of S-009A §8.</summary>
public sealed record ConnectorResult(bool Success, int? ResponseCode, string? FailureCode, string? FailureReason, bool Retryable, string ResponsePayload, TimeSpan Duration)
{
    public static ConnectorResult Ok(int code, string body, TimeSpan duration) => new(true, code, null, null, false, body, duration);
}

public static class ConnectorFailureCodes
{
    public const string ConnectorFailure = "ConnectorFailure";
    public const string AuthenticationFailure = "AuthenticationFailure";
    public const string DestinationUnavailable = "DestinationUnavailable";
    public const string Timeout = "Timeout";
}

/// <summary>Destination connector contract (S-009A §7).</summary>
public interface IDestinationConnector
{
    /// <summary>Returns configuration errors; empty when the context can be delivered.</summary>
    IReadOnlyList<string> ValidateConfiguration(ConnectorContext context);

    ConnectorRequest BuildRequest(ConnectorContext context);

    Task<ConnectorResponse> ExecuteAsync(ConnectorRequest request, CancellationToken cancellationToken = default);

    ConnectorResult ParseResponse(ConnectorResponse response);
}
