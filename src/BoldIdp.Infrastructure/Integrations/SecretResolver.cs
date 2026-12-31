namespace BoldIdp.Infrastructure.Integrations;

using System;
using System.Threading;
using System.Threading.Tasks;
using BoldIdp.Application;
using BoldIdp.Application.Abstractions;
using BoldIdp.Domain.Integrations;

public sealed class SecretResolver : ISecretResolver
{
    private readonly IEnvironmentVariableRepository _repository;
    private readonly ISecretProtector _protector;

    public SecretResolver(IEnvironmentVariableRepository repository, ISecretProtector protector)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
    }

    public async Task<string> ResolveSecretAsync(Guid tenantId, string secretReference, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(secretReference))
        {
            return string.Empty;
        }

        if (secretReference.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
        {
            var varName = secretReference[4..].Trim();
            var variable = await _repository.GetByNameAsync(varName, DefaultTenant.VariablesOwner(tenantId), cancellationToken);
            if (variable == null)
            {
                throw new InvalidOperationException($"Referenced environment variable '{varName}' was not found.");
            }

            return _protector.Unprotect(variable.EncryptedValue);
        }

        if (BoldIdp.Application.Integrations.SavedSecrets.IsEncrypted(secretReference))
        {
            throw new InvalidOperationException(BoldIdp.Application.Integrations.SavedSecrets.Unreadable);
        }

        return secretReference;
    }
}
