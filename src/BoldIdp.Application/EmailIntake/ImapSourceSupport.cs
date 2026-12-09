using System.Net;
using System.Net.Sockets;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.EmailIntake;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.EmailIntake;

/// <summary>Decides which IMAP server addresses Bold IDP may connect to, so a source cannot be used to reach internal services (SSRF).</summary>
public static class ImapHostPolicy
{
    /// <summary>True when connecting to the address is not allowed.</summary>
    public static bool IsBlocked(IPAddress address, bool allowPrivate)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal || address.IsIPv6Multicast)
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var first = address.GetAddressBytes()[0];
            return !allowPrivate && (first & 0xFE) == 0xFC; // fc00::/7 unique local
        }

        var b = address.GetAddressBytes();
        if (b[0] == 169 && b[1] == 254) return true;          // link-local, cloud metadata
        if (b[0] == 0 || b[0] >= 224) return true;            // "this" network, multicast, reserved
        return !allowPrivate && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] is >= 64 and <= 127));
    }

    /// <summary>Resolves the host and returns the addresses that may be used. Throws when none may.</summary>
    public static async Task<IReadOnlyList<IPAddress>> ResolveAllowedAsync(string host, bool allowPrivate, CancellationToken cancellationToken)
    {
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(host, out var literal) ? new[] { literal } : await Dns.GetHostAddressesAsync(host, cancellationToken);
        }
        catch (SocketException)
        {
            throw new MailboxTransientException($"{host} could not be found. Check the server name.");
        }

        var allowed = addresses.Where(a => !IsBlocked(a, allowPrivate)).ToArray();
        if (allowed.Length == 0)
        {
            throw new MailboxAccessException($"{host} is not an allowed IMAP server address.");
        }

        return allowed;
    }
}

/// <summary>
/// Wraps the Microsoft 365 / Gmail access so generic IMAP sources get their credential (username, password, server) from the
/// encrypted connection store. Other source types pass straight through.
/// </summary>
public sealed class ImapAwareMailboxAccess : IMailboxAccess
{
    private readonly IMailboxAccess _inner;
    private readonly IMailboxConnectionStore _connections;
    private readonly ISecretResolver _secretResolver;

    public ImapAwareMailboxAccess(IMailboxAccess inner, IMailboxConnectionStore connections, ISecretResolver secretResolver)
    {
        _inner = inner;
        _connections = connections;
        _secretResolver = secretResolver;
    }

    public string Mode => _inner.Mode;

    public Task<MailboxCredential> ResolveAsync(Guid tenantId, EmailSourceType type, string? account, Guid? connectionId, CancellationToken cancellationToken = default) =>
        type == EmailSourceType.Imap ? ResolveImapAsync(tenantId, connectionId, null, EmailIntakeRules.DefaultImapPort, cancellationToken) : _inner.ResolveAsync(tenantId, type, account, connectionId, cancellationToken);

    public Task<MailboxCredential> GetCredentialAsync(EmailSource source, CancellationToken cancellationToken = default) =>
        source.Type == EmailSourceType.Imap ? ResolveImapAsync(source.TenantId, source.ConnectionId, source.ImapHost, source.ImapPort, cancellationToken) : _inner.GetCredentialAsync(source, cancellationToken);

    public async Task ReleaseAsync(Guid tenantId, Guid? connectionId, CancellationToken cancellationToken = default)
    {
        if (connectionId is null)
        {
            return;
        }

        var connection = await _connections.GetAsync(tenantId, connectionId.Value, cancellationToken);
        if (connection?.Type == EmailSourceType.Imap)
        {
            await _connections.DeleteAsync(tenantId, connection.Id, cancellationToken);
            return;
        }

        await _inner.ReleaseAsync(tenantId, connectionId, cancellationToken);
    }

    private async Task<MailboxCredential> ResolveImapAsync(Guid tenantId, Guid? connectionId, string? host, int port, CancellationToken cancellationToken)
    {
        var connection = connectionId is null ? null : await _connections.GetAsync(tenantId, connectionId.Value, cancellationToken);
        if (connection is null || connection.Type != EmailSourceType.Imap)
        {
            throw new MailboxAuthenticationException("The saved password was not found. Enter the password again.");
        }

        var password = await SftpSourceService.ResolvePasswordAsync(_secretResolver, tenantId, connection.RefreshToken, cancellationToken);
        return new MailboxCredential(connection.Account, password ?? string.Empty, host, port);
    }
}
