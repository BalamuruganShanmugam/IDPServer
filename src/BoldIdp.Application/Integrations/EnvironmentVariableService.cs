using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Ai;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.EmailIntake;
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
    IReadOnlyList<string> ReferencedBy)
{
    /// <summary>What the user is told when the variable is still used.</summary>
    public string InUseMessage => $"Cannot delete this variable because it is used by: {string.Join(", ", ReferencedBy)}. Choose another secret there first.";
}

/// <summary>
/// Manages write-only environment variables. Values are encrypted before storage and
/// are only readable through <see cref="ResolveAsync"/> for server-side dispatch.
/// </summary>
public sealed class EnvironmentVariableService
{
    private readonly IEnvironmentVariableRepository _variables;
    private readonly IIntegrationDestinationRepository _destinations;
    private readonly ISecretProtector _protector;
    private readonly IAiSettingsRepository? _ai;
    private readonly ISftpSourceRepository? _sftpSources;
    private readonly ISftpSecretProtector? _sftpSecrets;
    private readonly IEmailSourceRepository? _emailSources;
    private readonly IMailboxConnectionStore? _mailboxes;
    private readonly IIntegrationSourceRepository? _otherSources;

    public EnvironmentVariableService(
        IEnvironmentVariableRepository variables,
        IIntegrationDestinationRepository destinations,
        ISecretProtector protector,
        IAiSettingsRepository? ai = null,
        ISftpSourceRepository? sftpSources = null,
        ISftpSecretProtector? sftpSecrets = null,
        IEmailSourceRepository? emailSources = null,
        IMailboxConnectionStore? mailboxes = null,
        IIntegrationSourceRepository? otherSources = null)
    {
        _variables = variables;
        _destinations = destinations;
        _protector = protector;
        _ai = ai;
        _sftpSources = sftpSources;
        _sftpSecrets = sftpSecrets;
        _emailSources = emailSources;
        _mailboxes = mailboxes;
        _otherSources = otherSources;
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

    /// <summary>Changes the value, the description or both. What is not given stays. Null when the variable does not exist.</summary>
    public async Task<EnvironmentVariable?> UpdateAsync(
        Guid tenantId, Guid id, string? value, string? description, string user, CancellationToken ct = default)
    {
        var existing = await _variables.GetByIdAsync(id, tenantId, ct);
        if (existing is null)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(value))
        {
            return await UpsertAsync(tenantId, existing.Name, value, description ?? existing.Description, user, ct);
        }

        if (description is null)
        {
            return existing;
        }

        existing.Description = description;
        existing.UpdatedBy = user;
        return await _variables.UpdateAsync(existing, ct);
    }

    /// <summary>Deletes the variable unless a destination, a source or the AI settings still reference it as <c>env:NAME</c>.</summary>
    public async Task<EnvironmentVariableDeleteResult> DeleteAsync(Guid tenantId, Guid id, CancellationToken ct = default)
    {
        var variable = await _variables.GetByIdAsync(id, tenantId, ct);
        if (variable is null)
        {
            return new(EnvironmentVariableDeleteOutcome.NotFound, Array.Empty<string>());
        }

        var referencing = new List<string>(await FindReferencingDestinationsAsync(tenantId, variable.Name, ct));
        referencing.AddRange(await FindOtherReferencesAsync(tenantId, variable.Name, ct));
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

    /// <summary>The AI settings and the sources that use the variable, as names for people, such as "SFTP source Suppliers".</summary>
    private async Task<IReadOnlyList<string>> FindOtherReferencesAsync(Guid tenantId, string name, CancellationToken ct)
    {
        var found = new List<string>();
        if (_ai is not null && IsReferenceTo((await _ai.GetAsync(tenantId, ct))?.ApiKeyReference, name))
        {
            found.Add("AI settings");
        }

        // Records stored under the fixed integrations ID use the organisation's variables too.
        foreach (var owner in tenantId == DefaultTenant.Id ? new[] { tenantId, DefaultTenant.IntegrationsId } : new[] { tenantId })
        {
            if (_sftpSources is not null && _sftpSecrets is not null)
            {
                foreach (var source in await _sftpSources.ListAsync(owner, ct))
                {
                    if (source.Secrets.ProtectedPassword is { } password && IsReferenceTo(ReadOrNull(() => _sftpSecrets.Unprotect(password)), name))
                    {
                        found.Add($"SFTP source {source.Name}");
                    }
                }
            }

            if (_emailSources is not null && _mailboxes is not null)
            {
                foreach (var source in await _emailSources.ListAsync(owner, ct))
                {
                    if (source.Type == EmailSourceType.Imap && source.ConnectionId is { } connectionId
                        && IsReferenceTo((await _mailboxes.GetAsync(owner, connectionId, ct))?.RefreshToken, name))
                    {
                        found.Add($"email source {source.Name}");
                    }
                }
            }

            if (_otherSources is not null)
            {
                var pattern = ReferencePattern(name);
                found.AddRange((await _otherSources.GetAllByTenantAsync(owner, ct))
                    .Where(s => pattern.IsMatch(s.CredentialPath ?? string.Empty) || pattern.IsMatch(s.ConfigurationJson ?? string.Empty))
                    .Select(s => $"source {s.Name}"));
            }
        }

        return found;
    }

    /// <summary>A secret that can no longer be decrypted works nowhere, so it does not keep the variable in use.</summary>
    private static string? ReadOrNull(Func<string> unprotect)
    {
        try
        {
            return unprotect();
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Same reading as the secret resolver: any case of "env:", spaces around the name ignored.</summary>
    private static bool IsReferenceTo(string? value, string name) =>
        value is not null && value.StartsWith("env:", StringComparison.OrdinalIgnoreCase) && value[4..].Trim() == name;

    private static Regex ReferencePattern(string name) =>
        new($"env:{Regex.Escape(name)}(?![A-Za-z0-9_])", RegexOptions.CultureInvariant);

    private async Task<IReadOnlyList<string>> FindReferencingDestinationsAsync(
        Guid tenantId, string name, CancellationToken ct)
    {
        var pattern = ReferencePattern(name);
        var destinations = (await _destinations.GetAllByTenantAsync(tenantId, ct)).ToList();
        // The organisation's destinations are stored under the fixed integrations ID.
        if (tenantId == DefaultTenant.Id) destinations.AddRange(await _destinations.GetAllByTenantAsync(DefaultTenant.IntegrationsId, ct));
        return destinations
            .Where(d => pattern.IsMatch(d.CredentialPath) || pattern.IsMatch(d.ConfigurationJson))
            .Select(d => d.Name)
            .ToList();
    }
}
