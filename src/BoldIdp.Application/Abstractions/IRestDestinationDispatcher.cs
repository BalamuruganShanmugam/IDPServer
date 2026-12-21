namespace BoldIdp.Application.Abstractions;

public sealed record RestDeliveryRequest(
    string Url,
    string Method,
    string Format,
    string AuthType,
    string SecretReference,
    IReadOnlyDictionary<string, string> Headers,
    IReadOnlyDictionary<string, object?> Payload,
    string? TokenUrl = null,
    string? ClientId = null);

public sealed record RestTestRequest(
    string Url,
    string AuthType,
    string SecretReference,
    IReadOnlyDictionary<string, string> Headers,
    string? TokenUrl = null,
    string? ClientId = null);

public sealed record RestDeliveryResult(bool Success, int? StatusCode, string Message);

public interface IRestDestinationDispatcher
{
    Task<RestDeliveryResult> SendAsync(Guid tenantId, RestDeliveryRequest request, CancellationToken cancellationToken = default);

    /// <summary>Checks the endpoint with a non-mutating request (HEAD, then GET); never sends POST, PUT, PATCH or DELETE.</summary>
    Task<RestDeliveryResult> TestAsync(Guid tenantId, RestTestRequest request, CancellationToken cancellationToken = default);
}
