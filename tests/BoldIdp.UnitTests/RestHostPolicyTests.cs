using System.Net;
using System.Net.Sockets;
using System.Text;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Integrations;
using BoldIdp.Infrastructure.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Work item 0001: REST destinations follow the SFTP address rules and connect to the address that was checked.</summary>
public sealed class RestHostPolicyTests
{
    private static RestHostPolicy Policy(string answer, params string[] allowed) =>
        new(new RestHostOptions { AllowedPrivateServers = [.. allowed] }, (_, _) => Task.FromResult(new[] { IPAddress.Parse(answer) }));

    [Theory]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("100.64.0.1")]
    [InlineData("fd12:3456::1")]
    [InlineData("::ffff:10.0.0.5")]
    public async Task A_private_address_needs_an_entry_for_its_name_and_port(string address)
    {
        var refused = await Policy(address).RefusalAsync(new Uri("https://erp.example.com/hook"));
        Assert.Equal(SftpHostPolicy.PrivateNetworkMessage, refused);
        Assert.Null(await Policy(address, "erp.example.com:443").RefusalAsync(new Uri("https://erp.example.com/hook")));
        Assert.NotNull(await Policy(address, "erp.example.com:443").RefusalAsync(new Uri("https://erp.example.com:8443/hook")));
        Assert.NotNull(await Policy(address, "other.example.com:443").RefusalAsync(new Uri("https://erp.example.com/hook")));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("169.254.169.254")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("224.0.0.1")]
    [InlineData("240.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("168.63.129.16")]
    [InlineData("100.100.100.200")]
    public async Task Some_addresses_are_refused_even_when_listed(string address) =>
        Assert.Equal(SftpHostPolicy.NeverAllowedMessage, await Policy(address, "erp.example.com:443").RefusalAsync(new Uri("https://erp.example.com/hook")));

    [Fact]
    public async Task An_address_typed_in_the_url_is_checked_and_can_be_listed()
    {
        Assert.NotNull(await Policy("203.0.113.1").RefusalAsync(new Uri("https://10.0.0.5/hook")));
        Assert.Null(await Policy("203.0.113.1", "10.0.0.5:443").RefusalAsync(new Uri("https://10.0.0.5/hook")));
        Assert.Null(await Policy("203.0.113.1", "[fd12::1]:8443").RefusalAsync(new Uri("https://[fd12::1]:8443/hook")));
    }

    /// <summary>The name answers with a public address when it is checked before sending and with a private one when connecting.</summary>
    [Fact]
    public async Task A_name_that_changes_after_the_check_is_refused_when_connecting()
    {
        var lookups = 0;
        var policy = new RestHostPolicy(new RestHostOptions(), (_, _) => Task.FromResult(new[] { IPAddress.Parse(lookups++ == 0 ? "203.0.113.5" : "10.0.0.5") }));
        var dialed = new List<IPAddress>();
        var result = await Dispatcher(policy, (a, _, _) => { dialed.Add(a); throw new SocketException(); }).SendAsync(Guid.NewGuid(), Request("http://erp.example.com/hook"));
        Assert.Equal((false, SftpHostPolicy.PrivateNetworkMessage), (result.Success, result.Message));
        Assert.Empty(dialed);
    }

    [Fact]
    public async Task The_connection_goes_to_the_checked_address_and_keeps_the_host_name()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var received = Task.Run(async () =>
        {
            using var client = await server.AcceptTcpClientAsync();
            var buffer = new byte[8192];
            var read = await client.GetStream().ReadAsync(buffer);
            await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
            return Encoding.ASCII.GetString(buffer, 0, read);
        });
        var dialed = new List<string>();
        var result = await Dispatcher(Policy("203.0.113.5"), async (address, port, ct) =>
        {
            dialed.Add($"{address}:{port}");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(server.LocalEndpoint, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }).SendAsync(Guid.NewGuid(), Request("http://erp.example.com:8080/hook"));

        Assert.True(result.Success, result.Message);
        Assert.Equal(["203.0.113.5:8080"], dialed);
        Assert.Contains("Host: erp.example.com:8080", await received);
    }

    [Fact]
    public async Task An_api_address_set_in_a_schema_follows_the_same_rules()
    {
        using var client = new HttpClient(RestHttpHandler.Create(Policy("10.0.0.5"), useProxy: false));
        var connector = new BoldIdp.Infrastructure.Connectors.RestDestinationConnector(client);
        var answer = await connector.ExecuteAsync(new BoldIdp.Application.Exports.Connectors.ConnectorRequest("POST", new Uri("https://erp.example.com/hook"), new Dictionary<string, string>(), "{}", "application/json", Guid.NewGuid(), "c", TimeSpan.FromSeconds(5)));
        Assert.Equal(SftpHostPolicy.PrivateNetworkMessage, connector.ParseResponse(answer).FailureReason);
    }

    private static RestDestinationDispatcher Dispatcher(RestHostPolicy policy, Func<IPAddress, int, CancellationToken, Task<Stream>> dial) =>
        new(new Factory(RestHttpHandler.Create(policy, dial, useProxy: false)), new NoSecrets(), policy);

    private static RestDeliveryRequest Request(string url) => new(url, "POST", "JSON", "None", string.Empty, new Dictionary<string, string>(), new Dictionary<string, object?>());

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class NoSecrets : ISecretResolver
    {
        public Task<string> ResolveSecretAsync(Guid tenantId, string secretReference, CancellationToken cancellationToken = default) => Task.FromResult(string.Empty);
    }
}
