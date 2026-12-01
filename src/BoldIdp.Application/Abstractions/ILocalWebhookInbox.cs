namespace BoldIdp.Application.Abstractions;

public interface ILocalWebhookInbox
{
    string RootPath { get; }

    Task<LocalInboxDelivery> WriteAsync(Guid destinationId, string payloadJson, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LocalInboxDelivery>> ListAsync(Guid destinationId, CancellationToken cancellationToken = default);

    Task<bool> ProbeAsync(CancellationToken cancellationToken = default);
}

public sealed record LocalInboxDelivery(
    Guid DeliveryId,
    Guid DestinationId,
    string RelativePath,
    DateTimeOffset WrittenAtUtc,
    string PayloadJson);
