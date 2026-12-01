namespace BoldIdp.Application.Abstractions;

public interface ISimpleIntegrationTrialService
{
    Task EnsureWebUploadSourceAsync(CancellationToken cancellationToken = default);

    Task<SimpleTrialTestResult> TestLocalInboxAsync(Guid destinationId, CancellationToken cancellationToken = default);

    Task<SimpleTrialDeliveryResult> DeliverToLocalInboxAsync(
        Guid destinationId,
        IReadOnlyCollection<Guid> documentIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LocalInboxDelivery>> ListInboxAsync(Guid destinationId, CancellationToken cancellationToken = default);
}

public sealed record SimpleTrialTestResult(bool Success, string Message);

public sealed record SimpleTrialDeliveryResult(
    Guid DeliveryJobId,
    int DocumentCount,
    int DeliveredCount,
    IReadOnlyList<string> Files);
