using System.Text.Json;
using BoldIdp.Application.Abstractions;

namespace BoldIdp.Infrastructure.Integrations;

/// <summary>
/// Writes destination deliveries as JSON files on the API host.
/// No outbound network call and no credential.
/// </summary>
public sealed class LocalWebhookInbox : ILocalWebhookInbox
{
    private readonly string _rootPath;

    public LocalWebhookInbox()
    {
        _rootPath = Path.Combine(AppContext.BaseDirectory, "App_Data", "webhook-inbox");
    }

    public string RootPath => _rootPath;

    public async Task<LocalInboxDelivery> WriteAsync(Guid destinationId, string payloadJson, CancellationToken cancellationToken = default)
    {
        var deliveryId = Guid.NewGuid();
        var folder = Path.Combine(_rootPath, destinationId.ToString("N"));
        Directory.CreateDirectory(folder);
        var fileName = $"{deliveryId:N}.json";
        var fullPath = Path.Combine(folder, fileName);
        await File.WriteAllTextAsync(fullPath, payloadJson, cancellationToken);
        return new LocalInboxDelivery(
            deliveryId,
            destinationId,
            Path.Combine(destinationId.ToString("N"), fileName),
            DateTimeOffset.UtcNow,
            payloadJson);
    }

    public async Task<IReadOnlyList<LocalInboxDelivery>> ListAsync(Guid destinationId, CancellationToken cancellationToken = default)
    {
        var folder = Path.Combine(_rootPath, destinationId.ToString("N"));
        if (!Directory.Exists(folder))
        {
            return Array.Empty<LocalInboxDelivery>();
        }

        var files = Directory.GetFiles(folder, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
        var deliveries = new List<LocalInboxDelivery>(files.Length);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var json = await File.ReadAllTextAsync(file, cancellationToken);
            Guid deliveryId = Guid.Empty;
            try
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.TryGetProperty("deliveryId", out var idElement)
                    && Guid.TryParse(idElement.GetString(), out var parsed))
                {
                    deliveryId = parsed;
                }
            }
            catch (JsonException)
            {
                deliveryId = Guid.Empty;
            }

            deliveries.Add(new LocalInboxDelivery(
                deliveryId,
                destinationId,
                Path.Combine(destinationId.ToString("N"), Path.GetFileName(file)),
                new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero),
                json));
        }

        return deliveries;
    }

    public async Task<bool> ProbeAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_rootPath);
        var probe = Path.Combine(_rootPath, $".probe-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(probe, "ok", cancellationToken);
        File.Delete(probe);
        return true;
    }
}
