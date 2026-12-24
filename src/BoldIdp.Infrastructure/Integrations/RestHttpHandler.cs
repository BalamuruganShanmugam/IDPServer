using System.Net;
using System.Net.Sockets;
using BoldIdp.Application.Integrations;

namespace BoldIdp.Infrastructure.Integrations;

/// <summary>Replaces how a REST connection to a checked address is opened. Not registered by the application.</summary>
public sealed record RestDial(Func<IPAddress, int, CancellationToken, Task<Stream>> ConnectAsync);

/// <summary>
/// The connections of REST destinations: no redirects, and every new connection checks the server's addresses and goes to a checked one,
/// so a later DNS answer cannot change the server.
/// </summary>
public static class RestHttpHandler
{
    /// <param name="dial">Opens the connection to a checked address; null for a normal TCP connection.</param>
    public static SocketsHttpHandler Create(RestHostPolicy policy, Func<IPAddress, int, CancellationToken, Task<Stream>>? dial = null, bool useProxy = true)
    {
        dial ??= DialAsync;
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = useProxy,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
                // The outgoing proxy set by the administrator is not a destination: it may be private, and it connects to the destination itself.
                var addresses = IsProxy(context) ? await Dns.GetHostAddressesAsync(host, cancellationToken) : await policy.ResolveAsync(host, port, cancellationToken);
                Exception? last = null;
                foreach (var address in addresses)
                {
                    try
                    {
                        return await dial(address, port, cancellationToken);
                    }
                    catch (SocketException ex)
                    {
                        last = ex; // the next checked address
                    }
                }

                throw last ?? new SocketException((int)SocketError.HostNotFound);
            },
        };
    }

    private static bool IsProxy(SocketsHttpConnectionContext context) =>
        context.InitialRequestMessage is { } request && (request.Method == HttpMethod.Connect || request.RequestUri is not { } url
            || !string.Equals(url.IdnHost, context.DnsEndPoint.Host, StringComparison.OrdinalIgnoreCase) || url.Port != context.DnsEndPoint.Port);

    private static async Task<Stream> DialAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
