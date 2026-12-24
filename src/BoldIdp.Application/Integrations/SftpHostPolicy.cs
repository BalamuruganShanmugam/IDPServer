using System.Net;
using System.Net.Sockets;
using BoldIdp.Application.EmailIntake;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Integrations;

/// <summary>Configuration section "Sftp": rules shared by SFTP sources and SFTP destinations.</summary>
public sealed class SftpHostOptions
{
    public const string SectionName = "Sftp";

    /// <summary>
    /// Servers on a private network that may be used, each as <c>name:port</c> (<c>[address]:port</c> for IPv6). The name must be
    /// exactly what the source or destination uses. No wildcards. Loopback, link-local and metadata addresses stay blocked.
    /// </summary>
    public List<string> AllowedPrivateServers { get; set; } = new();
}

/// <summary>The address may not be used. The message is safe to show and names no address.</summary>
public sealed class SftpHostNotAllowedException(string message) : Exception(message);

/// <summary>
/// Decides which addresses an SFTP source or destination may connect to. Callers must connect to a returned address, not to the
/// name, so that a later DNS answer cannot change the server that was checked.
/// </summary>
public sealed class SftpHostPolicy
{
    public const string PrivateNetworkMessage = "This server is on a private network. Ask an administrator to allow it.";
    public const string NeverAllowedMessage = "This server address is not allowed.";

    // Cloud metadata and platform addresses outside the link-local range.
    private static readonly IPAddress[] Metadata = { IPAddress.Parse("fd00:ec2::254"), IPAddress.Parse("100.100.100.200"), IPAddress.Parse("168.63.129.16") };

    private readonly HashSet<(string Host, int Port)> _allowed;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;

    public SftpHostPolicy(IOptions<SftpHostOptions> options) : this(options.Value, Dns.GetHostAddressesAsync)
    {
    }

    public SftpHostPolicy(SftpHostOptions options, Func<string, CancellationToken, Task<IPAddress[]>> resolve)
    {
        _allowed = options.AllowedPrivateServers.Select(e => Parse(e) ?? throw new OptionsValidationException(SftpHostOptions.SectionName, typeof(SftpHostOptions), [EntryError(e)])).ToHashSet();
        _resolve = resolve;
    }

    /// <summary>The first setting entry that cannot be used, as a message; null when all are valid.</summary>
    public static string? FirstError(SftpHostOptions options) =>
        options.AllowedPrivateServers.FirstOrDefault(e => Parse(e) is null) is { } bad ? EntryError(bad) : null;

    /// <summary>
    /// The addresses to connect to, in the order the name service gave them. Throws <see cref="SftpHostNotAllowedException"/> when any
    /// of them is not allowed, and <see cref="SocketException"/> when the name cannot be resolved.
    /// </summary>
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        var name = Normalize(host);
        var addresses = IPAddress.TryParse(name, out var literal) ? new[] { literal } : await _resolve(name, cancellationToken);
        if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);

        addresses = addresses.Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).Distinct().ToArray();
        if (addresses.Any(a => ImapHostPolicy.IsBlocked(a, allowPrivate: true) || Metadata.Contains(a))) throw new SftpHostNotAllowedException(NeverAllowedMessage);
        if (addresses.Any(a => ImapHostPolicy.IsBlocked(a, allowPrivate: false)) && !_allowed.Contains((name, port))) throw new SftpHostNotAllowedException(PrivateNetworkMessage);
        return addresses;
    }

    /// <summary>For a save: the reason the server may not be used, or null. A name that cannot be resolved now is not a reason.</summary>
    public async Task<string?> RefusalAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        try
        {
            await ResolveAsync(host, port, cancellationToken);
            return null;
        }
        catch (SftpHostNotAllowedException ex)
        {
            return ex.Message;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private static (string Host, int Port)? Parse(string? entry)
    {
        var value = (entry ?? string.Empty).Trim();
        var colon = value.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(value[(colon + 1)..], out var port) || port is < 1 or > 65535) return null;
        var host = value[..colon];
        if (host.Contains(':') && !(host.StartsWith('[') && host.EndsWith(']'))) return null; // IPv6 needs brackets
        host = Normalize(host);
        return Uri.CheckHostName(host) == UriHostNameType.Unknown ? null : (host, port);
    }

    private static string Normalize(string host)
    {
        var name = host.Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        return IPAddress.TryParse(name, out var address) ? (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString() : name;
    }

    private static string EntryError(string? entry) => $"Sftp:AllowedPrivateServers has an entry that is not name:port: \"{entry}\".";
}
