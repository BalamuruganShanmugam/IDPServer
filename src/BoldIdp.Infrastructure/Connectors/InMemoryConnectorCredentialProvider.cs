using System.Collections.Concurrent;
using BoldIdp.Application.Exports.Connectors;

namespace BoldIdp.Infrastructure.Connectors;

/// <summary>In-memory credential store (Sprint 1). Unknown destinations get no authentication.</summary>
public sealed class InMemoryConnectorCredentialProvider : IConnectorCredentialProvider
{
    private readonly ConcurrentDictionary<string, ConnectorCredentials> _credentials = new(StringComparer.Ordinal);

    public void Set(string destinationId, ConnectorCredentials credentials) => _credentials[destinationId] = credentials;

    public Task<ConnectorCredentials> GetAsync(string destinationId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_credentials.TryGetValue(destinationId, out var c) ? c : ConnectorCredentials.None);
}
