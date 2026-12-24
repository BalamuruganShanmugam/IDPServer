using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Integrations;

/// <summary>Configuration section "Rest": rules for REST destinations.</summary>
public sealed class RestHostOptions
{
    public const string SectionName = "Rest";

    /// <summary>As <see cref="SftpHostOptions.AllowedPrivateServers"/>, for REST destinations and their OAuth token addresses.</summary>
    public List<string> AllowedPrivateServers { get; set; } = new();
}

/// <summary>Decides which addresses a REST destination may connect to: the rules of <see cref="SftpHostPolicy"/> with a list of its own.</summary>
public sealed class RestHostPolicy
{
    private readonly SftpHostPolicy _rules;

    public RestHostPolicy(IOptions<RestHostOptions> options) : this(options.Value, Dns.GetHostAddressesAsync)
    {
    }

    public RestHostPolicy(RestHostOptions options, Func<string, CancellationToken, Task<IPAddress[]>> resolve) =>
        _rules = new SftpHostPolicy(new SftpHostOptions { AllowedPrivateServers = options.AllowedPrivateServers }, resolve);

    public static bool IsValid(RestHostOptions options) =>
        SftpHostPolicy.FirstError(new SftpHostOptions { AllowedPrivateServers = options.AllowedPrivateServers }) is null;

    /// <summary>The addresses to connect to; the same exceptions as <see cref="SftpHostPolicy.ResolveAsync"/>.</summary>
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        var addresses = await _rules.ResolveAsync(host, port, cancellationToken);
        // Refused for REST before this policy existed (fec0::/10, retired site-local addresses).
        return addresses.Any(a => a.IsIPv6SiteLocal) ? throw new SftpHostNotAllowedException(SftpHostPolicy.NeverAllowedMessage) : addresses;
    }

    /// <summary>The reason the address may not be used, or null. A name that cannot be resolved now is not a reason: connecting checks again.</summary>
    public async Task<string?> RefusalAsync(Uri url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        try
        {
            await ResolveAsync(url.IdnHost, url.Port, cancellationToken);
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
}
