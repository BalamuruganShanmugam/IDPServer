using System.Text.RegularExpressions;
using BoldIdp.Application.Abstractions;
using BoldIdp.Domain.Integrations;

namespace BoldIdp.Application.Integrations;

public enum EnvironmentVariableDeleteOutcome
{
    Deleted,
    NotFound,
    InUse,
}

public sealed record EnvironmentVariableDeleteResult(
    EnvironmentVariableDeleteOutcome Outcome,
    IReadOnlyList<string> ReferencedBy);

/// <summary>
/// Manages write-only environment variables. Values are encrypted before storage and
/// are only readable through <see cref="ResolveAsync"/> for server-side dispatch.
/// </summary>
public sealed class EnvironmentVariableService
{
    private readonly IEnvironmentVariableRepository _variables;
    private readonly IIntegrationDestinationRepository _destinations;
    private readonly ISecretProtector _protector;

    public EnvironmentVariableService(
        IEnvironmentVariableRepository variables,
        IIntegrationDestinationRepository destinations,
        ISecretProtector protector)
    {
        _variables = variables;
        _destinations = destinations;
        _protector = protector;
    }

    public async Task<IReadOnlyList<EnvironmentVariable>> ListAsync(Guid tenantId, CancellationToken ct = default) =>
        (await _variables.GetAllByTenantAsync(tenantId, ct)).ToList();

    /// <summary>Creates the variable, or replaces its value and description when the name exists.</summary>
    public async Task<EnvironmentVariable> UpsertAsync(
        Guid tenantId, string name, string value, string? description, string user, CancellationToken ct = default)
    {
        if (!EnvironmentVariable.IsValidName(name))
        {
            throw new ArgumentException("Name must be upper case letters, digits and underscores, starting with a letter.", nameof(name));
        }

        if (string.IsNullOrEmpty(value))
        {
            throw new ArgumentException("Value is required.", nameof(value));
        }

        var encrypted = _protector.Protect(value);
        var existing = await _variables.GetByNameAsync(name, tenantId, ct);
        if (existing is null)
        {
            return await _variables.CreateAsync(new EnvironmentVariable
            {
                TenantId = tenantId,
                Name = name,
                EncryptedValue = encrypted,
                Description = description ?? string.Empty,
                CreatedBy = user,
                UpdatedBy = user,
            }, ct);
        }

        existing.EncryptedValue = encrypted;
        existing.Description = description ?? existing.Description;
        existing.UpdatedBy = user;
        return await _variables.UpdateAsync(existing, ct);
    }

    /// <summary>Deletes the variable unless a destination still references it as <c>env:NAME</c>.</summary>
    public async Task<EnvironmentVariableDeleteResult> DeleteAsync(Guid tenantId, Guid id, CancellationToken ct = default)
    {
        var variable = await _variables.GetByIdAsync(id, tenantId, ct);
        if (variable is null)
        {
            return new(EnvironmentVariableDeleteOutcome.NotFound, Array.Empty<string>());
        }

        var referencing = await FindReferencingDestinationsAsync(tenantId, variable.Name, ct);
        if (referencing.Count > 0)
        {
            return new(EnvironmentVariableDeleteOutcome.InUse, referencing);
        }

        await _variables.DeleteAsync(id, tenantId, ct);
        return new(EnvironmentVariableDeleteOutcome.Deleted, Array.Empty<string>());
    }

    /// <summary>Returns the decrypted value, or null when the variable does not exist. For server-side use only.</summary>
    public async Task<string?> ResolveAsync(Guid tenantId, string name, CancellationToken ct = default)
    {
        var variable = await _variables.GetByNameAsync(name, tenantId, ct);
        return variable is null ? null : _protector.Unprotect(variable.EncryptedValue);
    }

    private async Task<IReadOnlyList<string>> FindReferencingDestinationsAsync(
        Guid tenantId, string name, CancellationToken ct)
    {
        var pattern = new Regex($"env:{Regex.Escape(name)}(?![A-Za-z0-9_])", RegexOptions.CultureInvariant);
        var destinations = (await _destinations.GetAllByTenantAsync(tenantId, ct)).ToList();
        // The organisation's destinations are stored under the fixed integrations ID.
        if (tenantId == DefaultTenant.Id) destinations.AddRange(await _destinations.GetAllByTenantAsync(DefaultTenant.IntegrationsId, ct));
        return destinations
            .Where(d => pattern.IsMatch(d.CredentialPath) || pattern.IsMatch(d.ConfigurationJson))
            .Select(d => d.Name)
            .ToList();
    }
}
