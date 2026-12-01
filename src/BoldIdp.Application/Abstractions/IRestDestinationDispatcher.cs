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

public sealed record RestDeliveryResult(bool Success, int? StatusCode, string Message);

public interface IRestDestinationDispatcher
{
    Task<RestDeliveryResult> SendAsync(Guid tenantId, RestDeliveryRequest request, CancellationToken cancellationToken = default);
}
