using System.Text.Json;
using BoldIdp.Application.Abstractions;
using BoldIdp.Domain.Integrations;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Infrastructure.Integrations;

public static class BuiltinWebUploadSource
{
    private static readonly Guid TenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    public static async Task EnsureAsync(IIntegrationSourceRepository sources, CancellationToken cancellationToken = default)
    {
        var existing = await sources.GetAllByTenantAsync(TenantId, cancellationToken);
        if (existing.Any(source => source.SourceType == IntegrationSourceType.WebUpload))
        {
            return;
        }

        await sources.CreateAsync(new IntegrationSource
        {
            TenantId = TenantId,
            Name = SimpleIntegrationTrialService.WebUploadSourceName,
            SourceType = IntegrationSourceType.WebUpload,
            AuthMethod = AuthenticationMethod.None,
            CredentialRef = CredentialReference.EnvironmentVariable,
            CredentialPath = string.Empty,
            ConfigurationJson = """{"maxFilesPerRequest":20,"maxFileSizeMb":50,"fileTypes":["pdf","docx","png","jpg","jpeg"]}""",
            Notes = "Built-in source. No credential and no network change.",
            Status = IntegrationConfigStatus.Active,
            IsEnabled = true,
            CreatedBy = "system",
            UpdatedBy = "system",
        }, cancellationToken);
    }
}

public sealed class SimpleIntegrationTrialService : ISimpleIntegrationTrialService
{
    public const string WebUploadSourceName = "Web upload";
    private static readonly Guid TenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly IIntegrationSourceRepository _sources;
    private readonly IIntegrationDestinationRepository _destinations;
    private readonly ILocalWebhookInbox _inbox;
    private readonly ILogger<SimpleIntegrationTrialService> _logger;

    public SimpleIntegrationTrialService(
        IIntegrationSourceRepository sources,
        IIntegrationDestinationRepository destinations,
        ILocalWebhookInbox inbox,
        ILogger<SimpleIntegrationTrialService> logger)
    {
        _sources = sources;
        _destinations = destinations;
        _inbox = inbox;
        _logger = logger;
    }

    public Task EnsureWebUploadSourceAsync(CancellationToken cancellationToken = default)
    {
        return BuiltinWebUploadSource.EnsureAsync(_sources, cancellationToken);
    }

    public async Task<SimpleTrialTestResult> TestLocalInboxAsync(Guid destinationId, CancellationToken cancellationToken = default)
    {
        var destination = await RequireLocalInboxAsync(destinationId, cancellationToken);
        await _inbox.ProbeAsync(cancellationToken);
        destination.LastTestResult = ConnectionTestResult.Success;
        destination.LastTestedAtUtc = DateTimeOffset.UtcNow;
        destination.Status = IntegrationConfigStatus.Tested;
        destination.UpdatedBy = "system";
        await _destinations.UpdateAsync(destination, cancellationToken);
        return new SimpleTrialTestResult(true, "Local webhook inbox is writable. No outbound call was made.");
    }

    public async Task<SimpleTrialDeliveryResult> DeliverToLocalInboxAsync(
        Guid destinationId,
        IReadOnlyCollection<Guid> documentIds,
        CancellationToken cancellationToken = default)
    {
        var destination = await RequireLocalInboxAsync(destinationId, cancellationToken);
        var files = new List<string>();
        foreach (var documentId in documentIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var deliveryId = Guid.NewGuid();
            var payload = JsonSerializer.Serialize(new
            {
                eventId = deliveryId,
                eventType = "document.approved",
                deliveryId,
                destinationId,
                documentId,
                occurredAtUtc = DateTimeOffset.UtcNow,
                data = new { documentId, source = "web-upload" },
            });
            var written = await _inbox.WriteAsync(destinationId, payload, cancellationToken);
            files.Add(written.RelativePath);
        }

        destination.LastDeliveryAtUtc = DateTimeOffset.UtcNow;
        destination.TotalDocumentsDelivered += files.Count;
        destination.Status = IntegrationConfigStatus.Active;
        destination.UpdatedBy = "system";
        await _destinations.UpdateAsync(destination, cancellationToken);

        return new SimpleTrialDeliveryResult(Guid.NewGuid(), documentIds.Count, files.Count, files);
    }

    public Task<IReadOnlyList<LocalInboxDelivery>> ListInboxAsync(Guid destinationId, CancellationToken cancellationToken = default)
    {
        return _inbox.ListAsync(destinationId, cancellationToken);
    }

    private async Task<IntegrationDestination> RequireLocalInboxAsync(Guid destinationId, CancellationToken cancellationToken)
    {
        var destination = await _destinations.GetByIdAsync(destinationId, TenantId, cancellationToken)
            ?? throw new InvalidOperationException("Destination was not found.");

        if (destination.DestinationType != IntegrationDestinationType.RESTWebhook
            || !IsLocalInbox(destination.ConfigurationJson))
        {
            throw new InvalidOperationException("This action is only available for a local webhook inbox destination.");
        }

        return destination;
    }

    public static bool IsLocalInbox(string? configurationJson)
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


