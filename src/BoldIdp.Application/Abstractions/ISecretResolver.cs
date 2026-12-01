namespace BoldIdp.Application.Abstractions;

public interface ISecretResolver
{
    Task<string> ResolveSecretAsync(Guid tenantId, string secretReference, CancellationToken cancellationToken = default);
}
